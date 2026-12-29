namespace HyprWin.Core.Layouts;

/// <summary>One or more master windows on the left, the others stacked on the right.</summary>
public sealed class MasterLayout(double ratio, int masterCount) : OrderedLayout
{
    private double _ratio = ratio;
    private int _width = 1, _height = 1;
    // Shares belong to slots, so a swap preserves the split positions.
    private readonly Dictionary<int, double> _lines = [];

    private readonly Dictionary<int, double> _temporary = [];
    private Dictionary<int, double> Lines => HasSuspended ? _temporary : _lines;
    protected override void VisibilityChanged() => _temporary.Clear();
    protected override void SlotsChanged(int index, bool added)
    {
        _temporary.Clear();
        if (_lines.Count == 0) return;
        int count = Windows.Count();
        int old = count + (added ? -1 : 1);
        // Normalize surviving shares independently in each column. A newly
        // appended or promoted slot gets the old average weight.
        var saved = new Dictionary<int, double>(_lines);
        _lines.Clear();
        Rebuild(0, Math.Min(old, masterCount), Math.Min(count, masterCount));
        Rebuild(masterCount, old - masterCount, count - masterCount);

        void Rebuild(int first, int before, int after)
        {
            if (after < 2 || before < 1) return;
            double At(int i) => saved.GetValueOrDefault(first + i, (double)i / before);
            double[] weights = new double[after];
            for (int i = 0; i < after; i++)
            {
                int source = !added && first + i >= index ? i + 1 : i;
                weights[i] = source < before ? At(source + 1) - At(source) : 1.0 / before;
            }
            double total = weights.Sum(), cumulative = 0;
            for (int i = 1; i < after; i++)
                _lines[first + i] = (cumulative += weights[i - 1]) / total;
        }
    }

    public override LayoutState Capture() =>
        new(LayoutType.Master, Windows.Select(w => (long)w).ToArray(), Ratio: _ratio, Masters: masterCount, Lines: new(_lines));

    internal bool Restore(LayoutState state)
    {
        if (state.Masters != masterCount || !(state.Ratio is >= 0 and <= 1)) return false;
        _ratio = state.Ratio;
        if (state.Lines is null) return true;
        foreach (var (index, value) in state.Lines)
        {
            if (index <= 0 || index >= state.Order.Length || index == masterCount || !(value is > 0 and < 1)) return false;
            _lines[index] = value;
        }
        // Validate raw shares before rounding or protecting one-pixel slots.
        int firstCount = Math.Min(masterCount, state.Order.Length);
        bool Ordered(int first, int count)
        {
            for (int i = 1; i <= count; i++)
                if (Line(first, count, i) <= Line(first, count, i - 1)) return false;
            return true;
        }
        return Ordered(0, firstCount) && Ordered(firstCount, state.Order.Length - firstCount);
    }

    public override bool MoveEdge(nint window, Direction edge, int delta)
    {
        var windows = Visible;
        int index = windows.IndexOf(window);
        if (index < 0) return false;
        if (edge is Direction.Up or Direction.Down)
        {
            int first = index < masterCount ? 0 : masterCount;
            int count = (first == 0 ? Math.Min(windows.Count, masterCount) : windows.Count - masterCount);
            int line = index - first + (edge == Direction.Down ? 1 : 0);
            if (line <= 0 || line >= count) return false;
            double At(int i) => Line(first, count, i);
            double min = Math.Min(1.0 / _height, (At(line + 1) - At(line - 1)) / 2);
            Lines[first + line] = Math.Clamp(At(line) + (double)delta / _height,
                At(line - 1) + min, Math.Max(At(line - 1) + min, At(line + 1) - min));
            return true;
        }
        if (windows.Count <= masterCount || edge != (index < masterCount ? Direction.Right : Direction.Left)) return false;
        double pixel = 1.0 / Math.Max(2, _width);
        _ratio = Math.Clamp(_ratio + (double)delta / _width, pixel, 1 - pixel);
        return true;
    }

    public override IReadOnlyList<(nint Window, Rect Box)> Arrange(Rect area)
    {
        var windows = Visible;
        _height = Math.Max(1, area.Height);
        _width = Math.Max(1, area.Width);
        if (windows.Count <= masterCount) return Stack(windows, 0, windows.Count, area).ToList();
        int split = (int)Math.Round(area.Width * _ratio);
        if (area.Width >= 2) split = Math.Clamp(split, 1, area.Width - 1);
        return Stack(windows, 0, masterCount, area with { Width = split })
            .Concat(Stack(windows, masterCount, windows.Count - masterCount, area with { X = area.X + split, Width = area.Width - split })).ToList();
    }

    private double Line(int first, int count, int i) => Lines.GetValueOrDefault(first + i, (double)i / count);

    private IEnumerable<(nint, Rect)> Stack(List<nint> windows, int first, int count, Rect box)
    {
        int y = 0;
        for (int i = 0; i < count; i++)
        {
            int end = (int)Math.Round(box.Height * Line(first, count, i + 1));
            if (box.Height >= count) end = Math.Clamp(end, y + 1, box.Height - (count - i - 1));
            yield return (windows[first + i], box with { Y = box.Y + y, Height = end - y });
            y = end;
        }
    }
}
