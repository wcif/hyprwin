namespace HyprWin.Core.Layouts;

/// <summary>
/// Divides an area between windows. Layouts know nothing about gaps, borders or Win32:
/// they only see opaque window ids and hand back boxes that exactly cover the area.
/// </summary>
public interface ILayout
{
    /// <summary>Slot order, including minimized windows. Arrange skips suspended slots.</summary>
    IEnumerable<nint> Windows { get; }
    void Suspend(nint window, bool suspended);
    void ReplaceWindow(nint old, nint replacement);
    LayoutState Capture();

    /// <summary>Adds a window, next to <paramref name="near"/> if that window is in the layout.</summary>
    void Add(nint window, nint near);

    void Remove(nint window);

    void Swap(nint a, nint b);

    /// <summary>Moves one edge of a window by <paramref name="delta"/> pixels (positive = right/down). False if no split has that edge.</summary>
    bool MoveEdge(nint window, Direction edge, int delta);

    IReadOnlyList<(nint Window, Rect Box)> Arrange(Rect area);
}
