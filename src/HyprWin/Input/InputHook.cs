using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using HyprWin.Core;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.Input;

/// <summary>
/// Global shortcuts through low-level keyboard and mouse hooks. RegisterHotKey cannot be used for these because
/// Explorer already owns most SUPER combinations (Win+V, Win+Q, Win+arrows...).
/// Both callbacks share a dedicated thread. Never wait for the manager or post movement events:
/// the manager samples the cursor at frame rate during a drag.
/// </summary>
internal sealed unsafe class InputHook : IDisposable
{
    private const nint OwnInput = 0x48595052; // marks keys we inject ourselves

    private sealed class Bindings(Config config)
    {
        public readonly Config Config = config;
        public readonly Dictionary<(Modifiers, int), Keybind> Keys = config.Keybinds.ToDictionary(b => (b.Mods, b.Key));
        public WheelSteps Wheel = new();
    }

    private volatile Bindings _bindings;
    private readonly ConcurrentDictionary<nint, bool> _targets = new();
    private readonly HookProc _mouseProc;
    private readonly Action<Keybind> _execute;
    private readonly Action<PointerEvent> _pointer;
    private uint _release;
    private volatile bool _disposed;
    public bool Passthrough { get => _keys.Passthrough; set => _keys.Passthrough = value; }
    private readonly HookProc _proc;
    private readonly Thread _thread;
    private uint _threadId;
    private const uint ResetMessage = WM_APP + 40, MaskStart = WM_APP + 41, SampleTarget = WM_APP + 42;
    private sealed record Pair(nint Keyboard, nint Mouse);
    private volatile Pair _hooks = new(0, 0);
    internal (nint Keyboard, nint Mouse) Handles
    {
        get { var pair = _hooks; return (pair.Keyboard, pair.Mouse); }
    }

    // Raw input is independent of low-level hooks. Compare message times, allowing
    // for ordering differences between the two queues and DWORD clock rollover.
    private sealed class Heartbeat
    {
        private int _last = unchecked(Environment.TickCount - 1000);
        private int _pending;
        public void Seen(uint time)
        {
            Volatile.Write(ref _last, (int)time);
            Interlocked.Exchange(ref _pending, 0);
        }

        public void Raw(int time)
        {
            if (unchecked(time - Volatile.Read(ref _last)) > 80)
                Interlocked.CompareExchange(ref _pending, time, 0);
        }

        public bool Missed => Volatile.Read(ref _pending) is int time && time != 0
            && unchecked(Environment.TickCount - time) > 250 && unchecked(time - Volatile.Read(ref _last)) > 80;
    }

    private readonly Heartbeat _keyboard = new(), _mouse = new();
    private readonly ShortcutState _keys = new();
    private (nint Hwnd, bool Resize, bool Desktop) _hit;

    internal void ObserveRaw(bool keyboard, int time) => (keyboard ? _keyboard : _mouse).Raw(time);
    public void Reset()
    {
        _keys.Invalidate();
        PostThreadMessage(_threadId, ResetMessage, 0, 0);
    }

    private int Install()
    {
        var old = _hooks;
        if (old.Keyboard != 0) UnhookWindowsHookEx(old.Keyboard);
        if (old.Mouse != 0) UnhookWindowsHookEx(old.Mouse);
        _keys.Invalidate();
        _keys.BeginInput();
        _release = 0;
        _bindings.Wheel = new();
        _keyboard.Seen((uint)(Environment.TickCount - 1000));
        _mouse.Seen((uint)(Environment.TickCount - 1000));
        nint key = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(0), 0);
        nint mouse = key == 0 ? 0 : SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(0), 0);
        int error = mouse == 0 ? Marshal.GetLastPInvokeError() : 0;
        _hooks = new(key, mouse);
        return error;
    }

    // Run native hit testing between callbacks. Never query another window inside a hook.
    private void Sample()
    {
        if (!GetCursorPos(out var point)) { _hit = default; return; }
        nint hwnd = GetAncestor(WindowFromPoint(point), GA_ROOT);
        bool desktop = !_targets.ContainsKey(hwnd) && Window.ClassName(hwnd) is "Progman" or "WorkerW";
        if (!IsWindowEnabled(hwnd) || IsZoomed(hwnd) || IsHungAppWindow(hwnd)) hwnd = 0;
        _hit = (hwnd, (GetWindowLong(hwnd, GWL_STYLE) & 0x40000) != 0, desktop);
    }

    public InputHook(Config config, Action<Keybind> execute, Action<PointerEvent> pointer)
    {
        _bindings = new(config);
        (_execute, _pointer, _proc, _mouseProc) = (execute, pointer, OnKey, OnMouse);

        using var ready = new ManualResetEventSlim();
        int error = 0;
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            var timer = SetTimer(0, 0, 250, 0);
            error = Install();
            ready.Set();
            while (error == 0 && GetMessage(out var message, 0, 0, 0) > 0)
            {
                switch (message.Message)
                {
                    case MaskStart:
                        if (!_keys.Accepts((int)message.LParam)) break;
                        // Never intercept or replay Win-up. Do not deliver a late mask
                        // to an app after Win-up, or release a physically held key.
                        ushort mask = (ushort)message.WParam;
                        if (mask == ShortcutState.GestureMask && (_keys.Pressed != Modifiers.Super || GetAsyncKeyState(mask) < 0)) break;
                        if (SendKeys(OwnInput, (mask, false), (mask, true)) == 1)
                            SendKeys(OwnInput, (mask, true));
                        break;
                    case SampleTarget: Sample(); break;
                    case WM_TIMER when _hooks.Mouse != 0 && !_keyboard.Missed && !_mouse.Missed:
                        if (_keys.Accepts(_keys.BeginInput()) && _keys.Pressed == _bindings.Config.ModKey) Sample();
                        break;
                    case WM_TIMER:
                    case ResetMessage:
                        MainThread.Post(() => { if (!_disposed) _pointer(new(0, default, WM_CANCELMODE)); });
                        if (Install() != 0) Logging.Log.Warn("Input hook reinstall failed, retrying");
                        else Logging.Log.Info("Reinstalled input hooks");
                        break;
                    default: DispatchMessage(message); break;
                }
            }
            KillTimer(0, timer);
            if (_hooks.Mouse != 0) UnhookWindowsHookEx(_hooks.Mouse);
            if (_hooks.Keyboard != 0) UnhookWindowsHookEx(_hooks.Keyboard);
        })
        { IsBackground = true, Name = "input hooks", Priority = ThreadPriority.Highest };
        _thread.Start();
        ready.Wait();
        if (error != 0) throw new Win32Exception(error, "Cannot install the input hooks");
    }

    public void Configure(Config config) => _bindings = new(config);

    public void SetTarget(nint hwnd, bool enabled, bool tiled = false)
    {
        if (enabled) _targets[hwnd] = tiled;
        else _targets.TryRemove(hwnd, out _);
    }

    public void Dispose()
    {
        _disposed = true;
        PostThreadMessage(_threadId, WM_QUIT, 0, 0);
        _thread.Join(1000);
    }

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        var key = (KBDLLHOOKSTRUCT*)lParam;
        if (code < 0 || _disposed || key->ExtraInfo == OwnInput) return CallNextHookEx(0, code, wParam, lParam);

        _keyboard.Seen(key->Time);
        int generation = _keys.BeginInput();
        if (!_keys.Accepts(generation)) return CallNextHookEx(0, code, wParam, lParam);
        bool up = (uint)wParam is WM_KEYUP or WM_SYSKEYUP;
        if (_keys.Key(key->VkCode, up)) return 1;
        if (!up && _keys.Pressed == _bindings.Config.ModKey) PostThreadMessage(_threadId, SampleTarget, 0, 0);
        if (up)
            return _keys.Swallowed.Remove(key->VkCode) ? 1 : CallNextHookEx(0, code, wParam, lParam);

        var bindings = _bindings;
        var mods = _keys.Pressed;
        if (mods == Modifiers.Super && key->VkCode == 'L') return CallNextHookEx(0, code, wParam, lParam);
        if (!bindings.Keys.TryGetValue((mods, (int)key->VkCode), out var bind))
            return _keys.Swallowed.Contains(key->VkCode) ? 1 : CallNextHookEx(0, code, wParam, lParam);

        if (_keys.Swallowed.Add(key->VkCode) || bind.Command == "resize") // Add is false while the key auto-repeats
        {
            // Windows must see some key between Win down and Win up, or it opens the Start menu.
            PostThreadMessage(_threadId, MaskStart, 0xE8, generation);
            MainThread.Post(() =>
            {
                // A reload may have freed the Lua function while the keystroke was queued.
                if (!_disposed && _keys.Accepts(generation) && bindings == _bindings) _execute(bind);
            });
        }
        return 1;
    }

    public readonly record struct PointerEvent(nint Hwnd, POINT At, uint Message, int Steps = 0);

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        uint message = (uint)wParam;
        if (code >= 0 && !_disposed)
        {
            _mouse.Seen(((MSLLHOOKSTRUCT*)lParam)->Time);
            if (message == 0x200 && _release == 0 && _keys.Pressed == _bindings.Config.ModKey)
                PostThreadMessage(_threadId, SampleTarget, 0, 0);
        }
        if (code >= 0 && !_disposed && message is (WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONDOWN or WM_MBUTTONUP or WM_MOUSEWHEEL))
        {
            if (HandleMouse(message, *(MSLLHOOKSTRUCT*)lParam)) return 1;
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private bool HandleMouse(uint message, MSLLHOOKSTRUCT mouse)
    {
        var bindings = _bindings;
        int generation = _keys.BeginInput();
        void Post(PointerEvent e) => MainThread.Post(() =>
        {
            if (!_disposed && _keys.Accepts(generation) && bindings == _bindings) _pointer(e);
        });

        // Pair a consumed down with its up, even if the modifier was released or the target vanished.
        if (message == _release)
        {
            _release = 0;
            if (message != WM_MBUTTONUP) Post(new(0, mouse.Pt, message));
            return true;
        }
        if (message is WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONUP) return false;
        if (_release != 0)
        {
            // A secure desktop transition can eat the up event. A new down on that button ends the old drag.
            if (message + 1 != _release) return false;
            _release = 0;
            Post(new(0, mouse.Pt, WM_CANCELMODE));
        }
        var config = bindings.Config;
        bool wheel = message == WM_MOUSEWHEEL;
        if (!_keys.Accepts(generation) || !(wheel ? config.MouseWheelWorkspaces : config.MouseBinds) || _keys.Pressed != config.ModKey) return false;
        var (hwnd, resize, desktop) = _hit;
        if (!_targets.TryGetValue(hwnd, out bool tiled))
        {
            if (!wheel || !desktop) return false;
            hwnd = 0;
        }
        if (message == WM_MBUTTONDOWN && !tiled || message == WM_RBUTTONDOWN && !resize) return false;
        PostThreadMessage(_threadId, MaskStart, _keys.BeginMouseGesture(), generation);
        if (wheel)
        {
            int steps = bindings.Wheel.Add((short)(mouse.MouseData >> 16), mouse.Time);
            if (steps != 0) Post(new(hwnd, mouse.Pt, message, steps));
        }
        else
        {
            _release = message + 1; // each button has adjacent down/up message numbers
            Post(new(hwnd, mouse.Pt, message));
        }
        return true;
    }
}
