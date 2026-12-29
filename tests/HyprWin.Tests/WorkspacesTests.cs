using HyprWin.Core;

namespace HyprWin.Tests;

public class WorkspacesTests
{
    private readonly Workspaces _spaces = new(new Config());
    private readonly Output _left = new("left") { Bounds = new(0, 0, 100, 100) }, _right = new("right") { Bounds = new(100, 0, 100, 100) };

    private void Window(nint window, string workspace) => _spaces.Assign(window, _spaces[workspace]);
    private string Shown => string.Join(' ', _spaces.Outputs.Select(o => $"{o.Device}:{o.Active.Name}"));

    [Fact]
    public void A_visible_displaced_workspace_returns_and_refills_the_survivor()
    {
        TwoMonitors();
        Window(1, "1");
        Window(2, "2");
        _spaces.Remove(_right);
        _spaces.Show(_spaces["2"]);
        _spaces.Add([new Output("right")]);
        Assert.Equal("left:1 right:2", Shown);
        Assert.Equal(2, _spaces.All.Count(w => w.Visible));
        Assert.Same(_spaces["2"].Output, _spaces.Focused);
    }

    [Fact]
    public void Hidden_home_tracks_monitor_id_across_name_exchange()
    {
        var a = new Output("DISPLAY2", "panel-a");
        var b = new Output("DISPLAY1", "panel-b");
        _spaces.Add([a, b]);
        _spaces.RestoreOutput(_spaces["5"], "panel-a");
        Assert.Same(a, _spaces["5"].Output);
        Assert.Same(b, _spaces.ResolveOutput("DISPLAY1"));
        Window(12, "5");
        _spaces.Remove(a);
        var replacement = new Output("DISPLAY3", "panel-a");
        _spaces.Add([replacement]);
        Assert.Same(replacement, _spaces["5"].Output);
    }

    private void TwoMonitors()
    {
        _spaces.Add([_left, _right]);
        Assert.Equal("left:1 right:2", Shown);
    }

    [Fact]
    public void An_empty_workspace_opens_on_the_focused_monitor()
    {
        TwoMonitors();
        _spaces.Focused = _right;
        _spaces.Show(_spaces["5"]);
        Assert.Equal("left:1 right:5", Shown);
        Assert.False(_spaces["2"].Visible);
    }

    [Fact]
    public void A_workspace_with_windows_stays_on_its_monitor_and_takes_the_focus_there()
    {
        TwoMonitors();
        Window(1, "2");
        _spaces.Focused = _right;
        _spaces.Show(_spaces["3"]);
        _spaces.Focused = _left;
        _spaces.Show(_spaces["2"]);
        Assert.Equal("left:1 right:2", Shown);
        Assert.Same(_right, _spaces.Focused);
        _spaces.Show(_spaces["1"]); // already visible: only the focus moves
        Assert.Equal("left:1 right:2", Shown);
        Assert.Same(_left, _spaces.Focused);
    }

    [Fact]
    public void Unplugging_moves_workspaces_and_plugging_in_brings_them_back()
    {
        TwoMonitors();
        Window(1, "2");
        Window(2, "7");
        _spaces.Focused = _right;
        _spaces.Show(_spaces["7"]);
        _spaces.Show(_spaces["2"]);
        _spaces.Special.Windows.Add(3);
        _spaces.Show(_spaces.Special);

        _spaces.Remove(_right);
        Assert.Equal("left:1", Shown);
        Assert.Same(_left, _spaces.Focused);
        Assert.True(_spaces.Special is { Visible: true } s && s.Output == _left);
        Assert.False(_spaces["2"].Visible);
        _spaces.Show(_spaces["7"]); // still reachable
        Assert.Equal("left:7", Shown);
        _spaces.Show(_spaces["1"]);

        _spaces.Add([new Output("right")]);
        Assert.Equal("left:1 right:2", Shown);
        Assert.Equal("right", _spaces["7"].Output!.Device);
    }

    [Fact]
    public void Workspaces_can_be_bound_to_a_monitor_by_number_or_name()
    {
        var spaces = new Workspaces(new Config
        {
            WorkspaceRules = new Dictionary<string, WorkspaceRule> { ["1"] = new(Monitor: "2"), ["8"] = new(Monitor: "LEFT"), ["9"] = new(Monitor: "3") },
            MonitorRules = new Dictionary<string, MonitorRule> { ["2"] = new(GapsOut: 7) },
        });
        spaces.Add([_right, _left]); // numbers go by position, not by order
        Assert.Equal(("1", "8"), (_right.Active.Name, _left.Active.Name));
        spaces.Focused = _right;
        spaces.Show(spaces["2"]);
        spaces.Focused = _left;
        spaces.Show(spaces["1"]);
        Assert.Equal(("1", "8"), (_right.Active.Name, _left.Active.Name));
        spaces.Show(spaces["9"]); // there is no third monitor
        Assert.Equal("9", _right.Active.Name);
        Assert.Equal((7, null), (spaces.RuleFor(_right).GapsOut, spaces.RuleFor(_left).GapsOut));
    }

    [Fact]
    public void The_last_monitor_is_never_removed()
    {
        _spaces.Add([_left]);
        _spaces.Remove(_left);
        Assert.Equal("left:1", Shown);
    }

    [Fact]
    public void Next_and_prev_wrap_around()
    {
        _spaces.Add([_left]);
        Assert.Equal("10", _spaces.Find("prev").Name);
        Assert.Equal("2", _spaces.Find("next").Name);
        _spaces.Show(_spaces["10"]);
        Assert.Equal("1", _spaces.Find("next").Name);
    }

    [Fact]
    public void A_new_config_only_rebuilds_layouts_that_changed()
    {
        _spaces.Add([_left]);
        _spaces["1"].Layout.Add(1, 0);
        var one = _spaces["1"].Layout;
        var changed = new Config { WorkspaceRules = new Dictionary<string, WorkspaceRule> { ["2"] = new(LayoutType.Master) } };
        Assert.Equal(LayoutType.Dwindle, _spaces["2"].LayoutType);
        _spaces.ApplyConfig(changed);
        Assert.Same(one, _spaces["1"].Layout);
        Assert.Equal(LayoutType.Master, _spaces["2"].LayoutType);
        _spaces.ApplyConfig(changed with { SplitDirection = SplitDirection.Down });
        Assert.NotSame(one, _spaces["1"].Layout);
        Assert.Equal([1], _spaces["1"].Layout.Windows);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("99", true)]
    [InlineData("special", true)]
    [InlineData("0", false)]
    [InlineData("01", false)]
    [InlineData("100", false)]
    [InlineData("", false)]
    public void Names(string name, bool valid) => Assert.Equal(valid, Workspace.IsName(name));
}
