namespace HyprWin.Core;

/// <summary>Distinguish a mouse crossing from a tile arriving under the pointer.</summary>
public struct HoverFocus
{
    private nint _hovered, _replacement, _warping;
    private Rect _origin;

    public void Warp(nint target, Rect destination)
    {
        _hovered = _warping = target;
        _origin = destination;
        _replacement = 0;
    }

    public void Swap(Rect origin, nint replacement, int x, int y)
    {
        _warping = 0;
        _origin = origin;
        _replacement = origin.Contains(x, y) ? replacement : 0;
    }

    public void Foreground(nint hwnd)
    {
        _replacement = 0;
        if (_warping != hwnd) _warping = 0;
    }

    public bool Entered(nint hwnd, int x, int y)
    {
        if (_warping != 0)
        {
            if (hwnd != _warping && _origin.Contains(x, y)) return false;
            _warping = 0;
        }
        if (_replacement != 0 && !_origin.Contains(x, y)) _replacement = 0;
        if (hwnd == _hovered) return false;
        _hovered = hwnd;
        return hwnd != _replacement;
    }
}
