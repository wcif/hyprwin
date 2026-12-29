using HyprWin.Core;

namespace HyprWin.Tests;

public class AnimationTests
{
    [Fact]
    public void Window_and_open_defaults_retime_the_same_spring_to_300_ms()
    {
        Assert.Equal(300, Config.DefaultAnimations["windows"].Duration);
        Assert.Equal(300, Config.DefaultAnimations["open"].Duration);
        Assert.InRange(Spring.Sample(0, 1, 0, .328).Position, 1.0188, 1.0189);
    }

    [Fact]
    public void Critical_damping_lands_monotonically_and_both_curves_finish_at_rest()
    {
        double previous = 0;
        for (int ms = 0; ms <= Spring.Duration; ms++)
        {
            var frame = Spring.Frame(0, 1000, 0, ms / 1000.0, true);
            Assert.InRange(frame.Position, previous, 1000);
            previous = frame.Position;
        }
        foreach (bool critical in new[] { false, true })
        {
            var near = Spring.Frame(0, 1000, 0, .445, critical);
            var reverse = Spring.Frame(near.Position, -50, near.Velocity, 0, critical);
            Assert.Equal(near.Position, reverse.Position, 6);
            Assert.Equal(near.Velocity, reverse.Velocity, 6);
            Assert.Equal((1000d, 0d), Spring.Frame(0, 1000, 0, .470, critical));
        }
    }

    [Fact]
    public void Default_workspace_slide_and_border_color_follow_the_configured_curves()
    {
        var workspace = Config.DefaultAnimations["workspaces"];
        Assert.True(workspace.Slide);
        Assert.Equal((300, new Curve(.5, .5, .75, 1)), (workspace.Duration, workspace.Curve));
        var border = Config.DefaultAnimations["border"];
        Assert.Equal((539, new Curve(.23, 1, .32, 1)), (border.Duration, border.Curve));
    }

    [Fact]
    public void Spring_preserves_velocity_and_position_on_reversal()
    {
        var before = Spring.Sample(10, 900, 0, .083);
        var after = Spring.Sample(before.Position, -90, before.Velocity, 0);
        Assert.Equal(before.Position, after.Position, 8);
        Assert.Equal(before.Velocity, after.Velocity, 8);
        Assert.InRange(before.Velocity, 4000, 7000);
        Assert.Equal(-90, Spring.Sample(before.Position, -90, before.Velocity, 2).Position, 5);
        Assert.Equal(.87, Config.DefaultAnimations["open"].StartScale);
    }

    [Fact]
    public void Curves_start_at_0_end_at_1_and_match_known_values()
    {
        foreach (var curve in Config.DefaultCurves.Values) Assert.Equal((0.0, 1.0), (curve.At(0), curve.At(1)));
        Assert.Equal(0.3, new Curve(0, 0, 1, 1).At(0.3), 3);
        Assert.Equal(0.8024, new Curve(0.25, 0.1, 0.25, 1).At(0.5), 3); // CSS "ease"
        Assert.True(new Curve(0.05, 0.9, 0.1, 1.05).At(0.6) > 1);       // overshoots
    }

    [Theory]
    [InlineData(0, 0xff0000)]
    [InlineData(0.25, 0x808000)]
    [InlineData(0.5, 0x00ff00)]
    [InlineData(1, 0x0000ff)]
    public void Gradients_mix_neighbouring_colours(double position, uint expected) =>
        Assert.Equal(expected, new Gradient(0, 0xff0000, 0x00ff00, 0x0000ff).At(position));

    [Fact]
    public void A_single_colour_is_the_same_everywhere() =>
        Assert.All(new[] { 0, 0.4, 1 }, p => Assert.Equal(0x123456u, new Gradient(0, 0x123456).At(p)));

    [Fact]
    public void Opening_keeps_the_target_centre_even_on_a_negative_monitor()
    {
        var target = new Rect(-1500, 25, 1000, 500);
        Assert.Equal(new Rect(-1470, 40, 940, 470), target.Centered(0.94));
        Assert.Equal(target, target.Centered(1));
        Assert.Equal(new Rect(0, 0, 1, 1), new Rect(0, 0, 1, 1).Centered(0.5));
    }

    [Fact]
    public void Rectangles_move_all_edges_together() =>
        Assert.Equal(new Rect(50, 0, 150, 75), Rect.Lerp(new(0, 0, 100, 50), new(100, 0, 200, 100), 0.5));

    [Fact]
    public void Growing_windows_get_their_final_size_at_once_and_stay_inside()
    {
        Rect small = new(800, 450, 800, 450), large = new(0, 0, 800, 900);
        Assert.Equal((large.Width, large.Height), (Rect.Glide(small, large, 0).Width, Rect.Glide(small, large, 0).Height));
        for (int i = -1; i <= 11; i++) // curves may overshoot
        {
            var step = Rect.Glide(small, large, i / 10.0);
            Assert.Equal((0, 900), (step.Y, step.Bottom)); // it grows this way, so it fills the space from the start
            Assert.Equal((int)Math.Round(800 - 80.0 * i), step.X);
        }
        Assert.Equal(large, Rect.Glide(small, large, 1));
        Assert.Equal(Rect.Lerp(large, small, 0.3), Rect.Glide(large, small, 0.3)); // shrinking is gradual
        Assert.Equal(new Rect(0, 0, 900, 900), Rect.Glide(new(0, 0, 800, 900), new(0, 0, 900, 900), 0.1)); // only the split moves
    }
}
