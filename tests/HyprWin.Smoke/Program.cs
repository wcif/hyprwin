// End-to-end test: opens real windows, runs the real hyprwin.exe, presses real keys, and checks where
// the windows end up. Usage: HyprWin.Smoke <path to hyprwin.exe> [animations]. Do not touch the keyboard meanwhile.
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using HyprWin.Core;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

const ushort Shift = 0x10, Ctrl = 0x11, Alt = 0x12, Win = 0x5B, Left = 0x25, Right = 0x27;
const uint WS_OVERLAPPEDWINDOW = 0xCF0000, WS_VISIBLE = 0x10000000, WS_CAPTION = 0xC00000, WS_SYSMENU = 0x80000;

int failures = 0;
int buttons = 0;
GlideProbe? glide = null;
WndProc proc = (hwnd, msg, w, l) =>
{
    if (msg == 0x47 && Volatile.Read(ref glide) is { } probe && hwnd == probe.Hwnd)
        probe.Position(Window.OuterRect(hwnd));
    if (msg is WM_LBUTTONDOWN or WM_LBUTTONUP or WM_RBUTTONDOWN or WM_RBUTTONUP)
        Interlocked.Increment(ref buttons);
    return DefWindowProc(hwnd, msg, w, l);
};
RegisterClass("HyprWinSmoke", proc);

// This test sends global keyboard and mouse input. Only run on a disposable interactive desktop.
if (args.Length == 0 || (!args.Contains("--interactive") && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"))
{
    Console.Error.WriteLine("Use HyprWin.DesktopTests locally. For global input pass <exe> [animations] --interactive on a disposable desktop.");
    return 2;
}
if (Mutex.TryOpenExisting(@"Local\HyprWin", out var existing))
{
    existing.Dispose();
    Console.Error.WriteLine("HyprWin is already running.");
    return 2;
}
GetCursorPos(out var initialCursor);

nint a = Open("A", WS_OVERLAPPEDWINDOW, 60), b = Open("B", WS_OVERLAPPEDWINDOW, 120), c = Open("C", WS_OVERLAPPEDWINDOW, 180);
nint dialog = Open("Dialog", WS_CAPTION | WS_SYSMENU, 240);
nint tool = Open("Tool", WS_OVERLAPPEDWINDOW, 300, WS_EX_TOOLWINDOW);
nint[] all = [a, b, c, dialog, tool];
var before = all.ToDictionary(w => w, Window.OuterRect);

string configPath = Path.Combine(Directory.CreateTempSubdirectory("hyprwin-smoke-").FullName, "init.lua");
bool animations = args.Contains("animations");
bool ghost = animations && args.Contains("ghost");
void Configure(string lua) => File.WriteAllText(configPath, $"config = {{ animations = {(animations ? "true" : "false")}, animation_backend = '{(ghost ? "ghost" : "window")}' }}\n"
    + "windowrule('ignore', { title = '' })\n"
    + "animation('workspaces', { style = 'fade' })\n"
    + "windowrule('tile', { class = 'HyprWinSmoke' })\n"
    + "windowrule('float', { class = 'HyprWinSmoke', title = 'Dialog' })\n" + lua);
nint Banner() => FindWindowEx(0, 0, "HyprWinBanner", null);
Configure("");

Process Launch() => Process.Start(new ProcessStartInfo(args[0], $"--debug --config \"{configPath}\"") { UseShellExecute = false })!;
var hyprwin = Launch();
try
{
    // A cold hosted runner can spend the entire geometry timeout in Start().
    // IPC starts after initial enumeration. Require a main-thread reply before timing placement.
    using (var pipe = new NamedPipeClientStream(".", $"hyprwin-{Environment.UserName}", PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        pipe.ConnectAsync(deadline.Token).GetAwaiter().GetResult();
        pipe.WriteAsync("status\n"u8.ToArray(), deadline.Token).AsTask().GetAwaiter().GetResult();
        using var reader = new StreamReader(pipe);
        var reply = reader.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult();
        using var status = JsonDocument.Parse(reply ?? throw new IOException("Missing startup status"));
        Check("manager ready before startup layout check", () => status.RootElement.GetProperty("running").GetBoolean());
    }
    Check("open windows are tiled", () => Tiled(a, b, c));
    Check("dialogs and tool windows are left alone", () => Unmoved(dialog, tool));

    nint d = Open("D", WS_OVERLAPPEDWINDOW, 360);
    before[d] = new Rect(360, 360, 500, 400);
    Check("a new window is tiled", () => Tiled(a, b, c, d));

    var (x, y) = LeftAndRightNeighbours(a, b, c, d);
    Focus(x);
    Press(Win, Right);
    Check("SUPER+Right moves focus and pointer", () => GetForegroundWindow() == y && Centered(y));

    var (rx, ry) = (Window.Frame(x), Window.Frame(y));
    Mouse(ry.Right - 30, ry.Y + 30, 0);
    Press(Win, Shift, Left);
    Check("SUPER+SHIFT+Left swaps windows and retains focus",
        () => Window.Frame(x) == ry && Window.Frame(y) == rx && GetForegroundWindow() == y && Centered(y));
    Mouse(rx.X + rx.Width / 2 + 1, rx.Y + rx.Height / 2, 0);
    Check("pointer drift after warp keeps swap focus", () => GetForegroundWindow() == y);

    Press(Win, 'V');
    nint[] remaining = new[] { a, b, c, d }.Where(w => w != y).ToArray();
    Check("SUPER+V floats a window back at its old place", () => Unmoved(y) && Tiled(remaining));
    Press(Win, 'V');
    Check("SUPER+V tiles it again", () => Tiled(a, b, c, d));

    ShowWindowAsync(y, SW_SHOWMINNOACTIVE);
    Check("minimizing gives the space to the others", () => IsIconic(y) && Tiled(remaining));
    ShowWindowAsync(y, SW_SHOWNOACTIVATE);
    Check("restoring brings it back", () => Tiled(a, b, c, d));

    SetWindowPos(x, 0, 700, 30, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    Check("a window that moves itself is put back", () => Tiled(a, b, c, d));

    Focus(x);
    Check("floating windows stay above the focused tiled one", () => GetForegroundWindow() == x && Above(x, dialog, tool));

    var monitor = MonitorInfo();
    for (int i = 0; i < 5; i++) // the taskbar gets out of the way by itself, and must do so every time
    {
        Press(Win, 'F');
        Check("SUPER+F covers the whole monitor and the taskbar", () => Window.Frame(x) == Window.ToRect(monitor.Monitor)
            && GetAncestor(WindowFromPoint(new POINT { X = monitor.Monitor.Right / 2, Y = monitor.Monitor.Bottom - 5 }), GA_ROOT) == x);
        Press(Win, 'F');
        Check("SUPER+F again puts it back", () => Tiled(a, b, c, d) && Above(x, dialog, tool));
    }

    Focus(dialog);
    Press(Win, 'F');
    Check("a floating window can be fullscreen", () => Window.Frame(dialog) == Window.ToRect(monitor.Monitor));
    Press(Win, 'F');
    Check("and goes back", () => Unmoved(dialog));
    Press(Win, Shift, Right);
    Check("SUPER+SHIFT+Right moves a floating window", () => Window.OuterRect(dialog) == before[dialog] with { X = before[dialog].X + 40 } && Centered(dialog));
    Press(Win, Shift, Left);
    Check("(and back)", () => Unmoved(dialog));

    var (w1, w2) = LeftAndRightNeighbours(a, b, c, d);
    int edge = Window.Frame(w2).X;
    Focus(w1);
    Press(Win, Alt, Right);
    Check("SUPER+ALT+Right moves the split", () => Tiled(a, b, c, d) && Math.Abs(Window.Frame(w2).X - edge - 40) <= 1);
    Press(Win, Alt, Left);
    Check("SUPER+ALT+Left moves it back", () => Tiled(a, b, c, d) && Math.Abs(Window.Frame(w2).X - edge) <= 1);

    nint Under(int fromRight) => new[] { a, b, c, d }.First(w => Window.Frame(w).Contains(monitor.Work.Right - fromRight, 30));
    nint hoverTo = Under(20);
    Focus(new[] { a, b, c, d }.First(w => w != hoverTo));
    Mouse(monitor.Work.Right - 20, 200, 0);
    Check("the focus follows the mouse", () => GetForegroundWindow() == hoverTo);

    Press(Win, 'T');
    Check("SUPER+T switches to the master layout", () => Tiled(a, b, c, d) && new[] { a, b, c, d }.Count(w => Window.Frame(w).Right == monitor.Work.Right - 10) == 3);
    Press(Win, 'T');
    Check("SUPER+T switches back to dwindle", () => Tiled(a, b, c, d) && new[] { a, b, c, d }.Count(w => Window.Frame(w).Right == monitor.Work.Right - 10) == 2);

    if (animations)
    {
        // Watch the windows change places, and let the app notice where they have been.
        var (left, right) = LeftAndRightNeighbours(a, b, c, d);
        Focus(left);
        var (from, to) = (Window.Frame(left), Window.Frame(right));
        var probe = new GlideProbe(left, Window.OuterRect(left));
        Volatile.Write(ref glide, probe);
        bool covered = false;
        nint Host() => FindWindowEx(0, 0, "HyprWinThumbnail", null);
        var seen = Watch(() =>
        {
            covered |= Alpha(left) == 0 && IsWindowVisible(Host());
            return Window.Frame(left);
        }, () => Press(Win, Shift, Right));
        Check($"windows glide to their new place (ghost={ghost}, covered={covered}, {probe.Moves} moves, {seen.Count} frames)",
            () => Window.Frame(left) == to && Window.Frame(right) == from && Tiled(a, b, c, d)
                && Host() == 0 && probe.Valid(ghost, covered, seen.Count));
        Volatile.Write(ref glide, null);
        Press(Win, '2');
        Thread.Sleep(100);
        Check("workspaces fade", () => Hidden(a, b, c, d, dialog));
        var alphas = Watch(() => IsWindowVisible(dialog) ? Alpha(dialog) : (byte)255, () => Press(Win, '1'));
        Check($"in and out ({alphas.Count} levels, lowest {alphas.Min()})", () => alphas.Count >= 4 && alphas.Min() < 100 && Tiled(a, b, c, d) && Unmoved(dialog));
    }

    // Drag the title bar of one window onto another, then the edge between two windows.
    ShowWindowAsync(dialog, SW_SHOWMINNOACTIVE); // it would be in the way of the mouse
    ShowWindowAsync(tool, SW_SHOWMINNOACTIVE);
    (x, y) = LeftAndRightNeighbours(a, b, c, d);
    remaining = [.. new[] { a, b, c, d }.Where(w => w != y)];
    Focus(x);
    var (fx, fy) = (Window.Frame(x), Window.Frame(y));
    Drag(fx.X + 60, fx.Y + 12, fy.X + fy.Width / 2, fy.Y + fy.Height / 2);
    Check("dropping a window on another swaps them", () => Window.Frame(x) == fy && Window.Frame(y) == fx);
    var (l, r) = LeftAndRightNeighbours(a, b, c, d);
    Focus(l);
    var (fl, fr) = (Window.Frame(l), Window.Frame(r));
    Drag(fl.Right + 1, fl.Y + fl.Height / 2, fl.Right - 59, fl.Y + fl.Height / 2);
    Check("dragging an edge resizes both sides of the split", () =>
        Tiled(a, b, c, d) && Math.Abs(Window.Frame(l).Right - fl.Right + 60) <= 1 && Math.Abs(Window.Frame(r).X - fr.X + 60) <= 1);

    // Start inside the client area, not on Windows' native title bar or resize handles.
    (l, r) = LeftAndRightNeighbours(a, b, c, d);
    (fl, fr) = (Window.Frame(l), Window.Frame(r));
    int beforeDrag = Volatile.Read(ref buttons);
    ModDrag(fl.X + fl.Width / 2, fl.Y + fl.Height / 2, fr.X + fr.Width / 2, fr.Y + fr.Height / 2, false, mouseFirst: true);
    Check("SUPER+left drag swaps tiles from the client area", () => Window.Frame(l) == fr && Window.Frame(r) == fl);
    ModDrag(fl.Right - 45, fl.Y + fl.Height / 2, fl.Right - 5, fl.Y + fl.Height / 2, true);
    Check("SUPER+right drag changes the split", () => Tiled(a, b, c, d) && Math.Abs(Window.Frame(r).Right - fl.Right - 40) <= 1);
    ModDrag(fl.Right - 5, fl.Y + fl.Height / 2, fl.Right - 45, fl.Y + fl.Height / 2, true, mouseFirst: true);
    Check("right drag with button released first restores the split", () => Window.Frame(l) == fr && Window.Frame(r) == fl);

    Focus(r);
    Press(Win, 'V');
    Check("float before dragging", () => Unmoved(r));
    var floatFrame = Window.Frame(r);
    ModDrag(floatFrame.X + 50, floatFrame.Y + 55, floatFrame.X + 85, floatFrame.Y + 75, false);
    Check("modifier release before button up finishes the floating move", () => Window.Frame(r) == floatFrame.Moved(35, 20));
    ModDrag(floatFrame.X + 85, floatFrame.Y + 75, floatFrame.X + 50, floatFrame.Y + 55, false);
    Check("return floating window", () => Unmoved(r));
    Check("modifier drags leak no client clicks or Start activation", () =>
        Volatile.Read(ref buttons) == beforeDrag && GetForegroundWindow() == r);
    Mouse(floatFrame.X + 55, floatFrame.Y + 65, 2);
    Mouse(floatFrame.X + 55, floatFrame.Y + 65, 4);
    Check("next ordinary click delivers exactly one pair", () => Volatile.Read(ref buttons) == beforeDrag + 2);
    Press(Win, 'V');
    Check("retile after dragging", () => Tiled(a, b, c, d));
    var wheelTarget = Window.Frame(r);
    int wheelX = wheelTarget.X + wheelTarget.Width / 2, wheelY = wheelTarget.Y + wheelTarget.Height / 2;
    Mouse(wheelX, wheelY, 0);
    SendKeys(0, (Win, false));
    try { Mouse(wheelX, wheelY, 0x800, -120); }
    finally { SendKeys(0, (Win, true)); }
    Check("SUPER+wheel switches workspaces", () => Hidden(a, b, c, d));
    Press(Win, '1');
    Check("return from wheel navigation", () => Tiled(a, b, c, d));

    ShowWindowAsync(dialog, SW_SHOWNOACTIVATE);
    ShowWindowAsync(tool, SW_SHOWNOACTIVATE);
    Configure("""
        config.gaps_in = 20
        windowrule("float", { class = "HyprWinSmoke", title = "D" })
        """);
    Check("saving init.lua applies new settings and rules", () => Unmoved(d) && Tiled(a, b, c) && Gap(20, a, b, c));
    Configure("config = { gaps_in = }");
    Check("a broken init.lua shows a banner and changes nothing", () => IsWindowVisible(Banner()) && Tiled(a, b, c) && Gap(20, a, b, c));
    Configure("bind('SUPER', 'N', function() dispatch('togglefloating') end)\nbind('SUPER', 'V', 'exec', 'nothing.exe')");
    Check("fixing it hides the banner", () => !IsWindowVisible(Banner()) && Tiled(a, b, c, d) && Gap(5, a, b, c, d));
    Focus(y);
    Press(Win, 'N');
    Check("a shortcut can run a Lua function", () => Unmoved(y) && Tiled(remaining));
    Press(Win, 'N');
    Check("(tiled again)", () => Tiled(a, b, c, d));
    Configure("""
        config.inactive_opacity = 0.8
        config.rounding = 0
        config.active_border = { "#ff0000", "#00ff00", angle = 0 }
        windowrule("opacity", { title = "Dialog" }, 0.5)
        """);
    Focus(y);
    Check("opacity for inactive windows and by rule", () => Alpha(y) == 255 && Alpha(x) == 204 && Alpha(dialog) == 128);
    Focus(x);
    Check("follows the focus", () => Alpha(x) == 255 && Alpha(y) == 204);
    Configure("bind('SUPER', 'V', 'exec', 'nothing.exe')");
    Check("(opaque again)", () => Tiled(a, b, c, d) && Unmoved(dialog));

    // ---- Control from outside
    var events = new List<string>();
    var listener = Msg("subscribe");
    listener.OutputDataReceived += (_, line) => { lock (events) events.Add(line.Data ?? "(end)"); };
    listener.BeginOutputReadLine();
    bool Event(string text) { lock (events) return events.Exists(line => line.Contains(text)); }
    Check("a script can subscribe to events", () => Event("subscribed"));
    Focus(y);
    Focus(x);
    Check("and hears about the focus", () => Event($"\"hwnd\":{x}") && Event("\"event\":\"focus\"") && Event($"\"title\":\"{Window.Title(x)}\""));
    Check("it can ask for the windows", () => Ask("windows") is var json && json.Contains("\"title\":\"Dialog\"") && json.Contains($"\"hwnd\":{x}"));
    Check("and for the monitors", () => Ask("monitors").Contains("\"number\":1") && Ask("activewindow").Contains($"\"hwnd\":{x}"));
    Check("mistakes get an error", () => Ask("dispatch movefocus sideways").StartsWith("{\"error\"") && Ask("nonsense").StartsWith("{\"error\""));
    Check("targeted close is refused", () => Ask($"dispatchwindow {x} close").StartsWith("{\"error\""));
    Ask($"dispatchwindow {x} togglegroup");
    Check("groups report the active member", () => Ask("windows").Contains($"\"groupActive\":{x}")
        && new[] { a, b, c, d }.Count(IsWindowVisible) == 3);
    Ask($"dispatchwindow {x} ungroup");
    Check("ungroup restores all tiles", () => Tiled(a, b, c, d));
    Check("status and bindings are queryable", () => Ask("status").Contains("\"running\":true") && Ask("binds").Contains("\"command\":\"togglegroup\""));
    Ask("dispatch workspace 4");
    Check("it can switch workspaces", () => Hidden(a, b, c, d) && Event("\"workspace\":\"4\"") && Ask("workspaces").Contains("\"name\":\"4\",\"visible\":true"));
    Ask("dispatch workspace 1");
    Check("(and back)", () => Tiled(a, b, c, d));

    // ---- Bar
    int top = MonitorInfo().Work.Top;
    Configure("""
        bar = { height = 34, right = { { text = function() return "hello" end }, "cpu", "clock" } }
        """);
    nint bar = 0;
    Check("the bar opens and windows make room", () =>
        (bar = FindWindowEx(0, 0, null, "HyprWin bar")) != 0 && IsWindowVisible(bar) && MonitorInfo().Work.Top == top + 34
        && Window.OuterRect(bar) == new Rect(0, top, monitor.Monitor.Right, 34) && Tiled(a, b, c, d));
    Focus(x);
    Press(Win, 'F');
    Check("fullscreen covers it", () => !IsWindowVisible(bar) && Window.Frame(x) == Window.ToRect(monitor.Monitor));
    Press(Win, 'F');
    Check("(and back)", () => IsWindowVisible(bar) && Tiled(a, b, c, d));
    Press(Win, '3');
    Check("(workspace 3)", () => Hidden(a, b, c, d));
    Mouse(20, top + 17, 0); // the first of the two workspaces it shows now
    Mouse(20, top + 17, 2);
    Mouse(20, top + 17, 4);
    Check("clicking a workspace goes there", () => Tiled(a, b, c, d) && GetForegroundWindow() == x);
    Configure("bind('SUPER', 'V', 'exec', 'nothing.exe')");
    Check("without its settings the bar closes", () => !IsWindow(bar) && MonitorInfo().Work.Top == top && Tiled(a, b, c, d));

    // ---- Launcher
    nint Launcher() => FindWindowEx(0, 0, null, "HyprWin launcher");
    Press(Win, 'R');
    Check("SUPER+R opens the launcher", () => Launcher() != 0 && GetForegroundWindow() == Launcher());
    Press(0x1B);
    Check("escape closes it and the focus goes back", () => Launcher() == 0 && GetForegroundWindow() == x);
    Press(Win, 'R');
    Check("(open again)", () => Launcher() != 0 && GetForegroundWindow() == Launcher());
    var existingMaps = Process.GetProcessesByName("charmap").Select(p => p.Id).ToHashSet();
    foreach (char key in "CHARMAP") Press(key);
    Press(0x0D);
    // A process can exist before CloseMainWindow has a window to close.
    Process? map = null;
    Check("typing a name and enter starts the app", () =>
    {
        map ??= Process.GetProcessesByName("charmap").FirstOrDefault(p => !existingMaps.Contains(p.Id));
        map?.Refresh();
        return Launcher() == 0 && map is { HasExited: false } && map.MainWindowHandle != 0;
    });
    map?.CloseMainWindow();
    Check("(it is gone)", () => map is { HasExited: true } && Tiled(a, b, c, d));
    map?.Dispose();

    if (Environment.GetEnvironmentVariable("CI") is not null) // do not change the wallpaper of a developer
    {
        static string? Current() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
        string image = Directory.EnumerateFiles(@"C:\Windows\Web", "*.jpg", SearchOption.AllDirectories).First(f => !f.Equals(Current(), StringComparison.OrdinalIgnoreCase));
        Ask("dispatch wallpaper " + image);
        Check("it sets the wallpaper", () => image.Equals(Current(), StringComparison.OrdinalIgnoreCase));
    }

    // ---- Workspaces
    Focus(y);
    Press(Win, '2');
    Check("SUPER+2 hides the windows of workspace 1", () => Hidden(a, b, c, d, dialog) && !all.Contains(GetForegroundWindow()));
    nint e = Open("E", WS_OVERLAPPEDWINDOW, 420);
    before[e] = new Rect(420, 420, 500, 400);
    Check("a new window opens on workspace 2", () => Tiled(e) && Window.Frame(e).Width == monitor.Work.Right - 20 && Hidden(a, b, c, d));
    Press(Win, '1');
    Check("SUPER+1 restores focus and pointer", () => Hidden(e) && Tiled(a, b, c, d) && Unmoved(dialog) && GetForegroundWindow() == y && Centered(y));
    Press(Win, Shift, '2');
    Check("SUPER+SHIFT+2 moves a window and follows it", () => Tiled(e, y) && Hidden(remaining) && GetForegroundWindow() == y && Centered(y));
    for (int i = 0; i < 15; i++) Press(Win, (ushort)('1' + i % 2)); // ends on 1
    Check("switching quickly ends in the right place", () => Hidden(e, y) && Tiled(remaining) && Unmoved(dialog));
    SetWindowPos(e, 0, 0, 0, 0, 0, SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    Check("a hidden window that shows itself is hidden again", () => Hidden(e, y) && Tiled(remaining));
    SetWindowPos(e, 0, 0, 0, 0, 0, SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
    Focus(e);
    Check("one that activates itself is followed to its workspace", () => Tiled(e, y) && Hidden(remaining) && GetForegroundWindow() == e);
    ShowWindowAsync(e, SW_HIDE); // like closing to the tray
    Check("a window that hides itself leaves the layout", () => Window.Frame(y).Width == monitor.Work.Right - 20);
    Press(Win, '1');
    Press(Win, '2');
    Check("and switching does not bring it back", () => Tiled(y) && Hidden(e));
    PostMessage(e, WM_CLOSE, 0, 0);

    Focus(y);
    Press(Win, Alt, 'S');
    Check("SUPER+ALT+S moves a window to the scratchpad", () => IsWindowVisible(y) && Window.Frame(y).X == 60 && Hidden(remaining));
    Press(Win, '1');
    Focus(x);
    Check("the scratchpad stays above the focused window", () => Tiled(remaining) && Above(x, y));
    Press(Win, 'S');
    Check("SUPER+S hides it", () => Hidden(y) && Tiled(remaining));
    Press(Win, 'S');
    Check("SUPER+S shows and focuses it", () => IsWindowVisible(y) && GetForegroundWindow() == y);
    Press(Win, Shift, '1');
    Check("SUPER+SHIFT+1 takes it out again", () => Tiled(a, b, c, d) && GetForegroundWindow() == y);
    Press(Win, 'S');
    Press(Win, 'S');
    Check("(empty scratchpad)", () => Tiled(a, b, c, d));

    // As in the drag check, remove the floating anchors so raising a tile cannot
    // restack it behind the hosted runner's console along with the dialog.
    ShowWindowAsync(dialog, SW_SHOWMINNOACTIVE);
    ShowWindowAsync(tool, SW_SHOWMINNOACTIVE);
    Check("float and tool clear the pointer path", () => IsIconic(dialog) && IsIconic(tool));
    var pointerTarget = remaining.Where(h => h != x).OrderBy(h => Window.Frame(h).Y).First();
    Focus(pointerTarget);
    Focus(y);
    var under = Window.Frame(pointerTarget);
    int hoverX = under.X < monitor.Work.Right - under.Right ? under.X + 32 : under.Right - 32;
    Mouse(hoverX, under.Y + 20, 0);
    Check("pointer is over the target tile", () => GetCursorPos(out var p) && GetAncestor(WindowFromPoint(p), GA_ROOT) == pointerTarget);
    Check("hover before close", () => GetForegroundWindow() == pointerTarget);
    Focus(x);
    Focus(y);
    Check("pointer stays over the target before close", () => GetCursorPos(out var p) && GetAncestor(WindowFromPoint(p), GA_ROOT) == pointerTarget);
    Press(Win, 'Q');
    Check("SUPER+Q focuses the tile under the stationary cursor", () => !IsWindow(y) && Tiled(remaining) && GetForegroundWindow() == pointerTarget);
    ShowWindowAsync(dialog, SW_SHOWNOACTIVATE);
    ShowWindowAsync(tool, SW_SHOWNOACTIVATE);
    Check("restore float and tool after close", () => Unmoved(dialog, tool));
    nint[] rest = remaining.Append(dialog).Append(tool).ToArray();

    void RememberFrames()
    {
        foreach (var hwnd in rest) before[hwnd] = Window.OuterRect(hwnd);
    }
    RememberFrames();
    Press(Ctrl, Alt, Shift, 'P');
    Check("Ctrl+Alt+Shift+P restores every window", () => Unmoved(rest));
    Press(Ctrl, Alt, Shift, 'P');
    Check("Ctrl+Alt+Shift+P again resumes tiling", () => Tiled(remaining));

    RememberFrames();
    Press(Ctrl, Alt, Shift, 'Q');
    Check("Ctrl+Alt+Shift+Q exits cleanly", () => hyprwin.HasExited && hyprwin.ExitCode == 0);
    Check("and the listener ends", () => listener.HasExited);
    Check("without errors in its log", () => LogErrors().Length == 0);
    Check("and restores every window", () => Unmoved(rest) && !rest.Any(IsLayered));

    // ---- Recovery
    hyprwin = Launch();
    Check("it starts again", () => Tiled(remaining));
    Focus(remaining[0]);
    Press(Win, Shift, '3');
    Check("(one window on workspace 3)", () => Tiled(remaining[0]) && Hidden(remaining[1..]));
    RememberFrames();
    Press(Ctrl, Alt, Shift, 'P');
    Check("pausing shows the windows of every workspace", () => Unmoved(rest));
    Press(Ctrl, Alt, Shift, 'P');
    Check("resuming keeps each window on its workspace", () => Tiled(remaining[0]) && Hidden(remaining[1..]));
    Configure("bar = {}");
    Check("(with a bar)", () => MonitorInfo().Work.Top == top + 30);
    var reserved = Window.ToRect(MonitorInfo().Work);
    var originalArea = Window.ToRect(monitor.Work);
    hyprwin.Kill();
    Check("killed manager exits", () => hyprwin.HasExited);
    using var recovery = Process.Start(new ProcessStartInfo(args[0], ["--restore"]) { UseShellExecute = false })!;
    Check("standalone repair exits cleanly", () => recovery.HasExited && recovery.ExitCode == 0);
    Check("repair brings back hidden windows", () => rest.All(IsWindowVisible) && !rest.Any(IsLayered));
    Check("crashed bar is gone", () => hyprwin.HasExited && FindWindowEx(0, 0, null, "HyprWin bar") == 0);
    Check("and the space of the bar is free again", () => Window.ToRect(MonitorInfo().Work) == originalArea);
    // A stale work area must not prevent any of the recovered clients moving.
    foreach (nint hwnd in rest)
    {
        var start = Window.OuterRect(hwnd);
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSIZE | SWP_ASYNCWINDOWPOS;
        SetWindowPos(hwnd, 0, start.X, top, 0, 0, flags);
        Check("recovered window can move into the former bar strip", () => Window.OuterRect(hwnd).Y == top);
        SetWindowPos(hwnd, 0, start.X, start.Y, 0, 0, flags);
        Check("and back", () => Window.OuterRect(hwnd) == start);
    }
    hyprwin = Launch();
    Check("and a restart puts them back on their workspaces", () => Tiled(remaining[0]) && Hidden(remaining[1..]));
    Check("restart reserves exactly one bar", () => (bar = FindWindowEx(0, 0, null, "HyprWin bar")) != 0
        && IsWindowVisible(bar) && Window.OuterRect(bar) == new Rect(0, top, monitor.Monitor.Right, 30)
        && Window.ToRect(MonitorInfo().Work) == reserved);
    Press(Ctrl, Alt, Shift, 'Q');
    Check("(quit)", () => hyprwin.HasExited && rest.All(IsWindowVisible) && !rest.Any(IsLayered));
    Check("work area fully restored after quit", () => Window.ToRect(MonitorInfo().Work) == originalArea);
    Check("(no errors in the log)", () => LogErrors().Length == 0);
}
finally
{
    if (!hyprwin.HasExited) hyprwin.Kill();
    SetCursorPos(initialCursor.X, initialCursor.Y);
}
Console.WriteLine(failures == 0 ? "All passed" : $"{failures} FAILED");
GC.KeepAlive(proc);
return failures;

// Each window gets its own thread, like windows of separate applications.
nint Open(string title, uint style, int at, uint exStyle = 0)
{
    var created = new TaskCompletionSource<nint>();
    new Thread(() =>
    {
        created.SetResult(CreateWindowEx(exStyle, "HyprWinSmoke", title, style | WS_VISIBLE, at, at, 500, 400, 0, 0, GetModuleHandle(0), 0));
        RunMessageLoop();
    })
    { IsBackground = true }.Start();
    return created.Task.Result;
}

void Check(string what, Func<bool> condition)
{
    var clock = Stopwatch.StartNew();
    bool ok;
    // It must become true and still be true a moment later.
    while (!(ok = condition() && Settled() && condition()) && clock.ElapsedMilliseconds < 8000) Thread.Sleep(50);
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what} ({clock.ElapsedMilliseconds} ms)");
    if (ok) return;
    failures++;
    DumpZOrder(); // Capture the failure before starting the screenshot process.
    if (failures == 1 && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted")
    {
        // Capture the first failing state while the test windows still exist.
        using var capture = Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-File", "tools/ci-screenshot.ps1"]));
        capture?.WaitForExit(5000);
    }
}

bool Settled() { Thread.Sleep(250); return true; }

void DumpZOrder()
{
    var order = ZOrder();
    var foreground = GetForegroundWindow();
    Console.WriteLine($"       Fixture Z-order (top first), foreground=0x{foreground:X}");
    for (int i = 0; i < order.Count; i++)
    {
        nint hwnd = order[i];
        if (!before.ContainsKey(hwnd)) continue; // Includes D and E when open.
        Console.WriteLine($"       z={i} {Window.Title(hwnd)} hwnd=0x{hwnd:X} owner=0x{GetWindow(hwnd, GW_OWNER):X} "
            + $"shown={Window.IsShown(hwnd)} topmost={(GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0} {Window.Frame(hwnd)}");
    }
    foreach (var tile in new[] { a, foreground }.Distinct())
    {
        int index = order.IndexOf(tile);
        if (index < 0 || tile == dialog || tile == tool || !before.ContainsKey(tile)) continue;
        string Relation(nint hwnd) => order.IndexOf(hwnd) switch
        {
            -1 => "absent",
            _ when !Window.IsShown(hwnd) => "hidden",
            int z => z < index ? "above" : "below",
        };
        Console.WriteLine($"       Relative to {Window.Title(tile)} (0x{tile:X}) — Dialog {Relation(dialog)}, Tool {Relation(tool)}");
    }
}

// Every different value that something has during an action and the animation it starts.
static HashSet<T> Watch<T>(Func<T> sample, Action action)
{
    var seen = new HashSet<T> { sample() };
    using var started = new ManualResetEventSlim();
    var watch = Task.Run(() =>
    {
        started.Set();
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 600; Thread.Sleep(2)) seen.Add(sample());
    });
    started.Wait();
    action();
    watch.Wait();
    return seen;
}

// Of the current and the previous run.
static string[] LogErrors()
{
    string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HyprWin", "hyprwin.log");
    var errors = new[] { log, log + ".old" }.Where(File.Exists).SelectMany(File.ReadLines).Where(line => line.Contains(" ERROR ")).ToArray();
    foreach (string error in errors) Console.WriteLine($"     {error}");
    return errors;
}

Process Msg(string request) =>
    Process.Start(new ProcessStartInfo(args[0], "msg " + request) { UseShellExecute = false, RedirectStandardOutput = true })!;

string Ask(string request)
{
    using var process = Msg(request);
    return process.StandardOutput.ReadToEnd().Trim();
}

static bool IsLayered(nint hwnd) => (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0;

static byte Alpha(nint hwnd) => IsLayered(hwnd) && GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out _) ? alpha : (byte)255;

static bool Hidden(params nint[] windows) => windows.All(w => IsWindow(w) && !IsWindowVisible(w));

bool Unmoved(params nint[] windows) => windows.All(w => IsWindowVisible(w) && Alpha(w) == 255 && Window.OuterRect(w) == before[w]);

// Inside the work area with the outer gap around them, and not overlapping.
bool Tiled(params nint[] windows)
{
    var frames = windows.Select(Window.Frame).ToList();
    var info = new MONITORINFO { Size = 40 };
    GetMonitorInfo(MonitorFromWindow(windows[0], MONITOR_DEFAULTTONEAREST), ref info);
    var area = Window.ToRect(info.Work);
    return windows.All(w => IsWindowVisible(w) && Alpha(w) == 255) && frames.All(f => f.X >= area.X + 10 && f.Y >= area.Y + 10 && f.Right <= area.Right - 10 && f.Bottom <= area.Bottom - 10)
        && frames.Min(f => f.X) == area.X + 10 && frames.Max(f => f.Right) == area.Right - 10
        && !frames.Where((f, i) => frames.Skip(i + 1).Any(g => f.X < g.Right && g.X < f.Right && f.Y < g.Bottom && g.Y < f.Bottom)).Any();
}

// The horizontal distance between side by side windows: the inner gap twice.
bool Gap(int inner, params nint[] tiled)
{
    var (left, right) = LeftAndRightNeighbours(tiled);
    return Window.Frame(right).X - Window.Frame(left).Right == 2 * inner;
}

(nint, nint) LeftAndRightNeighbours(params nint[] windows)
{
    foreach (nint w in windows)
        if (Geometry.Neighbor(Window.Frame(w), Direction.Right, windows.Where(o => o != w).Select(o => (o, Window.Frame(o)))) is { } right)
            return (w, right);
    throw new InvalidOperationException("no windows side by side");
}

void Focus(nint hwnd)
{
    bool TryFocus()
    {
        if (GetForegroundWindow() == hwnd) return true;
        SendKeys(0, ((ushort)0xE8, true)); // Windows only lets the process with the last input change the focus
        return SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd;
    }
    Check($"(focus {Window.Info(hwnd).Title})", TryFocus);
}

static bool Above(nint tile, params nint[] overlays)
{
    var order = ZOrder();
    int index = order.IndexOf(tile);
    if (index < 0 || !Window.IsShown(tile)) return false;
    foreach (var hwnd in overlays)
    {
        int z = order.IndexOf(hwnd);
        if (z < 0 || z >= index || !Window.IsShown(hwnd)) return false;
    }
    return true;
}

static List<nint> ZOrder()
{
    List<nint> order = [];
    EnumWindows((hwnd, _) => { order.Add(hwnd); return true; }, 0);
    return order;
}

static bool Centered(nint hwnd)
{
    var frame = Window.Frame(hwnd);
    return GetCursorPos(out var p) && (p.X, p.Y) == (frame.X + frame.Width / 2, frame.Y + frame.Height / 2);
}

static MONITORINFO MonitorInfo()
{
    var info = new MONITORINFO { Size = 40 };
    GetMonitorInfo(MonitorFromPoint(default, MONITOR_DEFAULTTONEAREST), ref info);
    return info;
}

static unsafe void Mouse(int x, int y, uint button, int wheel = 0)
{
    const uint Move = 1, Absolute = 0x8000;
    var monitor = MonitorInfo().Monitor;
    var input = new INPUT();
    input.U.Mouse = new MOUSEINPUT
    {
        Dx = (int)((x + 0.5) * 65536 / monitor.Right), Dy = (int)((y + 0.5) * 65536 / monitor.Bottom),
        Flags = Move | Absolute | button, MouseData = unchecked((uint)wheel),
    };
    SendInput(1, &input, sizeof(INPUT));
    Thread.Sleep(30);
}

static void Drag(int x1, int y1, int x2, int y2)
{
    const uint Down = 2, Up = 4;
    Mouse(x1, y1, 0);
    Mouse(x1, y1, Down);
    for (int i = 1; i <= 10; i++) Mouse(x1 + (x2 - x1) * i / 10, y1 + (y2 - y1) * i / 10, 0);
    Mouse(x2, y2, Up);
}

void ModDrag(int x1, int y1, int x2, int y2, bool resize, bool mouseFirst = false)
{
    Mouse(x1, y1, 0);
    SendKeys(0, (Win, false));
    try
    {
        Mouse(x1, y1, resize ? 8u : 2u);
        for (int i = 1; i <= 8; i++) Mouse(x1 + (x2 - x1) * i / 8, y1 + (y2 - y1) * i / 8, 0);
    }
    finally
    {
        if (mouseFirst) Mouse(x2, y2, resize ? 16u : 4u);
        SendKeys(0, (Win, true));
        if (!mouseFirst) Mouse(x2, y2, resize ? 16u : 4u);
    }
    bool start = false;
    for (int i = 0; i < 20; i++)
    {
        Thread.Sleep(20);
        start |= Window.Info(GetForegroundWindow()).Process is "StartMenuExperienceHost.exe" or "ShellExperienceHost.exe";
    }
    Check($"no Start or stuck keys after drag (resize={resize}, mouseFirst={mouseFirst})",
        () => !start && GetAsyncKeyState(Win) >= 0 && GetAsyncKeyState(Ctrl) >= 0);
}

static void Press(params ushort[] keys)
{
    foreach (ushort k in keys) { SendKeys(0, (k, false)); Thread.Sleep(20); }
    foreach (ushort k in keys.Reverse()) { SendKeys(0, (k, true)); Thread.Sleep(20); }
}
