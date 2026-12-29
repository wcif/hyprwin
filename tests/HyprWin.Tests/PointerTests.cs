using HyprWin.Core;

namespace HyprWin.Tests;

public class PointerTests
{
    [Fact]
    public void Divider_preview_moves_the_inner_edge_and_uses_total_delta()
    {
        var drag = new PointerDrag(new(500, 0, 500, 600), 990, 590, 4);
        drag.Advance(1010, 510, out _, out _);
        drag.Advance(1040, 540, out _, out _);
        Assert.Equal((50, -50), drag.Delta);
        Assert.Equal(new Rect(550, 0, 450, 600), drag.Position(true, 100, new Rect(0, 0, 1000, 600)));
    }

    private static readonly Rect Frame = new(-800, -50, 600, 400);

    [Fact]
    public void Threshold_preserves_the_first_delta_and_move_uses_the_original_anchor()
    {
        var drag = new PointerDrag(Frame, -400, 0, 6);
        Assert.False(drag.Advance(-405, 3, out _, out _));
        Assert.False(drag.Started);
        Assert.True(drag.Advance(-406, 3, out int dx, out int dy));
        Assert.Equal((-6, 3), (dx, dy));
        Assert.True(drag.Advance(-404, -2, out dx, out dy));
        Assert.Equal((2, -5), (dx, dy));
        Assert.Equal(Frame.Moved(-4, -2), drag.Position(false, 100));
        Assert.False(drag.Advance(-404, -2, out _, out _));
    }

    [Theory]
    [InlineData(-790, 0, -780, -30, 580, 380)]
    [InlineData(-210, 0, -800, -30, 620, 380)]
    [InlineData(-790, 340, -780, -50, 580, 420)]
    [InlineData(-210, 340, -800, -50, 620, 420)]
    public void Floating_resize_anchors_the_opposite_corner(int x, int y, int left, int top, int width, int height)
    {
        var drag = new PointerDrag(Frame, x, y, 0);
        drag.Advance(x + 20, y + 20, out _, out _);
        Assert.Equal(new Rect(left, top, width, height), drag.Position(true, 100));
    }

    [Fact]
    public void Resizing_past_the_opposite_corner_never_inverts_or_drifts()
    {
        var drag = new PointerDrag(Frame, -780, -25, 0);
        drag.Advance(800, 500, out _, out _);
        Assert.Equal(new Rect(-300, 250, 100, 100), drag.Position(true, 100));
        drag.Advance(-780, -25, out _, out _);
        Assert.Equal(Frame, drag.Position(true, 100));
    }

    [Theory]
    [InlineData(LayoutType.Dwindle)]
    [InlineData(LayoutType.Master)]
    public void Dragging_a_tile_moves_adjacent_splits_on_both_axes(LayoutType kind)
    {
        var layout = new Config { MasterRatio = 0.5 }.CreateLayout(kind);
        for (int i = 1; i <= 3; i++) layout.Add(i, i - 1);
        var tile = layout.Arrange(Frame).Single(p => p.Window == 3).Box;
        var drag = new PointerDrag(tile, tile.Right - 10, tile.Bottom - 10, 4);
        Assert.True(drag.Resize(layout, 3, 20, -10));
        Assert.Equal(new Rect(-480, 140, 280, 210), layout.Arrange(Frame).Single(p => p.Window == 3).Box);
    }

    [Fact]
    public void Small_wheel_steps_accumulate_but_expire_and_reset_on_reversal()
    {
        var wheel = new WheelSteps();
        Assert.Equal(0, wheel.Add(90, 100));
        Assert.Equal(1, wheel.Add(60, 101));
        Assert.Equal(0, wheel.Add(90, 502));
        Assert.Equal(-1, wheel.Add(-120, 503));
        Assert.Equal(2, wheel.Add(240, 504));
        Assert.Equal(0, wheel.Add(60, uint.MaxValue - 1));
        Assert.Equal(1, wheel.Add(60, 1));
    }

    [Fact]
    public void Multiple_notches_wrap_in_one_transition()
    {
        var spaces = new Workspaces(new Config { Workspaces = 4 });
        spaces.Add([new Output("one")]);
        Assert.Equal("3", spaces.FindRelative(2).Name);
        Assert.Equal("2", spaces.FindRelative(-5).Name);
        Assert.Equal("1", spaces.Focused.Active.Name);
    }

    [Fact]
    public void Huge_gaps_cannot_move_a_small_tile_off_the_display()
    {
        var box = new Rect(-9, -10, 9, 10);
        var result = Geometry.ApplyGaps(box, box, 300, 1000);
        Assert.True(box.Contains(result.X, result.Y));
        Assert.Equal((1, 1), (result.Width, result.Height));
    }
}
