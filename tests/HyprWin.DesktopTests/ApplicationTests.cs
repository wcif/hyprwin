using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using HyprWin.Core;
using HyprWin.Ipc;
using HyprWin.Win32;
using Microsoft.Win32.SafeHandles;
using static HyprWin.Win32.Native;

namespace HyprWin.DesktopTests;

internal static partial class Program
{
    [LibraryImport("kernel32.dll")]
    private static partial int GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    private static async Task<JsonElement> Request(Process manager, string command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var pipe = new NamedPipeClientStream(".", IpcServer.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        // The real pipe name is per user, not per desktop. Never send to another instance.
        if (manager.HasExited || GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) == 0 || pid != manager.Id)
            throw new InvalidOperationException("Pipe does not belong to the fixture");
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(command + "\n"), timeout.Token);
        using var reader = new StreamReader(pipe);
        string? line = await reader.ReadLineAsync(timeout.Token);
        if (line is null && command == "quit") return default; // shutdown may close the pipe before the reply
        var result = JsonSerializer.Deserialize<JsonElement>(line ?? throw new EndOfStreamException(command));
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out var error))
            throw new InvalidOperationException($"{command} failed: {error}");
        return result;
    }

    private static void TestApplication(string desktop, bool animations, int seconds)
    {
        if (Mutex.TryOpenExisting(@"Local\HyprWin", out var existing))
        {
            existing.Dispose();
            throw new InvalidOperationException("HyprWin is already running");
        }
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), desktop)).FullName;
        string config = Path.Combine(folder, "init.lua");
        string log = Path.Combine(folder, "hyprwin.log");
        Console.WriteLine($"Private application logs: {folder}");
        File.WriteAllText(config, $$"""
            config = { animations = {{(animations ? "true" : "false")}}, tray_icon = false,
                       animation_backend = "{{(seconds > 0 ? "ghost" : "window")}}",
                       focus_follows_mouse = false, split_direction = "right" }
            windowrule('ignore', { title = '' })
            windowrule('tile', { class = 'HyprWinFixture' })
            """);
        nint a = Open("A", 50), b = Open("B", 100);
        var original = (Window.OuterRect(a), Window.OuterRect(b));
        bool Restored() => Window.IsShown(a) && Window.IsShown(b) && (Window.OuterRect(a), Window.OuterRect(b)) == original
            && ((GetWindowLong(a, GWL_EXSTYLE) | GetWindowLong(b, GWL_EXSTYLE)) & WS_EX_LAYERED) == 0;
        bool Tiled() => Window.IsShown(a) && Window.IsShown(b)
            && (Window.Frame(a).Right < Window.Frame(b).X || Window.Frame(b).Right < Window.Frame(a).X);

        string host = Environment.GetEnvironmentVariable("HYPRWIN_TEST_HOST") ?? throw new Exception("Use tools/local-test.ps1");
        var start = new ProcessStartInfo(host, ["--config", config]) { CreateNoWindow = true, UseShellExecute = false };
        start.Environment["HYPRWIN_TEST_DESKTOP"] = desktop;
        if (seconds == 0)
        {
            start.ArgumentList.Add("--list");
            start.RedirectStandardOutput = true;
            using var list = Process.Start(start) ?? throw new Exception("Cannot list test windows");
            string output = list.StandardOutput.ReadToEnd();
            Check("list finds both test windows without moving them", () => list.HasExited && list.ExitCode == 0 && Restored()
                && output.Contains("class=HyprWinFixture  \"A\"") && output.Contains("class=HyprWinFixture  \"B\""));
            start.ArgumentList.Remove("--list");
            start.RedirectStandardOutput = false;
        }
        using var manager = Process.Start(start) ?? throw new Exception("Cannot launch test manager");
        JsonElement Ask(string command) => Request(manager, command).GetAwaiter().GetResult();
        Check("IPC running", () => Ask("status").GetProperty("running").GetBoolean());
        var windows = Ask("windows").EnumerateArray().ToDictionary(w => (nint)w.GetProperty("hwnd").GetInt64());
        Rect Target(nint id)
        {
            int Value(string key) => windows[id].GetProperty(key).GetInt32();
            return new(Value("x"), Value("y"), Value("width"), Value("height"));
        }
        string home = windows[a].GetProperty("workspace").GetString()!;
        Check("only fixture handles managed", () => windows.Count == 2 && windows[b].GetProperty("workspace").GetString() == home);
        var pair = (Target(a), Target(b));
        Check("tiled before IPC", () => Tiled() && (Window.Frame(a), Window.Frame(b)) == pair);
        if (seconds > 0)
        {
            Soak(a, b, seconds, command => Ask(command));
        }
        else
        {
            Ask($"dispatchwindow {a} swapsplit");
            Check("IPC swaps real frames", () => (Window.Frame(a), Window.Frame(b)) == (pair.Item2, pair.Item1));
            Ask($"dispatchwindow {a} resize right");
            Check("IPC resizes both tiles", () => Tiled() && Window.Frame(a) != pair.Item2 && Window.Frame(b) != pair.Item1);
            Ask($"dispatchwindow {a} movetoworkspacesilent 99");
            bool OnlyVisible(nint expected)
            {
                var clients = Ask("windows").EnumerateArray().ToDictionary(w => (nint)w.GetProperty("hwnd").GetInt64());
                return clients.Count == 2 && clients.ContainsKey(a) && clients.ContainsKey(b)
                    && clients[a].GetProperty("workspace").GetString() == "99"
                    && clients[b].GetProperty("workspace").GetString() == home
                    && clients.All(pair => pair.Value.GetProperty("visible").GetBoolean() == (pair.Key == expected)
                        && IsWindowVisible(pair.Key) == (pair.Key == expected))
                    && Window.IsShown(expected)
                    && (!GetLayeredWindowAttributes(expected, out _, out byte alpha, out uint flags) || (flags & LWA_ALPHA) == 0 || alpha == 255);
            }
            Check("silent transfer hides only A", () => !IsWindowVisible(a) && Window.IsShown(b));
            for (int i = 0; i < 6; i++)
            {
                Ask("dispatch workspace 99");
                Ask($"dispatch workspace {home}");
            }
            ShowWindowAsync(a, SW_SHOWNA);
            Thread.Sleep(700);
            Check("late unactivated show never reverses rapid transfer", () => OnlyVisible(b));
            Ask("dispatch workspace 99");
            Check("only A shows on 99", () => OnlyVisible(a));
            original = (Window.OuterRect(a), Window.OuterRect(b));
            Ask("pause");
            Check("pause restores both", Restored);
            Ask("resume");
            Check("resume preserves ownership", () => OnlyVisible(a));
            Ask($"dispatchwindow {a} movetoworkspace {home}");
            // The first disjoint frame can still be moving inside the gap.
            // Compare quit geometry only after both clients reach the IPC targets.
            windows = Ask("windows").EnumerateArray().ToDictionary(w => (nint)w.GetProperty("hwnd").GetInt64());
            var returned = (Target(a), Target(b));
            Check("return to original workspace", () => Tiled() && (Window.Frame(a), Window.Frame(b)) == returned);
        }
        original = (Window.OuterRect(a), Window.OuterRect(b));
        Ask("quit");
        Check("clean exit", () => manager.HasExited && manager.ExitCode == 0);
        Check("quit restores both", Restored);
        if (seconds == 0)
        {
            Check("no watchdog process started", () => !File.Exists($"{log}.{manager.Id}.watchdog"));
            using var crash = Process.Start(start) ?? throw new Exception("Cannot start crash manager");
            Request(crash, "status").GetAwaiter().GetResult();
            Check("ready for recovery", Tiled);
            Request(crash, "dispatch workspace 98").GetAwaiter().GetResult();
            Check("hidden before killing manager", () => !IsWindowVisible(a) && !IsWindowVisible(b));
            original = (Window.OuterRect(a), Window.OuterRect(b));
            crash.Kill();
            Check("crashed manager exited", () => crash.HasExited);
            if (animations)
            {
                // A fresh config exercises the embedded daily settings on restart.
                File.Delete(config);
                using var restart = Process.Start(start) ?? throw new Exception("Cannot restart manager");
                Check("restart creates a fresh config", () => File.Exists(config));
                // The file can still be open for writing. IPC starts after config loading.
                Request(restart, "status").GetAwaiter().GetResult();
                Check("first start writes the embedded config", () => File.ReadAllText(config) == LuaConfig.DefaultText);
                Request(restart, "pause").GetAwaiter().GetResult();
                Check("restart and pause recover both clients", () => Window.IsShown(a) && Window.IsShown(b));
                Request(restart, "quit").GetAwaiter().GetResult();
                Check("restarted manager exits cleanly", () => restart.HasExited && restart.ExitCode == 0);
            }
            else
            {
                var repair = new ProcessStartInfo(host, ["--restore"]) { CreateNoWindow = true, UseShellExecute = false };
                repair.Environment["HYPRWIN_TEST_DESKTOP"] = desktop;
                using var recovery = Process.Start(repair) ?? throw new Exception("Cannot start repair");
                Check("standalone repair exits cleanly", () => recovery.HasExited && recovery.ExitCode == 0);
                Check("repair restores both clients without changing their frames", Restored);
            }
        }
        Check("no application errors", () => File.Exists(log) && !File.ReadLines(log).Any(line => line.Contains(" ERROR ")));
    }

    // Count changed real positions on the sample window's message thread.
    // A thumbnail swap normally produces just one, at landing.
    private static nint _sampleWindow;
    private static int _count;
    private static Rect _last;

    private static void RecordPosition(nint hwnd)
    {
        var frame = Window.OuterRect(hwnd);
        if (_last == frame) return;
        _last = frame;
        Volatile.Write(ref _count, _count + 1);
    }

    private static void Soak(nint a, nint b, int seconds, Action<string> send)
    {
        var clock = Stopwatch.StartNew();
        var target = (Window.Frame(a), Window.Frame(b));
        int singleMoves = 0;
        List<double> landings = [];
        _last = Window.OuterRect(a);
        Volatile.Write(ref _sampleWindow, a);
        static bool Visible(nint hwnd) => Window.IsShown(hwnd)
            && (!GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out _) || alpha == 255);
        do
        {
            target = (target.Item2, target.Item1);
            int first = Volatile.Read(ref _count);
            long start = Stopwatch.GetTimestamp();
            send($"dispatchwindow {a} swapsplit");
            while (Volatile.Read(ref _count) == first || (Window.Frame(a), Window.Frame(b)) != target
                || !Visible(a) || !Visible(b) || FindWindowEx(0, 0, "HyprWinThumbnail", null) != 0)
            {
                if (Stopwatch.GetElapsedTime(start).TotalSeconds > 4)
                    throw new Exception($"Swap {landings.Count + 1} did not land visibly at both targets with no thumbnail host");
                Thread.Sleep(5);
            }
            landings.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (Volatile.Read(ref _count) - first == 1) singleMoves++;
        } while (clock.Elapsed.TotalSeconds < seconds);
        Volatile.Write(ref _sampleWindow, 0);
        landings.Sort();
        double P(double q) => landings[(int)Math.Ceiling(q * landings.Count) - 1];
        Console.WriteLine(FormattableString.Invariant($"Motion: {landings.Count} IPC swaps in {clock.Elapsed.TotalSeconds:F1} s, {singleMoves} single-move landings, command to landing p50 {P(.5):F2} ms, p95 {P(.95):F2} ms, p99 {P(.99):F2} ms, max {P(1):F2} ms"));
    }
}
