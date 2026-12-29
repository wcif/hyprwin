using HyprWin.Core;
using HyprWin.Core.Layouts;
using System.Text.Json;

namespace HyprWin.Tests;

public class LayoutStateTests
{
    private readonly Rect _area = new(-1920, -135, 1757, 943);

    [Fact]
    public void Every_layout_survives_random_suspension_and_disk_round_trips()
    {
        var config = new Config { MasterCount = 2 };
        var random = new Random(391);
        foreach (var kind in Enum.GetValues<LayoutType>())
        {
            for (int run = 1; run <= 100; run++)
            {
                var layout = config.CreateLayout(kind);
                int count = random.Next(1, 16);
                for (int i = 1; i <= count; i++) layout.Add(i, random.Next(0, i));
                layout.Arrange(_area);
                for (int i = 0; i < 8; i++)
                {
                    nint a = random.Next(1, count + 1);
                    layout.Swap(a, random.Next(1, count + 1));
                    layout.MoveEdge(a, (Direction)random.Next(4), random.Next(-300, 300));
                    if (layout is DwindleLayout d) d.ToggleSplit(a);
                }
                var before = layout.Arrange(_area);
                var json = JsonSerializer.Serialize(layout.Capture());
                var restored = JsonSerializer.Deserialize<LayoutState>(json)!.Restore(config, layout.Windows);
                Assert.NotNull(restored);
                Assert.Equal(before, restored.Arrange(_area));

                for (int i = 1; i <= count; i++)
                {
                    layout.Suspend(i, true);
                    var boxes = layout.Arrange(_area);
                    Assert.Equal(count - i, boxes.Count);
                    Assert.All(boxes, pair => Assert.True(pair.Window > i));
                    long area = (long)_area.Width * _area.Height;
                    long expected = kind == LayoutType.Monocle ? boxes.Count * area : boxes.Count == 0 ? 0 : area;
                    Assert.Equal(expected, boxes.Sum(p => (long)p.Box.Width * p.Box.Height));
                }
                for (int i = 1; i <= count; i++) layout.Suspend(i, false);
                Assert.Equal(before, layout.Arrange(_area));
            }
        }
    }

    [Fact]
    public void Recovery_cannot_resurrect_dead_handles_or_follow_cycles()
    {
        var state = new LayoutState(LayoutType.Dwindle, [3, 4], [new(3, 4, true, true, 0.25)]);
        var config = new Config();
        Assert.NotNull(state.Restore(config, [3, 4]));
        Assert.Null(state.Restore(config, [3, 5]));
        Assert.Null((state with { Order = [3, 3] }).Restore(config, [3, 4]));
        Assert.Null((state with { Splits = [new(3, 3, true, true, 0.25)] }).Restore(config, [3, 4]));
        Assert.Null((state with { Splits = [new(3, 4, true, true, double.NaN)] }).Restore(config, [3, 4]));
        Assert.Null(new LayoutState(LayoutType.Master, [1, 2, 3, 4], Lines: new() { [2] = .8, [3] = .2 }).Restore(config, [1, 2, 3, 4]));
    }

    [Theory]
    [InlineData(Direction.Left)]
    [InlineData(Direction.Right)]
    [InlineData(Direction.Up)]
    [InlineData(Direction.Down)]
    public void Preselection_only_affects_the_next_new_window(Direction side)
    {
        var layout = new DwindleLayout { Preselect = side };
        layout.Add(1, 0);
        layout.Open(2, 1);
        Assert.Null(layout.Preselect);
        var boxes = layout.Arrange(_area).ToDictionary(p => p.Window, p => p.Box);
        Assert.Equal((nint)2, Geometry.Neighbor(boxes[1], side, [((nint)2, boxes[2])]));
        Assert.True(layout.SwapSplit(2));
        layout.ReplaceWindow(2, 7);
        Assert.Equal(boxes[1], layout.Arrange(_area).Single(p => p.Window == 7).Box);
    }
}
