using HyprWin.Core;

namespace HyprWin.Tests;

public class NavigationTests
{
    private readonly Output _left = new(@"\\.\DISPLAY4") { Bounds = new(-1600, -50, 1600, 900) };
    private readonly Output _right = new(@"\\.\DISPLAY1") { Bounds = new(0, 0, 1920, 1080) };
    private readonly Workspaces _spaces = new(new Config());

    [Fact]
    public void Previous_is_per_output_and_ignores_scratchpad_and_repeated_focus()
    {
        _spaces.Add([_left, _right]);
        Assert.Same(_left.Active, _spaces.Find("previous"));
        _spaces.Show(_spaces["5"]);
        _spaces.Show(_spaces["2"]);
        _spaces.Show(_spaces["7"]);
        _spaces.Show(_spaces.Special);
        _spaces.HideSpecial();
        _spaces.Show(_spaces["7"]);
        Assert.Equal("2", _spaces.Find("previous").Name);
        _spaces.Show(_spaces["5"]);
        _spaces.Show(_spaces.Find("previous"));
        Assert.Equal("1", _left.Active.Name);
        Assert.Equal("5", _spaces.Find("previous").Name);
        Assert.Equal("7", _right.Active.Name);
    }

    [Fact]
    public void Monitor_selectors_and_swaps_preserve_unique_visible_workspaces()
    {
        _spaces.Add([_left, _right]);
        Assert.Same(_right, _spaces.ResolveOutput("right"));
        Assert.Same(_right, _spaces.ResolveOutput("DISPLAY1"));
        Assert.Same(_left, _spaces.ResolveOutput("1"));
        Assert.Null(_spaces.ResolveOutput("up"));
        Assert.Null(_spaces.ResolveOutput("Y1"));
        Assert.Same(_left, _spaces.ResolveOutput("left", _right));
        _spaces.SwapActive(_right);
        Assert.Equal(("2", "1"), (_left.Active.Name, _right.Active.Name));
        Assert.Same(_left, _left.Active.Output);
        Assert.Same(_right, _right.Active.Output);
        _spaces.Remove(_right);
        Assert.Same(_left, Assert.Single(_spaces.All, w => w.Visible).Output);
    }

    [Fact]
    public void New_monitor_cannot_take_a_saved_workspace_or_create_number_100()
    {
        _spaces.Add([_left, _right], ["", "1"]);
        Assert.Equal(("2", "1"), (_left.Active.Name, _right.Active.Name));
        for (int n = 1; n <= 99; n++) _spaces.Assign(n, _spaces[n.ToString()]);
        var third = new Output("third");
        _spaces.Add([third]);
        Assert.Equal("3", third.Active.Name);
        Assert.All(_spaces.All, w => Assert.True(Workspace.IsName(w.Name)));
    }

    [Fact]
    public void Occupied_wraps_and_empty_never_displaces_a_visible_workspace()
    {
        _spaces.Add([_left, _right]);
        _spaces.Assign(1, _spaces["3"]);
        _spaces.Assign(2, _spaces["97"]);
        Assert.Equal("4", _spaces.Find("empty").Name);
        Assert.Equal("97", _spaces.Find("prevoccupied").Name);
        Assert.Equal("3", _spaces.Find("nextoccupied").Name);
        _spaces.Show(_spaces["97"]);
        Assert.Equal("3", _spaces.Find("nextoccupied").Name);
    }

    [Fact]
    public void Floating_snap_uses_facing_edges_and_keeps_the_title_reachable()
    {
        Rect work = new(-1500, 100, 1500, 900);
        Rect frame = new(-1496, 105, 400, 300);
        Assert.Equal(frame.Moved(-4, -5), Geometry.Snap(frame, work, [], 10, 8));
        Assert.Equal(frame, Geometry.Snap(frame, work, [], 0, 8));
        var other = new Rect(-800, 400, 180, 120);
        frame = new(-610, 410, 300, 200);
        Assert.Equal(frame.Moved(-2, 0), Geometry.Snap(frame, work, [other], 6, 8));
        Assert.Equal(frame, Geometry.Snap(frame, work, [other.Moved(0, 300)], 6, 8));
        Assert.Equal(new Rect(-64, 100, 900, 300), new Rect(4200, -500, 900, 300).Reachable(work));
    }

    [Theory]
    [InlineData(-20, 100, Direction.Right)]
    [InlineData(-399, 100, Direction.Left)]
    [InlineData(-200, 5, Direction.Up)]
    [InlineData(-200, 190, Direction.Down)]
    [InlineData(-200, 100, null)]
    [InlineData(100, 20, null)]
    public void Edge_drop_uses_relative_distance_on_each_axis(int x, int y, Direction? side)
        => Assert.Equal(side, Geometry.DropSide(new Rect(-400, 0, 400, 200), x, y));

    [Fact]
    public void Edge_drop_reparents_one_leaf_and_preserves_launch_side()
    {
        var tree = new HyprWin.Core.Layouts.DwindleLayout { Preselect = Direction.Down };
        tree.Add(1, 0);
        tree.Add(2, 1);
        tree.Add(3, 2);
        Assert.False(tree.MoveBeside(2, 2, Direction.Right));
        Assert.False(tree.MoveBeside(2, 4, Direction.Left));
        Assert.True(tree.MoveBeside(3, 1, Direction.Up));
        var frames = tree.Arrange(new(0, 0, 200, 100)).ToDictionary(item => item.Window, item => item.Box);
        Assert.Equal(new Rect(0, 0, 100, 50), frames[3]);
        Assert.Equal(new Rect(0, 50, 100, 50), frames[1]);
        Assert.Equal(new Rect(100, 0, 100, 100), frames[2]);
        Assert.Equal(Direction.Down, tree.Preselect);
    }

    [Theory]
    [InlineData("focuswindow", "0", false)]
    [InlineData("focuswindow", "1234", true)]
    [InlineData("workspace", "previous", true)]
    [InlineData("workspace", "empty", true)]
    [InlineData("workspace", "prevoccupied", true)]
    [InlineData("cycle", "last", true)]
    [InlineData("groupwindow", "left", true)]
    [InlineData("groupwindow", "diagonal", false)]
    [InlineData("changegroupactive", "prev", true)]
    [InlineData("ungroup", "next", false)]
    [InlineData("preselect", "down", true)]
    [InlineData("preselect", "diagonal", false)]
    [InlineData("pin", "yes", false)]
    [InlineData("layout", "grid", true)]
    public void Dispatch_arguments_are_checked(string command, string arg, bool accepted)
        => Assert.Equal(accepted, Commands.Problem(command, arg) is null);
}
