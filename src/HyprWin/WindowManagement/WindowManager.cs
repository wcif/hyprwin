using System.ComponentModel;
using System.Runtime.InteropServices;
using HyprWin.Core;
using HyprWin.Core.Layouts;
using HyprWin.Input;
using HyprWin.Logging;
using HyprWin.Rendering;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.WindowManagement;

/// <summary>
/// Turns window events and commands into layout changes, and layout changes into window positions.
/// Everything here runs on the main thread, except <see cref="RestoreWindows"/> after a crash.
/// </summary>
internal sealed unsafe partial class WindowManager
{
    /// <summary>Apps that insist on their own position are corrected this often, then left alone.</summary>
    private const int MaxCorrections = 3;

    /// <summary>How far one key press moves or resizes, at 100% scaling.</summary>
    private const int KeyboardStep = 40;
    private const nint MouseTimer = 1, SettleTimer = 2, FrameTimer = 3, SessionTimer = 4, DisplayTimer = 5, SweepTimer = 6, VerifyTimer = 7, StackTimer = 8;
    private const uint MouseTimerInterval = 25, SettleTime = 250;

    private static readonly (uint Min, uint Max)[] EventRanges =
    [
        (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND),
        (EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND),
        (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
        (EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE),
        (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_NAMECHANGE),
        (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
    ];

    private readonly Func<nint, bool> _restricted;
    private readonly Dictionary<nint, (nint Owner, Session.Entry Entry)> _palettes = [];
    private readonly HashSet<uint> _reported = [];
    private readonly string _sessionPath;
    private readonly nint _messageWindow;
    private readonly Action<Keybind> _executeBind;
    private readonly WinEventProc _onWinEvent; // a field, so the GC cannot collect it while Windows holds it
    private readonly List<nint> _eventHooks = [];
    private readonly Dictionary<nint, ManagedWindow> _windows = [];
    private readonly Dictionary<nint, Output> _outputs = []; // by monitor handle
    private readonly HashSet<Workspace> _dirty = []; // to arrange at the end of the current event
    private readonly Queue<ManagerEvent> _events = []; // told to others once we are done
    private Config _config;
    private Workspaces _spaces;
    private Session _session = new([], []); // from the previous run or before the pause
    private readonly FrameClock _clock;
    private bool _settling, _starting, _systemAnimations, _deliveringEvents;
    private Output? _cursorOutput;
    private InputHook? _input;
    private long _focusSequence;
    private nint _active, _dragged;
    private HoverFocus _hover;
    private POINT _cursor;
    private Rect _dragStart;

    public WindowManager(Config config, nint messageWindow, Action<Keybind> executeBind, string? sessionPath = null, Func<nint, bool>? restricted = null)
    {
        _restricted = restricted ?? Window.HigherIntegrity;
        _sessionPath = sessionPath ?? Session.FilePath;
        (_config, _messageWindow, _executeBind) = (config, messageWindow, executeBind);
        _onWinEvent = OnWinEvent;
        _spaces = new Workspaces(config);
        _clock = new FrameClock(messageWindow, FrameMessage);
    }

    public bool Running { get; private set; }

    /// <summary>window_open, window_close, focus and workspace. Raised when our state is consistent, so handlers may run commands.</summary>
    public event Action<ManagerEvent>? Happened;

    public void Start()
    {
        if (Running) return;
        Running = true;
        var devices = stackalloc RAWINPUTDEVICE[2];
        devices[0] = new() { Page = 1, Usage = 2, Flags = 0x100, Target = _messageWindow };
        devices[1] = new() { Page = 1, Usage = 6, Flags = 0x100, Target = _messageWindow };
        if (RegisterRawInputDevices(devices, 2, sizeof(RAWINPUTDEVICE)) == 0) Log.Warn("Raw input watchdog unavailable");
        _input = new InputHook(_config, ExecuteShortcut, OnPointer);
        foreach (var (min, max) in EventRanges)
        {
            nint hook = SetWinEventHook(min, max, 0, _onWinEvent, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (hook == 0) throw new Win32Exception("SetWinEventHook failed");
            _eventHooks.Add(hook);
        }
        UpdateMouseTimer();
        SetTimer(_messageWindow, SweepTimer, 1500, 0);
        _systemAnimations = SystemAnimationsEnabled();
        _starting = true;
        Session.Recover(_sessionPath);
        _session = Session.Load(_sessionPath);
        // After a reboot all of its windows are gone, and the last workspace means nothing any more.
        if (!_session.Windows.Any(e => IsSameWindow(e, (nint)e.Hwnd))) _session = new([], []);
        _spaces = new Workspaces(_config);
        UpdateOutputs();
        if (_outputs.Count == 0 || _displayGate.Pending) OnDisplayChange();
        foreach (nint hwnd in EnumerateWindows()) Sync(hwnd);
        RestoreLayouts();
        OnForeground(GetForegroundWindow());
        ShowAndHide();
        UpdateWallpapers();
        _starting = false;
        _events.Clear(); // nothing was opened, it was already there
        Log.Info($"Managing {_windows.Count} windows on {_outputs.Count} monitors");
        Changed?.Invoke();
    }

    /// <summary>Stops managing without repositioning clients. Safe to call at any time.</summary>
    public void Stop()
    {
        if (!Running) return;
        Running = false;
        _input?.Dispose();
        _input = null;
        CancelGesture();
        _preview.Dispose();
        _previewDrop = null;
        foreach (nint hook in _eventHooks) UnhookWinEvent(hook);
        _eventHooks.Clear();
        UpdateMouseTimer();
        KillTimer(_messageWindow, SettleTimer);
        KillTimer(_messageWindow, SessionTimer);
        KillTimer(_messageWindow, DisplayTimer);
        KillTimer(_messageWindow, SweepTimer);
        KillTimer(_messageWindow, StackTimer);
        _stackChecks = 0;
        KillTimer(_messageWindow, VerifyTimer);
        _verifying = false;
        _settling = false;
        foreach (var w in _windows.Values.Where(w => w.Fullscreen)) Taskbar.MarkFullscreen(w.Hwnd, false);
        StopFrames();
        // Keep the pre-release intent until the client has actually consumed its queue.
        SaveSession();
        RestoreWindows();
        // Layer workers finish independently. A pending layer remains recoverable.
        var released = Session.Load(_sessionPath);
        (released with { Windows = released.Windows.Select(e => e.Observed()).ToArray() }).Save(_sessionPath);
        foreach (var w in _windows.Values) w.Border.Dispose();
        _windows.Clear();
        _outputs.Clear();
        _dirty.Clear();
        _resizeWorkspace = null;
        _waitingSlide = 0;
        _dragged = _active = 0;
        _hover = default;
        _cursorOutput = null;
        _focusIntent = _closedOn = null;
        _events.Clear();
        Log.Info("Stopped, windows restored");
        Changed?.Invoke();
    }

    /// <summary>Switches to a new configuration without disturbing what did not change.</summary>
    public void ApplyConfig(Config config)
    {
        var old = _config;
        _config = config;
        if (!Running) return;
        EndGesture();
        _input?.Configure(config);
        UpdateMouseTimer();
        _spaces.ApplyConfig(config);

        foreach (var w in _windows.Values.ToList())
        {
            if (!w.StillExists)
            {
                Forget(w);
                continue;
            }
            w.Effects = config.EffectsFor(w.Info);
            var kind = WindowClassifier.Classify(w.Info, config);
            if (kind == WindowClassifier.Classify(w.Info, old)) continue; // keeps manually toggled windows as they are
            if (kind == WindowKind.Ignore)
            {
                Release(w);
                Forget(w);
            }
            else if (w.Floating != (kind == WindowKind.Float)) ToggleFloating(w);
        }
        foreach (nint hwnd in EnumerateWindows()) Sync(hwnd); // windows that were ignored until now
        UpdateInputPolicy(GetForegroundWindow());
        foreach (var output in _spaces.Outputs) _dirty.Add(output.Active);
        _dirty.Add(_spaces.Special);
        foreach (var w in _windows.Values)
        {
            if (config.AnimationBackend == AnimationBackend.Window && w.Motion is { WorkspaceSlide: false, Ghost: { } ghost } moving)
            {
                ghost.Dispose();
                moving.Ghost = null;
                moving.Direct = true;
            }
            if (w.Leaving && AnimationFor("workspaces", w) is null)
            {
                w.Motion = null;
                w.Fade = null;
                HideNow(w);
            }
            if (w.OnScreen && w.Motion is { } motion && AnimationFor("windows", w) is null)
            {
                w.Motion = null;
                Request(w, motion.To);
            }
            if (!w.Leaving && w.Fade is not null && AnimationFor("fade", w) is null) w.Fade = null;
            UpdateLayer(w);
            UpdateOpacity(w);
            UpdateCorners(w);
        }
        ShowAndHide();
        UpdateWallpapers();
        _events.Clear();
        Changed?.Invoke();
    }

    private static bool SystemAnimationsEnabled() =>
        !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out int animations, 0) || animations != 0;

    public void OnAnimationSettingChange()
    {
        bool enabled = SystemAnimationsEnabled();
        if (enabled == _systemAnimations) return;
        _systemAnimations = enabled;
        if (_config.Animations is null) ApplyConfig(_config);
    }

    public void RestoreWindows()
    {
        foreach (var w in _windows.Values) Release(w);
        foreach (var (hwnd, item) in _palettes)
            if (item.Entry.Matches(hwnd)) ShowWindowAsync(hwnd, SW_SHOWNA);
        _palettes.Clear();
    }

    /// <summary>Release visibility and decoration changes without moving the client.</summary>
    private void Release(ManagedWindow w)
    {
        if (!w.StillExists) return;
        if (w.Hidden) ShowWindowAsync(w.Hwnd, SW_SHOWNA);
        w.Hidden = w.Leaving = false;
        w.Motion = null;
        w.Fade = null;
        UpdateCorners(w, restore: true);
        if (w.Layer is LayerState.Pending or LayerState.Ready) RemoveLayer(w);
    }

    public static List<nint> EnumerateWindows()
    {
        List<nint> windows = [];
        EnumWindows((hwnd, _) => { windows.Add(hwnd); return true; }, 0);
        return windows;
    }

    // ---- Events -------------------------------------------------------------------------------

    private void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        const int OBJID_WINDOW = 0;
        if (_displayGate.Suspended || idObject != OBJID_WINDOW || idChild != 0 || hwnd == 0 || !Running) return;
        try
        {
            _windows.TryGetValue(hwnd, out var known);
            if (known != null) IdleTrace.Event("WinEvent", hwnd, ev);
            switch (ev)
            {
                case EVENT_OBJECT_DESTROY:
                    if (known is null) return;
                    Forget(known, destroyed: true);
                    break;
                case EVENT_SYSTEM_FOREGROUND:
                    Sync(hwnd);
                    if (GetForegroundWindow() == hwnd) OnForeground(hwnd); // else it is old news
                    break;
                case EVENT_SYSTEM_MOVESIZESTART:
                    (_dragged, _dragStart) = (hwnd, Window.Frame(hwnd));
                    if (known is not null) known.Motion = null;
                    break;
                case EVENT_SYSTEM_MOVESIZEEND:
                    if (_dragged != hwnd) break;
                    _dragged = 0;
                    if (known is { Tiled: true } && GetCursorPos(out var dropped)) OnDragged(known, dropped);
                    else if (known is { Floating: true, OnScreen: true }) AdoptOutput(known, Window.Frame(hwnd));
                    break;
                case EVENT_OBJECT_LOCATIONCHANGE:
                    if (known is null) return;
                    OnLocationChange(known);
                    break;
                case EVENT_OBJECT_NAMECHANGE: // some windows are shown first and get their title later
                    if (known is null) Sync(hwnd);
                    else known.Title = Window.Title(hwnd);
                    break;
                default:
                    Sync(hwnd);
                    break;
            }
            Finish();
        }
        catch (Exception e) // an exception must not escape into the native caller
        {
            Log.Error($"Event 0x{ev:X} for window 0x{hwnd:X} failed", e);
        }
    }

    /// <summary>Brings our state for a window in line with what is on screen, whatever event got us here.</summary>
    private void Sync(nint hwnd)
    {
        if (_windows.TryGetValue(hwnd, out var previous) && !previous.StillExists) Forget(previous);
        bool shown = Window.IsShown(hwnd);
        if (!_windows.TryGetValue(hwnd, out var w))
        {
            if (_spaces.Outputs.Count == 0 || !shown || GetAncestor(hwnd, GA_ROOT) != hwnd) return;
            if (GetWindowThreadProcessId(hwnd, out uint pid) == 0) return;
            var info = Window.Info(hwnd);
            var kind = WindowClassifier.Classify(info, _config);
            if (kind == WindowKind.Ignore) return;
            if (_restricted(hwnd))
            {
                if (_reported.Add(pid)) Log.Warn($"Skipping higher-integrity process {pid} ({info.Process})");
                return;
            }
            var saved = _session.Windows.FirstOrDefault(e => e.Hwnd == hwnd && IsSameWindow(e, hwnd));
            if (saved?.Pending == true && saved.Observed().Pending) return;
            var effects = _config.EffectsFor(info);
            w = _windows[hwnd] = new ManagedWindow(hwnd, pid, info, ChooseWorkspace(hwnd, effects, saved))
            { Floating = saved?.Floating ?? kind == WindowKind.Float, Effects = effects };
            if (!w.Floating && saved is null && effects.Pseudo) w.PseudoSize = w.NaturalSize;
            if (!w.Floating && saved?.PseudoSize is { Width: > 0 and <= 65535, Height: > 0 and <= 65535 } size) w.PseudoSize = size;
            if (w.Floating && (saved?.Pinned ?? effects.Pin) && !w.Workspace.IsSpecial) w.Pin = OutputOf(hwnd);
            IdleTrace.Event(info.Class switch
            {
                "CabinetWClass" => "Explorer",
                "CASCADIA_HOSTING_WINDOW_CLASS" or "ConsoleWindowClass" => "Terminal",
                "Notepad" => "Notepad",
                "ApplicationFrameWindow" => "AppFrame",
                _ when info.Process.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase) => "Chrome",
                _ when info.Process.Equals("WindowsTerminal.exe", StringComparison.OrdinalIgnoreCase) => "Terminal",
                _ => "Manage",
            }, hwnd, pid);
            _spaces.Assign(hwnd, w.Workspace);
            Log.Info($"New window {w}: {(w.Floating ? "float" : "tile")} on workspace {w.Workspace.Name}");
            _events.Enqueue(new("window_open", info, w.Workspace.Name, hwnd));
            if (!_starting)
            {
                w.Opening = true;
                if (AnimationFor("fade", w) is not null) w.Alpha = 0;
            }
            UpdateLayer(w);
            UpdateCorners(w);
        }
        // Showing and hiding takes the app a moment. Until then, being invisible does not mean that the app hid itself.
        if (w.Hidden && !w.Leaving && !IsWindowVisible(hwnd)) w.HideObserved = true;
        if (w.Hidden || (_settling && !IsWindowVisible(hwnd)))
        {
            if (w.Hidden && IsWindowVisible(hwnd)) StartSettling();
            return;
        }
        bool native = shown && IsFullscreen(w);
        if (w.NativeFullscreen != native)
        {
            w.NativeFullscreen = native;
            w.Motion = null;
            if (native)
            {
                if (_gesture?.Window == w) CancelGesture();
                w.Fade = null;
                SetAlpha(w, 1);
                if (w.Layer is LayerState.Ready or LayerState.Pending) RemoveLayer(w);
            }
            else { UpdateLayer(w); UpdateOpacity(w); }
            if (w.Tiled)
            {
                w.Workspace.Suspend(hwnd, native || !shown);
                _dirty.Add(w.Workspace);
            }
            if (hwnd == GetForegroundWindow()) UpdateInputPolicy(hwnd);
            UpdateBorder(w);
        }
        if (w.Shown == shown) return;

        Log.Debug($"{w} {(shown ? "shown" : "hidden")}");
        w.Shown = shown;
        if (!shown)
        {
            if (hwnd == _active && !IsWindowVisible(hwnd)) w.ActiveCloseAt = Environment.TickCount64;
            if (_gesture?.Window == w) CancelGesture();
            w.Motion = null;
            DetachTab(w);
            if (w.Tiled)
            {
                w.Workspace.Suspend(hwnd, true);
                _dirty.Add(w.Workspace);
            }
        }
        else
        {
            w.ActiveCloseAt = null;
            if (w.Tiled)
            {
                w.Workspace.Suspend(hwnd, native);
                _dirty.Add(w.Workspace);
            }
            else if (!w.Floating) Tile(w);
            else w.Opening = false;
            UpdateOpacity(w);
            if (!w.OnScreen) StartSettling(); // it opened on a hidden workspace: hide it, or go there if it has the focus
        }
        UpdateBorder(w);
    }

    private void Reconcile()
    {
        IdleTrace.Event("Reconcile", GetForegroundWindow(), (uint)_windows.Count);
        var order = EnumerateWindows();
        foreach (var hwnd in _windows.Keys.Union(order).ToArray())
        {
            Sync(hwnd);
            if (!_windows.TryGetValue(hwnd, out var w) || w.Hidden || w.Leaving || IsWindowVisible(hwnd) || IsIconic(hwnd)) continue;
            // A client that withdrew its window (e.g. close to tray) gives back
            // its slot. A cloaked or minimized client still owns its place.
            if (Window.IsCloaked(hwnd)) continue;
            Release(w);
            Forget(w);
        }
        var foreground = GetForegroundWindow();
        if (foreground != _active) OnForeground(foreground);
        else UpdateInputPolicy(foreground);
        if (RepairStacking(order)) ScheduleStackCheck();
    }

    private static bool IsSameWindow(Session.Entry e, nint hwnd) => e.Matches(hwnd);

    private Workspace ChooseWorkspace(nint hwnd, WindowRule effects, Session.Entry? saved)
    {
        if (saved is not null && Workspace.IsName(saved.Workspace)) return _spaces[saved.Workspace];
        if (effects.Workspace is { } workspace) return _spaces[workspace];
        if (_windows.TryGetValue(GetWindow(hwnd, GW_OWNER), out var owner)) return owner.Workspace;
        var output = OutputOf(hwnd) ?? _spaces.Focused;
        bool fromSpecial = _windows.TryGetValue(_active, out var active) && active.Workspace is { IsSpecial: true, Visible: true } && active.Workspace.Output == output;
        return fromSpecial ? _spaces.Special : output.Active;
    }

    internal static ManagedWindow? Previous(IEnumerable<ManagedWindow> windows, Workspace workspace, POINT? cursor = null, nint hit = 0) =>
        windows.Where(o => o.Workspace == workspace && !o.Sticky && o.Shown && o.StillExists
            && !IsIconic(o.Hwnd) && IsWindowEnabled(o.Hwnd) && (o.Hidden || Window.IsShown(o.Hwnd))
            && (o.Group == null || o.Group.Active == o)).MaxBy(o =>
            {
                // After a close the client may still be animating into the vacated space.
                int priority = 0;
                if (cursor is { } point && !o.Hidden && !o.Effects.NoHover)
                {
                    if (o.Hwnd == hit && !o.Tiled) priority = 2;
                    else if (o.Tiled && o.Target.Contains(point.X, point.Y)) priority = 1;
                }
                return (priority, o.FocusOrder);
            });

    private Workspace? _closedOn;

    // Windows may activate a neighbor between WM_CLOSE / HIDE and DESTROY.
    // Only follow that handoff briefly, and never across workspaces or into another app's dialog.
    internal static bool CloseHandoff(ManagedWindow closing, ManagedWindow? successor, long now) =>
        closing.ActiveCloseAt is { } at && now - at is >= 0 and <= SettleTime
        && successor is { Tiled: true } && successor.Workspace == closing.Workspace
        && !closing.Hidden && !closing.Leaving;

    private void Forget(ManagedWindow w, bool destroyed = false)
    {
        if (_gesture?.Window == w) CancelGesture();
        if (_dragged == w.Hwnd) _dragged = 0;
        _input?.SetTarget(w.Hwnd, false);
        IdleTrace.Event("Forget", w.Hwnd);
        Log.Info($"Closed {w}");
        _events.Enqueue(new("window_close", w.Info with { Title = w.Title }, w.Workspace.Name, w.Hwnd));
        Untile(w);
        w.Motion = null;
        w.Border.Dispose();
        _windows.Remove(w.Hwnd);
        w.Workspace.Windows.Remove(w.Hwnd);
        bool wasActive = _active == w.Hwnd && w.Workspace.LastFocused == w.Hwnd;
        if (w.Workspace.LastFocused == w.Hwnd)
            w.Workspace.LastFocused = Previous(_windows.Values, w.Workspace)?.Hwnd ?? 0;
        if ((destroyed || !w.StillExists) && (wasActive ||
            CloseHandoff(w, _windows.GetValueOrDefault(GetForegroundWindow()), Environment.TickCount64)))
            _closedOn = w.Workspace;
    }

    private bool _keyboard;

    private void ExecuteShortcut(Keybind bind)
    {
        // A queued keystroke can beat EVENT_SYSTEM_FOREGROUND to the manager.
        nint foreground = GetForegroundWindow();
        if (foreground != _active) UpdateInputPolicy(foreground);
        if (_input is not { Passthrough: false }) return;
        _keyboard = true;
        try { _executeBind(bind); }
        finally { _keyboard = false; }
    }

    private void UpdateInputPolicy(nint hwnd)
    {
        if (_input is null) return;
        bool pass = false;
        if (_windows.TryGetValue(hwnd, out var window))
            pass = window.Effects.Passthrough || window.NativeFullscreen || window.Sticky;
        else if (hwnd != 0 && Window.ClassName(hwnd) is not ("WorkerW" or "Progman" or "Shell_TrayWnd"))
            pass = OutputOf(hwnd)?.Bounds == Window.OuterRect(hwnd)
                || _restricted(hwnd)
                || (_config.WindowRules.Any(r => r.Passthrough) && _config.EffectsFor(Window.Info(hwnd)).Passthrough);
        if (pass && !_input.Passthrough)
        {
            EndGesture();
            _dragged = 0;
        }
        _input.Passthrough = pass;
    }

    private void OnForeground(nint hwnd)
    {
        UpdateInputPolicy(hwnd);
        nint previous = _active;
        // Windows can activate a Z-order neighbor before sending DESTROY.
        if (_windows.TryGetValue(previous, out var closed) && !closed.StillExists)
        {
            Forget(closed);
            if (hwnd != GetForegroundWindow()) return;
        }
        if (previous != hwnd) _hover.Foreground(hwnd);
        _active = hwnd;
        ScheduleStackCheck();
        if (_windows.TryGetValue(previous, out var old))
        {
            UpdateBorder(old);
            UpdateOpacity(old);
        }
        if (!_windows.TryGetValue(hwnd, out var w)) return;
        if (!w.OnScreen)
        {
            w.ActivatedAfterHide = !w.Hidden || w.HideObserved && !w.Leaving;
            StartSettling();
            return;
        }
        if (!w.Sticky)
        {
            w.FocusOrder = ++_focusSequence;
            w.Workspace.LastFocused = hwnd;
            _spaces.Focused = w.Workspace.Output!;
        }
        UpdateBorder(w);
        UpdateOpacity(w);
        if (hwnd != previous) _events.Enqueue(new("focus", w.Info with { Title = w.Title }, w.Workspace.Name, hwnd));
    }

    // Foreground activation and the resulting raise can arrive on different queues.
    // Re-read the real order after activation, even if the first snapshot looks right.
    private int _stackChecks;

    private void ScheduleStackCheck()
    {
        if (_stackChecks == 0) SetTimer(_messageWindow, StackTimer, 50, 0);
        _stackChecks = 4;
    }

    private bool RepairStacking(List<nint> order)
    {
        bool requested = false;
        foreach (var output in _spaces.Outputs)
        {
            var clients = _windows.Values.Where(w => w.OnScreen && !w.Sticky && !w.Hidden && !w.Leaving
                && w.StillExists && OutputOf(w.Hwnd) == output && Window.IsShown(w.Hwnd)).ToDictionary(w => w.Hwnd);
            if (clients.Count == 0 || clients.Values.Any(w => w.Fullscreen || w.NativeFullscreen)) continue;

            // Scratchpad floats > scratchpad tiles > ordinary floats > ordinary tiles.
            // Only real windows anchor the order. Borders move independently on the visual thread.
            List<(nint Hwnd, int Rank, bool Movable)> stack = [];
            for (int index = 0; index < order.Count; index++)
            {
                nint hwnd = order[index];
                int style = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((style & WS_EX_TOPMOST) != 0) continue;
                if (clients.TryGetValue(hwnd, out var w))
                {
                    stack.Add((hwnd, (w.Workspace.IsSpecial ? 2 : 0) + (w.Floating ? 1 : 0), true));
                    nint border = w.Border.Hwnd;
                    if (border != 0 && IsWindowVisible(border))
                    {
                        // Invisible helpers and click-through overlays can sit between the two
                        // indefinitely. Repair only a reversal or a crossing with another client.
                        int behind = order.IndexOf(border);
                        if (behind >= 0 && behind < index || behind > index + 1
                            && order.FindIndex(index + 1, behind - index - 1, clients.ContainsKey) >= 0)
                        {
                            IdleTrace.Event("BorderRestack", hwnd);
                            w.Border.Restack();
                        }
                    }
                    continue;
                }

                // Explorer owns both folder windows and the desktop. The desktop must
                // never become a palette anchor that moves every tile behind it.
                if ((style & (WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT)) != WS_EX_TOOLWINDOW
                    || !Window.IsShown(hwnd) || OutputOf(hwnd) != output || GetWindowThreadProcessId(hwnd, out uint pid) == 0
                    || WindowClassifier.IsShellClass(Window.ClassName(hwnd))) continue;
                nint owner = GetWindow(hwnd, GW_OWNER);
                if (owner == 0)
                {
                    if ((style & WS_EX_NOACTIVATE) == 0 && clients.Values.Any(client => client.Pid == pid))
                        stack.Add((hwnd, 1, false));
                }
                else if (clients.TryGetValue(owner, out var parent) && parent.Pid == pid)
                    stack.Add((hwnd, parent.Workspace.IsSpecial ? 3 : 1, false));
            }

            // Walk up from the bottom. Lower only clients above a higher layer, using
            // the lowest window of that layer, without taking focus or changing size.
            for (int rank = 0; rank < 3; rank++)
            {
                nint anchor = 0;
                for (int i = stack.Count - 1; i >= 0; --i)
                {
                    var item = stack[i];
                    if (anchor == 0 && item.Rank > rank) anchor = item.Hwnd;
                    if (anchor == 0 || item.Rank != rank || !item.Movable) continue;
                    Log.Debug($"Restacking {item.Hwnd:X} below {anchor:X}");
                    IdleTrace.Event("ClientRestack", item.Hwnd);
                    SetWindowPos(item.Hwnd, anchor, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS);
                    requested = true;
                }
            }
        }
        return requested;
    }

    public void OnRawInput(nint input)
    {
        RAWINPUTHEADER header;
        uint size = (uint)sizeof(RAWINPUTHEADER);
        if (GetRawInputData(input, 0x10000005, &header, ref size, size) == size && header.Type <= 1)
            _input?.ObserveRaw(header.Type == 1, GetMessageTime());
    }

    public void OnTimer(nint id)
    {
        if (!Running) return;
        if (id == StackTimer)
        {
            if (_stackChecks == 0) return;
            if (--_stackChecks == 0) KillTimer(_messageWindow, StackTimer);
            if (!_displayGate.Suspended && !_displayGate.Pending) RepairStacking(EnumerateWindows());
            return;
        }
        if (_displayGate.Suspended) return;
        if (id == VerifyTimer)
        {
            VerifyPlacements();
            if (_dirty.Count == 0) return;
        }
        if (id == SweepTimer)
        {
            if (_displayGate.Pending || _settling) return;
            Reconcile();
            SyncPalettes();
            if (_dirty.Count == 0 && _events.Count == 0 && !_tabsChanged) return;
            ScheduleSave();
        }
        if (id == DisplayTimer)
        {
            if (!_displayGate.Due(Environment.TickCount64)) return;
            var displays = ReadDisplays();
            if (!_displayGate.Sample(Environment.TickCount64, displays)) return;
            KillTimer(_messageWindow, DisplayTimer);
            EndGesture();
            UpdateOutputs(displays);
            _cursorOutput = null;
            Reconcile();
            ShowAndHide();
            UpdateWallpapers();
        }
        if (id == SessionTimer)
        {
            foreach (var w in _windows.Values)
                if (w is { Floating: true, Fullscreen: false, Motion: null, Original: not null }
                    && Session.Placement.From(w.Original)!.Applied(w.Hwnd)) w.Original = null;
            SaveSession();
            return;
        }
        if (id == MouseTimer)
        {
            OnMouseTimer(); // foreground changes arrive as separate events
            return;
        }
        else if (id == SettleTimer) Settle();
        else if (id == FrameTimer)
        {
            // The timer is only a fallback. Do not run a second animation loop between DWM frames.
            if (Now - _lastFrame >= 24) OnFrame();
            return;
        }
        Finish();
    }

    /// <summary>Sample hover separately from drag input. Never queue a message per pixel of movement.</summary>
    private void OnMouseTimer()
    {
        if (_displayGate.Pending || _input?.Passthrough == true || !GetCursorPos(out var cursor) || (cursor.X, cursor.Y) == (_cursor.X, _cursor.Y)) return;
        _cursor = cursor;
        var output = _outputs.GetValueOrDefault(MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST));
        if (output is not null && output != _cursorOutput) _spaces.Focused = _cursorOutput = output;
        if (_gesture is not null || _dragged != 0 || GetAsyncKeyState(0x01) < 0 || GetAsyncKeyState(0x02) < 0) return; // a mouse button is down
        nint hwnd = GetAncestor(WindowFromPoint(cursor), GA_ROOT);
        if (!_hover.Entered(hwnd, cursor.X, cursor.Y)) return;
        nint foreground = GetForegroundWindow();
        if (hwnd == foreground || !_windows.TryGetValue(hwnd, out var w) || !w.OnScreen || w.Effects.NoHover || !IsWindowEnabled(hwnd)) return; // disabled: it has a modal dialog
        // Do not close the Start menu or a popup because the mouse passes over a window on its way there.
        if (foreground != 0 && !_windows.ContainsKey(foreground) && Window.Info(foreground).Class is not ("Progman" or "WorkerW")) return;
        Focus(w);
    }

    private void UpdateMouseTimer()
    {
        if (Running && _config.FocusFollowsMouse) SetTimer(_messageWindow, MouseTimer, MouseTimerInterval, 0);
        else KillTimer(_messageWindow, MouseTimer);
    }

    private void OnLocationChange(ManagedWindow w)
    {
        Sync(w.Hwnd);
        if (_windows.GetValueOrDefault(w.Hwnd) != w) return;
        if (w.OnScreen && !w.NativeFullscreen && (w.Tiled || w.Fullscreen) && w.Hwnd != _dragged && _gesture?.Window != w && w.Motion is null)
        {
            if (IsZoomed(w.Hwnd)) w.Corrections = 0;
            else if (w.VerifyAt == 0 && w.Corrections < MaxCorrections && Window.Frame(w.Hwnd) != w.Target)
                VerifyLater(w);
        }
        TellTaskbar(w);
        UpdateBorder(w);
    }

    /// <summary>
    /// The taskbar checks only once whether a fullscreen window covers the monitor: when it is told about it. So this
    /// must not happen before the window has arrived.
    /// </summary>
    public void OnShellRestart()
    {
        if (!Running) return;
        foreach (var w in _windows.Values) TellTaskbar(w);
        OnDisplayChange();
    }

    private static void TellTaskbar(ManagedWindow w)
    {
        if (w.Fullscreen && w.OnScreen && w.Motion is null && Window.Frame(w.Hwnd) == w.Target) Taskbar.MarkFullscreen(w.Hwnd, true);
    }

    /// <summary>The user finished dragging a tiled window or one of its edges.</summary>
    private void OnDragged(ManagedWindow w, POINT cursor)
    {
        if (IsZoomed(w.Hwnd)) return; // dropped at the top of the screen: Windows maximized it
        var from = _dragStart;
        var to = Window.Frame(w.Hwnd);
        int left = to.X - from.X, right = to.Right - from.Right, top = to.Y - from.Y, bottom = to.Bottom - from.Bottom;
        var workspace = w.Workspace;
        _dirty.Add(workspace);
        w.Corrections = 0;

        // A resize moves at most one edge per axis; a move or an Aero Snap moves both.
        if ((left == 0 || right == 0) && (top == 0 || bottom == 0))
        {
            var layout = workspace.Layout;
            if (left != 0) layout.MoveEdge(w.Hwnd, Direction.Left, left);
            if (right != 0) layout.MoveEdge(w.Hwnd, Direction.Right, right);
            if (top != 0) layout.MoveEdge(w.Hwnd, Direction.Up, top);
            if (bottom != 0) layout.MoveEdge(w.Hwnd, Direction.Down, bottom);
            return;
        }

        Drop(w, cursor);
    }

    private void Drop(ManagedWindow w, POINT cursor)
    {
        var workspace = w.Workspace;
        var output = _outputs.GetValueOrDefault(MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST));
        if (output is null) return;
        var target = output == workspace.Output ? workspace : output.Active;
        var over = _windows.Values.FirstOrDefault(o => o != w && o.Tiled && o.OnScreen && o.Workspace == target && o.Target.Contains(cursor.X, cursor.Y));
        if (target != workspace)
        {
            if (workspace.IsSpecial) return;
            MoveToWorkspace(w, target, over?.Hwnd ?? 0);
        }
        if (over is null) return;
        if (target.Layout is DwindleLayout tree && DropSide(over, cursor) is { } side)
            tree.MoveBeside(w.Hwnd, over.Hwnd, side);
        else if (target == workspace) target.Layout.Swap(w.Hwnd, over.Hwnd);
    }

    /// <summary>A floating window was moved to another monitor, so it now belongs to the workspace there.</summary>
    private void AdoptOutput(ManagedWindow w, Rect position)
    {
        if (OutputAt(position) is not { } output || output == w.Workspace.Output || w.Workspace.IsSpecial || w.Sticky) return;
        if (w.Pin is not null) w.Pin = output;
        if (w.Parked) Untile(w);
        w.Workspace = output.Active;
        _spaces.Assign(w.Hwnd, w.Workspace);
        if (w.Hwnd == _active) (w.Workspace.LastFocused, _spaces.Focused) = (w.Hwnd, output);
    }

    internal sealed class DisplayGate
    {
        private bool _locked, _asleep;
        private long _due;
        private Display[]? _candidate;
        public bool Pending { get; private set; }
        public bool Suspended => _locked || _asleep;
        public bool Due(long now) => Pending && !Suspended && now >= _due;

        public void Change(long now, bool? locked = null, bool? asleep = null)
        {
            _locked = locked ?? _locked;
            _asleep = asleep ?? _asleep;
            _candidate = null;
            Pending = true;
            _due = now + 750;
        }

        public bool Sample(long now, Display[] current)
        {
            if (!Due(now)) return false;
            _due = now + 350;
            if (!Valid(current)) { _candidate = null; return false; }
            if (_candidate == null || !_candidate.SequenceEqual(current))
            {
                _candidate = current;
                return false;
            }
            Pending = false;
            _candidate = null;
            return true;
        }
    }

    private readonly DisplayGate _displayGate = new();

    public void OnDisplayChange(bool? locked = null, bool? asleep = null)
    {
        _displayGate.Change(Environment.TickCount64, locked, asleep);
        if (!Running) return;
        if (locked != null || asleep != null)
        {
            _dragged = 0;
            _hover = default;
            CancelGesture();
            _input?.Reset();
        }
        if (_displayGate.Suspended) KillTimer(_messageWindow, DisplayTimer);
        else SetTimer(_messageWindow, DisplayTimer, 400, 0);
    }

    // ---- Workspaces ---------------------------------------------------------------------------

    private void SwitchTo(Workspace workspace)
    {
        var before = _spaces.Outputs.ToDictionary(o => o, o => o.Active);
        _spaces.Show(workspace);
        if (workspace.IsSpecial) _slide = (0, 1);
        else if (before[workspace.Output!] is var old && old != workspace) _slide = (Math.Sign(int.Parse(workspace.Name) - int.Parse(old.Name)), 0);
        _dirty.Add(workspace);
        ShowAndHide(workspace);
        _slide = default;
        if (!workspace.IsSpecial && before[workspace.Output!] != workspace) _events.Enqueue(new("workspace", Workspace: workspace.Name));
    }

    // Own only the visibility of tool palettes. Do not style, reposition or focus them.
    private void SyncPalettes()
    {
        foreach (var (hwnd, item) in _palettes.ToArray())
        {
            if (!item.Entry.Matches(hwnd) || GetWindow(hwnd, GW_OWNER) != item.Owner)
                _palettes.Remove(hwnd);
            else if (!_windows.TryGetValue(item.Owner, out var owner) || owner.OnScreen || !owner.Shown)
            {
                if (IsWindowVisible(hwnd)) _palettes.Remove(hwnd);
                else ShowWindowAsync(hwnd, SW_SHOWNA);
            }
        }
        List<nint> hide = [];
        foreach (var hwnd in EnumerateWindows())
        {
            if (_windows.ContainsKey(hwnd) || (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) == 0
                || !Window.IsShown(hwnd) || !_windows.TryGetValue(GetWindow(hwnd, GW_OWNER), out var owner)
                || owner.OnScreen || !owner.Shown || GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != owner.Pid
                || WindowClassifier.IsShellClass(Window.ClassName(hwnd))) continue;
            _palettes[hwnd] = (owner.Hwnd, new(hwnd, pid, owner.Workspace.Name, true, true, false, Class: Window.ClassName(hwnd)));
            hide.Add(hwnd);
        }
        if (hide.Count != 0 && SaveSession())
            foreach (var hwnd in hide) ShowWindowAsync(hwnd, SW_HIDE);
    }

    /// <summary>Makes the windows on screen match the visible workspaces.</summary>
    /// <param name="focus">The workspace to give the focus to, if any.</param>
    private void ShowAndHide(Workspace? focus = null)
    {
        _tabsChanged = false;
        foreach (var pinned in _windows.Values.Where(w => w.Pin is not null))
        {
            var screen = _spaces.Outputs.Contains(pinned.Pin!) ? pinned.Pin! : _spaces.Focused;
            pinned.Pin = screen;
            if (pinned.Workspace == screen.Active) continue;
            if (pinned.Parked) Untile(pinned);
            pinned.Workspace = screen.Active;
            _spaces.Assign(pinned.Hwnd, pinned.Workspace);
        }
        ArrangeDirty(); // positions windows before they appear
        foreach (var w in _windows.Values.Where(w => !w.Hidden && w.Floating && w.OnScreen && !w.Sticky)) KeepOnOutput(w);
        double preparing = Now;
        foreach (var w in _windows.Values.Where(w => w.Hidden && w.OnScreen)) Appear(w);

        // Move the focus before hiding, or Windows picks some window to focus by itself.
        if (focus is not null)
        {
            _focusIntent = focus;
            FocusWorkspace(focus);
        }

        // A missed tray withdrawal is not ours to undo when this workspace returns.
        var hide = _windows.Values.Where(w => w.Shown && !w.OnScreen && !w.Hidden && IsWindowVisible(w.Hwnd)).ToList();
        foreach (var w in hide)
        {
            UpdateMargins(w);
            w.Hidden = true;
            w.HideObserved = w.ActivatedAfterHide = false;
        }
        if (!SaveSession() && hide.Count > 0)
        {
            // Never leave a window hidden without a durable recovery record.
            foreach (var w in hide) w.Hidden = false;
            Log.Error("Cannot record hidden windows. Restoring the desktop and exiting.");
            PostMessage(_messageWindow, WM_CLOSE, 0, 0);
            return;
        }
        SyncPalettes();
        foreach (var w in hide) Leave(w);
        // Start both sides together after journal I/O and focus changes. Leave
        // unrelated slides already running on another monitor alone.
        double start = Now;
        foreach (var w in _windows.Values)
        {
            if (w.Motion is { WorkspaceSlide: true } slide && slide.Start >= preparing)
            {
                _waitingSlide = slide.Start = start;
                if (w.Fade is { } fade) fade.Start = start;
            }
            UpdateBorder(w);
        }
        ScheduleStackCheck();
        StartSettling();
    }

    /// <summary>Look again in a moment, when apps have had the time to show and hide their windows.</summary>
    private void StartSettling()
    {
        _settling = true;
        SetTimer(_messageWindow, SettleTimer, SettleTime, 0);
    }

    internal static bool FollowActivation(ManagedWindow w, nint foreground, bool activatedAfterHide = false) =>
        activatedAfterHide && !w.Sticky && w.Hwnd == foreground && IsWindowEnabled(foreground);

    private Workspace? _focusIntent;

    internal static bool RestoreIntentForStray(ManagedWindow w, nint foreground) =>
        w.Hwnd == foreground && !FollowActivation(w, foreground, w.ActivatedAfterHide);

    private void Settle()
    {
        KillTimer(_messageWindow, SettleTimer);
        _settling = false;
        foreach (nint hwnd in _windows.Keys.ToList()) Sync(hwnd);
        foreach (var w in _windows.Values.Where(w => w.OnScreen && w.Fade is null)) SetAlpha(w, OpacityOf(w)); // never leave one faded

        var strays = _windows.Values.Where(w => w.Shown && !w.OnScreen && !w.Leaving && IsWindowVisible(w.Hwnd)).ToList();
        var foreground = GetForegroundWindow();
        if (_focusIntent is { Visible: true } intended
            && (foreground == 0 || strays.Any(w => RestoreIntentForStray(w, foreground))
                || foreground == GetShellWindow() || !_windows.ContainsKey(foreground) && Window.ClassName(foreground) == "WorkerW"))
            FocusWorkspace(intended);
        _focusIntent = null;
        if (strays.Find(w => FollowActivation(w, GetForegroundWindow(), w.ActivatedAfterHide)) is { } activated)
        {
            // For example a link that opened in a browser on another workspace.
            SelectTab(activated);
            activated.Workspace.LastFocused = activated.Hwnd;
            SwitchTo(activated.Workspace);
            return;
        }
        // Those that we already hid either came back by themselves or their app hangs. Once more, but do not wait for it.
        foreach (var w in strays.Where(w => w.Hidden))
        {
            w.ActivatedAfterHide = false;
            if (!ShowWindowAsync(w.Hwnd, SW_HIDE)) Refused(w);
        }
        KillTimer(_messageWindow, SettleTimer);
        _settling = false;
        if (strays.Exists(w => !w.Hidden)) ShowAndHide();
    }

    private void FocusWorkspace(Workspace workspace)
    {
        if (Active() is { OnScreen: true } active && active.Workspace == workspace && active.Hwnd == workspace.LastFocused)
        {
            WarpCursor(active);
            return;
        }
        var windows = _windows.Values.Where(w => w.OnScreen && !w.Sticky && w.StillExists && !IsIconic(w.Hwnd) && w.Workspace == workspace && IsWindowEnabled(w.Hwnd))
            .OrderByDescending(w => w.FocusOrder).ToList();
        var next = windows.Find(w => w.Hwnd == workspace.LastFocused) ?? windows.Find(w => w.Tiled) ?? windows.FirstOrDefault();
        if (next is not null)
        {
            Focus(next);
            return;
        }
        SendKeys(0, ((ushort)0xE8, true)); // see Focus
        SetForegroundWindow(GetShellWindow()); // the desktop
    }

    private void MoveToWorkspace(ManagedWindow w, Workspace workspace, nint near = 0)
    {
        bool tiled = w.Tiled;
        Untile(w);
        w.Workspace = workspace;
        _spaces.Assign(w.Hwnd, workspace);
        if (tiled) Tile(w, near);
        if (w.Hwnd == _active) workspace.LastFocused = w.Hwnd;
    }

    /// <summary>Brings a floating window along when its workspace moved to another monitor.</summary>
    private void KeepOnOutput(ManagedWindow w)
    {
        if (OutputAt(w.Place) is not { } from || w.Workspace.Output is not { } to) return;
        if (w.Fullscreen)
        {
            if (w.Target == to.Bounds) return;
            w.Target = to.Bounds;
            MoveToTarget(w);
        }
        else
        {
            var place = w.Place;
            var target = place.Moved(to.WorkArea.X - from.WorkArea.X, to.WorkArea.Y - from.WorkArea.Y).Reachable(to.WorkArea);
            if (target != place) Nudge(w, target.X - place.X, target.Y - place.Y, 0, 0);
        }
    }

    private void RestoreLayouts()
    {
        if (_session.Layouts is not { } saved) return;
        foreach (var space in _spaces.All)
        {
            if (saved.GetValueOrDefault(space.Name) is not { State: not null } entry) continue;
            if (entry.Home != null && !_spaces.Outputs.Any(o => o.Id == entry.Home)) space.Home = (entry.Home, entry.WasActive);
            if (!space.Visible && entry.Device is not null)
                _spaces.RestoreOutput(space, space.Home == null ? entry.Home ?? entry.Device : entry.Device);
            foreach (var id in entry.State.Order ?? [])
            {
                if (_windows.GetValueOrDefault((nint)id) is not { Floating: true, Sticky: false } parked
                    || parked.Workspace != space) continue;
                parked.Parked = true;
                space.Layout.Add(parked.Hwnd, 0);
                space.Suspend(parked.Hwnd, true);
            }
            RestoreGroups(space, entry.Groups ?? []);
            if (space.Windows.Contains((nint)entry.Focus)) space.LastFocused = (nint)entry.Focus;
            if (entry.Default == _config.LayoutFor(space.Name) && space.Layout.Windows.All(hwnd =>
                _session.Windows.Any(e => e.Hwnd == hwnd && e.Workspace == space.Name && IsSameWindow(e, hwnd))))
                _spaces.RestoreLayout(space, entry.State);
        }
    }

    private void ScheduleSave() => SetTimer(_messageWindow, SessionTimer, 400, 0);

    private bool SaveSession()
    {
        KillTimer(_messageWindow, SessionTimer);
        var session = new Session(
            _spaces.Outputs.Select(o => o.Active.Name).ToList(),
            _windows.Values.Select(w => new Session.Entry(w.Hwnd, w.Pid, w.Workspace.Name, w.Floating, w.Hidden, w.OwnsLayer,
                w.Pin is not null, w.PseudoSize, w.Info.Class,
                RestoreAlpha: w.BorrowedAlpha && (w.Hidden || w.Alpha == 0 || w.Motion is { WorkspaceSlide: true })))
                .Concat(_palettes.Values.Select(p => p.Entry))
                .Concat(_session.Windows.Where(e => e.Pending && !_palettes.ContainsKey((nint)e.Hwnd) && !_windows.ContainsKey((nint)e.Hwnd) && e.Matches((nint)e.Hwnd))
                    .Select(e => e.Observed()).Where(e => e.Pending)).ToList())
        {
            Displays = _spaces.Outputs.ToDictionary(o => o.Id, o => o.Active.Name),
            Layouts = _spaces.All.Where(s => s.Windows.Count != 0).ToDictionary(s => s.Name, s =>
                new Session.SavedLayout(_config.LayoutFor(s.Name), s.Layout.Capture(), s.LastFocused, s.Output?.Id, CaptureGroups(s), s.Home?.Device, s.Home?.Active ?? false)),
        };
        return session.Save(_sessionPath);
    }

    // ---- Tiling -------------------------------------------------------------------------------

    private void Tile(ManagedWindow w, nint near = 0)
    {
        PrepareToMove(w);
        if (w.Parked)
        {
            w.Parked = false;
            w.Workspace.Suspend(w.Hwnd, false);
        }
        w.Tiled = true;
        w.Negotiations = 0;
        w.Corrections = 0;
        var layout = w.Workspace.Layout;
        nint anchor = near != 0 ? near : w.Workspace.LastFocused;
        if (w.Opening && layout is DwindleLayout dwindle) dwindle.Open(w.Hwnd, anchor);
        else layout.Add(w.Hwnd, anchor);
        if (!w.Shown || w.NativeFullscreen) w.Workspace.Suspend(w.Hwnd, true);
        _dirty.Add(w.Workspace);
    }

    private static void PrepareToMove(ManagedWindow w)
    {
        if (w.Original is null)
        {
            var placement = new WINDOWPLACEMENT { Length = (uint)sizeof(WINDOWPLACEMENT) };
            if (GetWindowPlacement(w.Hwnd, ref placement)) w.Original = placement;
        }
        if (IsZoomed(w.Hwnd)) ShowWindowAsync(w.Hwnd, SW_SHOWNOACTIVATE); // un-maximize without stealing focus
    }

    private void Untile(ManagedWindow w)
    {
        DetachTab(w);
        if (!w.Tiled && !w.Parked) return;
        w.Parked = w.Tiled = false;
        w.Workspace.Suspend(w.Hwnd, false);
        w.Workspace.Layout.Remove(w.Hwnd);
        _dirty.Add(w.Workspace);
    }

    private void Finish()
    {
        if (_tabsChanged) ShowAndHide();
        else ArrangeDirty();
        if (_closedOn is { } space)
        {
            _closedOn = null;
            POINT? cursor = _config.FocusFollowsMouse && GetCursorPos(out var point) ? point : null;
            nint hit = cursor is { } p ? GetAncestor(WindowFromPoint(p), GA_ROOT) : 0;
            if (space.Visible && Previous(_windows.Values, space, cursor, hit) is { OnScreen: true, Hidden: false } next)
            {
                space.LastFocused = next.Hwnd;
                if (Log.Verbose) Log.Debug($"Focus after close: {next.Hwnd:X}, pointer {cursor?.X},{cursor?.Y}, hit {hit:X}");
                if (GetForegroundWindow() != next.Hwnd) Focus(next);
            }
        }
        if (_deliveringEvents) return;
        // A Lua callback may dispatch another command. Drain its events after it returns so that
        // a circular binding cannot recurse through the Lua and native stacks.
        _deliveringEvents = true;
        try
        {
            int budget = _events.Count + 32;
            while (budget-- > 0 && _events.TryDequeue(out var e)) Happened?.Invoke(e);
            if (_events.Count > 0)
            {
                Log.Warn("Stopped a loop of events from config callbacks");
                _events.Clear();
            }
        }
        finally { _deliveringEvents = false; }
        Changed?.Invoke();
    }

    private Workspace? _resizeWorkspace;

    private void MarkResize(Workspace workspace)
    {
        _resizeWorkspace = workspace;
        _dirty.Add(workspace);
    }

    private void ArrangeDirty()
    {
        if (_dirty.Count > 0) ScheduleSave();
        while (_dirty.Count > 0)
        {
            var workspace = _dirty.First();
            _dirty.Remove(workspace);
            bool resizing = workspace == _resizeWorkspace;
            if (resizing) _resizeWorkspace = null;
            if (workspace.Visible) Arrange(workspace, resizing); // the others are arranged when shown
        }
    }

    private IEnumerable<(ManagedWindow Window, Rect Frame, Rect Box)> Frames(Workspace workspace, ILayout layout)
    {
        var output = workspace.Output!;
        var area = output.WorkArea;
        if (workspace.IsSpecial) // leaves the workspace below visible around the edges
        {
            int inset = Math.Min(Scaled(50, output), Math.Max(0, (Math.Min(area.Width, area.Height) - 1) / 2));
            area = new Rect(area.X + inset, area.Y + inset, area.Width - 2 * inset, area.Height - 2 * inset);
        }
        var boxes = layout.Arrange(area);
        var rule = _config.WorkspaceRules.GetValueOrDefault(workspace.Name);
        var monitorRule = _spaces.RuleFor(output);
        bool gaps = !(_config.SmartGaps && boxes.Count == 1);
        int inner = gaps ? Scaled(rule?.GapsIn ?? monitorRule.GapsIn ?? _config.GapsIn, output) : 0, outer = gaps ? Scaled(rule?.GapsOut ?? monitorRule.GapsOut ?? _config.GapsOut, output) : 0;
        if (_config.FloatOnMinimumSize && layout is DwindleLayout tree && boxes.Any(b => Math.Min(b.Box.Width, b.Box.Height) <= 2 * Math.Max(inner, outer)))
            boxes = tree.Arrange(area, 2 * Math.Max(inner, outer) + 1);
        foreach (var (hwnd, box) in boxes)
        {
            var w = _windows[hwnd];
            if (box.Width <= 0 || box.Height <= 0)
            {
                yield return (w, default, box);
                continue;
            }
            var target = w.Fullscreen ? output.Bounds : Geometry.ApplyGaps(box, area, inner, outer);
            if (!w.Fullscreen && w.PseudoSize is { } size) target = target.FitCentered(size);
            yield return (w, target, box);
        }
    }

    private void Refused(ManagedWindow w)
    {
        if (_reported.Add(w.Pid)) Log.Warn($"Windows refused control of {w}, leaving it unmanaged");
        w.Fade = null;
        w.Motion = null;
        w.Original = null;
        w.Hidden = w.Leaving = w.Fullscreen = false;
        w.Floating = w.Sticky = true;
        Untile(w);
        if (w.Layer is LayerState.Pending or LayerState.Ready) RemoveLayer(w);
        w.Border.Hide();
        _input?.SetTarget(w.Hwnd, false);
    }

    private bool _verifying;

    private void VerifyLater(ManagedWindow w)
    {
        w.VerifyAt = Now + 180;
        if (_verifying) return;
        _verifying = true;
        SetTimer(_messageWindow, VerifyTimer, 100, 0);
    }

    private void VerifyPlacements()
    {
        var now = Now;
        foreach (var w in _windows.Values)
        {
            if (w.VerifyAt == 0 || now < w.VerifyAt) continue;
            if (w.Motion != null || _gesture != null || _dragged != 0 || _displayGate.Pending) continue;
            w.VerifyAt = 0;
            if (!w.OnScreen || !w.StillExists || !Window.IsShown(w.Hwnd) || IsZoomed(w.Hwnd)
                || IsFullscreen(w) || !w.Tiled && !w.Fullscreen) continue;
            var actual = Window.Frame(w.Hwnd);
            IdleTrace.Event("ObservedWidth", w.Hwnd, (uint)actual.Width);
            IdleTrace.Event("ObservedHeight", w.Hwnd, (uint)actual.Height);
            if (actual == w.Target)
            {
                w.Negotiations = w.Corrections = 0;
                // An async final move can complete after the last animation frame.
                // Same-process clients need not send a location notification.
                UpdateBorder(w);
                continue;
            }
            int dx = actual.Width - w.Target.Width, dy = actual.Height - w.Target.Height;
            if (!_config.FloatOnMinimumSize && !w.Fullscreen && (dx != 0 || dy != 0))
            {
                // Keep the layout's slot. Accept what the application drew in it.
                w.Corrections = MaxCorrections;
                UpdateBorder(w);
                continue;
            }
            if (w.Tiled && !w.Fullscreen && (dx > 0 || dy > 0))
            {
                var layout = w.Workspace.Layout;
                var area = w.Workspace.Output!.WorkArea;
                if (w.Negotiations++ < 2 && actual.Width <= area.Width && actual.Height <= area.Height
                    && (dx <= 0 || layout.MoveEdge(w.Hwnd, Direction.Right, dx) || layout.MoveEdge(w.Hwnd, Direction.Left, -dx))
                    && (dy <= 0 || layout.MoveEdge(w.Hwnd, Direction.Down, dy) || layout.MoveEdge(w.Hwnd, Direction.Up, -dy)))
                    _dirty.Add(w.Workspace);
                else
                {
                    Untile(w);
                    w.Floating = true;
                    w.Original = null;
                    w.Motion = null;
                    UpdateBorder(w);
                }
            }
            else if (w.Corrections++ < MaxCorrections)
            {
                if (!Position(w, w.Target)) Refused(w);
                else VerifyLater(w);
            }
        }
        if (_windows.Values.Any(w => w.VerifyAt != 0)) return;
        KillTimer(_messageWindow, VerifyTimer);
        _verifying = false;
    }

    private void Arrange(Workspace workspace, bool resizing)
    {
        Motion? folder = null;
        foreach (var (w, target, box) in Frames(workspace, workspace.Layout))
        {
            if (target.Width <= 0 || target.Height <= 0)
            {
                if (!_config.FloatOnMinimumSize) continue;
                Untile(w);
                w.Floating = true;
                Restore(w);
                return; // dirty, resplit without the unplaceable leaf
            }
            var previous = w.LayoutBox;
            w.LayoutBox = box;
            var placement = target;
            if (!_config.FloatOnMinimumSize && w.Corrections == MaxCorrections && !w.Fullscreen)
            {
                if (target == w.Target) continue;
                // Exchanging equal leaves can change the gaps at the screen edge.
                // Translate an oversized client without asking it to shrink again.
                if (!resizing && !w.Hidden && previous != box && previous.Width == box.Width && previous.Height == box.Height)
                {
                    var actual = Window.Frame(w.Hwnd);
                    if (actual.Width > w.Target.Width && actual.Width > target.Width) placement = placement with { Width = actual.Width };
                    if (actual.Height > w.Target.Height && actual.Height > target.Height) placement = placement with { Height = actual.Height };
                }
            }
            if (target != w.Target && placement == target) w.Corrections = 0;
            w.Target = target;
            if (!MoveToTarget(w, resizing, placement)) Refused(w);
            else VerifyLater(w);
            if (w.Info.Class == "CabinetWClass" && w.Motion is { SingleResize: true, Opening: false, Ghost: not null, Sent: null } motion)
            {
                if (folder != null && folder.From == motion.To && folder.To == motion.From)
                {
                    folder.Exchange = motion;
                    motion.Exchange = folder;
                    folder = null;
                }
                else folder = motion;
            }
            UpdateBorder(w);
        }
    }

    /// <summary>Asks the window to go to its target. False if Windows does not allow us to move it.</summary>
    private bool Position(ManagedWindow w, Rect frame)
    {
        if (IsZoomed(w.Hwnd) || IsFullscreen(w)) return true;
        UpdateMargins(w);
        if (Window.OuterRect(w.Hwnd) == Outer(w, frame)) return true;
        w.Requested = frame;
        return Request(w, frame);
    }

    /// <summary>The window rectangle, including the invisible resize border, that gives this frame.</summary>
    private static Rect Outer(ManagedWindow w, Rect frame) =>
        new(frame.X + w.Margins.X, frame.Y + w.Margins.Y, frame.Width + w.Margins.Width, frame.Height + w.Margins.Height);

    private bool Request(ManagedWindow w, Rect frame)
    {
        var wanted = Outer(w, frame);
        IdleTrace.Event("Width", w.Hwnd, (uint)frame.Width);
        IdleTrace.Event("Height", w.Hwnd, (uint)frame.Height);
        if (wanted.Width <= 0 || wanted.Height <= 0) return true;
        uint flags = SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS;
        var current = Window.OuterRect(w.Hwnd);
        if (current.Width == wanted.Width && current.Height == wanted.Height) flags |= SWP_NOSIZE;
        else if (w.Motion is { SingleResize: true } resize && frame == resize.To)
        {
            // A live thumbnail shows Explorer's background erase too. Preserve the
            // old pixels and queue one non-erasing repaint once the resize arrives.
            resize.DeferredPaint = w.Info.Class == "CabinetWClass" && resize.Ghost is { Hidden: true };
            flags |= resize.DeferredPaint ? SWP_NOREDRAW : SWP_NOCOPYBITS;
        }
        if ((wanted.Width < current.Width || wanted.Height < current.Height)
            && _config.BypassSizeLimits && !_config.FloatOnMinimumSize && w.Tiled && frame == w.Target
            && !w.Hidden && !w.Sticky && !w.Fullscreen && !w.NativeFullscreen && !w.Info.HasOwner
            && w.OnScreen && Window.IsShown(w.Hwnd) && !IsHungAppWindow(w.Hwnd))
            flags |= SWP_NOSENDCHANGING;
        IdleTrace.Event("PlacementFlags", w.Hwnd, flags);
        // Async, so that a hung application cannot hang us.
        return SetWindowPos(w.Hwnd, 0, wanted.X, wanted.Y, wanted.Width, wanted.Height, flags);
    }

    private static void UpdateMargins(ManagedWindow w)
    {
        if (!Window.IsShown(w.Hwnd)) return;
        Rect frame = Window.Frame(w.Hwnd), outer = Window.OuterRect(w.Hwnd);
        w.Margins = new Rect(outer.X - frame.X, outer.Y - frame.Y, outer.Width - frame.Width, outer.Height - frame.Height);
    }

    /// <summary>The app made itself fullscreen (F11, video, game).</summary>
    private bool IsFullscreen(ManagedWindow w) =>
        !w.Fullscreen && OutputOf(w.Hwnd) is { } output && output.Bounds != w.Requested && Window.OuterRect(w.Hwnd) == output.Bounds;

    private static void Restore(ManagedWindow w)
    {
        w.Motion = null;
        if (w.Original is not { } placement) return;
        if (!IsWindow(w.Hwnd)) return;
        bool maximized = placement.ShowCmd == SW_SHOWMAXIMIZED;
        placement.Flags = WPF_ASYNCWINDOWPLACEMENT;
        placement.ShowCmd = w.Hidden || (!w.Shown && !IsWindowVisible(w.Hwnd)) ? SW_HIDE // by us, or it went to the tray
            : IsIconic(w.Hwnd) ? SW_SHOWMINNOACTIVE
            : maximized && !w.Floating ? SW_SHOWMAXIMIZED
            : SW_SHOWNOACTIVATE;
        if (maximized && placement.ShowCmd == SW_SHOWMINNOACTIVE) placement.Flags |= WPF_RESTORETOMAXIMIZED;
        w.Original = placement;
        TraceWrite?.Invoke("SetWindowPlacement", w.Hwnd);
        if (!SetWindowPlacement(w.Hwnd, placement)) Log.Warn($"Cannot restore {w}: {Marshal.GetLastPInvokeErrorMessage()}");
    }

    /// <param name="above">See <see cref="Rendering.BorderWindow.Show"/>.</param>
    private void UpdateBorder(ManagedWindow w)
    {
        if (w.Sticky) return;
        bool fullscreen = w.Fullscreen || IsFullscreen(w);
        _input?.SetTarget(w.Hwnd, w.OnScreen && !w.Sticky && !fullscreen, w.Tiled);
        if (OutputOf(w.Hwnd) is not { } output) return;
        bool alone = _config.SmartGaps && w.Tiled && w.Workspace.Layout.Windows.Where(h => !w.Workspace.Suspended.Contains(h)).Take(2).Count() == 1;
        double opacity = OpacityOf(w);
        bool blur = _config.Blur && opacity < 1;
        // Arrange runs before Appear. A zero-opacity composition visual can still
        // show its previous outline when its HWND is made visible at home.
        bool arriving = !w.Leaving && (w.Hidden || w.Motion is { WorkspaceSlide: true });
        if (arriving || w.Effects.NoBorder || (_config.BorderSize <= 0 && !blur) || !(w.OnScreen || w.Leaving) || alone || fullscreen || IsZoomed(w.Hwnd))
        {
            w.Border.Hide();
            return;
        }
        bool active = w.Hwnd == _active;
        w.Border.Show(w.Hwnd, w.Motion?.Published ?? Window.Frame(w.Hwnd), Scaled(_config.BorderSize, output), (int)Math.Round(CornerRadius * output.Scale),
            (float)Math.Min(1, w.Alpha / opacity), blur, active ? _config.ActiveBorder : _config.InactiveBorder,
            AnimationFor("border", w), active ? AnimationFor("borderangle", w) : null);
    }

    // ---- Monitors -----------------------------------------------------------------------------

    private Output? OutputOf(nint hwnd) => _outputs.GetValueOrDefault(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));

    private Output? OutputAt(Rect r) =>
        _outputs.GetValueOrDefault(MonitorFromPoint(new POINT { X = r.X + r.Width / 2, Y = r.Y + r.Height / 2 }, MONITOR_DEFAULTTONEAREST));

    internal readonly record struct Display(nint Handle, string Name, string Id, Rect Bounds, Rect Work, double Scale);

    private static Display[] ReadDisplays()
    {
        List<nint> handles = [];
        if (!EnumDisplayMonitors(0, 0, (handle, _, _, _) => { handles.Add(handle); return true; }, 0)) return [];
        List<Display> displays = [];
        foreach (nint handle in handles)
        {
            var info = new MONITORINFO { Size = (uint)sizeof(MONITORINFO) };
            if (!GetMonitorInfo(handle, ref info)) return [];
            string name = new(info.Device);
            var monitor = new DISPLAY_DEVICE { Size = (uint)sizeof(DISPLAY_DEVICE) };
            string id = name; // Remote/virtual displays may have no monitor interface.
            for (uint i = 0; EnumDisplayDevices(name, i, ref monitor, 1) != 0; i++)
            {
                if ((monitor.Flags & 1) == 0 || monitor.Id[0] == 0) continue;
                id = new string(monitor.Id).ToUpperInvariant();
                break;
            }
            double scale = GetDpiForMonitor(handle, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
            displays.Add(new(handle, name, id, Window.ToRect(info.Monitor), Window.ToRect(info.Work), scale));
        }
        return displays.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray();
    }

    internal static bool Valid(Display[] displays) => displays.Length > 0
        && displays.All(d => d.Handle != 0 && d.Name.Length > 0 && d.Id.Length > 0 && d.Work.Width > 0 && d.Work.Height > 0)
        && displays.DistinctBy(d => d.Id).Count() == displays.Length
        && displays.DistinctBy(d => d.Name).Count() == displays.Length
        && displays.DistinctBy(d => d.Handle).Count() == displays.Length;

    private void UpdateOutputs(Display[]? snapshot = null)
    {
        var displays = snapshot ?? ReadDisplays();
        if (!Valid(displays)) return;
        Dictionary<nint, Output> current = [];
        List<Output> added = [];
        foreach (var display in displays)
        {
            var output = _spaces.Outputs.FirstOrDefault(o => o.Id == display.Id);
            if (output is null) added.Add(output = new Output(display.Name, display.Id));
            output.Device = display.Name;
            output.Bounds = display.Bounds;
            output.WorkArea = display.Work;
            output.Scale = display.Scale;
            current[display.Handle] = output;
        }
        if (current.Count == 0) return;
        _outputs.Clear();
        foreach (var pair in current) _outputs.Add(pair.Key, pair.Value);
        if (added.Count > 0)
        {
            var preferred = !_starting ? null : _session.Displays is { Count: > 0 } savedDisplays
                ? added.Select(o => savedDisplays.GetValueOrDefault(o.Id, savedDisplays.GetValueOrDefault(o.Device, ""))).ToList() : _session.Visible;
            _spaces.Add(added, preferred);
        }
        foreach (var gone in _spaces.Outputs.Except(_outputs.Values).ToList())
        {
            Log.Info($"Monitor {gone.Device} is gone");
            _spaces.Remove(gone);
        }
        foreach (var output in _spaces.Ordered)
        {
            var b = output.Bounds;
            Log.Info($"Monitor {output.Device}: {b.Width}x{b.Height} at {b.X},{b.Y}, scale {output.Scale:0.##}, workspace {output.Active.Name}");
        }
        foreach (var workspace in _spaces.All.Where(w => w.Visible)) _dirty.Add(workspace);
    }

    private int Scaled(int size, Output output) => (int)Math.Round(size * output.Scale * _spaces.RuleFor(output).Scale);
}
