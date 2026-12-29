using System.Diagnostics;
using System.Text.Json;
using HyprWin.Core;
using HyprWin.Core.Layouts;
using HyprWin.Logging;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.WindowManagement;

/// <summary>
/// Which window is on which workspace, on disk. It is written before any window is hidden, so that windows can
/// always be found again after a crash. It also keeps windows on their workspace over a pause or restart.
/// </summary>
internal sealed record Session(IReadOnlyList<string> Visible, IReadOnlyList<Session.Entry> Windows)
{
    public sealed record SavedGroup(long Active, long[] Members);
    public sealed record SavedLayout(LayoutType Default, LayoutState State, long Focus, string? Device, SavedGroup[]? Groups = null, string? Home = null, bool WasActive = false);
    public Dictionary<string, SavedLayout>? Layouts { get; init; }
    public Dictionary<string, string>? Displays { get; init; }

    public sealed record Entry(long Hwnd, uint Pid, string Workspace, bool Floating, bool Hidden, bool Layered,
        bool Pinned = false, Rect? PseudoSize = null, string? Class = null, bool RestoreAlpha = false)
    {
        public bool Pending => Hidden || Layered || RestoreAlpha;

        public Entry Observed()
        {
            nint hwnd = (nint)Hwnd;
            if (!Matches(hwnd)) return this;
            return this with
            {
                Hidden = Hidden && !IsWindowVisible(hwnd),
                RestoreAlpha = RestoreAlpha && Win32.Layered.SimpleAlpha(hwnd, 0),
                Layered = Layered && (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0
            };
        }

        public bool Matches(nint hwnd) => hwnd == Hwnd && GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == Pid
            && (Class is null || Class == Window.ClassName(hwnd));
    }

    // WINDOWPLACEMENT uses workspace coordinates. Never mix them with monitor or frame rectangles.
    public sealed record Placement(int Left, int Top, int Right, int Bottom, bool Maximized)
    {
        public static Placement? From(WINDOWPLACEMENT? placement) => placement is { NormalPosition: var r } p
            ? new(r.Left, r.Top, r.Right, r.Bottom, p.ShowCmd == SW_SHOWMAXIMIZED) : null;

        public unsafe bool Applied(nint hwnd)
        {
            var p = new WINDOWPLACEMENT { Length = (uint)sizeof(WINDOWPLACEMENT) };
            if (!GetWindowPlacement(hwnd, ref p)) return false;
            var r = p.NormalPosition;
            return (r.Left, r.Top, r.Right, r.Bottom) == (Left, Top, Right, Bottom)
                && (IsIconic(hwnd) || !IsWindowVisible(hwnd) || IsZoomed(hwnd) == Maximized);
        }
    }

    internal static readonly string FilePath = Path.Combine(Path.GetDirectoryName(Log.FilePath)!, "session.json");

    public static Session Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Session>(File.ReadAllText(path)) is { Visible: not null, Windows: not null } session)
                return session with
                {
                    Visible = session.Visible.Where(n => Workspace.IsName(n) && n != Workspace.SpecialName).ToList(),
                    Windows = session.Windows.Where(w => w is { Hwnd: not 0, Pid: > 0 }).ToList()
                };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"Cannot read {path}: {e.Message}");
        }
        return new([], []);
    }

    public bool Save(string path)
    {
        try
        {
            // Never leaves a half-written file behind.
            File.WriteAllText(path + ".new", JsonSerializer.Serialize(this));
            File.Move(path + ".new", path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Cannot write {path}", e);
            return false;
        }
    }

    /// <summary>Shows the windows that a HyprWin that did not exit normally left hidden or translucent.</summary>
    public static int Recover(string? path = null)
    {
        path ??= FilePath;
        var session = Load(path);
        var windows = session.Windows.ToArray();
        int count = 0;
        for (int i = 0; i < windows.Length; i++)
        {
            var w = windows[i];
            nint hwnd = (nint)w.Hwnd;
            if (!w.Pending || !w.Matches(hwnd)) continue;
            var pending = w.Observed();
            if (pending.RestoreAlpha)
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            if (pending.Layered)
            {
                // Restoring alpha is immediate. Removing the style can block in the client.
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
                _ = Task.Run(() =>
                {
                    if (pending.Matches(hwnd)) Win32.Layered.Remove(hwnd);
                });
            }
            if (pending.Hidden)
                ShowWindowAsync(hwnd, SW_SHOWNA);
            windows[i] = pending.Observed();
            if (windows[i] != w) count++;
        }
        if (count > 0) (session with { Windows = windows }).Save(path);
        return count;
    }

    // Only the standalone repair process can wait. Give queued requests a bounded
    // opportunity to complete before this process and its background workers exit.
    public static int Repair()
    {
        var before = Load(FilePath);
        Recover();
        var watch = Stopwatch.StartNew();
        Session observed;
        do
        {
            var windows = before.Windows.Select(e => e.Observed()).ToArray();
            observed = before with { Windows = windows };
            if (!windows.Any(e => e.Pending && e.Matches((nint)e.Hwnd))) break;
            Thread.Sleep(25);
        } while (watch.ElapsedMilliseconds < 1500);
        if (before.Windows.SequenceEqual(observed.Windows)) return 0;
        observed.Save(FilePath);
        return before.Windows.Zip(observed.Windows).Count(pair => pair.First.Pending && !pair.Second.Pending);
    }
}
