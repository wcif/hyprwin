using HyprWin.Core;
using HyprWin.Core.Layouts;

namespace HyprWin.Tests;

public class WorkspacePropertyTests
{
    [Theory]
    [InlineData(LayoutType.Dwindle, 17763)]
    [InlineData(LayoutType.Master, 19045)]
    public void Every_operation_preserves_ownership_geometry_and_focus(LayoutType kind, int seed)
    {
        var random = new Random(seed);
        var config = new Config { Layout = kind };
        var spaces = new Workspaces(config);
        // Independent of both Workspace.Windows and the layout leaves, including off-screen windows.
        var owners = new Dictionary<nint, string>();
        var monitors = new[] { new Rect(0, 0, 1920, 1040), new Rect(-1440, -200, 1440, 860), new Rect(1920, 80, 1080, 1880) };
        Output Display(int i) => new($"screen-{i}") { WorkArea = monitors[i], Bounds = monitors[i] };
        spaces.Add([Display(0), Display(1)]);
        for (int step = 1; step <= 10_000; step++)
        {
            var here = spaces.Focused.Active;
            var members = here.Windows.Order().ToArray();
            int count = members.Length;
            nint id = count == 0 ? 0 : members[random.Next(count)];
            int op = random.Next(10);
            if (count == 0 && op < 6) op = 0;
            if (count >= 8 && op == 0) op = 2;
            try
            {
                switch (op)
                {
                    case 0:
                    case 1 when count < 8:
                        spaces.Assign(step, here);
                        owners.Add(step, here.Name);
                        if (here.Layout is DwindleLayout tree) tree.Open(step, here.LastFocused);
                        else here.Layout.Add(step, here.LastFocused);
                        here.LastFocused = step;
                        break;
                    case 1:
                    case 2:
                        here.Layout.Remove(id);
                        here.Windows.Remove(id);
                        owners.Remove(id);
                        // Close and foreground events belong to the Windows layer, not Core.
                        if (here.LastFocused == id) here.LastFocused = members.FirstOrDefault(w => w != id);
                        break;
                    case 3:
                        var target = spaces[(1 + (int.Parse(here.Name) + random.Next(9)) % 10).ToString()];
                        here.Layout.Remove(id);
                        var previous = here.LastFocused;
                        spaces.Assign(id, target);
                        Assert.Equal(previous == id ? 0 : previous, here.LastFocused);
                        if (previous == id) here.LastFocused = members.FirstOrDefault(w => w != id);
                        owners[id] = target.Name;
                        target.Layout.Add(id, target.LastFocused);
                        target.LastFocused = id;
                        spaces.Show(target);
                        break;
                    case 4:
                        here.Layout.MoveEdge(id, (Direction)random.Next(4), random.Next(-120, 121));
                        break;
                    case 5:
                        if (count > 1)
                        {
                            var other = members.First(w => w != id);
                            if (here.Layout is DwindleLayout d && random.Next(2) == 0)
                                d.MoveBeside(id, other, (Direction)random.Next(4));
                            else here.Layout.Swap(id, other);
                        }
                        here.LastFocused = id;
                        break;
                    case 6:
                        spaces.Show(spaces.Find(random.Next(1, 11).ToString()));
                        break;
                    case 7:
                        spaces.Show(spaces.Find("previous"));
                        break;
                    case 8:
                        var screen = Display(random.Next(monitors.Length));
                        var attached = spaces.Outputs.SingleOrDefault(o => o.Device == screen.Device);
                        if (attached is null) spaces.Add([screen]);
                        else spaces.Remove(attached);
                        break;
                    case 9:
                        var output = spaces.Outputs[random.Next(spaces.Outputs.Count)];
                        if (random.Next(2) == 0) spaces.SwapActive(output);
                        else spaces.Show(output.Active);
                        break;
                }
                Verify(spaces, owners, config);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{kind} seed {seed}, step {step}, op {op}, workspace {here.Name}, window {id}", error);
            }
        }
    }

    private static void Verify(Workspaces spaces, Dictionary<nint, string> owners, Config config)
    {
        Assert.Contains(spaces.Focused, spaces.Outputs);
        Assert.Same(spaces.Focused, spaces.Focused.Active.Output);
        foreach (var output in spaces.Outputs)
        {
            Assert.True(output.Active.Visible);
            Assert.Same(output, output.Active.Output);
        }

        var seen = new HashSet<nint>();
        var visible = new List<Rect>();
        foreach (var space in spaces.All)
        {
            Assert.Equal(space.Output?.Active == space, space.Visible);
            if (space.Output is { } output) Assert.Contains(output, spaces.Outputs);
            if (space.Windows.Count == 0) Assert.Equal(0, space.LastFocused);
            else Assert.Contains(space.LastFocused, space.Windows);
            foreach (var id in space.Windows)
            {
                if (!seen.Add(id)) Assert.Fail($"Duplicate window {id}");
                Assert.Equal(owners[id], space.Name);
            }
            var expected = space.Windows.Order().ToArray();
            Assert.Equal(expected, space.Layout.Windows.Order());
            if (expected.Length == 0) continue;
            var area = Assert.IsType<Output>(space.Output).WorkArea;
            var boxes = space.Layout.Arrange(area);
            Assert.Equal(expected, boxes.Select(b => b.Window).Order());
            var frames = space.Visible ? visible : new List<Rect>();
            foreach (var (_, box) in boxes)
            {
                var frame = Geometry.ApplyGaps(box, area, config.GapsIn, config.GapsOut);
                Assert.True(box.Width > 0 && box.Height > 0 && frame.Width > 0 && frame.Height > 0);
                if (frame.X < area.X || frame.Y < area.Y || frame.Right > area.Right || frame.Bottom > area.Bottom)
                    Assert.Fail($"{frame} outside {area}");
                foreach (var other in frames)
                    if (frame.Right > other.X && frame.X < other.Right && frame.Bottom > other.Y && frame.Y < other.Bottom)
                        Assert.Fail($"{frame} overlaps {other}");
                frames.Add(frame);
            }
        }
        Assert.Equal(owners.Count, seen.Count);
    }
}
