using HyprWin.Core;
using static HyprWin.Win32.Native;

namespace HyprWin.WindowManagement;

/// <summary>A group occupies one slot. Only Active is in the layout, all members stay on the workspace.</summary>
internal sealed class WindowGroup(ManagedWindow active, IEnumerable<ManagedWindow> members)
{
    public List<ManagedWindow> Members { get; } = [.. members];
    public ManagedWindow Active { get; set; } = active;

    public ManagedWindow Step(int offset) => Members[(Members.IndexOf(Active) + Members.Count + offset) % Members.Count];

    public long[] Handles() => Members.Select(w => (long)w.Hwnd).ToArray();
}

internal sealed partial class WindowManager
{
    private bool _tabsChanged;

    private bool CanGroup(ManagedWindow w) => w is { Tiled: true, OnScreen: true, Fullscreen: false, Sticky: false }
        && !IsFullscreen(w) && !IsZoomed(w.Hwnd) && IsWindowEnabled(w.Hwnd);

    private bool JoinGroup(ManagedWindow w, string direction)
    {
        if (!CanGroup(w)) return false;
        var space = w.Workspace;
        var order = space.Layout.Windows.ToList();
        var candidates = order.Select(h => _windows[h]).Where(other => other != w && CanGroup(other)).ToList();
        ManagedWindow? neighbor;
        if (Enum.TryParse<Direction>(direction, true, out var side))
        {
            var handle = Geometry.Neighbor(w.Place, side, candidates.Select(o => (o.Hwnd, o.Place)));
            neighbor = candidates.Find(o => o.Hwnd == handle);
        }
        else neighbor = candidates.Find(o => order.IndexOf(o.Hwnd) > order.IndexOf(w.Hwnd)) ?? candidates.FirstOrDefault();
        if (neighbor is null) return false;

        Untile(w);
        var group = neighbor.Group ??= new WindowGroup(neighbor, [neighbor]);
        w.Group = group;
        group.Members.Insert(group.Members.IndexOf(neighbor) + 1, w);
        SelectTab(w);
        return true;
    }

    private void SelectTab(ManagedWindow w)
    {
        if (w.Group is not { } group || group.Active == w) return;
        var old = group.Active;
        if (old.Fullscreen && old.OnScreen) ToggleFullscreen(old);
        w.Workspace.Layout.ReplaceWindow(old.Hwnd, w.Hwnd);
        old.Tiled = false;
        w.Tiled = true;
        w.Corrections = 0;
        group.Active = w;
        w.Workspace.LastFocused = w.Hwnd;
        _dirty.Add(w.Workspace);
        _tabsChanged = true;
    }

    // Remove just this member, preserving the slot even if its previous owner has been destroyed.
    private void DetachTab(ManagedWindow w)
    {
        if (w.Group is not { } group) return;
        if (group.Active == w) SelectTab(group.Step(1));
        group.Members.Remove(w);
        w.Group = null;
        if (group.Members.Count == 1) group.Active.Group = null;
        _tabsChanged = true;
    }

    private bool GroupCommand(ManagedWindow w, string command, string arg)
    {
        if (command == "groupwindow" || (command == "togglegroup" && w.Group is null))
        {
            if (!JoinGroup(w, arg)) return false;
        }
        else if (w.Group is not { } group || !CanGroup(w)) return false;
        else if (command == "changegroupactive")
        {
            var next = group.Step(arg.Equals("prev", StringComparison.OrdinalIgnoreCase) ? -1 : 1);
            if (!IsWindowEnabled(next.Hwnd)) return false;
            SelectTab(next);
        }
        else
        {
            DetachTab(w);
            Tile(w, group.Active.Hwnd);
            w.Workspace.LastFocused = w.Hwnd;
        }
        ShowAndHide(w.Workspace);
        return true;
    }

    private Session.SavedGroup[] CaptureGroups(Workspace space) =>
        space.Layout.Windows.Select(h => _windows[h].Group).OfType<WindowGroup>()
            .Select(g => new Session.SavedGroup(g.Active.Hwnd, g.Handles())).ToArray();

    private void RestoreGroups(Workspace space, Session.SavedGroup[] groups)
    {
        foreach (var saved in groups)
        {
            if (saved?.Members is not { Length: >= 2 } ids || ids.Length > space.Windows.Count
                || ids.Distinct().Count() != ids.Length || !ids.Contains(saved.Active)) continue;
            if (!ids.All(id => _windows.TryGetValue((nint)id, out var w) && w.Workspace == space && w.Group is null
                && w.Tiled && w.Shown && !w.Sticky && IsWindowEnabled(w.Hwnd) && !IsFullscreen(w)
                && _session.Windows.Any(e => e.Hwnd == id && e.Workspace == space.Name && IsSameWindow(e, w.Hwnd)))) continue;
            var active = _windows[(nint)saved.Active];
            var group = new WindowGroup(active, ids.Select(id => _windows[(nint)id]));
            foreach (var tab in group.Members)
            {
                if (tab != active) Untile(tab);
                tab.Group = group;
            }
        }
    }
}
