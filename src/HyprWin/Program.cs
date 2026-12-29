using System.Runtime.InteropServices;
using HyprWin.Core;
using HyprWin.Ipc;
using HyprWin.Logging;
using HyprWin.Rendering;
using HyprWin.UI;
using HyprWin.Win32;
using HyprWin.WindowManagement;
using static HyprWin.Win32.Native;

namespace HyprWin;

/// <summary>Application lifecycle: one hidden window that receives everything addressed to HyprWin as a whole.</summary>
internal static class Program
{
    private const uint WM_RELOAD = WM_APP + 2;
    public const string MutexName = @"Local\HyprWin";
    private const int HotkeyPause = 1, HotkeyQuit = 2;

    private static readonly WndProc Proc = OnMessage;
    private static string _configPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "hyprwin", "init.lua");
    private static Config _config = new();
    private static LuaConfig? _lua;
    private static WindowManager? _manager;
    private static nint _window;
    private static Bar? _bar;
    private static TrayIcon? _tray;
    private static uint _taskbarCreated;

    [STAThread] // for the taskbar COM object
    private static int Main(string[] args)
    {
        if (args is ["msg", .. var request]) return IpcServer.RunClient(string.Join(' ', request));

        bool debug = args.Contains("--debug");
        int config = Array.IndexOf(args, "--config");
        if (config >= 0 && config + 1 < args.Length)
        {
            _configPath = Path.GetFullPath(args[config + 1]);
            args = [.. args[..config], .. args[(config + 2)..]];
        }
        if (args is ["--check-config"]) return CheckConfig();
        if (args is ["--list"]) return ListWindows();
        bool restore = args is ["--restore"] && config < 0;
        if (!restore && args is not ([] or ["--debug"]))
        {
            Console.WriteLine("Usage: hyprwin [--debug | --list | --check-config] [--config <file>]\n"
                + "       hyprwin msg <request>   asks a running HyprWin something, see docs/IPC.md\n"
                + "  --check-config  validate the Lua file without starting the manager\n"
                + "  --restore  recover windows from an interrupted session and exit\n"
                + "  --debug  verbose log, also printed to this console\n"
                + "  --list   print how each open window would be treated, then exit without touching anything\n"
                + $"  --config use this file instead of {_configPath}");
            return 2;
        }

        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            Console.Error.WriteLine("HyprWin is already running.");
            return 1;
        }

        // The session mutex makes it safe to reclaim a previous instance's bar.
        AppBarRecovery.Cleanup(crashed: true);
        if (restore)
        {
            Console.WriteLine($"Recovered {Session.Repair()} windows.");
            return 0;
        }

        if (!debug) CloseOwnConsole();
        Log.Verbose = debug;
        Log.Open();
        if (Environment.GetEnvironmentVariable("HYPRWIN_IDLE_TRACE") is { Length: > 0 } trace)
            _ = IdleTrace.Capture(trace);
        Log.Info($"HyprWin {typeof(Program).Assembly.GetName().Version} on {Environment.OSVersion.VersionString}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Crashed, restoring windows", e.ExceptionObject as Exception);
            _manager?.RestoreWindows();
        };

        // A normal (never shown) top-level window: message-only windows do not get WM_DISPLAYCHANGE.
        RegisterClass("HyprWin", Proc);
        _window = CreateWindowEx(WS_EX_TOOLWINDOW, "HyprWin", "HyprWin", WS_POPUP, 0, 0, 0, 0, 0, 0, GetModuleHandle(0), 0);
        MainThread.Start(_window);
        if (WTSRegisterSessionNotification(_window, 0) == 0) Log.Warn("Session notification registration failed");
        var mainThread = Thread.CurrentThread;
        void Quit(PosixSignalContext signal)
        {
            signal.Cancel = true;
            PostMessage(_window, WM_CLOSE, 0, 0);
            mainThread.Join(4000); // closing the console kills the process as soon as this returns
        }
        using var ctrlC = PosixSignalRegistration.Create(PosixSignal.SIGINT, Quit);
        using var consoleClosed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Quit);

        // The emergency keys use RegisterHotKey, so they work even if the keyboard hook does not.
        const uint mods = MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT;
        if (!RegisterHotKey(_window, HotkeyPause, mods, 'P') | !RegisterHotKey(_window, HotkeyQuit, mods, 'Q'))
            Log.Warn("Ctrl+Alt+Shift+P / Ctrl+Alt+Shift+Q are taken by another program; use Task Manager to stop HyprWin");

        LoadConfig();
        using var watcher = WatchConfig();
        _manager = new WindowManager(_config, _window, bind =>
        {
            if (bind.Callback is { } callback) callback();
            else Dispatch(bind.Command, bind.Arg);
        });
        using var ipc = new IpcServer(Answer);
        _manager.Happened += e =>
        {
            if (e.Window is { } w) _lua?.Emit(e.Name, ("process", w.Process), ("class", w.Class), ("title", w.Title),
                ("workspace", e.Workspace!), ("hwnd", e.Hwnd.ToString()!));
            else _lua?.Emit(e.Name, ("name", e.Workspace!));
            ipc.Publish(new { Event = e.Name, e.Workspace, e.Window?.Process, e.Window?.Class, e.Window?.Title, e.Hwnd });
        };
        _bar = new Bar(_manager, _window, Dispatch);
        _manager.Changed += _bar.Update;
        _tray = new TrayIcon(_window);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        try
        {
            _manager.Start();
            _bar.Apply(Shown(_config.Bar));
            _tray.Show(_config.TrayIcon, paused: false);
            ipc.Start();
            _lua?.Emit("start");
            RunMessageLoop();
        }
        finally
        {
            WTSUnRegisterSessionNotification(_window);
            _manager.Stop();
            _tray.Show(false, paused: false);
            UiThread.Stop();
            AppBarRecovery.Cleanup(crashed: false);
        }
        return 0;
    }

    private static nint OnMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case 0xFF: // WM_INPUT, DefWindowProc performs cleanup
                    _manager?.OnRawInput(lParam);
                    break;
                case WM_TIMER when wParam == Bar.Timer:
                    _bar?.Tick();
                    return 0;
                case WM_TIMER:
                    _manager?.OnTimer(wParam);
                    return 0;
                case WindowManager.FrameMessage:
                    _manager?.OnFrameMessage();
                    return 0;
                case MainThread.Message:
                    MainThread.HandleMessage();
                    return 0;
                case WM_RELOAD:
                    LoadConfig();
                    return 0;
                case WM_HOTKEY when wParam == HotkeyPause:
                    TogglePause();
                    return 0;
                case TrayIcon.Message when (uint)lParam is WM_LBUTTONUP or WM_RBUTTONUP:
                    switch (_tray!.Menu(_manager is { Running: true } ? "Pause" : "Resume", "Edit config", "Reload config", "Quit"))
                    {
                        case 1: TogglePause(); break;
                        case 2: System.Diagnostics.Process.Start("notepad.exe", [_configPath])?.Dispose(); break;
                        case 3: LoadConfig(); break;
                        case 4: PostQuitMessage(0); break;
                    }
                    return 0;
                case var _ when msg == _taskbarCreated && msg != 0: // Explorer was restarted
                    _tray?.Show(_config.TrayIcon, _manager is not { Running: true }, again: true);
                    Taskbar.Reset();
                    _bar?.Reopen();
                    _manager?.OnShellRestart();
                    return 0;
                case WM_HOTKEY when wParam == HotkeyQuit:
                case WM_CLOSE:
                    PostQuitMessage(0);
                    return 0;
                case WM_SETTINGCHANGE when wParam == SPI_SETCLIENTAREAANIMATION:
                    _manager?.OnAnimationSettingChange();
                    return 0;
                case 0x2B1 when wParam is 7 or 8: // WM_WTSSESSION_CHANGE, lock/unlock
                    _manager?.OnDisplayChange(locked: wParam == 7);
                    return 0;
                case 0x218 when wParam is 4 or 6 or 7 or 18: // WM_POWERBROADCAST, suspend/resume
                    _manager?.OnDisplayChange(asleep: wParam == 4);
                    return 1;
                case WM_DISPLAYCHANGE:
                case WM_SETTINGCHANGE when wParam == SPI_SETWORKAREA:
                    _manager?.OnDisplayChange();
                    return 0;
            }
        }
        catch (Exception e) // an exception must not escape into the native caller
        {
            Log.Error($"Message 0x{msg:X} failed", e);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static BarConfig? Shown(BarConfig bar) => bar.Enabled ? bar : null;

    private static void TogglePause()
    {
        if (_manager is null) return;
        if (_manager.Running) _manager.Stop();
        else _manager.Start();
        _tray?.Show(_config.TrayIcon, paused: !_manager.Running);
    }

    /// <summary>Closes the console window Windows opened just for us. One shared with a terminal stays, so Ctrl+C works.</summary>
    private static unsafe void CloseOwnConsole()
    {
        uint pid;
        if (GetConsoleProcessList(&pid, 1) == 1) FreeConsole();
    }

    /// <summary>Loads init.lua, creating it if needed. If it has an error, everything stays as it was.</summary>
    private static void LoadConfig()
    {
        try
        {
            if (!File.Exists(_configPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
                File.WriteAllText(_configPath, LuaConfig.DefaultText);
                Log.Info($"Created {_configPath}");
            }
            var loaded = new LuaConfig(_configPath, Dispatch, m => Log.Info($"lua: {m}"), ReportConfigProblem);
            _config = loaded.Config;
            _manager?.ApplyConfig(_config);
            _bar?.Apply(Shown(_config.Bar));
            _tray?.Show(_config.TrayIcon, _manager is not { Running: true });
            _lua?.Dispose();
            _lua = loaded;
            Log.Info($"Loaded {_configPath}");
            if (loaded.Warnings.Count > 0) ReportConfigProblem(string.Join('\n', loaded.Warnings));
            else Banner.Hide();
        }
        catch (Exception e) when (e is ConfigException or IOException or UnauthorizedAccessException)
        {
            ReportConfigProblem($"{e.Message}\nThe config was not loaded, the previous settings stay active.");
        }
    }

    private static void ReportConfigProblem(string message)
    {
        Log.Warn($"Config: {message}");
        Banner.Show(message);
    }

    /// <summary>Reloads shortly after any .lua file next to the config is saved.</summary>
    private static FileSystemWatcher? WatchConfig()
    {
        string directory = Path.GetDirectoryName(_configPath)!;
        if (!Directory.Exists(directory)) return null;
        // Editors write a file in several steps, so wait until it has been quiet for a moment.
        var timer = new Timer(_ => PostMessage(_window, WM_RELOAD, 0, 0));
        var watcher = new FileSystemWatcher(directory, "*.lua") { IncludeSubdirectories = true };
        void Changed(object sender, FileSystemEventArgs e) => timer.Change(200, Timeout.Infinite);
        watcher.Changed += Changed;
        watcher.Created += Changed;
        watcher.Renamed += Changed;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private static void Dispatch(string command, string arg)
    {
        // Posted, because the Lua function that asked for it may still be running.
        if (command == "reload") PostMessage(_window, WM_RELOAD, 0, 0);
        else if (command == "quit") PostMessage(_window, WM_CLOSE, 0, 0);
        else if (command == "launcher")
        {
            if (_manager?.FocusedOutput() is not { } output) return;
            var look = _config.Bar;
            UiThread.Post(() => Launcher.Toggle(output, look, program => MainThread.Post(() => Dispatch("exec", program))));
        }
        else _manager?.Execute(command, arg);
    }

    private static object Answer(string verb, string rest)
    {
        if (verb == "status") return new { Running = _manager?.Running == true, Version = typeof(Program).Assembly.GetName().Version?.ToString(3) };
        if (verb is "pause" or "resume")
        {
            if (_manager?.Running == (verb == "pause")) TogglePause();
            return new { Ok = true, Running = _manager?.Running == true };
        }
        if (verb == "binds") return _config.Keybinds.Select(b => new
        {
            Modifiers = b.Mods.ToString(), Key = b.Key, Command = b.Callback is null ? b.Command : "callback",
            Argument = b.Command == "exec" ? null : b.Arg,
        }).ToList();
        if (verb is "reload" or "quit") (verb, rest) = ("dispatch", verb);
        if (_manager is not { Running: true } && (verb, rest) is not ("dispatch", "reload" or "quit")) return new { Error = "HyprWin is paused" };
        nint target = 0;
        if (verb == "dispatchwindow")
        {
            int end = rest.IndexOf(' ');
            if (end < 1 || !long.TryParse(rest[..end], out long hwnd) || hwnd <= 0)
                return new { Error = "dispatchwindow needs a window handle and command" };
            target = (nint)hwnd;
            rest = rest[(end + 1)..].Trim();
        }
        else if (verb != "dispatch") return _manager!.Query(verb) ?? new { Error = $"unknown request \"{verb}\"" };
        int space = rest.IndexOf(' ');
        var (command, arg) = space < 0 ? (rest, "") : (rest[..space], rest[(space + 1)..].Trim());
        if (Commands.Problem(command, arg) is { } problem) return new { Error = problem };
        if (command is "reload" or "quit" or "launcher" && target == 0) Dispatch(command, arg);
        else if (!_manager!.Execute(command, arg, target)) return new { Error = "Command or target is unavailable" };
        return new { Ok = true };
    }

    private static int CheckConfig()
    {
        try
        {
            using var lua = new LuaConfig(_configPath, (_, _) => { }, _ => { }, Console.Error.WriteLine);
            foreach (var warning in lua.Warnings) Console.Error.WriteLine(warning);
            if (lua.Warnings.Count > 0) return 1;
            Console.WriteLine($"Valid config. {lua.Config.Keybinds.Count} bindings, {lua.Config.WindowRules.Count} window rules.");
            return 0;
        }
        catch (ConfigException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int ListWindows()
    {
        var config = new Config();
        try
        {
            if (File.Exists(_configPath))
            {
                using var lua = new LuaConfig(_configPath, (_, _) => { }, _ => { }, _ => { });
                config = lua.Config;
            }
        }
        catch (ConfigException e)
        {
            Console.WriteLine($"Ignoring the config: {e.Message}\n");
        }
        foreach (nint hwnd in WindowManager.EnumerateWindows().Where(Window.IsShown))
        {
            var info = Window.Info(hwnd);
            Console.WriteLine($"{WindowClassifier.Classify(info, config),-6} {info.Process,-30} class={info.Class}  \"{info.Title}\"");
        }
        return 0;
    }
}
