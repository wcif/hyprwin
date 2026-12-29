using HyprWin.Core;
using HyprWin.Core.Layouts;
using HyprWin.Logging;
using HyprWin.Win32;

namespace HyprWin.WindowManagement;

/// <summary>Something that happened, for scripts, the config and the bar.</summary>
internal sealed record ManagerEvent(string Name, WindowInfo? Window = null, string? Workspace = null, long? Hwnd = null);

internal sealed record BarItem(string Name, bool Active, long Hwnd = 0);

/// <summary>What the bar on one monitor shows.</summary>
internal sealed record OutputState(string Device, (Rect Bounds, double Scale, double ExtraScale) Place, bool Fullscreen, string Title, string Layout, IReadOnlyList<BarItem> Workspaces, IReadOnlyList<BarItem> Tabs)
{
    public bool Equals(OutputState? other) =>
        other is not null && (Device, Place, Fullscreen, Title, Layout) == (other.Device, other.Place, other.Fullscreen, other.Title, other.Layout)
        && Workspaces.SequenceEqual(other.Workspaces) && Tabs.SequenceEqual(other.Tabs);

    public override int GetHashCode() => HashCode.Combine(Device, Title);
}

/// <summary>What other parts of the program can see of the window manager.</summary>
internal sealed partial class WindowManager
{
    private readonly Dictionary<string, string> _wallpapers = []; // applied, by monitor device; "" is all of them

    /// <summary>Raised after everything that may have changed <see cref="OutputStates"/>.</summary>
    public event Action? Changed;

    /// <summary>The monitors that have a bar. None while paused.</summary>
    public List<OutputState> OutputStates() => Running ? _spaces.Ordered.Where(o => _spaces.RuleFor(o).Bar).Select(StateOf).ToList() : [];

    public OutputState? FocusedOutput() => Running ? StateOf(_spaces.Focused) : null;

    private OutputState StateOf(Output o)
    {
        var window = _windows.GetValueOrDefault(o.Active.LastFocused);
        if (window is not { OnScreen: true }) window = null;
        return new OutputState(o.Device, (o.Bounds, o.Scale, _spaces.RuleFor(o).Scale),
            window is not null && (window.Fullscreen || IsFullscreen(window)), window?.Title ?? "", o.Active.LayoutType.ToString().ToLowerInvariant(),
            _spaces.All.Where(w => w.Output == o && !w.IsSpecial && (w.Visible || w.Windows.Count > 0))
                .OrderBy(w => int.Parse(w.Name)).Select(w => new BarItem(w.Name, w.Visible)).ToList(),
            window?.Group?.Members.Select(w => new BarItem(string.IsNullOrWhiteSpace(w.Title) ? w.Info.Process : w.Title,
                window == w, w.Hwnd)).ToList() ?? []);
    }

    /// <summary>Answers "windows", "activewindow", "workspaces" and "monitors". Null for anything else.</summary>
    public object? Query(string what) => what switch
    {
        "windows" => _windows.Values.Select(Describe).ToList(),
        "activewindow" => _windows.GetValueOrDefault(Native.GetForegroundWindow()) is { } w ? Describe(w) : new { },
        "workspaces" => _spaces.All.Where(w => w.Visible || w.Windows.Count > 0)
            .OrderBy(w => w.IsSpecial ? 100 : int.Parse(w.Name))
            .Select(w => new
            {
                w.Name, w.Visible, Focused = !w.IsSpecial && w == _spaces.Focused.Active, Monitor = w.Output?.Device,
                Layout = w.LayoutType.ToString().ToLowerInvariant(), Windows = w.Windows.Count,
                Preselect = (w.Layout as DwindleLayout)?.Preselect?.ToString().ToLowerInvariant(),
            }).ToList(),
        "monitors" => _spaces.Ordered.Select((o, i) => new
        {
            Number = i + 1, o.Device, o.Bounds.X, o.Bounds.Y, o.Bounds.Width, o.Bounds.Height, o.Scale,
            Workspace = o.Active.Name, Focused = o == _spaces.Focused, Previous = o.Previous?.Name,
            o.WorkArea,
        }).ToList(),
        _ => null,
    };

    private static object Describe(ManagedWindow w)
    {
        var place = w.Place;
        return new
        {
            Hwnd = (long)w.Hwnd, w.Info.Process, w.Info.Class, w.Title, Workspace = w.Workspace.Name, w.Floating, w.Fullscreen,
            Pinned = w.Pin is not null, Pseudo = w.PseudoSize is not null, w.Sticky,
            w.Effects.Passthrough, Group = w.Group?.Handles(), GroupActive = (long?)w.Group?.Active.Hwnd,
            Visible = w.OnScreen, Minimized = Native.IsIconic(w.Hwnd), Focused = w.Hwnd == Native.GetForegroundWindow(),
            place.X, place.Y, place.Width, place.Height,
        };
    }

    /// <summary>Sets the wallpapers of the config that are not in place yet.</summary>
    private void UpdateWallpapers()
    {
        SetWallpaper("", _config.Wallpaper, null);
        foreach (var output in _spaces.Outputs) SetWallpaper(output.Device, _spaces.RuleFor(output).Wallpaper, output.Bounds);

        void SetWallpaper(string device, string? file, Rect? bounds)
        {
            if (file is null || _wallpapers.GetValueOrDefault(device) == file) return;
            _wallpapers[device] = file;
            if (device == "") foreach (string other in _wallpapers.Keys.Where(k => k != "").ToList()) _wallpapers.Remove(other); // it replaces those
            SetWallpaperAsync(file, bounds);
        }
    }

    private Task _wallpaperTask = Task.CompletedTask; // one after the other, because their order matters

    private void SetWallpaperAsync(string file, Rect? bounds) => _wallpaperTask = _wallpaperTask.ContinueWith(_ =>
    {
        try
        {
            Wallpaper.Set(file, bounds);
        }
        catch (Exception e)
        {
            Log.Warn($"Cannot set the wallpaper {file}: {e.Message}");
        }
    });
}
