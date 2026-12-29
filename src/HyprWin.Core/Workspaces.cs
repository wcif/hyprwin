using HyprWin.Core.Layouts;

namespace HyprWin.Core;

/// <summary>A monitor. It always shows one numbered workspace.</summary>
public sealed class Output(string device, string? id = null)
{
    /// <summary>GDI display name for rules and IPC. The monitor interface ID survives remapping.</summary>
    public string Device { get; set; } = device;
    public string Id { get; } = id ?? device;
    public Rect Bounds { get; set; }
    public Rect WorkArea { get; set; }
    public double Scale { get; set; } = 1;
    public Workspace? Previous { get; internal set; }
    public Workspace Active { get; internal set; } = null!; // set by Workspaces.Add
}

public sealed class Workspace(string name, ILayout layout, LayoutType layoutType)
{
    public const string SpecialName = "special";

    public string Name { get; } = name;

    /// <summary>The scratchpad: shown on top of the numbered workspace.</summary>
    public bool IsSpecial => Name == SpecialName;

    /// <summary>The tiled windows. <see cref="Windows"/> also has the floating and minimized ones.</summary>
    public ILayout Layout { get; internal set; } = layout;
    public LayoutType LayoutType { get; internal set; } = layoutType;
    public HashSet<nint> Windows { get; } = [];
    public HashSet<nint> Suspended { get; } = [];

    public void Suspend(nint window, bool suspended)
    {
        if (suspended) Suspended.Add(window);
        else Suspended.Remove(window);
        Layout.Suspend(window, suspended);
    }

    public nint LastFocused { get; set; }

    /// <summary>Where it is, or was last, shown.</summary>
    public Output? Output { get; internal set; }
    public bool Visible { get; internal set; }

    /// <summary>The unplugged monitor it came from, and whether it was showing there.</summary>
    public (string Device, bool Active)? Home { get; set; }

    public static bool IsName(string name) => name == SpecialName || (int.TryParse(name, out int n) && n is >= 1 and <= 99 && name == n.ToString());
}

/// <summary>Which workspace is on which monitor. Like Hyprland: they are shared, and one is on at most one monitor.</summary>
public sealed class Workspaces(Config config)
{
    private readonly Dictionary<string, Workspace> _all = [];
    private readonly List<Output> _outputs = [];

    public IReadOnlyList<Output> Outputs => _outputs;
    public IEnumerable<Workspace> All => _all.Values;
    public Workspace Special => this[Workspace.SpecialName];

    /// <summary>The monitor that commands without a window act on.</summary>
    public Output Focused { get; set; } = null!; // set by Add

    /// <summary>From left to right. This gives them their numbers, starting at 1.</summary>
    public IEnumerable<Output> Ordered => _outputs.OrderBy(o => o.Bounds.X).ThenBy(o => o.Bounds.Y);

    private bool IsNamed(Output output, string name) =>
        int.TryParse(name, out int number) ? number > 0 && Ordered.ElementAtOrDefault(number - 1) == output
            : output.Device.Equals(name, StringComparison.OrdinalIgnoreCase)
                || output.Device.Equals(@"\\.\" + name, StringComparison.OrdinalIgnoreCase);

    public MonitorRule RuleFor(Output output) => config.MonitorRules.LastOrDefault(r => IsNamed(output, r.Key)).Value ?? new MonitorRule();

    /// <summary>The monitor that a workspace is bound to by its rule, if it has one and it is plugged in.</summary>
    private Output? Bound(string workspace) =>
        config.WorkspaceRules.GetValueOrDefault(workspace)?.Monitor is { } name ? _outputs.Find(o => IsNamed(o, name)) : null;

    public Workspace this[string name]
    {
        get
        {
            if (_all.TryGetValue(name, out var workspace)) return workspace;
            var type = config.LayoutFor(name);
            return _all[name] = new Workspace(name, config.CreateLayout(type), type);
        }
    }

    public Output? ResolveOutput(string selector, Output? from = null)
    {
        if (Enum.GetNames<Direction>().Contains(selector, StringComparer.OrdinalIgnoreCase))
        {
            from ??= Focused;
            var direction = Enum.Parse<Direction>(selector, true);
            var candidates = _outputs.Select((o, i) => ((nint)i, o.Bounds)).Where(c => _outputs[(int)c.Item1] != from);
            return Geometry.Neighbor(from.Bounds, direction, candidates) is { } index ? _outputs[(int)index] : null;
        }
        return _outputs.Find(o => IsNamed(o, selector));
    }

    public void SwapActive(Output other)
    {
        if (other == Focused || !_outputs.Contains(other)) return;
        var first = Focused.Active;
        var second = other.Active;
        (Focused.Active, other.Active) = (second, first);
        first.Output = other;
        second.Output = Focused;
        first.Home = second.Home = null;
    }

    /// <summary>Explicit names, history and relative workspace selectors.</summary>
    public Workspace Find(string arg)
    {
        if (arg == "previous")
            return Focused.Previous is { Visible: false } back && back.Output == Focused ? back : Focused.Active;
        if (arg == "empty")
        {
            for (int n = 1; n <= 99; n++)
            {
                string name = n.ToString();
                if (_all.GetValueOrDefault(name) is not { Visible: true } and not { Windows.Count: > 0 }
                    && (Bound(name) is not { } bound || bound == Focused)) return this[name];
            }
            return Focused.Active;
        }
        if (arg is "nextoccupied" or "prevoccupied")
        {
            var choices = All.Where(w => !w.IsSpecial && w.Windows.Count > 0 && w != Focused.Active);
            int sign = arg == "nextoccupied" ? 1 : -1;
            int here = int.Parse(Focused.Active.Name);
            return choices.MinBy(w => (sign * (int.Parse(w.Name) - here) + 99) % 99) ?? Focused.Active;
        }
        if (arg is not ("next" or "prev")) return this[arg];
        return FindRelative(arg == "next" ? -1 : 1);
    }

    /// <summary>Positive wheel deltas go back. A multi-notch event needs just one workspace transition.</summary>
    public Workspace FindRelative(int wheelSteps)
    {
        int current = int.Parse(Focused.Active.Name) - 1, count = Math.Max(config.Workspaces, current + 1);
        return this[((current - wheelSteps % count + count) % count + 1).ToString()];
    }

    /// <summary>Makes a workspace visible: on its own monitor if it has windows, else on the focused one.</summary>
    public void Show(Workspace workspace)
    {
        if (workspace.IsSpecial)
        {
            workspace.Output = Focused;
            workspace.Visible = true;
            return;
        }
        if (!workspace.Visible)
        {
            if (workspace.Windows.Count == 0) (workspace.Output, workspace.Home) = (null, null);
            Activate(workspace, workspace.Output ?? Bound(workspace.Name) ?? Focused);
        }
        Focused = workspace.Output!;
    }

    public void HideSpecial() => Special.Visible = false;

    public void Assign(nint window, Workspace workspace)
    {
        foreach (var other in _all.Values)
            if (other != workspace && other.Windows.Remove(window) && other.LastFocused == window) other.LastFocused = 0;
        workspace.Windows.Add(window);
    }

    /// <param name="preferred">The workspaces to show on them, in the same order, unless another monitor has them.</param>
    public void Add(IReadOnlyList<Output> outputs, IReadOnlyList<string>? preferred = null)
    {
        _outputs.AddRange(outputs); // all of them first, because their numbers depend on each other
        Focused ??= outputs[0];
        // A new monitor must not consume a saved workspace before its previous monitor is assigned.
        foreach (int i in Enumerable.Range(0, outputs.Count).OrderByDescending(i =>
            preferred?.ElementAtOrDefault(i) is { } name && name != Workspace.SpecialName && Workspace.IsName(name)))
            FillNew(outputs[i], preferred?.ElementAtOrDefault(i));
    }

    private void FillNew(Output output, string? preferred)
    {
        var returning = _all.Values.Where(w => w.Home?.Device == output.Id).OrderByDescending(w => w.Home!.Value.Active).ToList();
        foreach (var displaced in returning.Where(w => w.Visible))
        {
            var survivor = displaced.Output!;
            var replacement = survivor.Previous is { Visible: false } previous && previous.Output == survivor && !returning.Contains(previous)
                ? previous : Enumerable.Range(1, 99).Select(n => this[n.ToString()])
                    .First(w => !w.Visible && !returning.Contains(w) && (w.Output == survivor || w.Windows.Count == 0));
            Activate(replacement, survivor);
            if (Focused == survivor) Focused = output;
        }
        foreach (var workspace in returning) (workspace.Output, workspace.Home) = (output, null);

        var active = preferred is not null && Workspace.IsName(preferred) && preferred != Workspace.SpecialName && !this[preferred].Visible ? this[preferred] : returning.FirstOrDefault();
        active ??= config.WorkspaceRules.Keys.Where(name => name != Workspace.SpecialName && Bound(name) == output)
            .OrderBy(int.Parse).Select(name => this[name]).FirstOrDefault(w => !w.Visible);
        for (int n = 1; active is null && n <= 99; n++)
            if (this[n.ToString()] is { Visible: false, Windows.Count: 0 } free && Bound(free.Name) is null) active = free;
        // All numbers may be assigned by rules or occupied. Keep the new screen usable in either case.
        active ??= Enumerable.Range(1, 99).Select(n => this[n.ToString()]).First(w => !w.Visible);
        Activate(active, output);
    }

    /// <summary>The workspaces of an unplugged monitor move to another one and return when it does.</summary>
    public void Remove(Output output)
    {
        if (_outputs.Count == 1) return;
        _outputs.Remove(output);
        if (Focused == output) Focused = _outputs[0];
        foreach (var workspace in _all.Values.Where(w => w.Output == output))
        {
            workspace.Output = _outputs[0];
            if (workspace.IsSpecial) continue;
            if (workspace.Windows.Count > 0) workspace.Home ??= (output.Id, workspace.Visible);
            workspace.Visible = false;
        }
    }

    public void RestoreOutput(Workspace workspace, string device)
    {
        if (!workspace.Visible && !workspace.IsSpecial)
            workspace.Output = Bound(workspace.Name) ?? _outputs.Find(o => o.Id == device) ?? _outputs.Find(o => o.Device == device);
    }

    public void SetLayout(Workspace workspace, LayoutType type)
    {
        var layout = config.CreateLayout(type);
        nint last = 0;
        foreach (nint window in workspace.Layout.Windows.ToList())
        {
            layout.Add(window, last);
            layout.Suspend(window, workspace.Suspended.Contains(window));
            last = window;
        }
        (workspace.Layout, workspace.LayoutType) = (layout, type);
    }

    public bool RestoreLayout(Workspace workspace, LayoutState state)
    {
        if (state.Restore(config, workspace.Layout.Windows) is not { } layout) return false;
        foreach (var hwnd in workspace.Suspended) layout.Suspend(hwnd, true);
        (workspace.Layout, workspace.LayoutType) = (layout, state.Type);
        return true;
    }

    /// <summary>Rebuilds only layouts whose settings changed, because that resets their split ratios.</summary>
    public void ApplyConfig(Config changed)
    {
        var old = config;
        config = changed;
        foreach (var workspace in _all.Values)
        {
            var desired = config.LayoutFor(workspace.Name);
            if (old.LayoutFor(workspace.Name) != desired) SetLayout(workspace, desired);
            else if (workspace.LayoutType == LayoutType.Master
                ? (old.MasterRatio, old.MasterCount) != (config.MasterRatio, config.MasterCount)
                : workspace.LayoutType == LayoutType.Dwindle && (old.SplitDirection, old.PreserveSplit) != (config.SplitDirection, config.PreserveSplit))
                SetLayout(workspace, workspace.LayoutType);
        }
    }

    private static void Activate(Workspace workspace, Output output)
    {
        if (output.Active is { } previous)
        {
            output.Previous = previous;
            previous.Visible = false;
        }
        (output.Active, workspace.Output, workspace.Visible) = (workspace, output, true);
    }
}
