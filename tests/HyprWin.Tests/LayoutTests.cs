using HyprWin.Core;
using HyprWin.Core.Layouts;

namespace HyprWin.Tests;

public class LayoutTests
{
    private static readonly Rect Area = new(100, 50, 1600, 900);

    [Theory]
    [InlineData(LayoutType.Dwindle)]
    [InlineData(LayoutType.Master)]
    public void Thin_tiles_have_only_a_pixel_floor(LayoutType kind)
    {
        var layout = new Config { MasterRatio = 0.5 }.CreateLayout(kind);
        layout.Add(1, 0);
        layout.Add(2, 1);
        layout.Arrange(Area);
        Assert.True(layout.MoveEdge(1, Direction.Right, -799));
        var thin = layout.Arrange(Area).Single(b => b.Window == 1).Box;
        Assert.Equal(1, thin.Width);
        Assert.Equal(1, Geometry.ApplyGaps(thin, Area, 12, 24).Width);
        Assert.NotNull(layout.Capture().Restore(new Config(), layout.Windows));
    }

    [Fact]
    public void Deep_forced_splits_redistribute_before_rounding_a_leaf_to_zero()
    {
        var tree = new DwindleLayout(SplitDirection.Right);
        for (int i = 1; i <= 40; i++) tree.Add(i, i - 1);
        var area = new Rect(-1920, -50, 1920, 1080);
        var boxes = tree.Arrange(area);
        Assert.Equal(40, boxes.Count);
        Assert.All(boxes, b => Assert.True(b.Box.Width > 0));
        var frames = tree.Arrange(area, 31).Select(b => Geometry.ApplyGaps(b.Box, area, 8, 15)).ToArray();
        Assert.Equal((-1905, -15), (frames[0].X, frames[^1].Right));
        Assert.All(frames.Zip(frames.Skip(1)), p => Assert.True(p.First.Right + 16 <= p.Second.X));
    }

    [Fact]
    public void Master_preserves_resized_stack_shares_through_open_and_close()
    {
        var layout = new MasterLayout(.5, 1);
        for (int i = 1; i <= 3; i++) layout.Add(i, 0);
        Boxes(layout);
        layout.MoveEdge(1, Direction.Right, 120);
        layout.MoveEdge(2, Direction.Down, 90);
        var before = Boxes(layout);
        layout.Add(4, 3);
        var during = Boxes(layout);
        Assert.Equal(3 * during[3].Height, 2 * during[2].Height);
        layout.Remove(4);
        Assert.Equal(before, Boxes(layout));
    }

    private static DwindleLayout With(int count)
    {
        var layout = new DwindleLayout();
        for (nint w = 1; w <= count; w++) layout.Add(w, w - 1); // like opening windows one after another
        return layout;
    }

    private static Dictionary<nint, Rect> Boxes(ILayout layout) => layout.Arrange(Area).ToDictionary(p => p.Window, p => p.Box);

    [Fact]
    public void Refocusing_an_older_leaf_splits_only_that_leaf_on_its_long_axis()
    {
        var layout = With(2);
        var other = Boxes(layout)[2];
        layout.Add(3, 1);
        var tall = Boxes(layout);
        Assert.Equal(other, tall[2]);
        Assert.Equal(new Rect(100, 50, 800, 450), tall[1]);
        Assert.Equal(new Rect(100, 500, 800, 450), tall[3]);
        layout.Add(4, 1);
        var wide = Boxes(layout);
        Assert.Equal(other, wide[2]);
        Assert.Equal(tall[3], wide[3]);
        Assert.Equal(new Rect(100, 50, 400, 450), wide[1]);
        Assert.Equal(new Rect(500, 50, 400, 450), wide[4]);
    }

    [Fact]
    public void Splits_alternate_and_shrink_towards_the_newest_window()
    {
        var boxes = Boxes(With(4));
        Assert.Equal(new Rect(100, 50, 800, 900), boxes[1]);
        Assert.Equal(new Rect(900, 50, 800, 450), boxes[2]);
        Assert.Equal(new Rect(900, 500, 400, 450), boxes[3]);
        Assert.Equal(new Rect(1300, 500, 400, 450), boxes[4]);
    }

    [Theory]
    [InlineData(LayoutType.Dwindle, SplitDirection.Auto, false)]
    [InlineData(LayoutType.Dwindle, SplitDirection.Auto, true)]
    [InlineData(LayoutType.Dwindle, SplitDirection.Down, false)]
    [InlineData(LayoutType.Master, SplitDirection.Auto, false)]
    public void Any_sequence_of_changes_covers_the_area_exactly_without_overlap(LayoutType kind, SplitDirection direction, bool preserve)
    {
        var random = new Random(1);
        var layout = new Config { SplitDirection = direction, PreserveSplit = preserve, MasterCount = 2 }.CreateLayout(kind);
        List<nint> open = [];
        for (nint step = 1; step <= 500; step++)
        {
            nint Any() => open[random.Next(open.Count)];
            switch (open.Count == 0 ? 0 : random.Next(open.Count > 8 ? 1 : 0, 4))
            {
                case 0: layout.Add(step, open.Count == 0 ? 0 : Any()); open.Add(step); break;
                case 1: var gone = Any(); layout.Remove(gone); open.Remove(gone); break;
                case 2: layout.Swap(Any(), Any()); break;
                case 3: layout.MoveEdge(Any(), (Direction)random.Next(4), random.Next(-80, 80)); break;
            }
            var boxes = Boxes(layout);
            Assert.Equal(open.Order(), boxes.Keys.Order());
            if (open.Count == 0) continue;
            Assert.Equal((long)Area.Width * Area.Height, boxes.Values.Sum(b => (long)b.Width * b.Height));
            foreach (var a in boxes)
                foreach (var b in boxes.Where(b => b.Key > a.Key))
                    Assert.False(a.Value.X < b.Value.Right && b.Value.X < a.Value.Right
                        && a.Value.Y < b.Value.Bottom && b.Value.Y < a.Value.Bottom);
        }
    }

    [Fact]
    public void Manual_split_only_rotates_the_parent_and_survives_reflow()
    {
        var layout = With(3);
        var before = Boxes(layout);
        Assert.True(layout.ToggleSplit(3));
        var after = Boxes(layout);
        Assert.Equal(before[1], after[1]);
        Assert.Equal(after[2].Y, after[3].Y);
        Assert.Equal(after[2].Right, after[3].X);
        Assert.Equal(after, Boxes(layout));
        Assert.True(layout.ToggleSplit(2));
        Assert.Equal(before, Boxes(layout));
        Assert.False(layout.ToggleSplit(99));
        Assert.False(With(1).ToggleSplit(1));
    }

    [Fact]
    public void Swap_exchanges_boxes()
    {
        var layout = With(3);
        var before = Boxes(layout);
        layout.Swap(1, 3);
        var after = Boxes(layout);
        Assert.Equal((before[1], before[2], before[3]), (after[3], after[2], after[1]));
    }

    [Fact]
    public void Dragging_an_edge_moves_the_split_it_belongs_to_and_outer_edges_stay_put()
    {
        var layout = With(3);
        Boxes(layout);
        layout.MoveEdge(3, Direction.Left, -50); // 3 is bottom right: its left edge is the root split
        layout.MoveEdge(2, Direction.Up, 40);     // the top of the screen
        var boxes = Boxes(layout);
        Assert.Equal(750, boxes[1].Width);
        Assert.Equal(850, boxes[2].Width);
        Assert.Equal(450, boxes[2].Height);
    }

    [Fact]
    public void Preserve_split_keeps_the_direction_when_the_box_changes_shape()
    {
        foreach (bool preserve in new[] { false, true })
        {
            var layout = new DwindleLayout(preserveSplit: preserve);
            for (nint w = 1; w <= 3; w++) layout.Add(w, w - 1);
            Boxes(layout); // 2 above 3
            layout.MoveEdge(1, Direction.Right, -400); // now their box is wide
            var boxes = Boxes(layout);
            Assert.Equal(preserve, boxes[2].X == boxes[3].X);
        }
    }

    [Fact]
    public void Master_has_masters_left_and_a_stack_right()
    {
        var layout = new MasterLayout(0.5, 1);
        layout.Add(1, 0);
        Assert.Equal(Area, Boxes(layout)[1]);
        layout.Add(2, 1);
        layout.Add(3, 2);
        Assert.True(layout.MoveEdge(3, Direction.Left, 100));
        Assert.True(layout.MoveEdge(3, Direction.Up, 100));
        var boxes = Boxes(layout);
        Assert.Equal(new Rect(100, 50, 900, 900), boxes[1]);
        Assert.Equal(new Rect(1000, 50, 700, 550), boxes[2]);
        Assert.Equal(new Rect(1000, 600, 700, 350), boxes[3]);
    }

    [Fact]
    public void Gaps_are_outer_at_the_screen_edge_and_inner_between_windows()
    {
        var boxes = Boxes(With(2)).Values.Select(b => Geometry.ApplyGaps(b, Area, 5, 10)).ToList();
        Assert.Equal(new Rect(110, 60, 785, 880), boxes[0]);
        Assert.Equal(new Rect(905, 60, 785, 880), boxes[1]);
    }

    [Theory]
    [InlineData(1, Direction.Right, 2)] // equally close: 2 and 3 are aligned the same, first one wins
    [InlineData(4, Direction.Left, 3)]
    [InlineData(4, Direction.Up, 2)]
    [InlineData(2, Direction.Down, 3)]
    [InlineData(3, Direction.Left, 1)]
    [InlineData(1, Direction.Left, null)]
    [InlineData(2, Direction.Right, null)] // 4 is further right, but below
    public void Focus_moves_to_the_window_next_to_it(int from, Direction direction, int? expected)
    {
        var boxes = Boxes(With(4));
        var next = Geometry.Neighbor(boxes[from], direction, boxes.Where(b => b.Key != from).Select(b => (b.Key, b.Value)));
        Assert.Equal(expected, (int?)next);
    }
}
