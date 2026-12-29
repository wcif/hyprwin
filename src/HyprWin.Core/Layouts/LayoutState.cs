namespace HyprWin.Core.Layouts;

public sealed record SplitState(long First, long Second, bool SideBySide, bool Manual, double Ratio);

/// <summary>A saved layout never introduces windows. Only a verified set of current handles can be restored.</summary>
public sealed record LayoutState(LayoutType Type, long[] Order, SplitState[]? Splits = null,
    double Ratio = 0.5, int Masters = 1, Dictionary<int, double>? Lines = null)
{
    public ILayout? Restore(Config config, IEnumerable<nint> live)
    {
        if (!Enum.IsDefined(Type) || Order is not { Length: > 0 and <= 4096 }) return null;
        var expected = live.ToHashSet();
        if (expected.Count != Order.Length || Order.Any(w => w == 0 || !expected.Remove((nint)w))) return null;
        var layout = config.CreateLayout(Type);
        if (layout is DwindleLayout dwindle) return dwindle.Restore(this) ? dwindle : null;
        foreach (long id in Order) layout.Add((nint)id, 0);
        if (layout is MasterLayout master && !master.Restore(this)) return null;
        return layout;
    }
}
