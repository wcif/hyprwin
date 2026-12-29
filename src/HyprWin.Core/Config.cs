using HyprWin.Core.Layouts;

namespace HyprWin.Core;

[Flags]
public enum Modifiers { None = 0, Super = 1, Alt = 2, Ctrl = 4, Shift = 8 }

public enum LayoutType { Dwindle, Master, Columns, Rows, Grid, Monocle }
public enum AnimationBackend { Window, Ghost }

/// <summary>Where dwindle puts a new window. Auto: across the longer side.</summary>
public enum SplitDirection { Auto, Right, Down }

/// <summary>A key chord and what it does: a command, or a Lua function. <paramref name="Key"/> is a Win32 virtual-key code.</summary>
public sealed record Keybind(Modifiers Mods, int Key, string Command, string Arg = "", Action? Callback = null);

/// <summary>
/// One thing to do with matching windows; the other effects are null or false. A null process, class or title matches everything.
/// </summary>
public sealed record WindowRule(WindowKind? Kind, string? Process = null, string? Class = null, string? Title = null,
    string? Workspace = null, double? Opacity = null, bool NoAnimation = false, bool NoBorder = false,
    bool NoHover = false, bool Passthrough = false, bool Pin = false, bool Pseudo = false)
{
    public bool Matches(WindowInfo w) =>
        (Process is null || Process.Equals(w.Process, StringComparison.OrdinalIgnoreCase))
        && (Class is null || Class.Equals(w.Class, StringComparison.OrdinalIgnoreCase))
        && (Title is null || w.Title.Contains(Title, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What one workspace does differently.</summary>
/// <param name="Monitor">Where it opens, see <see cref="Config.MonitorRules"/> for the names.</param>
public sealed record WorkspaceRule(LayoutType? Layout = null, int? GapsIn = null, int? GapsOut = null, string? Monitor = null);

/// <summary>What one monitor does differently. Settings of a workspace come before those of its monitor.</summary>
/// <param name="Scale">Multiplies gaps, borders and the bar, on top of the DPI scale.</param>
public sealed record MonitorRule(int? GapsIn = null, int? GapsOut = null, double Scale = 1, string? Wallpaper = null, bool Bar = true);

/// <summary>All settings, with their defaults. <see cref="LuaConfig"/> fills this in from init.lua.</summary>
public sealed record Config
{
    // Sizes are at 100% scaling; they are multiplied by each monitor's DPI scale.
    public int GapsIn { get; init; } = 5;
    public int GapsOut { get; init; } = 10;
    public int BorderSize { get; init; } = 2;

    /// <summary>Drop gaps and border when a monitor shows a single tiled window.</summary>
    public bool SmartGaps { get; init; }

    public LayoutType Layout { get; init; } = LayoutType.Dwindle;
    public SplitDirection SplitDirection { get; init; }
    public bool PreserveSplit { get; init; }
    public double MasterRatio { get; init; } = 0.55;
    public int MasterCount { get; init; } = 1;

    public Modifiers ModKey { get; init; } = Modifiers.Super;
    public bool DefaultBinds { get; init; } = true;
    public bool MouseBinds { get; init; } = true;
    public bool MouseWheelWorkspaces { get; init; } = true;
    public bool DragSplit { get; init; } = true;
    public bool DropPreview { get; init; } = true;
    public int SnapDistance { get; init; } = 10;
    public int DragThreshold { get; init; } = 4;

    public bool FocusFollowsMouse { get; init; } = true;

    /// <summary>Move the mouse along when the focus is moved with the keyboard.</summary>
    public bool CursorWarping { get; init; } = true;
    public bool BypassSizeLimits { get; init; }
    public bool FloatOnMinimumSize { get; init; }

    public Gradient ActiveBorder { get; init; } = new(45, 0x89b4fa);
    public Gradient InactiveBorder { get; init; } = new(45, 0x45475a);

    public double ActiveOpacity { get; init; } = 1;
    public double InactiveOpacity { get; init; } = 1;

    /// <summary>Blur what is behind translucent windows.</summary>
    public bool Blur { get; init; }

    /// <summary>Corner radius. Null leaves it to Windows and the app. Windows only has a few sizes, see WindowManager.CornerRadius.</summary>
    public int? Rounding { get; init; }

    /// <summary>Null follows the "Animation effects" switch in the Windows settings.</summary>
    public bool? Animations { get; init; }
    public AnimationBackend AnimationBackend { get; init; } = AnimationBackend.Window;
    public double AnimationSpeed { get; init; } = 1;

    public static readonly IReadOnlyDictionary<string, Curve> DefaultCurves = new Dictionary<string, Curve>
    {
        ["linear"] = new(0, 0, 1, 1),
        ["easeOutQuint"] = new(0.23, 1, 0.32, 1),
        ["easeInOutCubic"] = new(0.65, 0.05, 0.36, 1),
        ["almostLinear"] = new(0.5, 0.5, 0.75, 1),
        ["quick"] = new(0.15, 0, 0.1, 1),
    };

    public IReadOnlyDictionary<string, Animation> AnimationRules { get; init; } = DefaultAnimations;

    public static readonly IReadOnlyDictionary<string, Animation> DefaultAnimations = new Dictionary<string, Animation>
    {
        ["open"] = new(true, 300, DefaultCurves["easeOutQuint"], StartScale: 0.87, Spring: true, Critical: true),
        ["windows"] = new(true, 300, DefaultCurves["easeOutQuint"], Spring: true, Critical: true),
        ["fade"] = new(true, 150, DefaultCurves["almostLinear"]),          // opening, and opacity when the focus changes
        ["workspaces"] = new(true, 300, DefaultCurves["almostLinear"], Slide: true),
        ["border"] = new(true, 539, DefaultCurves["easeOutQuint"]),        // colour when the focus changes
        ["borderangle"] = new(false, 5000, DefaultCurves["linear"]),       // turns the gradient forever
    };

    /// <summary>How many workspaces have shortcuts and take part in "next" and "prev". Others exist once they are used.</summary>
    public int Workspaces { get; init; } = 10;
    public IReadOnlyDictionary<string, WorkspaceRule> WorkspaceRules { get; init; } = new Dictionary<string, WorkspaceRule>();

    /// <summary>By number, counted from the left, or by Windows' name for it, such as DISPLAY1.</summary>
    public IReadOnlyDictionary<string, MonitorRule> MonitorRules { get; init; } = new Dictionary<string, MonitorRule>();

    public BarConfig Bar { get; init; } = new() { Enabled = false };

    public bool TrayIcon { get; init; } = true;

    /// <summary>An image file for all monitors. Null leaves the wallpaper alone.</summary>
    public string? Wallpaper { get; init; }

    /// <summary>The last matching rule wins.</summary>
    public IReadOnlyList<WindowRule> WindowRules { get; init; } =
        [new(WindowKind.Float, Process: "CalculatorApp.exe"), new(WindowKind.Float, Process: "Taskmgr.exe")];

    public IReadOnlyList<Keybind> Keybinds { get; init; } = DefaultKeybinds(Modifiers.Super, 10);

    /// <summary>Resolve independent rules once per window or reload, outside the frame loop.</summary>
    public WindowRule EffectsFor(WindowInfo info)
    {
        WindowRule effects = new(null);
        foreach (var rule in WindowRules)
        {
            if (!rule.Matches(info)) continue;
            effects = effects with
            {
                Kind = rule.Kind ?? effects.Kind,
                Pin = rule.Kind is null ? effects.Pin : rule.Pin,
                Pseudo = rule.Kind is null ? effects.Pseudo : rule.Pseudo,
                Opacity = rule.Opacity ?? effects.Opacity,
                Workspace = rule.Workspace ?? effects.Workspace,
                NoAnimation = effects.NoAnimation || rule.NoAnimation,
                NoBorder = effects.NoBorder || rule.NoBorder,
                NoHover = effects.NoHover || rule.NoHover,
                Passthrough = effects.Passthrough || rule.Passthrough,
            };
        }
        return effects;
    }

    public LayoutType LayoutFor(string workspace) => WorkspaceRules.GetValueOrDefault(workspace)?.Layout ?? Layout;

    public ILayout CreateLayout(LayoutType kind) => kind switch
    {
        LayoutType.Master => new MasterLayout(MasterRatio, MasterCount),
        LayoutType.Dwindle => new DwindleLayout(SplitDirection, PreserveSplit),
        _ => new GridLayout(kind),
    };

    public static List<Keybind> DefaultKeybinds(Modifiers mod, int workspaces)
    {
        const int Return = 0x0D, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
        var alternate = mod | (mod.HasFlag(Modifiers.Alt) ? Modifiers.Ctrl : Modifiers.Alt);
        List<Keybind> binds =
        [
            new(mod, 'Q', "close"),
            new(mod, 0x08, "workspace", "previous"),
            new(alternate, 'P', "pin"),
            new(alternate, 'C', "centerwindow"),
            new(alternate, 'V', "pseudo"),
            new(alternate, 'T', "swapsplit"),
            new(alternate, 'G', "togglegroup"),
            new(alternate, 0xBE, "changegroupactive", "next"),
            new(alternate, 0xBC, "changegroupactive", "prev"),
            new(mod, 0xBE, "cycle", "next"),
            new(mod, 0xBC, "cycle", "prev"),
            new(mod, 'V', "togglefloating"),
            new(mod, 'F', "fullscreen"),
            new(mod, 'T', "layout", "toggle"),
            new(mod | Modifiers.Shift, 'T', "togglesplit"),
            new(mod, Return, "exec", "wt.exe"),
            new(mod, 'S', "togglespecialworkspace"),
            new(alternate, 'S', "movetoworkspace", Workspace.SpecialName), // Win+Shift+S is Windows' screenshot key
            new(mod, 'R', "launcher"),
            new(mod | Modifiers.Shift, 'R', "reload"),
        ];
        for (int n = 1; n <= Math.Min(workspaces, 10); n++) // the 0 key is workspace 10
        {
            binds.Add(new(mod, '0' + n % 10, "workspace", n.ToString()));
            binds.Add(new(mod | Modifiers.Shift, '0' + n % 10, "movetoworkspace", n.ToString()));
        }
        foreach (var (key, arrow, direction) in new[]
                 { ('H', Left, "left"), ('J', Down, "down"), ('K', Up, "up"), ('L', Right, "right") })
        {
            foreach (int k in new[] { key, arrow })
            {
                if (mod != Modifiers.Super || k != 'L') binds.Add(new(mod, k, "movefocus", direction));
                binds.Add(new(mod | Modifiers.Shift, k, "movewindow", direction));
                binds.Add(new(alternate, k, "resize", direction));
            }
        }
        return binds;
    }
}
