namespace HyprWin.Core;

public enum Direction { Left, Right, Up, Down }

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct Rect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public Rect Moved(int x, int y) => this with { X = X + x, Y = Y + y };

    public Rect Centered(double scale)
    {
        int width = Math.Max(1, (int)Math.Round(Width * scale));
        int height = Math.Max(1, (int)Math.Round(Height * scale));
        return new(X + (Width - width) / 2, Y + (Height - height) / 2, width, height);
    }

    public Rect FitCentered(Rect preferred)
    {
        int width = Math.Clamp(preferred.Width, 1, Math.Max(1, Width));
        int height = Math.Clamp(preferred.Height, 1, Math.Max(1, Height));
        return new(X + (Width - width) / 2, Y + (Height - height) / 2, width, height);
    }

    /// <summary>Keep a usable strip of the title bar on the work area, even for oversized apps.</summary>
    public Rect Reachable(Rect area)
    {
        int grab = Math.Max(1, Math.Min(64, Math.Min(Width, area.Width)));
        return this with
        {
            X = Math.Clamp(X, area.X - Width + grab, Math.Max(area.X - Width + grab, area.Right - grab)),
            Y = Math.Clamp(Y, area.Y, Math.Max(area.Y, area.Bottom - Math.Min(40, Height))),
        };
    }

    public static Rect Lerp(Rect a, Rect b, double t)
    {
        int Mix(int from, int to) => (int)Math.Round(double.Lerp(from, to, t));
        return new Rect(Mix(a.X, b.X), Mix(a.Y, b.Y), Math.Max(1, Mix(a.Width, b.Width)), Math.Max(1, Mix(a.Height, b.Height)));
    }

    /// <summary>
    /// A step of a window animation. A side that grows has its final length from the start and only slides, because an
    /// app that is made larger every frame does not get to redraw and shows leftovers of its old content. It never
    /// leaves the space that both rectangles take up together.
    /// </summary>
    public static Rect Glide(Rect a, Rect b, double t)
    {
        var r = Lerp(a, b, t);
        var (x, width) = Side(a.X, a.Width, b.X, b.Width, r.X, r.Width);
        var (y, height) = Side(a.Y, a.Height, b.Y, b.Height, r.Y, r.Height);
        return new Rect(x, y, width, height);

        static (int, int) Side(int from, int fromLength, int to, int toLength, int now, int length)
        {
            if (toLength <= fromLength) return (now, length);
            int low = Math.Min(from, to), high = Math.Max(from + fromLength, to + toLength) - toLength;
            return (Math.Clamp(now, low, high), toLength);
        }
    }

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

public static class Geometry
{
    /// <summary>Use the outer fifth for a split. At a corner, pick the nearer edge relative to its axis.</summary>
    public static Direction? DropSide(Rect box, int x, int y)
    {
        if (!box.Contains(x, y)) return null;
        double across = (x - box.X + 0.5) / box.Width, down = (y - box.Y + 0.5) / box.Height;
        double dx = Math.Abs(across - 0.5), dy = Math.Abs(down - 0.5);
        if (Math.Max(dx, dy) < 0.3) return null;
        if (dx >= dy) return across < 0.5 ? Direction.Left : Direction.Right;
        return down < 0.5 ? Direction.Up : Direction.Down;
    }

    /// <summary>The candidate to go to when moving from <paramref name="from"/> in a direction, or null.</summary>
    public static nint? Neighbor(Rect from, Direction direction, IEnumerable<(nint Id, Rect Rect)> candidates)
    {
        // Rotate/mirror everything so the question is always "what is to the right?".
        static (int Near, int Far, int Lo, int Hi) Project(Rect r, Direction d) => d switch
        {
            Direction.Right => (r.X, r.Right, r.Y, r.Bottom),
            Direction.Left => (-r.Right, -r.X, r.Y, r.Bottom),
            Direction.Down => (r.Y, r.Bottom, r.X, r.Right),
            _ => (-r.Bottom, -r.Y, r.X, r.Right),
        };

        var f = Project(from, direction);
        bool SideBySide((int Near, int Far, int Lo, int Hi) c) => c.Lo < f.Hi && c.Hi > f.Lo;
        return candidates
            .Select(c => (c.Id, P: Project(c.Rect, direction)))
            .Where(c => c.P.Near + c.P.Far > f.Near + f.Far)
            .Where(c => SideBySide(c.P) || c.P.Near >= f.Far)              // a window below is not "to the right"
            .OrderBy(c => SideBySide(c.P) ? 0 : 1)                         // side by side beats diagonal
            .ThenBy(c => Math.Max(0, c.P.Near - f.Far))                    // then the closest one
            .ThenBy(c => Math.Abs(c.P.Lo + c.P.Hi - f.Lo - f.Hi))          // then the best aligned one
            .Select(c => (nint?)c.Id)
            .FirstOrDefault();
    }

    /// <summary>Snap independently along each axis. Only facing edges with a shared span attract.</summary>
    public static Rect Snap(Rect frame, Rect work, ReadOnlySpan<Rect> neighbors, int threshold, int gap)
    {
        if (threshold <= 0) return frame;
        int dx = threshold + 1, dy = threshold + 1;
        void X(int d) { if (Math.Abs(d) < Math.Abs(dx)) dx = d; }
        void Y(int d) { if (Math.Abs(d) < Math.Abs(dy)) dy = d; }
        X(work.X - frame.X);
        X(work.Right - frame.Right);
        Y(work.Y - frame.Y);
        Y(work.Bottom - frame.Bottom);
        foreach (var n in neighbors)
        {
            if (frame.Y < n.Bottom && frame.Bottom > n.Y)
            {
                X(n.Right + gap - frame.X);
                X(n.X - gap - frame.Right);
            }
            if (frame.X < n.Right && frame.Right > n.X)
            {
                Y(n.Bottom + gap - frame.Y);
                Y(n.Y - gap - frame.Bottom);
            }
        }
        return frame.Moved(dx > threshold ? 0 : dx, dy > threshold ? 0 : dy);
    }

    /// <summary>Shrinks a layout box: outer gap on the sides touching the area's edge, inner gap elsewhere.</summary>
    public static Rect ApplyGaps(Rect box, Rect area, int inner, int outer)
    {
        int left = box.X == area.X ? outer : inner;
        int top = box.Y == area.Y ? outer : inner;
        int right = box.Right == area.Right ? outer : inner;
        int bottom = box.Bottom == area.Bottom ? outer : inner;
        // On a tiny split shrink the gaps together instead of pushing the window outside its box.
        static void Fit(ref int a, ref int b, int length)
        {
            int available = Math.Max(0, length - 1);
            if (a + b <= available) return;
            a = (int)((long)a * available / (a + b));
            b = available - a;
        }
        Fit(ref left, ref right, box.Width);
        Fit(ref top, ref bottom, box.Height);
        return new Rect(box.X + left, box.Y + top,
            Math.Max(1, box.Width - left - right), Math.Max(1, box.Height - top - bottom));
    }
}
