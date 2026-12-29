using HyprWin.Core;

namespace HyprWin.Tests;

public sealed class LuaConfigTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("hyprwin-é-").FullName;
    private readonly List<string> _ran = [], _log = [], _errors = [];
    private readonly List<LuaConfig> _loaded = [];

    private LuaConfig Load(string lua)
    {
        string path = Path.Combine(_directory, "init.lua");
        File.WriteAllText(path, lua);
        var config = new LuaConfig(path, (command, arg) => _ran.Add($"{command} {arg}"), _log.Add, _errors.Add);
        _loaded.Add(config);
        return config;
    }

    private string Error(string lua) => Assert.Throws<ConfigException>(() => Load(lua)).Message;

    private static Keybind? Find(LuaConfig c, Modifiers mods, int key) => c.Config.Keybinds.SingleOrDefault(b => b.Mods == mods && b.Key == key);

    public void Dispose()
    {
        foreach (var config in _loaded) config.Dispose();
        Directory.Delete(_directory, true);
    }

    [Fact]
    public void The_embedded_config_matches_the_review_session()
    {
        var config = Load(LuaConfig.DefaultText);
        Assert.Empty(config.Warnings);
        Assert.Empty(_log);
        Assert.Equal(new Config().Keybinds, config.Config.Keybinds);
        Assert.True(config.Config.Animations);
        Assert.Equal(AnimationBackend.Ghost, config.Config.AnimationBackend);
        Assert.True(config.Config.BypassSizeLimits);
        Assert.False(config.Config.FloatOnMinimumSize);
        Assert.True(config.Config.AnimationRules["open"].Critical);
        Assert.True(config.Config.AnimationRules["windows"].Critical);
        Assert.True(config.Config.AnimationRules["workspaces"].Slide);
        Assert.Equal(new Config() with
        {
            Animations = true,
            AnimationBackend = AnimationBackend.Ghost,
            BypassSizeLimits = true,
            Keybinds = config.Config.Keybinds,
            WindowRules = config.Config.WindowRules,
            WorkspaceRules = config.Config.WorkspaceRules,
            AnimationRules = config.Config.AnimationRules,
            MonitorRules = config.Config.MonitorRules,
            Bar = config.Config.Bar,
        }, config.Config);
        Assert.Equal(new Config().AnimationRules, config.Config.AnimationRules);
    }

    [Fact]
    public void Critical_damping_is_per_animation()
    {
        Assert.True(new Config().AnimationRules["windows"].Critical);
        Assert.True(new Config().AnimationRules["open"].Critical);
        var rules = Load("animation('windows', { damping = 'critical' })\nanimation('open', { damping = 'default' })").Config.AnimationRules;
        Assert.True(rules["windows"].Spring && rules["windows"].Critical);
        Assert.False(rules["open"].Critical);
        Assert.Contains("critical", Error("animation('open', { damping = 'invalid' })"));
    }

    [Fact]
    public void Custom_configs_choose_the_backend_and_native_limits_independently()
    {
        Assert.Equal(AnimationBackend.Window, Load("config = {}").Config.AnimationBackend);
        Assert.False(Load("config = {}").Config.BypassSizeLimits);
        Assert.True(Load("config = { bypass_size_limits = true }").Config.BypassSizeLimits);
        Assert.Equal(AnimationBackend.Ghost, Load("config = { animation_backend = 'ghost' }").Config.AnimationBackend);
        Assert.Contains("window", Error("config = { animation_backend = 'other' }"));
    }

    [Fact]
    public void Cursor_follows_keyboard_by_default_and_respects_existing_opt_out()
    {
        Assert.True(Load(LuaConfig.DefaultText).Config.CursorWarping);
        Assert.False(Load("config = { cursor_follows_focus = false }").Config.CursorWarping);
        Assert.False(Load("config = { cursor_warping = false }").Config.CursorWarping);
    }

    [Fact]
    public void Fresh_workspace_defaults_to_dwindle_but_can_restore_a_saved_master_layout()
    {
        var config = Load(LuaConfig.DefaultText).Config;
        var spaces = new Workspaces(config);
        var workspace = spaces["1"];
        Assert.Equal(LayoutType.Dwindle, workspace.LayoutType);
        workspace.Layout.Add(1, 0);
        workspace.Layout.Add(2, 1);
        spaces.SetLayout(workspace, LayoutType.Master);
        var saved = workspace.Layout.Capture();

        var restarted = new Workspaces(config);
        var restored = restarted["1"];
        restored.Layout.Add(1, 0);
        restored.Layout.Add(2, 1);
        Assert.True(restarted.RestoreLayout(restored, saved));
        Assert.Equal(LayoutType.Master, restored.LayoutType);
        Assert.Equal(LayoutType.Dwindle, restarted["2"].LayoutType);
    }

    [Fact]
    public void The_example_from_the_project_brief_loads()
    {
        var config = Load("""
            config = {
                modkey = "SUPER", gaps_in = 5, gaps_out = 10, border_size = 2,
                active_border = "#89b4fa", inactive_border = "#45475a",
                layout = "dwindle", animations = true, animation_speed = 1.0, rounding = 10,
                focus_follows_mouse = true, workspaces = 10, cursor_warping = false,
            }
            bind("SUPER", "Q", "close")
            bind("SUPER", "RETURN", "exec", "wt.exe")
            bind("SUPER", "E", "exec", "explorer.exe")
            bind("SUPER", "1", "workspace", 1)
            bind("SUPER SHIFT", "1", "movetoworkspace", 1)
            bind("SUPER", "V", "togglefloating")
            bind("SUPER", "F", "fullscreen")
            windowrule("float", "CalculatorApp.exe")
            """);
        Assert.Empty(config.Warnings);
        Assert.Equal((true, 10), (config.Config.Animations, config.Config.Rounding));
        Assert.Equal("explorer.exe", Find(config, Modifiers.Super, 'E')!.Arg);
    }

    [Fact]
    public void Settings_binds_and_rules_are_applied_over_the_defaults()
    {
        var config = Load("""
            config = { modkey = "ALT", gaps_in = 0, smart_gaps = true, active_border = "#FF8000" }
            bind("ALT", "Q", "exec", "notepad.exe")
            unbind("ALT", "V")
            windowrule("tile", "CalculatorApp.exe")
            windowrule("ignore", { process = "game.exe", title = "launcher" })
            """);
        Assert.Equal((0, 10, true, 0xFF8000u), (config.Config.GapsIn, config.Config.GapsOut, config.Config.SmartGaps, config.Config.ActiveBorder.Colors[0]));
        Assert.Equal("exec", Find(config, Modifiers.Alt, 'Q')!.Command);
        Assert.Null(Find(config, Modifiers.Alt, 'V'));
        Assert.Equal("movefocus", Find(config, Modifiers.Alt, 'H')!.Command);

        WindowKind Kind(string process, string title) =>
            WindowClassifier.Classify(new(title, "", process, 0x14CF0000, 0, false), config.Config);
        Assert.Equal(WindowKind.Tile, Kind("calculatorapp.exe", "Calculator"));
        Assert.Equal(WindowKind.Ignore, Kind("game.exe", "Game Launcher"));
        Assert.Equal(WindowKind.Tile, Kind("game.exe", "Game"));
    }

    [Theory]
    [InlineData("\nbind('SUPER', 'Nope', 'close')", "init.lua:2: unknown key \"Nope\"")]
    [InlineData("bind('HYPER', 'Q', 'close')", "init.lua:1: unknown modifier")]
    [InlineData("bind('CTRL ALT SHIFT', 'Q', 'close')", "init.lua:1: this shortcut is reserved")]
    [InlineData("x = = 1", "init.lua:1: unexpected symbol")]
    [InlineData("local a\n\nprint(a.b)", "init.lua:3: attempt to index a nil value (local 'a')")]
    [InlineData("windowrule('flaot', 'a.exe')", "init.lua:1: unknown rule \"flaot\"")]
    [InlineData("windowrule('float', { titel = 'x' })", "init.lua:1: a window is matched by")]
    [InlineData("windowrule('workspace', 'a.exe')", "init.lua:1: windowrule(\"workspace\", ...) needs a workspace")]
    [InlineData("\nworkspacerule(1, { gaps_in = -1 })", "init.lua:2: gaps_in must be a whole number")]
    [InlineData("windowrule('opacity', 'a.exe', 2)", "init.lua:1: windowrule(\"opacity\", ...) needs a number from 0.1 to 1")]
    [InlineData("curve('a', { 2, 0, 0, 0 })", "init.lua:1: a curve has four numbers")]
    [InlineData("animation('windows', { curve = 'nope' })", "init.lua:1: curve must be the name of a curve: linear,")]
    [InlineData("animation('workspaces', { style = 'spin' })", "init.lua:1: style must be \"slide\" or \"fade\", not \"spin\"")]
    [InlineData("config = { active_border = {} }", "config.active_border must be one to ten colours")]
    [InlineData("bar = { right = { 'clok' } }", "bar.right must be a list of workspaces, tabs, title, layout, clock, cpu, memory, battery, or tables")]
    [InlineData("bar = { height = 5 }", "bar.height must be a number from 16 to 200, not \"5\"")]
    [InlineData("windowrule('float')", "init.lua:1: windowrule() needs")]
    [InlineData("exec('notepad.exe')", "init.lua:1: commands can only run inside")]
    [InlineData("config = { gaps_in = 'big' }", "config.gaps_in must be a whole number from 0 to 1000, not \"big\"")]
    [InlineData("config = { active_border = 'blue' }", "config.active_border must be a colour")]
    [InlineData("config = { layout = 'spiral' }", "config.layout must be \"dwindle\" or \"master\" or \"columns\"")]
    [InlineData("config = { master_ratio = 2 }", "config.master_ratio must be a number from 0 to 1")]
    [InlineData("config = 5", "config must be a table")]
    [InlineData("require('missing')", "no file 'missing.lua'")]
    [InlineData("while true do end", "init.lua:1: this took too long")]
    public void Errors_say_what_is_wrong_and_where(string lua, string expected) => Assert.Contains(expected, Error(lua));

    [Fact]
    public void Mouse_controls_follow_modkey_and_can_be_disabled_independently()
    {
        var config = Load("config = { modkey = 'ALT SHIFT', mouse_binds = false, drag_threshold = 8 }").Config;
        Assert.Equal(Modifiers.Alt | Modifiers.Shift, config.ModKey);
        Assert.False(config.MouseBinds);
        Assert.True(config.MouseWheelWorkspaces);
        Assert.Equal(8, config.DragThreshold);
        Assert.False(Load("config = { mouse_wheel_workspaces = false }").Config.MouseWheelWorkspaces);
        Assert.Contains("mouse_binds", Error("config = { mouse_binds = 1 }"));
        Assert.Contains("drag_threshold", Error("config = { drag_threshold = -1 }"));
    }

    [Fact]
    public void Per_app_input_and_appearance_rules_are_independent_of_placement()
    {
        var config = Load("""
            windowrule("pin", "Remote.exe")
            windowrule("nohover", "Remote.exe")
            windowrule("noborder", "Remote.exe")
            windowrule("passthrough", "Remote.exe")
            windowrule("pseudo", { title = "console" })
            windowrule("opacity", "Remote.exe", 0.8)
            windowrule("opacity", "Remote.exe", 0.9)
            """).Config;
        var info = new WindowInfo("Desktop", "test", "remote.exe", 0, 0, false);
        var first = config.EffectsFor(info);
        Assert.True(first.Pin && first.Passthrough && first.NoBorder && first.NoHover);
        Assert.Equal(0.9, first.Opacity);
        var second = config.EffectsFor(info with { Title = "Console" });
        Assert.True(second.Pseudo && !second.Pin && second.Passthrough);
        Assert.Equal(WindowKind.Tile, second.Kind);
        Assert.False(config.EffectsFor(info with { Process = "other.exe" }).Passthrough);
    }

    [Fact]
    public void Workspace_rules()
    {
        var config = Load("""
            config = { workspaces = 3, layout = "master" }
            workspacerule(2, { layout = "dwindle", gaps_out = 0 })
            workspacerule(2, { gaps_in = 1 })
            windowrule("workspace", "Spotify.exe", 9)
            workspacerule(1, { monitor = 2 })
            monitor(2, { gaps_out = 0, scale = 1.5, wallpaper = "~/a.png" })
            monitor("DISPLAY1", { gaps_in = 3 })
            """).Config;
        Assert.Equal("2", config.WorkspaceRules["1"].Monitor);
        Assert.Equal((0, 1.5), (config.MonitorRules["2"].GapsOut, config.MonitorRules["2"].Scale));
        Assert.EndsWith("/a.png", config.MonitorRules["2"].Wallpaper);
        Assert.False(config.MonitorRules["2"].Wallpaper!.StartsWith('~'));
        Assert.Equal(3, config.MonitorRules["DISPLAY1"].GapsIn);
        Assert.Equal((LayoutType.Master, LayoutType.Dwindle), (config.LayoutFor("1"), config.LayoutFor("2")));
        Assert.Equal(new WorkspaceRule(LayoutType.Dwindle, 1, 0), config.WorkspaceRules["2"]);
        Assert.DoesNotContain(config.Keybinds, b => b.Arg == "4");
        var spotify = new WindowInfo("Spotify", "", "spotify.exe", 0x14CF0000, 0, false);
        Assert.Equal(WindowKind.Tile, WindowClassifier.Classify(spotify, config)); // the workspace rule does not decide this
        Assert.Equal("9", config.WindowRules.Last(r => r.Matches(spotify)).Workspace);
    }

    [Fact]
    public void Opt_in_shortcuts_and_open_animation()
    {
        var config = Load("""
            config = {default_binds = false}
            bind("ALT", "Z", "togglesplit")
            animation("open", {scale = 0.85, duration = 175})
            """).Config;
        Assert.Equal(new Keybind(Modifiers.Alt, 'Z', "togglesplit"), Assert.Single(config.Keybinds));
        Assert.True(config.MouseBinds);
        Assert.Equal(0.85, config.AnimationRules["open"].StartScale);
        Assert.Equal(175, config.AnimationRules["open"].Duration);
        Assert.Contains("scale must be", Error("animation('open', {scale = 0})"));
        Assert.Contains("default_binds", Error("config = {default_binds = 1}"));
    }

    [Fact]
    public void Visuals()
    {
        var loaded = Load("""
            config = { active_border = { "#ff0000", "#0000ff", angle = 90 }, inactive_opacity = 0.5, animation_speed = 2 }
            curve("mine", { 0.05, 0.9, 0.1, 1.05 })
            animation("windows", { duration = 400, curve = "mine" })
            animation("workspaces", { style = "fade" })
            animation("fade", { enabled = false })
            animation("nope", {})
            windowrule("opacity", "a.exe", 0.8)
            windowrule("noanimation", "game.exe")
            """);
        var config = loaded.Config;
        Assert.Equal(new Gradient(90, 0xff0000, 0x0000ff), config.ActiveBorder);
        Assert.Equal((0.5, 2.0), (config.InactiveOpacity, config.AnimationSpeed));
        Assert.Equal(new Animation(true, 400, new Curve(0.05, 0.9, 0.1, 1.05)), config.AnimationRules["windows"]);
        Assert.False(config.AnimationRules["workspaces"].Slide);
        Assert.False(config.AnimationRules["fade"].Enabled);
        Assert.Equal(0.8, config.WindowRules[^2].Opacity);
        Assert.True(config.WindowRules[^1].NoAnimation);
        Assert.Single(loaded.Warnings);
    }

    [Fact]
    public void Bar()
    {
        Assert.False(Load("").Config.Bar.Enabled);
        Assert.Equal((true, 30), (Load("bar = {}").Config.Bar.Enabled, Load("bar = {}").Config.Bar.Height));
        Assert.False(Load("bar = { enabled = false, font_size = 20 }").Config.Bar.Enabled);
        var bar = Load("""
            local count = 0
            bar = {
                position = "bottom", accent = "#ff0000", left = {},
                right = {
                    "cpu", { "clock", format = "HH:mm:ss" },
                    { text = function() count = count + 1 return "n" .. count end, interval = 5, on_click = function() exec("a.exe") end },
                },
            }
            """).Config.Bar;
        Assert.Equal((true, 0xff0000u, 0, 3), (bar.Bottom, bar.Accent, bar.Left.Count, bar.Right.Count));
        Assert.Equal(new Widget("clock", "HH:mm:ss"), bar.Right[1]);
        Assert.Equal(("n1", "n2", 5), (bar.Right[2].Text!(), bar.Right[2].Text!(), bar.Right[2].Interval));
        bar.Right[2].Click!();
        Assert.Equal(["exec a.exe"], _ran);
    }

    [Fact]
    public void Readme_keys_match_the_default_bindings()
    {
        var bindings = new Config().Keybinds.ToDictionary(b => (b.Mods, b.Key));
        const Modifiers win = Modifiers.Super, alt = win | Modifiers.Alt, shift = win | Modifiers.Shift;
        void Expect(Modifiers mods, int key, string command, string arg = "")
        {
            Assert.True(bindings.Remove((mods, key), out var actual));
            Assert.Equal((command, arg), (actual.Command, actual.Arg));
        }
        foreach (var (letter, arrow, dir) in new[] { ('H', 37, "left"), ('K', 38, "up"), ('L', 39, "right"), ('J', 40, "down") })
            foreach (int key in new[] { letter, arrow })
            {
                if (key != 'L') Expect(win, key, "movefocus", dir);
                Expect(shift, key, "movewindow", dir);
                Expect(alt, key, "resize", dir);
            }
        for (int i = 1; i <= 10; i++)
        {
            Expect(win, '0' + i % 10, "workspace", i.ToString());
            Expect(shift, '0' + i % 10, "movetoworkspace", i.ToString());
        }
        foreach (var (key, arg) in new[] { (0xBC, "prev"), (0xBE, "next") })
        {
            Expect(win, key, "cycle", arg);
            Expect(alt, key, "changegroupactive", arg);
        }
        Expect(win, 8, "workspace", "previous");
        Expect(win, 13, "exec", "wt.exe");
        Expect(win, 'T', "layout", "toggle");
        Expect(win, 'S', "togglespecialworkspace");
        Expect(alt, 'S', "movetoworkspace", "special");
        Expect(win, 'R', "launcher");
        Expect(win, 'V', "togglefloating");
        Expect(win, 'F', "fullscreen");
        Expect(win, 'Q', "close");
        Expect(shift, 'T', "togglesplit");
        Expect(shift, 'R', "reload");
        Expect(alt, 'G', "togglegroup");
        Expect(alt, 'C', "centerwindow");
        Expect(alt, 'V', "pseudo");
        Expect(alt, 'T', "swapsplit");
        Expect(alt, 'P', "pin");
        Assert.Empty(bindings);
        Assert.Contains("Win+L", Error("bind('SUPER', 'L', 'close')"));
    }

    [Fact]
    public void Default_shortcuts_work_with_any_modkey()
    {
        foreach (string mod in new[] { "SUPER", "ALT", "CTRL" })
            Assert.Equal(new Config().Keybinds.Count + (mod == "SUPER" ? 0 : 1), Load($"config = {{ modkey = '{mod}' }}").Config.Keybinds.Count);
        // Must not take the emergency shortcut for quitting.
        var all = Modifiers.Ctrl | Modifiers.Alt | Modifiers.Shift;
        Assert.Null(Find(Load("config = { modkey = 'CTRL ALT SHIFT' }"), all, 'Q'));
    }

    [Fact]
    public void Unknown_names_are_skipped_with_a_warning()
    {
        var config = Load("config = { gaps_im = 5 }\nbind('SUPER', 'Q', 'clse')\nbind('SUPER', 'X', 'movefocus', 'sideways')\non('strat', function() end)");
        Assert.Equal(4, config.Warnings.Count);
        Assert.Contains(config.Warnings, w => w.StartsWith("init.lua:2: there is no command \"clse\""));
        Assert.Contains(config.Warnings, w => w.Contains("config.gaps_im"));
        Assert.Equal("close", Find(config, Modifiers.Super, 'Q')!.Command); // the default survives
    }

    [Fact]
    public void Functions_run_on_shortcuts_and_events_and_their_errors_are_reported()
    {
        var config = Load("""
            bind("SUPER", "N", function() exec("notepad.exe") dispatch("movefocus", "left") end)
            bind("SUPER", "B", function()
                error("oops") end)
            on("window_open", function(w) print(w.process, w.title) end)
            on("window_open", function(w) while true do end end)
            """);
        Find(config, Modifiers.Super, 'N')!.Callback!();
        Assert.Equal(["exec notepad.exe", "movefocus left"], _ran);
        Find(config, Modifiers.Super, 'B')!.Callback!();
        config.Emit("window_open", ("process", "p.exe"), ("title", "Títle"));
        Assert.Equal(["p.exe\tTítle"], _log);
        Assert.Equal(["init.lua:3: oops", "init.lua:5: this took too long and was stopped"], _errors);
    }

    [Fact]
    public void Files_can_be_split_with_require()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "my"));
        File.WriteAllText(Path.Combine(_directory, "my", "theme.lua"), "return { accent = '#010203' }");
        Assert.Equal(0x010203u, Load("config = { active_border = require('my.theme').accent }").Config.ActiveBorder.Colors[0]);
        File.WriteAllText(Path.Combine(_directory, "my", "theme.lua"), "\nreturn nil + 1");
        Assert.Contains("my/theme.lua:2: attempt to perform arithmetic", Error("require('my.theme')"));
    }

    [Theory]
    [InlineData("wt.exe", "wt.exe", "")]
    [InlineData("wt.exe -d .", "wt.exe", "-d .")]
    [InlineData("\"C:\\Program Files\\a.exe\" \"b c\"", "C:\\Program Files\\a.exe", "\"b c\"")]
    public void Splits_command_lines(string line, string file, string args) => Assert.Equal((file, args), Commands.SplitCommandLine(line));
}
