namespace HyprWin.Core.Layouts;

/// <summary>Linear slots shared by master and the equal-size layouts.</summary>
public abstract class OrderedLayout : ILayout
{
    private readonly List<nint> _windows = [];
    private readonly HashSet<nint> _suspended = [];
    public IEnumerable<nint> Windows => _windows;
    protected List<nint> Visible => _suspended.Count == 0 ? _windows : _windows.Where(w => !_suspended.Contains(w)).ToList();
    protected bool HasSuspended => _suspended.Count > 0;

    protected virtual void SlotsChanged(int index, bool added) { }
    protected virtual void VisibilityChanged() { }

    public void Add(nint window, nint near)
    {
        if (_windows.Contains(window)) return;
        _windows.Add(window);
        SlotsChanged(_windows.Count - 1, true);
    }

    public void Remove(nint window)
    {
        _suspended.Remove(window);
        int index = _windows.IndexOf(window);
        if (index < 0) return;
        _windows.RemoveAt(index);
        SlotsChanged(index, false);
    }

    public void Suspend(nint window, bool suspended)
    {
        if (suspended ? _windows.Contains(window) && _suspended.Add(window) : _suspended.Remove(window))
            VisibilityChanged();
    }

    public void ReplaceWindow(nint old, nint replacement)
    {
        int index = _windows.IndexOf(old);
        if (index < 0 || _windows.Contains(replacement)) return;
        _windows[index] = replacement;
        if (_suspended.Remove(old)) _suspended.Add(replacement);
    }

    public void Swap(nint a, nint b)
    {
        int i = _windows.IndexOf(a), j = _windows.IndexOf(b);
        if (i >= 0 && j >= 0) (_windows[i], _windows[j]) = (b, a);
    }

    public abstract bool MoveEdge(nint window, Direction edge, int delta);
    public abstract IReadOnlyList<(nint Window, Rect Box)> Arrange(Rect area);
    public abstract LayoutState Capture();
}

/// <summary>Balanced rows, columns or a single pile. Monocle uses normal Z-order, so Alt+Tab still works.</summary>
public sealed class GridLayout(LayoutType type) : OrderedLayout
{
    public override bool MoveEdge(nint window, Direction edge, int delta) => false;
    public override LayoutState Capture() => new(type, Windows.Select(w => (long)w).ToArray());

    public override IReadOnlyList<(nint Window, Rect Box)> Arrange(Rect area)
    {
        var windows = Visible;
        int count = windows.Count;
        if (count == 0) return [];
        if (type == LayoutType.Monocle) return windows.Select(w => (w, area)).ToList();
        int rows = type switch
        {
            LayoutType.Rows => count,
            LayoutType.Columns => 1,
            _ => Math.Clamp((int)Math.Round(Math.Sqrt(count * (double)area.Height / Math.Max(1, area.Width))), 1, count),
        };
        List<(nint, Rect)> result = [];
        int index = 0;
        for (int row = 0; row < rows; row++)
        {
            int columns = count / rows + (row < count % rows ? 1 : 0);
            int top = area.Y + row * area.Height / rows;
            int bottom = area.Y + (row + 1) * area.Height / rows;
            for (int col = 0; col < columns; col++)
            {
                int left = area.X + col * area.Width / columns;
                int right = area.X + (col + 1) * area.Width / columns;
                result.Add((windows[index++], new Rect(left, top, right - left, bottom - top)));
            }
        }
        return result;
    }
}
