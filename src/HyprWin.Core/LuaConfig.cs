using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using NLua;
using NLua.Exceptions;

namespace HyprWin.Core;

/// <summary>The config could not be loaded. The message is meant for the user and says where the problem is.</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>
/// A loaded init.lua: the settings it produced, and the Lua functions it left behind for shortcuts and events.
/// Must be used from one thread. The Lua side of the API is in prelude.lua.
/// </summary>
public sealed class LuaConfig : IDisposable
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(2);
    private static readonly string[] Events = ["start", "window_open", "window_close", "focus", "workspace"];

    private static readonly Dictionary<string, Func<Config, object, Config>> Settings = new()
    {
        ["modkey"] = (c, _) => c, // read separately, see ReadSettings
        ["gaps_in"] = (c, v) => c with { GapsIn = Size(v) },
        ["gaps_out"] = (c, v) => c with { GapsOut = Size(v) },
        ["border_size"] = (c, v) => c with { BorderSize = Size(v) },
        ["smart_gaps"] = (c, v) => c with { SmartGaps = Bool(v) },
        ["layout"] = (c, v) => c with { Layout = OneOf<LayoutType>(v) },
        ["split_direction"] = (c, v) => c with { SplitDirection = OneOf<SplitDirection>(v) },
        ["preserve_split"] = (c, v) => c with { PreserveSplit = Bool(v) },
        ["master_ratio"] = (c, v) => c with { MasterRatio = Number(v, 0, 1) },
        ["master_count"] = (c, v) => c with { MasterCount = Math.Max(1, Size(v)) },
        ["workspaces"] = (c, v) => c with { Workspaces = Math.Clamp(Size(v), 1, 99) },
        ["default_binds"] = (c, v) => c with { DefaultBinds = Bool(v) },
        ["mouse_binds"] = (c, v) => c with { MouseBinds = Bool(v) },
        ["mouse_wheel_workspaces"] = (c, v) => c with { MouseWheelWorkspaces = Bool(v) },
        ["drag_split"] = (c, v) => c with { DragSplit = Bool(v) },
        ["drop_preview"] = (c, v) => c with { DropPreview = Bool(v) },
        ["snap_distance"] = (c, v) => c with { SnapDistance = Size(v) },
        ["drag_threshold"] = (c, v) => c with { DragThreshold = Size(v) },
        ["focus_follows_mouse"] = (c, v) => c with { FocusFollowsMouse = Bool(v) },
        ["cursor_warping"] = (c, v) => c with { CursorWarping = Bool(v) },
        ["cursor_follows_focus"] = (c, v) => c with { CursorWarping = Bool(v) },
        ["bypass_size_limits"] = (c, v) => c with { BypassSizeLimits = Bool(v) },
        ["float_on_minimum_size"] = (c, v) => c with { FloatOnMinimumSize = Bool(v) },
        ["active_border"] = (c, v) => c with { ActiveBorder = Colors(v) },
        ["inactive_border"] = (c, v) => c with { InactiveBorder = Colors(v) },
        ["active_opacity"] = (c, v) => c with { ActiveOpacity = Number(v, 0.1, 1) },
        ["inactive_opacity"] = (c, v) => c with { InactiveOpacity = Number(v, 0.1, 1) },
        ["tray_icon"] = (c, v) => c with { TrayIcon = Bool(v) },
        ["wallpaper"] = (c, v) => c with { Wallpaper = FilePath(v) },
        ["blur"] = (c, v) => c with { Blur = Bool(v) },
        ["rounding"] = (c, v) => c with { Rounding = Size(v) },
        ["animations"] = (c, v) => c with { Animations = Bool(v) },
        ["animation_backend"] = (c, v) => c with { AnimationBackend = OneOf<AnimationBackend>(v) },
        ["animation_speed"] = (c, v) => c with { AnimationSpeed = Number(v, 0.1, 10) },
    };

    private readonly Lua _lua = new();
    private readonly string _directory;
    private readonly Action<string, string> _dispatch;
    private readonly Action<string> _log, _onError;
    private readonly List<string> _warnings = [];
    private readonly List<WindowRule> _rules = [];
    private readonly Dictionary<string, WorkspaceRule> _workspaceRules = [];
    private readonly Dictionary<string, MonitorRule> _monitorRules = [];
    private readonly Dictionary<string, Curve> _curves = new(Config.DefaultCurves);
    private readonly Dictionary<string, Animation> _animations = new(Config.DefaultAnimations);
    private readonly List<(Modifiers Mods, int Key, Keybind? Bind)> _binds = []; // in order; null = unbind
    private readonly Dictionary<string, List<LuaFunction>> _handlers = [];
    private readonly Stopwatch _running = new();
    private bool _loading = true, _disposed;

    /// <summary>Runs a config. Throws <see cref="ConfigException"/> if it has an error.</summary>
    /// <param name="dispatch">Runs a command with its argument.</param>
    /// <param name="log">Receives print() output and notes that need no attention.</param>
    /// <param name="onError">Receives errors in Lua functions that are called later.</param>
    public LuaConfig(string path, Action<string, string> dispatch, Action<string> log, Action<string> onError)
    {
        (_directory, _dispatch, _log, _onError) = (Path.GetDirectoryName(Path.GetFullPath(path))!, dispatch, log, onError);
        try
        {
            _lua.State.Encoding = Encoding.UTF8;
            foreach (var (name, method) in new[]
                     {
                         ("bind", nameof(Bind)), ("unbind", nameof(Unbind)), ("windowrule", nameof(AddRule)), ("workspacerule", nameof(AddWorkspaceRule)), ("monitor", nameof(AddMonitorRule)),
                         ("curve", nameof(AddCurve)), ("animation", nameof(AddAnimation)), ("on", nameof(On)),
                         ("dispatch", nameof(Dispatch)), ("expired", nameof(Expired)), ("log", nameof(Print)), ("read_module", nameof(ReadModule)),
                     })
                _lua.RegisterFunction("host_" + name, this, GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!);

            _lua.DoString(Resource("prelude.lua"), "@prelude.lua");
            string source = File.ReadAllText(path);
            Run(() => _lua.DoString(source, "@" + Path.GetFileName(path)));
            Config = ReadSettings();
        }
        catch (Exception e) when (e is LuaException or IOException or UnauthorizedAccessException)
        {
            _lua.Dispose();
            throw new ConfigException(e.Message);
        }
        catch
        {
            _lua.Dispose();
            throw;
        }
        _loading = false;
    }

    public Config Config { get; }

    /// <summary>Things that were skipped but should be looked at, such as misspelled settings.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>The init.lua written on the first start.</summary>
    public static string DefaultText => Resource("init.lua");

    /// <summary>Calls the functions registered with on(), with the details in a table.</summary>
    public void Emit(string name, params ReadOnlySpan<(string Key, string Value)> details)
    {
        foreach (var handler in _handlers.GetValueOrDefault(name, []))
        {
            var table = (LuaTable)_lua.DoString("return {}")[0];
            foreach (var (key, value) in details) table[key] = value;
            Call(handler, table);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _lua.Dispose();
    }

    /// <returns>The first result, if any.</returns>
    private object? Call(LuaFunction function, params object[] args)
    {
        if (_disposed) return null; // a click on an old bar may still be queued after reload
        object? result = null;
        try
        {
            Run(() => result = function.Call(args)?.FirstOrDefault());
        }
        catch (LuaException e)
        {
            _onError(e.Message);
        }
        return result;
    }

    private void Run(Action action)
    {
        _running.Restart();
        action();
        _running.Stop(); // left running after an error, but the next Run restarts it
    }

    // ---- Called from prelude.lua. The result is an error message, or null. --------------------

    private string? Bind(string where, object? mods, object? key, object? command, object? arg)
    {
        if (ParseChord(mods, key, out var chord) is { } problem) return problem;
        if (chord == (Modifiers.Super, 'L')) return "Win+L is reserved for Windows lock";
        if (IsReserved(chord))
            return "this shortcut is reserved for pausing and quitting HyprWin";

        if (command is LuaFunction function)
        {
            _binds.Add((chord.Mods, chord.Key, new Keybind(chord.Mods, chord.Key, "", "", () => Call(function))));
            return null;
        }
        if (command is not string name) return "bind() needs a command name or a function as its third argument";
        string argument = Text(arg);
        if (Commands.Problem(name, argument) is { } wrong) Skip(where + wrong + ", shortcut skipped");
        else _binds.Add((chord.Mods, chord.Key, new Keybind(chord.Mods, chord.Key, name, argument)));
        return null;
    }

    /// <summary>The emergency shortcuts of Program.cs. The keyboard hook would see them first, so no bind may have them.</summary>
    private static bool IsReserved((Modifiers Mods, int Key) chord) =>
        chord.Mods == (Modifiers.Ctrl | Modifiers.Alt | Modifiers.Shift) && chord.Key is ('P' or 'Q');

    private string? Unbind(string where, object? mods, object? key, object? _, object? __)
    {
        if (ParseChord(mods, key, out var chord) is { } problem) return problem;
        _binds.Add((chord.Mods, chord.Key, null));
        return null;
    }

    private static string? ParseChord(object? mods, object? key, out (Modifiers Mods, int Key) chord)
    {
        chord = default;
        if (!Keys.TryParseModifiers(Text(mods), out chord.Mods)) return $"unknown modifier in \"{Text(mods)}\", use SUPER, ALT, CTRL and SHIFT";
        if (!Keys.TryParseKey(Text(key), out chord.Key)) return $"unknown key \"{Text(key)}\"";
        return null;
    }

    private string? AddRule(string where, object? kind, object? match, object? value, object? _)
    {
        WindowRule rule;
        if (kind is "workspace")
        {
            if (!Workspace.IsName(Text(value))) return "windowrule(\"workspace\", ...) needs a workspace as its third argument: 1 to 99 or \"special\"";
            rule = new WindowRule(null, Workspace: Text(value));
        }
        else if (kind is "opacity")
        {
            try
            {
                rule = new WindowRule(null, Opacity: Number(value, 0.1, 1));
            }
            catch (FormatException e)
            {
                return $"windowrule(\"opacity\", ...) needs {e.Message} as its third argument";
            }
        }
        else if (kind is "pin") rule = new WindowRule(WindowKind.Float, Pin: true);
        else if (kind is "pseudo") rule = new WindowRule(WindowKind.Tile, Pseudo: true);
        else if (kind is "noborder") rule = new WindowRule(null, NoBorder: true);
        else if (kind is "nohover") rule = new WindowRule(null, NoHover: true);
        else if (kind is "passthrough") rule = new WindowRule(null, Passthrough: true);
        else if (kind is "noanimation") rule = new WindowRule(null, NoAnimation: true);
        else if (Enum.TryParse<WindowKind>(kind as string, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) rule = new WindowRule(parsed);
        else return $"unknown rule \"{Text(kind)}\", use \"float\", \"tile\", \"ignore\", \"workspace\", \"opacity\", \"pin\", \"pseudo\", \"noborder\", \"nohover\", \"passthrough\" or \"noanimation\"";

        if (match is string process)
        {
            _rules.Add(rule with { Process = process });
            return null;
        }
        if (match is not LuaTable table || table.Keys.Count == 0)
            return "windowrule() needs a program such as \"notepad.exe\", or a table such as { title = \"...\" }";
        foreach (object field in table.Keys)
            if (field is not ("process" or "class" or "title") || table[field] is not string)
                return $"a window is matched by process, class and title (text), not by \"{field}\"";
        _rules.Add(rule with { Process = table["process"] as string, Class = table["class"] as string, Title = table["title"] as string });
        return null;
    }

    private string? AddWorkspaceRule(string where, object? workspace, object? settings, object? _, object? __)
    {
        string name = Text(workspace);
        if (!Workspace.IsName(name)) return "workspacerule() needs a workspace, 1 to 99 or \"special\", as its first argument";
        if (settings is not LuaTable table) return "workspacerule() needs a table such as { layout = \"master\" } as its second argument";
        var rule = _workspaceRules.GetValueOrDefault(name) ?? new WorkspaceRule();
        foreach (object key in table.Keys)
        {
            object value = table[key];
            try
            {
                switch (key)
                {
                    case "layout": rule = rule with { Layout = OneOf<LayoutType>(value) }; break;
                    case "gaps_in": rule = rule with { GapsIn = Size(value) }; break;
                    case "gaps_out": rule = rule with { GapsOut = Size(value) }; break;
                    case "monitor": rule = rule with { Monitor = Text(value) }; break;
                    default: Skip($"{where}a workspace has no setting \"{Text(key)}\""); break;
                }
            }
            catch (FormatException e)
            {
                return $"{Text(key)} must be {e.Message}, not \"{Text(value)}\"";
            }
        }
        _workspaceRules[name] = rule;
        return null;
    }

    private string? AddMonitorRule(string where, object? monitor, object? settings, object? _, object? __)
    {
        string name = Text(monitor);
        if (name.Length == 0 || settings is not LuaTable table) return "monitor() needs a number or name and a table: monitor(2, { gaps_out = 0 })";
        var rule = _monitorRules.GetValueOrDefault(name) ?? new MonitorRule();
        foreach (object key in table.Keys)
        {
            object value = table[key];
            try
            {
                switch (key)
                {
                    case "gaps_in": rule = rule with { GapsIn = Size(value) }; break;
                    case "gaps_out": rule = rule with { GapsOut = Size(value) }; break;
                    case "bar": rule = rule with { Bar = Bool(value) }; break;
                    case "scale": rule = rule with { Scale = Number(value, 0.25, 4) }; break;
                    case "wallpaper": rule = rule with { Wallpaper = FilePath(value) }; break;
                    default: Skip($"{where}a monitor has no setting \"{Text(key)}\""); break;
                }
            }
            catch (FormatException e)
            {
                return $"{Text(key)} must be {e.Message}, not \"{Text(value)}\"";
            }
        }
        _monitorRules[name] = rule;
        return null;
    }

    private string? AddCurve(string where, object? name, object? points, object? _, object? __)
    {
        if (name is not string text || points is not LuaTable table) return "curve() needs a name and four numbers: curve(\"mine\", { 0.05, 0.9, 0.1, 1.05 })";
        try
        {
            _curves[text] = new Curve(Number(table[1], 0, 1), Number(table[2], -10, 10), Number(table[3], 0, 1), Number(table[4], -10, 10));
        }
        catch (FormatException)
        {
            return "a curve has four numbers x1, y1, x2, y2, where x1 and x2 are from 0 to 1";
        }
        return null;
    }

    private string? AddAnimation(string where, object? name, object? settings, object? _, object? __)
    {
        if (name is not string text || !_animations.TryGetValue(text, out var animation))
        {
            Skip($"{where}there is no animation \"{Text(name)}\", use {string.Join(", ", _animations.Keys)}");
            return null;
        }
        if (settings is not LuaTable table) return "animation() needs a table such as { duration = 300 } as its second argument";
        foreach (object key in table.Keys)
        {
            object value = table[key];
            try
            {
                switch (key)
                {
                    case "enabled": animation = animation with { Enabled = Bool(value) }; break;
                    case "duration": animation = animation with { Duration = (int)Number(value, 1, 60000) }; break;
                    case "damping" when text is "open" or "windows":
                        if (value is not ("default" or "underdamped" or "critical")) throw new FormatException("\"underdamped\" or \"critical\"");
                        animation = animation with { Critical = value is "critical" };
                        break;
                    case "curve": animation = animation with { Spring = false, Critical = false, Curve = _curves.GetValueOrDefault(Text(value)) ?? throw new FormatException("the name of a curve: " + string.Join(", ", _curves.Keys)) }; break;
                    case "scale" when text == "open": animation = animation with { StartScale = Number(value, 0.5, 1) }; break;
                    case "style" when text == "workspaces" && value is ("slide" or "fade"): animation = animation with { Slide = value is "slide" }; break;
                    case "style" when text == "workspaces": throw new FormatException("\"slide\" or \"fade\"");
                    default: Skip($"{where}the animation \"{text}\" has no setting \"{Text(key)}\""); break;
                }
            }
            catch (FormatException e)
            {
                return $"{Text(key)} must be {e.Message}, not \"{Text(value)}\"";
            }
        }
        _animations[text] = animation;
        return null;
    }

    private string? On(string where, object? name, object? function, object? _, object? __)
    {
        if (function is not LuaFunction handler) return "on() needs a function as its second argument";
        if (!Events.Contains(name as string)) Skip($"{where}there is no event \"{Text(name)}\"");
        else if (_handlers.TryGetValue((string)name!, out var handlers)) handlers.Add(handler);
        else _handlers[(string)name!] = [handler];
        return null;
    }

    private string? Dispatch(string where, object? command, object? arg, object? _, object? __)
    {
        if (_loading) return "commands can only run inside a bind() or on() function; for startup use on(\"start\", ...)";
        string name = Text(command), argument = Text(arg);
        if (Commands.Problem(name, argument) is { } problem) return problem;
        _dispatch(name, argument);
        return null;
    }

    private bool Expired() => _running.Elapsed > TimeLimit;

    private void Print(string text) => _log(text);

    private string? ReadModule(string name)
    {
        string path = Path.Combine(_directory, name.Replace('.', Path.DirectorySeparatorChar) + ".lua");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    // ---- Settings -----------------------------------------------------------------------------

    private Config ReadSettings()
    {
        var config = new Config();
        var mod = Modifiers.Super;
        switch (_lua["config"])
        {
            case null: break;
            case LuaTable table:
                foreach (object key in table.Keys)
                {
                    string name = Text(key);
                    if (!Settings.TryGetValue(name, out var apply))
                    {
                        Skip($"there is no setting config.{name}");
                        continue;
                    }
                    try
                    {
                        config = apply(config, table[key]);
                    }
                    catch (FormatException e)
                    {
                        throw new ConfigException($"config.{name} must be {e.Message}, not \"{Text(table[key])}\"");
                    }
                }
                if (table["modkey"] is { } text && (!Keys.TryParseModifiers(Text(text), out mod) || mod == Modifiers.None))
                    throw new ConfigException($"config.modkey must be SUPER, ALT, CTRL or SHIFT, not \"{Text(text)}\"");
                break;
            default:
                throw new ConfigException("config must be a table: config = { ... }");
        }

        config = config with { Bar = ReadBar() };

        var binds = new Dictionary<(Modifiers, int), Keybind>();
        if (config.DefaultBinds)
        {
            foreach (var bind in Config.DefaultKeybinds(mod, config.Workspaces)) // some coincide if modkey is unusual; the first one wins
                if (!IsReserved((bind.Mods, bind.Key))) binds.TryAdd((bind.Mods, bind.Key), bind);
        }
        foreach (var (mods, key, bind) in _binds)
        {
            if (bind is null) binds.Remove((mods, key));
            else binds[(mods, key)] = bind;
        }
        return config with { ModKey = mod, Keybinds = [.. binds.Values], WindowRules = [.. config.WindowRules, .. _rules], WorkspaceRules = _workspaceRules, AnimationRules = _animations, MonitorRules = _monitorRules };
    }

    private BarConfig ReadBar()
    {
        if (_lua["bar"] is not { } value) return new Config().Bar;
        if (value is not LuaTable table) throw new ConfigException("bar must be a table: bar = { ... }");
        var bar = new BarConfig();
        foreach (object key in table.Keys)
        {
            object setting = table[key];
            try
            {
                switch (key)
                {
                    case "position": bar = bar with { Bottom = setting switch { "top" => false, "bottom" => true, _ => throw new FormatException("\"top\" or \"bottom\"") } }; break;
                    case "enabled": bar = bar with { Enabled = Bool(setting) }; break;
                    case "height": bar = bar with { Height = (int)Number(setting, 16, 200) }; break;
                    case "background": bar = bar with { Background = Color(setting) }; break;
                    case "foreground": bar = bar with { Foreground = Color(setting) }; break;
                    case "accent": bar = bar with { Accent = Color(setting) }; break;
                    case "opacity": bar = bar with { Opacity = Number(setting, 0, 1) }; break;
                    case "font": bar = bar with { Font = Text(setting) }; break;
                    case "font_size": bar = bar with { FontSize = (int)Number(setting, 6, 100) }; break;
                    case "left": bar = bar with { Left = ReadWidgets(setting) }; break;
                    case "center": bar = bar with { Center = ReadWidgets(setting) }; break;
                    case "right": bar = bar with { Right = ReadWidgets(setting) }; break;
                    default: Skip($"there is no setting bar.{Text(key)}"); break;
                }
            }
            catch (FormatException e)
            {
                throw new ConfigException($"bar.{Text(key)} must be {e.Message}{(setting is LuaTable ? "" : $", not \"{Text(setting)}\"")}");
            }
        }
        return bar;
    }

    /// <summary>{ "clock", { "cpu", format = "{}%" }, { text = function() ... end, interval = 5, on_click = function() ... end } }</summary>
    private List<Widget> ReadWidgets(object value)
    {
        if (value is not LuaTable list) throw new FormatException("a list of widgets");
        List<Widget> widgets = [];
        for (int i = 1; list[i] is { } item; i++)
        {
            var table = item as LuaTable;
            string kind = Text(table is null ? item : table[1]);
            var text = table?["text"] as LuaFunction;
            if (text is null && !BarConfig.Kinds.ContainsKey(kind))
                throw new FormatException($"a list of {string.Join(", ", BarConfig.Kinds.Keys)}, or tables with a text function; \"{kind}\" is neither");
            var widget = text is null ? new Widget(kind, BarConfig.Kinds[kind]) : new Widget("custom", Text: () => Text(Call(text)));
            if (table?["format"] is { } format) widget = widget with { Format = Text(format) };
            if (table?["interval"] is { } interval) widget = widget with { Interval = (int)Number(interval, 1, 86400) };
            if (table?["on_click"] is LuaFunction click) widget = widget with { Click = () => Call(click) };
            if (kind == "clock")
            {
                try
                {
                    _ = DateTime.Now.ToString(widget.Format);
                }
                catch (FormatException)
                {
                    throw new FormatException($"a list of widgets with valid settings; \"{widget.Format}\" is not a date format");
                }
            }
            widgets.Add(widget);
        }
        return widgets;
    }

    /// <summary>Settings and commands we do not know are skipped, so that a config also works with older and newer versions.</summary>
    private void Skip(string message) => _warnings.Add(message);

    private static int Size(object value) =>
        value is long and >= 0 and <= 1000 ? (int)(long)value : throw new FormatException("a whole number from 0 to 1000");

    private static bool Bool(object value) => value as bool? ?? throw new FormatException("true or false");

    private static double Number(object? value, double min, double max)
    {
        double? number = value is long whole ? whole : value as double?;
        return number >= min && number <= max ? number.Value : throw new FormatException(FormattableString.Invariant($"a number from {min} to {max}"));
    }

    private static T OneOf<T>(object value) where T : struct, Enum
    {
        string[] names = Enum.GetNames<T>();
        int i = Array.FindIndex(names, n => n.Equals(value as string, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? Enum.Parse<T>(names[i]) : throw new FormatException(string.Join(" or ", names.Select(n => $"\"{n.ToLowerInvariant()}\"")));
    }

    /// <summary>Expands %VARIABLES% and a leading ~.</summary>
    private static string FilePath(object value)
    {
        if (value is not string { Length: > 0 } path) throw new FormatException("a file");
        if (path.StartsWith('~')) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>"#rrggbb", or a gradient: { "#rrggbb", "#rrggbb", angle = 45 }.</summary>
    private static Gradient Colors(object value)
    {
        if (value is not LuaTable table) return new Gradient(45, Color(value));
        var colors = new List<uint>();
        while (table[colors.Count + 1] is { } next) colors.Add(Color(next));
        if (colors.Count is 0 or > 10) throw new FormatException("one to ten colours");
        return new Gradient(table["angle"] is { } angle ? Number(angle, -360, 360) : 45, [.. colors]);
    }

    private static uint Color(object value) =>
        value is string { Length: 7 } s && s[0] == '#'
        && uint.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb)
            ? rgb : throw new FormatException("a colour such as \"#89b4fa\"");

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(LuaConfig).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
