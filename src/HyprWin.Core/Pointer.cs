using HyprWin.Core.Layouts;

namespace HyprWin.Core;

/// <summary>All drag coordinates are physical pixels. Pick the edges once, even if the cursor crosses the centre.</summary>
public sealed class PointerDrag(Rect frame, int startX, int startY, int threshold)
{
    private readonly bool _left = startX < frame.X + frame.Width / 2;
    private readonly bool _top = startY < frame.Y + frame.Height / 2;
    private readonly (int X, int Y) _origin = (startX, startY);
    private int _lastX = startX, _lastY = startY;

    public bool Started { get; private set; }
    public (int X, int Y) Delta => (_lastX - _origin.X, _lastY - _origin.Y);

    public bool Advance(int x, int y, out int dx, out int dy)
    {
        dx = x - _lastX;
        dy = y - _lastY;
        if (dx == 0 && dy == 0) return false;
        if (!Started && Math.Max(Math.Abs(dx), Math.Abs(dy)) < threshold) return false;
        Started = true;
        (_lastX, _lastY) = (x, y);
        return true;
    }

    public Rect Position(bool resize, int minimum, Rect? bounds = null)
    {
        var (x, y) = Delta;
        if (!resize) return frame.Moved(x, y);
        bool left = _left, top = _top;
        if (bounds is { } area)
        {
            // Mirror Resize's opposite-edge rule without changing the live layout.
            left = frame.X > area.X && (left || frame.Right >= area.Right);
            top = frame.Y > area.Y && (top || frame.Bottom >= area.Bottom);
            if (!left && frame.Right >= area.Right) x = 0;
            if (!top && frame.Bottom >= area.Bottom) y = 0;
            x = left ? Math.Max(x, area.X - frame.X) : Math.Min(x, area.Right - frame.Right);
            y = top ? Math.Max(y, area.Y - frame.Y) : Math.Min(y, area.Bottom - frame.Bottom);
        }
        int width = Math.Max(Math.Min(frame.Width, minimum), frame.Width + (left ? -x : x));
        int height = Math.Max(Math.Min(frame.Height, minimum), frame.Height + (top ? -y : y));
        return new(left ? frame.Right - width : frame.X, top ? frame.Bottom - height : frame.Y, width, height);
    }

    public bool Resize(ILayout layout, nint hwnd, int dx, int dy)
    {
        // On an outside edge use the opposite split so either half of a tile can resize it.
        bool moved = dx != 0 && (layout.MoveEdge(hwnd, _left ? Direction.Left : Direction.Right, dx)
            || layout.MoveEdge(hwnd, _left ? Direction.Right : Direction.Left, dx));
        if (dy != 0) moved |= layout.MoveEdge(hwnd, _top ? Direction.Up : Direction.Down, dy)
            || layout.MoveEdge(hwnd, _top ? Direction.Down : Direction.Up, dy);
        return moved;
    }
}

/// <summary>Accumulate high-resolution wheel deltas within one gesture.</summary>
public sealed class WheelSteps
{
    private int _remainder;
    private uint _time;

    public int Add(int delta, uint time)
    {
        if (unchecked(time - _time) > 400 || Math.Sign(_remainder) != Math.Sign(delta)) _remainder = 0;
        _time = time;
        _remainder += delta;
        int steps = _remainder / 120;
        _remainder %= 120;
        return steps;
    }
}
