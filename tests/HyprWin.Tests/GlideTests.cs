using HyprWin.Core;

namespace HyprWin.Tests;

public class GlideTests
{
    [Fact]
    public void One_real_move_needs_evidence_of_a_cover()
    {
        var from = new Rect(0, 0, 640, 480);
        var probe = new GlideProbe(1, from);
        probe.Position(from);
        Assert.False(probe.Valid(true, true, 1));
        probe.Position(from.Moved(660, 0));
        Assert.True(probe.Valid(true, true, 2));
        Assert.False(probe.Valid(true, false, 2));
        Assert.False(probe.Valid(false, true, 2));
        for (int i = 1; i <= 5; i++) probe.Position(from.Moved(660 + i, 0));
        Assert.False(probe.Valid(true, true, 6));
        Assert.True(probe.Valid(true, false, 6));
        Assert.True(probe.Valid(false, false, 6));
    }
}
