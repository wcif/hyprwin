using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using HyprWin.Ipc;
using System.Runtime.InteropServices;
using HyprWin.Core;
using HyprWin.Win32;
using HyprWin.WindowManagement;
using static HyprWin.Win32.Native;

namespace HyprWin.DesktopTests;

internal static partial class Program
{
    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    private static partial int PeekMessage(out MSG message, nint window, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint timeout, uint mask, uint flags);

    private static readonly WndProc Proc = Message;
    private static WindowManager? _manager;
    private static readonly ManualResetEventSlim Blocked = new(), Resume = new();
    private static nint _constrained;
    private static int _minimum, _sizeRequests, _noCopy;
    private static nint _folder;
    private static nint _folderView;
    private static int _delayPaint, _viewPainted, _erases;
    private static bool _closeRequested, _client;
    private static readonly string Journal = Path.Combine(Path.GetTempPath(), $"hyprwin-tests-{Guid.NewGuid():N}.json");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0) return PrivateDesktop.Run();
        if (args is ["--notepad"] && Environment.OSVersion.Version.Build == 19045) return PrivateDesktop.Run("--notepad");
        if (args is ["--explorer"]) return PrivateDesktop.Run("--explorer");
        if (args is ["--browser"]) return PrivateDesktop.Run("--browser");
        if (args is ["--terminals"]) return PrivateDesktop.Run("--terminals");
        if (args is ["--idle"]) return PrivateDesktop.Run("--idle");
        if (args is ["--slides"]) return PrivateDesktop.Run("--slides");
        if (args is ["--preview"]) return PrivateDesktop.Run("--preview");
        if (args is ["--profile-motion"]) return PrivateDesktop.Run("--profile-motion");
        if (args is ["--ipc", "still" or "animations"]) return PrivateDesktop.Run($"--{args[1]}");
        if (args is ["--soak", var duration] && int.TryParse(duration, out int seconds) && seconds is >= 1 and <= 7200)
            return PrivateDesktop.Run("--motion", seconds);
        try
        {
            PrivateDesktop.Verify(args[1]);
            RegisterClass("HyprWinFixture", Proc);
            if (args[0] is "--still" or "--animations" or "--motion")
            {
                TestApplication(args[1], args[0] != "--still", int.Parse(args[2]));
                return 0;
            }
            if (args[0] == "--client")
            {
                _client = true;
                nint client = CreateWindowEx(0, "HyprWinFixture", "Client", 0x10CF0000, 50, 50, 420, 320, 0, 0, GetModuleHandle(0), 0);
                if (client == 0) return 1;
                SetTimer(client, 1, 30000, 0);
                RunMessageLoop();
                return 0;
            }
            nint target = CreateWindowEx(0, "HyprWinFixture", "", WS_POPUP, 0, 0, 0, 0, 0, 0, GetModuleHandle(0), 0);
            MainThread.Start(target);
            if (args[0] == "--notepad") { TestNotepad(args[1]); return 0; }
            if (args[0] == "--explorer") { TestExplorer(target); return 0; }
            if (args[0] == "--browser") { TestBrowserSwap(target); return 0; }
            if (args[0] == "--terminals") { TestTerminals(target, args[1]); return 0; }
            if (args[0] == "--idle") { TestIdle(target); return 0; }
            if (args[0] == "--slides") { TestSlides(target); return 0; }
            if (args[0] == "--preview") { TestPreview(target); return 0; }
            if (args[0] == "--profile-motion") { ProfileMotion(target); return 0; }
            Test(target, args[1]);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
        finally
        {
            _manager?.Stop();
            File.Delete(Journal);
        }
    }

    private static unsafe nint Message(nint hwnd, uint msg, nint w, nint l)
    {
        if (msg == WM_APP + 73)
        {
            Volatile.Write(ref _folderView, CreateWindowEx(0, "HyprWinFixture", "Folder view",
                0x50000000 /* WS_CHILD | WS_VISIBLE */, 0, 0, 160, 100, hwnd, 0, GetModuleHandle(0), 0));
            return 0;
        }
        if (msg == WM_ERASEBKGND && hwnd == Volatile.Read(ref _folder)) Interlocked.Increment(ref _erases);
        if (msg == 0x0F && hwnd == Volatile.Read(ref _folderView) && Interlocked.Exchange(ref _delayPaint, 0) != 0)
        {
            Thread.Sleep(55); // Leave the child dirty after the folder frame finishes painting.
            Volatile.Write(ref _viewPainted, 1);
        }
        if (msg == 0x46 && hwnd == Volatile.Read(ref _folder) && (*(uint*)(l + 2 * nint.Size + 16) & 0x100) != 0)
            Interlocked.Increment(ref _noCopy);
        if (msg == 0x46 && hwnd == Volatile.Read(ref _constrained)) // WM_WINDOWPOSCHANGING
        {
            int* position = (int*)(l + 2 * nint.Size);
            if ((position[4] & SWP_NOSIZE) == 0)
            {
                Interlocked.Increment(ref _sizeRequests);
                position[2] = Math.Max(position[2], _minimum);
            }
        }
        if (msg == 0x47 && hwnd == Volatile.Read(ref _sampleWindow)) RecordPosition(hwnd); // WM_WINDOWPOSCHANGED
        if (msg == 0x0F && hwnd == Volatile.Read(ref _sampleWindow) && Volatile.Read(ref _count) != 0)
            Interlocked.CompareExchange(ref _paint, Stopwatch.GetTimestamp(), 0);
        if (_client && msg is WM_CLOSE or WM_TIMER)
        {
            DestroyWindow(hwnd);
            PostQuitMessage(0);
            return 0;
        }
        if (msg == WM_APP + 72) { DestroyWindow(hwnd); PostQuitMessage(0); return 0; }
        if (msg == WM_APP + 71)
        {
            Blocked.Set();
            Resume.Wait(5000);
            return 0;
        }
        switch (msg)
        {
            case WM_CLOSE: _closeRequested = true; return 0;
            case MainThread.Message: MainThread.HandleMessage(); return 0;
            case WindowManager.FrameMessage:
                long before = GC.GetAllocatedBytesForCurrentThread();
                _manager?.OnFrameMessage();
                _managerBytes?.Invoke(GC.GetAllocatedBytesForCurrentThread() - before);
                return 0;
            case WM_TIMER: _manager?.OnTimer(w); return 0;
            default: return DefWindowProc(hwnd, msg, w, l);
        }
    }

    private static nint Open(string name, int offset, uint style = 0, nint owner = 0, string cls = "HyprWinFixture")
    {
        var result = new TaskCompletionSource<nint>();
        new Thread(() =>
        {
            var hwnd = CreateWindowEx(style, cls, name, 0x10CF0000, offset, offset, 420, 320, owner, 0, GetModuleHandle(0), 0);
            result.SetResult(hwnd);
            RunMessageLoop();
        })
        { IsBackground = true }.Start();
        return result.Task.Result;
    }

    private static void Check(string label, Func<bool> ok, int timeout = 4000)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            while (PeekMessage(out var msg, 0, 0, 0, 1) != 0) DispatchMessage(msg);
            if (ok())
            {
                Console.WriteLine($"ok  {label}");
                return;
            }
            // Sleep can delay a posted frame by a whole scheduler tick. Wake on
            // messages like the application loop, still polling external state.
            MsgWaitForMultipleObjectsEx(0, 0, 5, 0x04FF, 4); // QS_ALLINPUT, MWMO_INPUTAVAILABLE
        } while (clock.ElapsedMilliseconds < timeout);
        throw new InvalidOperationException($"Failed: {label}");
    }

    private static POINT Center(Rect r) => new() { X = r.X + r.Width / 2, Y = r.Y + r.Height / 2 };

    private static void TestIpc(WindowManager wm, nint active)
    {
        string pipeName = $"hyprwin-test-{Guid.NewGuid():N}";
        using var server = new IpcServer((verb, _) => wm.Query(verb) ?? new { Error = "unknown" }, pipeName);
        server.Start();
        async Task<string?> Send(string request)
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(2000);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"));
            using var reader = new StreamReader(pipe);
            return await reader.ReadLineAsync();
        }
        string Ask(string request)
        {
            var task = Send(request);
            Check("private pipe answers request", () => task.IsCompleted);
            return task.GetAwaiter().GetResult() ?? "";
        }
        if (!Ask(new string('X', IpcServer.MaxRequestLength + 1)).Contains("too long"))
            throw new Exception("oversized request accepted");
        if (!Ask("windows").Contains($"\"groupActive\":{active}") || !Ask("monitors").Contains("\"workArea\""))
            throw new Exception("missing IPC response fields");
    }

    private static void TestPreview(nint target)
    {
        nint a = Open("Preview A", 50), b = Open("Preview B", 100);
        var config = new Config { Animations = false, FocusFollowsMouse = false, SplitDirection = SplitDirection.Right };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        Check("two preview tiles", () => Window.Frame(a).Right < Window.Frame(b).X || Window.Frame(b).Right < Window.Frame(a).X);
        if (Window.Frame(a).X > Window.Frame(b).X) (a, b) = (b, a);
        var left = Window.Frame(a);
        var right = Window.Frame(b);
        using (var preview = new HyprWin.Rendering.BorderWindow())
        {
            preview.Show(0, left, 3, 0, 1, false, config.ActiveBorder, null, null);
            Check("preview visible", () => preview.Hwnd != 0);
            Check("no layered preview or interior-sized surface", () =>
                (GetWindowLong(preview.Hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) == 0
                && Window.OuterRect(preview.Hwnd).Height == 3, 300);
            var smaller = left with { Width = left.Width - 140 };
            preview.Move(smaller, 1);
            Check("resize outline moves inside the old tile", () => Window.OuterRect(preview.Hwnd).Width == smaller.Width + 6);
            if (!SetWindowPos(a, 0, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE))
                throw new Exception("Could not raise test client");
            Check("inward preview stays above a late client raise", () => WindowManager.EnumerateWindows()
                .TakeWhile(h => h != a).Count(h => Window.ClassName(h) == "HyprWinPreview" && IsWindowVisible(h)) == 4, 150);
            Check("four solid strips leave interior untouched", () => WindowManager.EnumerateWindows()
                .Where(h => Window.ClassName(h) == "HyprWinPreview" && IsWindowVisible(h))
                .Count(h => Math.Min(Window.OuterRect(h).Width, Window.OuterRect(h).Height) == 3) == 4);
        }
        int writes = 0;
        TraceWrite = (name, hwnd) =>
        {
            if (name == "SetWindowPos" && (hwnd == a || hwnd == b)) Interlocked.Increment(ref writes);
        };
        try
        {
            wm.OnPointer(new(a, Center(left), WM_RBUTTONDOWN));
            for (int i = 1; i <= 32; i++)
            {
                wm.TrackGesture(Center(left.Moved(i * 2, 0)));
                wm.OnTimer(0);
            }
            if (writes != 0 || Window.Frame(a) != left || Window.Frame(b) != right)
                throw new Exception($"Resize wrote to the clients {writes} times before release");
            wm.OnPointer(new(0, Center(left.Moved(64, 0)), WM_RBUTTONUP));
            Check("divider commits once per tile", () => writes == 2 && Window.Frame(a).Right == left.Right + 64
                && Window.Frame(b).X == right.X + 64);
            wm.OnPointer(new(a, Center(left), WM_RBUTTONDOWN));
            wm.TrackGesture(Center(left.Moved(-60, 0)));
            wm.OnPointer(new(0, default, WM_CANCELMODE));
            Check("cancel discards preview", () => writes == 2 && Window.Frame(a).Right == left.Right + 64);
            _minimum = Window.OuterRect(a).Width + 120;
            Volatile.Write(ref _constrained, a);
            wm.Execute("resize", "right", a);
            Check("client refuses a smaller slot", () => Window.OuterRect(a).Width >= _minimum);
            var elapsed = Stopwatch.StartNew();
            Check("wait through placement checks", () => elapsed.ElapsedMilliseconds >= 850);
            if (_sizeRequests != 1 || writes != 4)
                throw new Exception($"Minimum changed the split or retried: {_sizeRequests} size requests, {writes} total writes");
            wm.ApplyConfig(config with { BypassSizeLimits = true });
            wm.Execute("resize", "left", a);
            Check("guarded placement bypasses native track floor", () => Window.OuterRect(a).Width < _minimum, 500);
            Volatile.Write(ref _constrained, 0);
        }
        finally { TraceWrite = null; }
    }

    // Manual comparison for classic Notepad only. Do not activate packaged apps on the user's desktop.
    private static void TestNotepad(string desktop)
    {
        using var process = PrivateDesktop.OpenNotepad(desktop);
        nint hwnd = 0;
        Check("isolated classic Notepad", () =>
        {
            hwnd = WindowManager.EnumerateWindows().FirstOrDefault(h => IsWindowVisible(h)
                && GetWindowThreadProcessId(h, out var pid) != 0 && pid == process.Id && Window.ClassName(h) == "Notepad");
            return hwnd != 0;
        });
        foreach (uint option in new uint[] { 0, SWP_NOSENDCHANGING })
        {
            if (!SetWindowPos(hwnd, 0, 100, 100, 90, 72, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | option))
                throw new Exception("Notepad refused sizing");
            var timer = Stopwatch.StartNew();
            Check("native sizing observed", () => timer.ElapsedMilliseconds >= 400 && Window.IsShown(hwnd));
            var r = Window.OuterRect(hwnd);
            Console.WriteLine($"Notepad outer 90x72, option {option:X}, actual {r.Width}x{r.Height}");
        }
    }

    private static void TestBrowserSwap(nint target)
    {
        RegisterClass("MozillaWindowClass", Proc);
        nint[] clients = [Open("A", 50, cls: "MozillaWindowClass"), Open("B", 100, cls: "MozillaWindowClass"),
            Open("C", 150, cls: "MozillaWindowClass")];
        var config = new Config
        {
            Animations = false, AnimationBackend = AnimationBackend.Ghost,
            BypassSizeLimits = true, FocusFollowsMouse = false, SplitDirection = SplitDirection.Right
        };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        Check("three browser slots", () => clients.All(h => Window.Frame(h).Height > 400));
        var pair = clients.OrderBy(h => Window.Frame(h).Width).Take(2).OrderBy(h => Window.Frame(h).X).ToArray();
        var (a, b) = (pair[0], pair[1]);
        var (left, right) = (Window.Frame(a), Window.Frame(b));
        // Waterfox restores its own width after the initial bypassed request, before verification.
        int width = Math.Max(left.Width, right.Width) + 32;
        foreach (var hwnd in pair)
        {
            var r = Window.OuterRect(hwnd);
            SetWindowPos(hwnd, 0, 0, 0, r.Width + width - Window.Frame(hwnd).Width, r.Height,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        var timer = Stopwatch.StartNew();
        Check("both clients kept their native width", () => timer.ElapsedMilliseconds >= 450 && pair.All(h => Window.Frame(h).Width == width));
        wm.ApplyConfig(config with { Animations = true });
        Check("browser layers ready", () => Session.Load(Journal).Windows.Count(e => e.Layered) == 3);
        wm.Execute("swapsplit", "", a);
        Check("exchanged sibling slots", () => Window.Frame(a).X == right.X && Window.Frame(b).X == left.X && HyprWin.Rendering.Ghost.Count == 0);
        Console.WriteLine($"Slots {left.Width}/{right.Width}, accepted {width}, after swap {Window.Frame(a).Width}/{Window.Frame(b).Width}");
        if (pair.Any(h => Window.Frame(h).Width != width)) throw new Exception("Equal split swap retried a refused size");
        wm.Execute("resize", "left", a);
        Check("real resize still requests the new split", () => Window.Frame(a).Width != width && HyprWin.Rendering.Ghost.Count == 0);
    }

    private static void TestExplorer(nint target)
    {
        // Exercise the Explorer policy with our own message pump, including a client-owned layer.
        RegisterClass("CabinetWClass", Proc);
        var config = new Config { Animations = true, AnimationBackend = AnimationBackend.Ghost, FocusFollowsMouse = false };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        var client = Open("Folder fixture", 150, WS_EX_LAYERED, cls: "CabinetWClass");
        SetLayeredWindowAttributes(client, 0, 255, LWA_ALPHA);
        Volatile.Write(ref _folder, client);
        int writes = 0, redraws = 0, reveals = 0;
        int delay = 1;
        nint covered = 0;
        TraceWrite = (name, hwnd) =>
        {
            if (hwnd != client && hwnd != covered) return;
            // The review trace recorded a 90 ms Explorer layer setup on a worker.
            if (name == "LayerAdd" && hwnd == covered && Interlocked.Exchange(ref delay, 0) == 1) Thread.Sleep(90);
            if (name == "SetWindowPos") Interlocked.Increment(ref writes);
            if (name == "ExplorerRedraw") Interlocked.Increment(ref redraws);
            if (name == "Reveal") Interlocked.Increment(ref reveals);
        };
        try
        {
            var timer = Stopwatch.StartNew();
            wm.ApplyConfig(config);
            Check("app-owned layer finished opening", () => timer.ElapsedMilliseconds >= 850);
            Console.WriteLine($"Fallback open writes {writes}, redraws {redraws}");
            if (writes != 1 || redraws != 1 || _noCopy != 1) throw new Exception("Explorer fallback must resize once and invalidate children");
            writes = redraws = 0;
            covered = Open("Covered folder", 220, cls: "CabinetWClass");
            timer.Restart();
            wm.ApplyConfig(config);
            Check("covered split landed", () => timer.ElapsedMilliseconds >= 850 && HyprWin.Rendering.Ghost.Count == 0);
            Console.WriteLine($"Split writes {writes}, redraws {redraws}, reveals {reveals}");
            if (writes != 2 || redraws != 2 || reveals != 1)
                throw new Exception("Slow layer setup must still cover the opening and place each folder once");

            RegisterClass("MozillaWindowClass", Proc);
            var browser = Open("Browser with its own layer", 250, WS_EX_LAYERED, cls: "MozillaWindowClass");
            SetLayeredWindowAttributes(browser, 0, 255, LWA_ALPHA);
            wm.ApplyConfig(config);
            timer.Restart();
            Check("browser ready", () => timer.ElapsedMilliseconds >= 650);
            writes = redraws = 0;
            TraceWrite = (name, hwnd) =>
            {
                if (hwnd != browser) return;
                if (name == "SetWindowPos") Interlocked.Increment(ref writes);
                if (name == "ResizeRedraw") Interlocked.Increment(ref redraws);
            };
            wm.Execute("resize", "right", browser);
            timer.Restart();
            Check("browser resize finished", () => timer.ElapsedMilliseconds >= 600);
            Console.WriteLine($"App-owned browser layer writes {writes}, redraws {redraws}");
            if (writes != 1 || redraws != 1) throw new Exception("Uncovered resize must place once and refresh the client");

            wm.Execute("movetoworkspacesilent", "2", client);
            PostMessage(covered, WM_APP + 73, 0, 0);
            timer.Restart();
            Check("folder view ready", () => Volatile.Read(ref _folderView) != 0 && timer.ElapsedMilliseconds >= 650);
            wm.Execute("resize", "right", browser);
            timer.Restart();
            Check("unequal browser and folder", () => timer.ElapsedMilliseconds >= 500 && Window.Frame(browser).Width != Window.Frame(covered).Width);
            Volatile.Write(ref _folder, covered);
            foreach (var source in new[] { browser, covered })
            {
                int early = 0, frames = 0;
                writes = redraws = reveals = _erases = _viewPainted = 0;
                TraceWrite = (name, hwnd) =>
                {
                    if (hwnd != covered) return;
                    if (name == "SetWindowPos") Interlocked.Increment(ref writes);
                    if (name == "ExplorerRedraw") Interlocked.Increment(ref redraws);
                    if (name == "Reveal") Interlocked.Increment(ref reveals);
                    if (name == "ThumbnailFrame")
                    {
                        Interlocked.Increment(ref frames);
                        if (Volatile.Read(ref _viewPainted) == 0) Interlocked.Increment(ref early);
                    }
                };
                var destination = Window.Frame(browser);
                Volatile.Write(ref _delayPaint, 1);
                wm.Execute("movewindow", Window.Frame(source).X < Window.Frame(source == browser ? covered : browser).X ? "right" : "left", source);
                Check("mixed swap landed", () => Window.Frame(covered) == destination && HyprWin.Rendering.Ghost.Count == 0);
                Console.WriteLine($"Folder frames {frames}, before child paint {early}, background erases {_erases}, redraws {redraws}");
                if (early != 0 || _viewPainted == 0 || frames == 0 || writes != 1 || redraws != 1 || reveals != 1 || _erases != 0)
                    throw new Exception("Covered folder resize exposed an erase or moved before its child repainted");
            }

            TraceWrite = null;
            wm.Execute("movetoworkspacesilent", "2", browser);
            var other = Open("Second covered folder", 320, cls: "CabinetWClass");
            timer.Restart();
            wm.ApplyConfig(config);
            Check("two folder views", () => timer.ElapsedMilliseconds >= 650 && HyprWin.Rendering.Ghost.Count == 0);
            wm.Execute("resize", "right", covered);
            timer.Restart();
            Check("unequal folder slots", () => timer.ElapsedMilliseconds >= 450 && Window.Frame(covered).Width != Window.Frame(other).Width);
            TestFolderExchange(wm, covered, other);
        }
        finally { TraceWrite = null; }
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmQueryThumbnailSourceSize(nint thumbnail, out POINT size);

    private static void TestFolderExchange(WindowManager wm, nint a, nint b)
    {
        var fromA = Window.Frame(a);
        var fromB = Window.Frame(b);
        Rect frameA = default, frameB = default;
        int count = 0, paired = 0, partial = 0, drift = 0, writes = 0, reveals = 0;
        int stale = 0;
        HyprWin.Rendering.Ghost.TraceFrame = (hwnd, frame, thumbnail) =>
        {
            if (hwnd == a) frameA = frame;
            else if (hwnd == b) frameB = frame;
            else return;
            var destination = hwnd == a ? fromB : fromA;
            var outer = Window.OuterRect(hwnd);
            if (Window.Frame(hwnd) != destination || DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0
                || (size.X, size.Y) != (destination.Width, destination.Height) && (size.X, size.Y) != (outer.Width, outer.Height))
                stale++;
            count++;
        };
        HyprWin.Rendering.VisualThread.FrameBytes = _ =>
        {
            if (count == 2)
            {
                paired++;
                if (frameA.X + frameB.X != fromA.X + fromB.X || frameA.Width + frameB.Width != fromA.Width + fromB.Width) drift++;
            }
            else if (count != 0 && Volatile.Read(ref reveals) == 0) partial++;
            count = 0;
        };
        TraceWrite = (name, hwnd) =>
        {
            if (hwnd != a && hwnd != b) return;
            if (name == "SetWindowPos") Interlocked.Increment(ref writes);
            if (name == "Reveal") Interlocked.Increment(ref reveals);
        };
        try
        {
            Volatile.Write(ref _delayPaint, 1);
            wm.Execute("movewindow", fromA.X < fromB.X ? "right" : "left", a);
            Check("swapped both folders", () => Window.Frame(a) == fromB && Window.Frame(b) == fromA && HyprWin.Rendering.Ghost.Count == 0);
            Console.WriteLine($"Folder pairs {paired}, partial {partial}, drift {drift}, stale sources {stale}, writes {writes}, reveals {reveals}");
            if (paired == 0 || partial != 0 || drift != 0 || stale != 0 || writes != 2 || reveals != 2)
                throw new Exception("Folder thumbnails did not exchange sizes together");
        }
        finally { TraceWrite = null; HyprWin.Rendering.VisualThread.FrameBytes = null; HyprWin.Rendering.Ghost.TraceFrame = null; }
    }

    private static void TestTerminals(nint target, string desktop)
    {
        var config = new Config { Animations = true, BypassSizeLimits = true, AnimationBackend = AnimationBackend.Ghost, SplitDirection = SplitDirection.Right };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        // Each cmd gets a separate console on this desktop, owned by the fixture's kill-on-close job.
        for (int i = 1; i <= 8; i++)
        {
            using var process = PrivateDesktop.OpenClient(desktop, i);
            Check($"terminal {i} opened", () => WindowManager.EnumerateWindows().Any(h => Window.Title(h) == $"HyprWinConsole{i}"));
            wm.OnTimer(6);
        }
        var timer = Stopwatch.StartNew();
        Check("terminal placements settled", () => timer.ElapsedMilliseconds >= 1700 && HyprWin.Rendering.Ghost.Count == 0);
        var windows = System.Text.Json.JsonSerializer.SerializeToElement(wm.Query("windows")).EnumerateArray().ToArray();
        var slots = windows.Select(w => new Rect(w.GetProperty("X").GetInt32(), w.GetProperty("Y").GetInt32(),
            w.GetProperty("Width").GetInt32(), w.GetProperty("Height").GetInt32())).OrderBy(r => r.X).ToArray();
        Console.WriteLine($"Terminal widths requested: {string.Join(", ", slots.Select(r => r.Width))}");
        Check("eight terminals, no floats, positive disjoint slots", () => windows.Length == 8
            && windows.All(w => !w.GetProperty("Floating").GetBoolean() && w.GetProperty("Workspace").GetString() == "1")
            && slots.All(r => r.Width > 0 && r.Height > 0) && slots.Zip(slots.Skip(1)).All(p => p.First.Right <= p.Second.X), 100);
        var actual = windows.Select(w => Window.Frame((nint)w.GetProperty("Hwnd").GetInt64())).OrderBy(r => r.X).ToArray();
        Console.WriteLine($"Terminal widths observed: {string.Join(", ", actual.Select(r => r.Width))}");
        // Conhost can draw a two-pixel frame in the final one-pixel slot even with NOSENDCHANGING.
        Check("console frames remain visible and separate", () => actual.All(r => r.Width > 0 && r.Height > 0)
            && actual.Zip(actual.Skip(1)).All(p => p.First.Right <= p.Second.X), 100);
        int writes = 0;
        TraceWrite = (_, _) => Interlocked.Increment(ref writes);
        try
        {
            timer.Restart();
            Check("two terminal sweeps", () => timer.ElapsedMilliseconds >= 3200);
            if (writes != 0) throw new Exception($"Idle console writes: {writes}");
        }
        finally { TraceWrite = null; }
    }

    private static void TestIdle(nint target)
    {
        nint a = Open("Idle A", 50), b = Open("Idle B", 100);
        var config = new Config { Animations = true, AnimationBackend = AnimationBackend.Ghost, FocusFollowsMouse = false, SplitDirection = SplitDirection.Right };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        var timer = Stopwatch.StartNew();
        Check("idle fixture settled", () => timer.ElapsedMilliseconds >= 1600 &&
            (Window.Frame(a).Right < Window.Frame(b).X || Window.Frame(b).Right < Window.Frame(a).X));
        var overlay = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
            "HyprWinFixture", "Overlay", WS_POPUP, 10, 10, 32, 32, 0, 0, GetModuleHandle(0), 0);
        SetWindowPos(overlay, a, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Check("transparent overlay between client and border", () => GetWindow(a, 2 /* GW_HWNDNEXT */) == overlay);
        // Explorer shares a process with WS_EX_TOOLWINDOW desktop surfaces.
        // A desktop surface behind the tiles is not an application palette.
        RegisterClass("WorkerW", Proc);
        RegisterClass("Progman", Proc);
        foreach (string cls in new[] { "WorkerW", "Progman" })
        {
            var shell = CreateWindowEx(WS_EX_TOOLWINDOW, cls, "Desktop fixture", WS_POPUP,
                0, 0, 800, 600, 0, 0, GetModuleHandle(0), 0);
            SetWindowPos(shell, 1 /* HWND_BOTTOM */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            Check($"{cls} is behind both clients", () =>
            {
                var order = WindowManager.EnumerateWindows();
                return Window.IsShown(shell) && order.IndexOf(shell) > Math.Max(order.IndexOf(a), order.IndexOf(b));
            });
        }
        var writes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        TraceWrite = (name, hwnd) => writes.Enqueue($"{timer.ElapsedMilliseconds} ms {name} {hwnd:X}");
        try
        {
            timer.Restart();
            wm.OnTimer(6);
            if (!writes.IsEmpty) throw new Exception($"Shell surface caused a restack: {string.Join(", ", writes)}");
            Check("10 seconds without input", () => timer.ElapsedMilliseconds >= 10000, 12000);
            Console.WriteLine($"Idle writes: {writes.Count}, thumbnails: {HyprWin.Rendering.Ghost.Count}");
            wm.ApplyConfig(config);
            Check("unchanged refresh settled", () => timer.ElapsedMilliseconds >= 10700);
            wm.OnDisplayChange(locked: true);
            wm.OnDisplayChange(locked: false);
            wm.OnShellRestart();
            Check("simulated unlock and shell refresh settled", () => timer.ElapsedMilliseconds >= 13500);
            foreach (var write in writes) Console.WriteLine(write);
            Check("unchanged layout and Z order produce zero writes", () => writes.IsEmpty && HyprWin.Rendering.Ghost.Count == 0, 50);
        }
        finally { TraceWrite = null; }

        string trace = Journal + ".idle";
        try
        {
            var capture = HyprWin.Logging.IdleTrace.Capture(trace, 1800);
            Check("trace immediately visible while recording", () => File.Exists(trace) && new FileInfo(trace).Length > 0, 400);
            Check("review trace saved", () => capture.IsCompletedSuccessfully && File.Exists(trace));
            var lines = File.ReadAllLines(trace);
            foreach (var line in lines) Console.WriteLine(line);
            Check("review trace includes sweep without redraws", () => lines.Any(line => line.Contains(" Reconcile "))
                && !lines.Any(line => line.Contains("SetWindowPos") || line.Contains(" Border ")));
        }
        finally { File.Delete(trace); DestroyWindow(overlay); }
    }

    private static void Test(nint target, string desktop)
    {
        nint a = Open("First", 50), b = Open("Second", 100), f = Open("Floating", 150, WS_EX_LAYERED);
        SetLayeredWindowAttributes(f, 0, 197, LWA_ALPHA);
        var original = (Window.OuterRect(a), Window.OuterRect(b));
        bool AppAlpha() => GetLayeredWindowAttributes(f, out _, out byte alpha, out _) && alpha == 197;
        var config = new Config
        {
            FocusFollowsMouse = false, Animations = false, SplitDirection = SplitDirection.Right,
            WindowRules = [new(WindowKind.Float, Title: "Floating")],
        };
        File.WriteAllText(Journal, """{"Visible":["bad",null,"special","2"],"Windows":[null,{}]}""");
        var saved = Session.Load(Journal);
        Check("reject malformed recovery entries", () => saved.Windows.Count == 0 && saved.Visible.SequenceEqual(["2"]));
        int attempts = 0;
        using (var border = new HyprWin.Rendering.BorderWindow(() => { attempts++; throw new InvalidOperationException("no compositor"); }))
        {
            for (int i = 0; i < 2; i++) border.Show(a, new(0, 0, 100, 100), 3, 0, 1, false, config.ActiveBorder, null, null);
            Check("border compositor runs on the visual thread", () => attempts == 1 && border.OwnerThread != 0
                && border.OwnerThread != Environment.CurrentManagedThreadId);
            Check("composition failure disables only this visual", () => border.Hwnd == 0 && attempts == 1);
        }
        // No global input. Simulate raw input after Windows silently dropped one hook.
        using (var hooks = new HyprWin.Input.InputHook(config, _ => { }, _ => { }))
        {
            foreach (bool keyboard in new[] { true, false })
            {
                var before = hooks.Handles;
                if (!UnhookWindowsHookEx(keyboard ? before.Keyboard : before.Mouse)) throw new Exception("unhook failed");
                hooks.ObserveRaw(keyboard, Environment.TickCount);
                Check("raw input triggers hook repair", () => hooks.Handles != before && hooks.Handles is (not 0, not 0));
                var after = hooks.Handles;
                Thread.Sleep(600);
                if (hooks.Handles != after) throw new Exception("reinstalled twice at idle");
            }
        }
        int creates = 0, marks = 0;
        var shell = new Taskbar.Connection(() =>
        {
            if (++creates == 1) return (_, _) => throw new COMException("Explorer disconnected");
            return (_, _) => marks++;
        });
        shell.Mark(a, true);
        shell.Reset();
        shell.Mark(a, false);
        Check("reconnect and reinitialize taskbar", () => creates == 3 && marks == 2);
        // Warm the same loop that we measure, including the wake-up and the
        // rectangle translation. Keep the measured 10,000 handoffs separate.
        static long Handoff(HyprWin.Rendering.FrameSlot<Rect> slot, Rect basis)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                slot.Publish(basis.Moved(i, 0));
                if (!slot.Read(out var frame) || frame.X != basis.X + i) throw new Exception("lost frame");
            }
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        var slot = new HyprWin.Rendering.FrameSlot<Rect>();
        long coldBytes = Handoff(slot, original.Item1);
        long frameBytes = Handoff(slot, original.Item1);
        Console.WriteLine($"Frame handoff bytes {frameBytes}, warmup bytes {coldBytes}");
        Check("warm visual frame handoff allocates zero bytes", () => frameBytes == 0, 100);
        Check("recovery never removes a reused live appbar handle", () => !AppBarRecovery.Orphan(a));
        var gate = new WindowManager.DisplayGate();
        var aPanel = new WindowManager.Display(1, "A", "id1", default, new(0, 0, 100, 100), 1);
        var bPanel = aPanel with { Handle = 2, Name = "B", Id = "id2" };
        gate.Change(0, locked: true, asleep: true);
        gate.Change(1000, asleep: false);
        Check("locked and waking ignore topology", () => !gate.Sample(3000, [aPanel]) && !gate.Sample(4000, [aPanel]));
        gate.Change(5000, locked: false);
        Check("debounce, verify identities and reject partial wake snapshots", () =>
            !gate.Sample(5200, [aPanel]) && !gate.Sample(6000, []) && !gate.Sample(6500, [bPanel])
            && !gate.Sample(7000, [aPanel, bPanel with { Name = "A" }])
            && !gate.Sample(7500, [aPanel, bPanel]) && gate.Sample(8000, [aPanel, bPanel]));
        gate.Change(8100);
        Check("stable removal migrates once", () => !gate.Sample(9000, [aPanel])
            && gate.Sample(9500, [aPanel]) && !gate.Sample(10000, [aPanel]));
        var focusSpaces = new Workspaces(config);
        focusSpaces.Add([new Output("A")]);
        var focusSpace = focusSpaces.Focused.Active;
        ManagedWindow Candidate(nint h, int order) => new(h, (uint)Environment.ProcessId, Window.Info(h), focusSpace)
        { FocusOrder = order, Shown = true, Effects = config.EffectsFor(Window.Info(h)) };
        var older = Candidate(a, 1);
        var recent = Candidate(b, 2);
        var denied = Candidate(f, 3);
        denied.Sticky = true;
        Check("close selects last focusable client", () => WindowManager.Previous([older, recent, denied], focusSpace) == recent);
        older.Tiled = recent.Tiled = true;
        recent.ActiveCloseAt = 100;
        Check("close survives a foreground change before destruction", () => WindowManager.CloseHandoff(recent, older, 105));
        Check("cancelled close and unrelated foreground cannot take focus", () =>
            !WindowManager.CloseHandoff(recent, older, 1000) && !WindowManager.CloseHandoff(recent, null, 105)
            && !WindowManager.CloseHandoff(recent, denied, 105));
        recent.ActiveCloseAt = null;
        older.Target = new(0, 0, 500, 500);
        recent.Target = new(500, 0, 500, 500);
        Check("close prefers tile expanding under stationary pointer", () =>
            WindowManager.Previous([older, recent, denied], focusSpace, Center(older.Target)) == older, 100);
        ShowWindowAsync(b, SW_SHOWMINNOACTIVE);
        Check("close skips minimized client", () => IsIconic(b) && WindowManager.Previous([older, recent, denied], focusSpace) == older);
        ShowWindowAsync(b, SW_SHOWNOACTIVATE);
        Check("reset focus candidates", () => Window.IsShown(b));
        Check("a departing client cannot retake its workspace", () =>
            !WindowManager.FollowActivation(recent, b) && WindowManager.FollowActivation(recent, b, activatedAfterHide: true)
            && !WindowManager.FollowActivation(recent, a, activatedAfterHide: true));
        recent.ActivatedAfterHide = true;
        Check("confirmed activation outranks pending workspace focus", () => !WindowManager.RestoreIntentForStray(recent, b));
        recent.ActivatedAfterHide = false;
        Check("departing foreground still restores workspace focus", () => WindowManager.RestoreIntentForStray(recent, b));
        var restricted = new WindowManager(config, target, _ => { }, Journal, h => h == a);
        restricted.Start();
        Rect restrictedFrame;
        try
        {
            Check("inaccessible client gets no slot, hide or move", () =>
                !Session.Load(Journal).Windows.Any(e => e.Hwnd == a) && Window.OuterRect(a) == original.Item1
                && Window.Frame(b).Width > 600);
            Check("drag respects an elevated foreground", () => !restricted.FocusForDrag(b, a)
                && restricted.FocusForDrag(b, 0), 100);
            restrictedFrame = Window.OuterRect(b);
            restricted.Execute("workspace", "2");
            Check("inaccessible client left alone", () => IsWindowVisible(a) && !IsWindowVisible(b));
        }
        finally { restricted.Stop(); }
        Check("keep frame after privilege simulation", () => IsWindowVisible(b) && Window.OuterRect(b) == restrictedFrame);
        File.Delete(Journal);
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        Check("tile real windows", () => Window.Frame(a).Right < Window.Frame(b).X || Window.Frame(b).Right < Window.Frame(a).X);
        if (Window.Frame(a).X > Window.Frame(b).X)
        {
            (a, b) = (b, a);
            original = (original.Item2, original.Item1);
        }
        void Drag(nint window, POINT start, POINT end, bool resize)
        {
            wm.OnPointer(new(window, start, resize ? WM_RBUTTONDOWN : WM_LBUTTONDOWN));
            wm.OnPointer(new(0, end, resize ? WM_RBUTTONUP : WM_LBUTTONUP));
        }
        var left = Window.Frame(a);
        var right = Window.Frame(b);
        var screen = wm.FocusedOutput()!.Place.Bounds;
        void PlaceA(Rect r) => SetWindowPos(a, 0, r.X, r.Y, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        var beforeGame = Window.OuterRect(a);
        PlaceA(screen);
        Check("native fullscreen frees slot without moving game", () =>
            Window.OuterRect(a) == screen && Window.Frame(b).X == left.X && Window.Frame(b).Right == right.Right);
        PlaceA(beforeGame);
        Check("leaving native fullscreen restores split", () => Window.Frame(a) == left && Window.Frame(b) == right);
        Drag(a, Center(left), Center(right), false);
        Check("drop swaps both tiles", () => Window.Frame(a) == right && Window.Frame(b) == left);
        Drag(a, Center(right), Center(right.Moved(-50, 0)), true);
        Check("drag resizes split", () => Window.Frame(a).X == right.X - 50 && Window.Frame(b).Right == left.Right - 50);
        var pair = (Window.Frame(a), Window.Frame(b));
        bool Above(nint upper, nint lower)
        {
            var order = WindowManager.EnumerateWindows();
            return order.IndexOf(upper) >= 0 && order.IndexOf(upper) < order.IndexOf(lower);
        }
        void LowerBehindTile(nint window)
        {
            SetWindowPos(window, a, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
            Check("late raise puts tile above overlay", () => Above(a, window));
        }
        LowerBehindTile(f);
        Check("sweep restacks float after late raise", () => Above(f, a));
        var tool = Open("Tool", 230, WS_EX_TOOLWINDOW);
        var owned = Open("Palette", 270, WS_EX_TOOLWINDOW, b);
        var toolFrames = (Window.Frame(tool), Window.Frame(owned));
        void SimulateLateRaise(nint first, nint second)
        {
            // Reproduce the final order without asking for foreground rights on a private desktop.
            const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | SWP_NOOWNERZORDER;
            // Put the float between A and both palettes. Moving A just below the float is insufficient.
            nint previous = a;
            foreach (var h in new[] { f, first, second, b })
            {
                SetWindowPos(h, previous, 0, 0, 0, 0, flags);
                if (!SpinWait.SpinUntil(() => Above(previous, h), 1000))
                    throw new Exception($"could not place {Window.Title(h)} below {Window.Title(previous)}");
                previous = h;
            }
        }
        bool OverlaysAboveTile()
        {
            var order = WindowManager.EnumerateWindows();
            int tile = order.IndexOf(a);
            bool Higher(nint h)
            {
                int z = order.IndexOf(h);
                return z >= 0 && z < tile && Window.IsShown(h);
            }
            return Higher(f) && Higher(tool) && Higher(owned);
        }
        // Drain checks from the preceding repair, then test each palette as the lowest overlay.
        void CheckStableOrder()
        {
            var clock = Stopwatch.StartNew();
            Check("stack stays ordered after deferred checks", () => clock.ElapsedMilliseconds >= 350 && OverlaysAboveTile());
        }
        CheckStableOrder();
        SimulateLateRaise(tool, owned);
        Check("sweep restores float, tool and owned palette above a tile", OverlaysAboveTile);
        CheckStableOrder();
        if (!wm.Execute("focuswindow", a.ToString())) throw new Exception("focus request failed");
        SimulateLateRaise(owned, tool);
        var foregroundAfterRaise = GetForegroundWindow();
        Check("focus verification repairs a late raise", OverlaysAboveTile, 750);
        Check("stack repair preserves foreground, geometry and unmanaged palettes", () =>
            GetForegroundWindow() == foregroundAfterRaise && (Window.Frame(a), Window.Frame(b)) == pair
            && (Window.Frame(tool), Window.Frame(owned)) == toolFrames
            && !Session.Load(Journal).Windows.Any(e => e.Hwnd == tool || e.Hwnd == owned));
        PostMessage(tool, WM_APP + 72, 0, 0);
        PostMessage(owned, WM_APP + 72, 0, 0);
        Check("stack test palettes dismissed", () => !IsWindow(tool) && !IsWindow(owned));
        wm.Execute("movetoworkspace", "special", f);
        Check("float entered scratchpad", () => Session.Load(Journal).Windows.Any(e => e.Hwnd == f && e.Workspace == "special"));
        LowerBehindTile(f);
        Check("sweep restacks scratchpad after late raise", () => Above(f, a));
        wm.Execute("movetoworkspace", "1", f);
        foreach (string action in new[] { "togglefloating", "fullscreen" })
        {
            wm.Execute(action, "", b);
            Check($"enter {action}", () => Window.Frame(b) != pair.Item2);
            wm.Execute(action, "", b);
            Check($"exact resized slot after {action}", () => (Window.Frame(a), Window.Frame(b)) == pair);
        }
        ShowWindowAsync(a, SW_SHOWMINNOACTIVE);
        Check("minimize a tile", () => IsIconic(a));
        wm.ApplyConfig(config); // fixture windows share our process and are excluded from WinEvents
        Check("minimized tile yields its space", () => Window.Frame(b).Right == pair.Item1.Right);
        ShowWindowAsync(a, SW_SHOWNOACTIVATE);
        Check("restore window", () => Window.IsShown(a));
        wm.ApplyConfig(config);
        Check("restoring preserves the resized split", () => (Window.Frame(a), Window.Frame(b)) == pair);
        Check("reject non-managed and unsafe targets", () => !wm.Execute("close", "", a)
            && !wm.Execute("resize", "left", target) && !wm.Execute("focuswindow", "99999999"));
        var palette = Open("Owned palette", 220, WS_EX_TOOLWINDOW, a);
        var toolbox = Window.OuterRect(palette);
        wm.Execute("workspace", "2");
        Check("palette hides with owner", () => !IsWindowVisible(a) && !IsWindowVisible(palette)
            && Session.Load(Journal).Windows.Any(e => e.Hwnd == palette && e.Hidden));
        wm.Execute("workspace", "1");
        Check("palette follows owner without moving", () => IsWindowVisible(a) && IsWindowVisible(palette) && Window.OuterRect(palette) == toolbox);
        PostMessage(palette, WM_APP + 72, 0, 0);
        Check("palette dismissed", () => !IsWindow(palette) && IsWindowVisible(b));
        wm.Execute("pseudo", "", a);
        Check("pseudo centers the natural size in its tile", () => Window.Frame(a).Width <= 420 && Window.Frame(a).X > pair.Item1.X);
        wm.Execute("resize", "left", a);
        Check("pseudo resizes inside the tile", () => Window.Frame(a).Width <= 380 && Window.Frame(b) == pair.Item2);
        wm.Execute("pseudo", "", a);
        Check("toggle pseudo restores tile", () => Window.Frame(a) == pair.Item1);
        wm.Execute("pin", "", f);
        wm.Execute("workspace", "empty");
        Check("pinned float stays on the monitor", () => !IsWindowVisible(a) && !IsWindowVisible(b) && IsWindowVisible(f));
        wm.Execute("workspace", "previous");
        Check("previous workspace returns", () => IsWindowVisible(a) && IsWindowVisible(b) && IsWindowVisible(f));
        wm.Execute("pin", "", f);
        var floating = Window.Frame(f);
        Drag(f, Center(floating), Center(floating.Moved(35, 20)), false);
        Check("move floating window", () => Window.Frame(f) == floating.Moved(35, 20));
        var position = Window.Frame(f);
        Drag(f, Center(position), Center(position.Moved(45, 30)), true);
        Check("resize floating window", () => Window.Frame(f) == position with { Width = position.Width + 45, Height = position.Height + 30 });

        var ghostConfig = config with { Animations = true, AnimationBackend = AnimationBackend.Ghost };
        wm.ApplyConfig(ghostConfig);
        Check("journal only our layers", () => Session.Load(Journal).Windows.Count(w => w.Layered) == 2 && AppAlpha());
        using (var missing = new HyprWin.Rendering.Ghost(0, 0, screen))
        {
            missing.Publish(left, 255);
            Check("thumbnail refusal falls back", () => missing.Failed);
        }
        bool probeAvailable = false;
        using (var probe = new HyprWin.Rendering.Ghost(a, (uint)Environment.ProcessId, screen))
        {
            probe.Publish(left, 255);
            Check("probe registers or reports unavailable compositor", () => probe.Ready || probe.Failed);
            probeAvailable = probe.Ready;
            if (probeAvailable)
            {
                Check("registered ghost hides only its source", () => probe.Hide(255)
                    && GetLayeredWindowAttributes(a, out _, out byte alpha, out _) && alpha == 0);
                Check("lost frames expire independently and restore source", () => probe.Failed
                    && GetLayeredWindowAttributes(a, out _, out byte alpha, out _) && alpha == 255);
            }
        }
        Check("idle registered thumbnails zero", () => HyprWin.Rendering.Ghost.Count == 0);
        var start = Window.Frame(a);
        var positions = new HashSet<Rect>();
        wm.ApplyConfig(ghostConfig with { GapsOut = 80 });
        Check("animated reflow has intermediate frames", () =>
        {
            var frame = Window.Frame(a);
            positions.Add(frame);
            return HyprWin.Rendering.Ghost.Count > 0 || (positions.Count >= 3 && frame.Y > start.Y);
        });
        wm.ApplyConfig(ghostConfig);
        Check("interrupted reflow returns to its target", () => Window.Frame(a) == start && HyprWin.Rendering.Ghost.Count == 0);
        if (probeAvailable)
        {
            var size = Window.Frame(a);
            wm.OnPointer(new(a, Center(size), WM_RBUTTONDOWN));
            wm.TrackGesture(Center(size.Moved(-20, 0)));
            wm.OnTimer(0);
            if (HyprWin.Rendering.Ghost.Count != 0 || Window.Frame(a) != size)
                throw new Exception("resize preview touched the source");
            wm.OnPointer(new(0, Center(size), WM_RBUTTONUP));
            Check("returning the preview to origin is a no-op", () => HyprWin.Rendering.Ghost.Count == 0 && Window.Frame(a) == size);
        }
        var swapFrames = (Window.Frame(a), Window.Frame(b));
        _last = Window.OuterRect(a); // Z-order changes alone also send WM_WINDOWPOSCHANGED.
        Volatile.Write(ref _count, 0);
        Volatile.Write(ref _sampleWindow, a);
        wm.Execute("swapsplit", "", a);
        Check("swap has live thumbnail or direct fallback", () => HyprWin.Rendering.Ghost.Count != 0 || Volatile.Read(ref _count) > 0);
        bool live = HyprWin.Rendering.Ghost.Count > 0;
        Check("swap landed without ghosts", () => Window.Frame(a).X == swapFrames.Item2.X && HyprWin.Rendering.Ghost.Count == 0);
        Volatile.Write(ref _sampleWindow, 0);
        if (live) Check("live swap moves real client just once", () => Volatile.Read(ref _count) == 1);
        wm.Execute("swapsplit", "", a);
        Check("swap back", () => Window.Frame(a) == swapFrames.Item1 && HyprWin.Rendering.Ghost.Count == 0);
        wm.OnPointer(new(a, Center(Window.Frame(a)), WM_MOUSEWHEEL, -1));
        Check("wheel switches and hides windows", () => !IsWindowVisible(a) && !IsWindowVisible(b));
        wm.OnPointer(new(0, default, WM_MOUSEWHEEL, 1));
        Check("desktop wheel brings them back", () => IsWindowVisible(a) && IsWindowVisible(b));
        for (int i = 0; i < 10; i++) wm.Execute("workspace", i % 2 == 0 ? "2" : "1");
        Check("interrupted fades recover", () => GetLayeredWindowAttributes(a, out _, out byte alpha, out _) && alpha == 255 && IsWindowVisible(a));
        wm.Execute("workspace", "2");
        wm.ApplyConfig(config);
        Check("disable animations during exit", () => !IsWindowVisible(a) && !IsWindowVisible(b)
            && (GetWindowLong(a, GWL_EXSTYLE) & WS_EX_LAYERED) == 0);
        wm.Execute("workspace", "1");
        Check("show after reduced motion", () => IsWindowVisible(a) && IsWindowVisible(b) && AppAlpha());
        wm.ApplyConfig(config with { Animations = true });
        Check("resume animations", () => Session.Load(Journal).Windows.Count(w => w.Layered) == 2);
        wm.Execute("workspace", "2");
        Check("hide before stop", () => !IsWindowVisible(a) && !IsWindowVisible(f));
        var crash = Session.Load(Journal);
        original = (Window.OuterRect(a), Window.OuterRect(b));
        wm.Stop();
        Check("retain frames and preserve app opacity", () => IsWindowVisible(a) && IsWindowVisible(b) && IsWindowVisible(f)
            && (Window.OuterRect(a), Window.OuterRect(b)) == original && AppAlpha() && (GetWindowLong(a, GWL_EXSTYLE) & WS_EX_LAYERED) == 0);

        SetWindowPos(a, 0, 300, 200, 510, 410, SWP_ASYNCWINDOWPOS | SWP_NOZORDER | SWP_NOACTIVATE);
        Check("move window away from saved placement", () => Window.OuterRect(a) is { X: 300, Width: 510 });
        original.Item1 = Window.OuterRect(a);
        // Replay the recovery journal independently of Stop. Only matching identities may be changed.
        ShowWindowAsync(a, SW_HIDE);
        ShowWindowAsync(b, SW_HIDE);
        Check("simulate crash with hidden windows", () => !IsWindowVisible(a) && !IsWindowVisible(b));
        var wrong = crash with { Windows = crash.Windows.Select(e => e.Hwnd == b ? e with { Class = "AnotherApp" } : e).ToArray() };
        if (!wrong.Save(Journal)) throw new Exception("journal write failed");
        if (!Layered.Add(a, 1)) throw new Exception("could not prepare stalled layer");
        var recoveryTime = Stopwatch.StartNew();
        PostMessage(a, WM_APP + 71, 0, 0);
        Check("client pump stalled", () => Blocked.IsSet);
        Session.Recover(Journal);
        if (recoveryTime.ElapsedMilliseconds >= 700) throw new Exception("recovery blocked on an unresponsive client");
        var pending = Session.Load(Journal).Windows.Single(e => e.Hwnd == a);
        Resume.Set();
        Check("queued restore stays journaled", () => pending.Hidden);
        Check("recovery checks identity and keeps current placement", () => IsWindowVisible(a) && !IsWindowVisible(b)
            && Window.OuterRect(a) == original.Item1 && AppAlpha());
        Check("layer cleanup after unstall", () => (GetWindowLong(a, GWL_EXSTYLE) & WS_EX_LAYERED) == 0);
        Session.Recover(Journal);
        Check("verified restore clears pending work", () => !Session.Load(Journal).Windows.Single(e => e.Hwnd == a).Hidden);
        if (Session.Recover(Journal) != 0) throw new Exception("recovery should be idempotent");
        if (!crash.Save(Journal)) throw new Exception("journal write failed");
        Session.Recover(Journal);
        Check("recover second window", () => IsWindowVisible(b) && Window.OuterRect(b) == original.Item2);

        wm.ApplyConfig(config);
        wm.Start();
        wm.Execute("workspace", "1");
        Check("resume restores workspace", () => IsWindowVisible(a) && IsWindowVisible(b));
        Check("resume restores split and slot order", () => (Window.Frame(a), Window.Frame(b)) == pair);
        var box = Window.Frame(b);
        Drag(a, Center(Window.Frame(a)), new POINT { X = box.X + box.Width / 2, Y = box.Y + 2 }, false);
        Check("drop at upper edge creates a vertical stack", () => Window.Frame(a).Bottom < Window.Frame(b).Y);
        wm.OnPointer(new(a, default, WM_MBUTTONDOWN));
        Check("only the selected tab is visible and other tab is recoverable", () => IsWindowVisible(a) && !IsWindowVisible(b)
            && Session.Load(Journal).Windows.Any(w => w.Hwnd == b && w.Hidden));
        TestIpc(wm, a);
        var grouped = Window.Frame(a);
        wm.Execute("changegroupactive", "next", a);
        Check("tab switch reuses slot", () => !IsWindowVisible(a) && IsWindowVisible(b) && Window.Frame(b) == grouped
            && wm.FocusedOutput()?.Tabs.Count == 2);
        wm.Stop();
        Check("stop shows every tab", () => IsWindowVisible(a) && IsWindowVisible(b));
        // Give the next session a distinct home for its explicit float command.
        SetWindowPos(a, 0, 300, 200, 510, 410, SWP_ASYNCWINDOWPOS | SWP_NOZORDER | SWP_NOACTIVATE);
        Check("prepare float home", () => Window.OuterRect(a) == original.Item1);
        wm.Start();
        Check("restore group and active tab", () => !IsWindowVisible(a) && IsWindowVisible(b) && Window.Frame(b) == grouped);
        wm.Execute("focuswindow", a.ToString());
        Check("focuswindow selects hidden tab", () => IsWindowVisible(a) && !IsWindowVisible(b));
        wm.Execute("ungroup", "", a);
        Check("ungroup splits the slot", () => IsWindowVisible(a) && IsWindowVisible(b) && Window.Frame(a) != Window.Frame(b));
        wm.Execute("groupwindow", "next", b);
        wm.Execute("movetoworkspacesilent", "2", b);
        Check("moving a tab promotes the next member", () => IsWindowVisible(a) && !IsWindowVisible(b) && Window.Frame(a) == grouped);
        wm.Execute("workspace", "2");
        Check("moved tab visible on destination", () => !IsWindowVisible(a) && IsWindowVisible(b));
        wm.Execute("movetoworkspace", "1", b);
        Check("rejoin workspace", () => IsWindowVisible(a) && IsWindowVisible(b));
        wm.ApplyConfig(config with { Animations = true });
        Check("layers ready for float transition", () => Session.Load(Journal).Windows.Count(e => e.Layered) == 2);
        var tiledBeforeFloat = Window.OuterRect(a);
        wm.Execute("togglefloating", "", a);
        Check("floating animates through an intermediate frame", () => HyprWin.Rendering.Ghost.Count > 0 || Window.OuterRect(a) != tiledBeforeFloat && Window.OuterRect(a) != original.Item1);
        wm.ApplyConfig(config with { Animations = true });
        Check("float return records floating state", () => Session.Load(Journal).Windows.Single(e => e.Hwnd == a).Floating);
        wm.Execute("togglefloating", "", a);
        wm.Execute("togglefloating", "", a);
        Check("interrupted float returns to original placement", () => Window.OuterRect(a) == original.Item1);
        wm.ApplyConfig(config);
        wm.Execute("togglefloating", "", a);
        Check("retile after animated float", () => Window.Frame(a) != Window.Frame(b) && Window.OuterRect(a) != original.Item1);

        // This client really delivers WinEvents. No synthetic Sync or config reload is involved.
        using (var process = PrivateDesktop.OpenClient(desktop))
        {
            try
            {
                nint client = 0;
                Check("manage a new cross-process window", () =>
                {
                    client = WindowManager.EnumerateWindows().FirstOrDefault(h =>
                        GetWindowThreadProcessId(h, out uint pid) != 0 && pid == process.Id && Window.Title(h) == "Client");
                    return client != 0 && Session.Load(Journal).Windows.Any(e => e.Hwnd == client) && Window.Frame(client).Width != 420;
                });
                string Tree()
                {
                    wm.OnTimer(4); // flush the debounced session save
                    return System.Text.Json.JsonSerializer.Serialize(Session.Load(Journal).Layouts!["1"].State);
                }
                var initialTree = Tree();
                var initialFrame = Window.Frame(a);
                wm.Execute("resize", "right", a);
                Check("resize among three tiles", () => Window.Frame(a) != initialFrame && Tree() != initialTree);
                var tree = Tree();
                var beforeMinimize = (Window.Frame(a), Window.Frame(b), Window.Frame(client));
                wm.Execute("togglefloating", "", a);
                Check("float releases space among three tiles", () => (Window.Frame(b), Window.Frame(client)) != (beforeMinimize.Item2, beforeMinimize.Item3));
                wm.Execute("focuswindow", client.ToString());
                wm.Execute("togglefloating", "", a);
                Check("three tiles restore every frame and split after refocus", () =>
                    (Window.Frame(a), Window.Frame(b), Window.Frame(client)) == beforeMinimize && Tree() == tree);
                ShowWindowAsync(client, SW_SHOWMINNOACTIVE);
                Check("native minimize event releases space", () => IsIconic(client) && (Window.Frame(a), Window.Frame(b)) != (beforeMinimize.Item1, beforeMinimize.Item2));
                ShowWindowAsync(client, SW_SHOWNOACTIVATE);
                Check("native restore event preserves layout", () => Window.IsShown(client) && (Window.Frame(a), Window.Frame(b), Window.Frame(client)) == beforeMinimize);
                wm.Execute("togglegroup", "", client);
                Check("client becomes active tab", () => IsWindowVisible(client) && IsWindowVisible(a) != IsWindowVisible(b));
                PostMessage(client, WM_CLOSE, 0, 0);
                Check("native destroy event brings back sibling", () => process.HasExited && IsWindowVisible(a) && IsWindowVisible(b)
                    && !Session.Load(Journal).Windows.Any(w => w.Hwnd == client));
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
        // Same-process clients generate no WinEvents for this manager.
        nint missed = Open("Missed", 200), tray = Open("Tray", 220);
        bool Tracked(nint h) => Session.Load(Journal).Windows.Any(e => e.Hwnd == h);
        Check("sweep adopts both missed clients", () => Tracked(missed) && Tracked(tray));
        PostMessage(missed, WM_APP + 72, 0, 0);
        ShowWindowAsync(tray, SW_HIDE);
        ShowWindowAsync(a, SW_SHOWMINNOACTIVE);
        Check("sweep drops dead and tray but preserves minimized", () => !Tracked(missed) && !Tracked(tray) && Tracked(a));
        ShowWindowAsync(a, SW_SHOWNOACTIVATE);
        ShowWindowAsync(tray, SW_SHOWNOACTIVATE);
        Check("readopts tray exactly once", () => Session.Load(Journal).Windows.Count(e => e.Hwnd == tray) == 1);
        ShowWindowAsync(tray, SW_HIDE);
        Check("tray withdraws before switch", () => !IsWindowVisible(tray));
        wm.Execute("workspace", "2");
        wm.Execute("workspace", "1");
        Check("rapid switch never claims a missed withdrawal", () => Window.IsShown(a) && Window.IsShown(b)
            && !IsWindowVisible(tray) && !Tracked(tray));
        PostMessage(tray, WM_APP + 72, 0, 0);
        Check("drops readopted client", () => !Tracked(tray));
        var smaller = Window.Frame(a).Width < Window.Frame(b).Width ? a : b;
        var other = smaller == a ? b : a;
        _minimum = Window.OuterRect(smaller).Width + 110;
        Volatile.Write(ref _constrained, smaller);
        wm.Execute("resize", "right", smaller);
        Check("app enforces native minimum", () => Window.OuterRect(smaller).Width >= _minimum);
        var accepted = Stopwatch.StartNew();
        Check("accept native size without retrying", () => accepted.ElapsedMilliseconds > 650 && _sizeRequests == 1);
        _minimum = screen.Width + 100;
        wm.Execute("resize", "left", smaller);
        var settle = Stopwatch.StartNew();
        Check("wait past placement verification", () => settle.ElapsedMilliseconds > 800);
        Check("impossible minimum keeps the tiled slot by default", () =>
            Window.OuterRect(smaller).Width > screen.Width
            && Session.Load(Journal).Windows.Any(e => e.Hwnd == smaller && !e.Floating)
            && Window.Frame(other).Width < right.Right - left.X, 250);
        wm.ApplyConfig(config with { FloatOnMinimumSize = true });
        Check("impossible minimum floats and releases slot", () => Session.Load(Journal).Windows.Any(e => e.Hwnd == smaller && e.Floating)
            && Window.Frame(other).Width >= right.Right - left.X);
        Check("bounded size negotiation", () => _sizeRequests <= 10);
        Volatile.Write(ref _constrained, 0);
        int callbacks = 0, depth = 0, maxDepth = 0;
        void Loop(ManagerEvent e)
        {
            if (e.Name != "workspace") return;
            maxDepth = Math.Max(maxDepth, ++depth);
            if (++callbacks < 100) wm.Execute("workspace", e.Workspace == "2" ? "3" : "2");
            depth--;
        }
        wm.Happened += Loop;
        wm.Execute("workspace", "2");
        wm.Happened -= Loop;
        Check("bound recursive event handlers", () => maxDepth == 1 && callbacks is > 1 and < 100);
        wm.Execute("workspace", "1");
        Check("commands still work after a callback loop", () => IsWindowVisible(a) && IsWindowVisible(b));
        Directory.CreateDirectory(Journal + ".new"); // force an atomic save failure
        try
        {
            wm.Execute("workspace", "2");
            Check("exit without hiding if recovery file is unwritable", () => _closeRequested && IsWindowVisible(a) && IsWindowVisible(b));
        }
        finally { Directory.Delete(Journal + ".new"); }
        wm.Stop();
    }
}
