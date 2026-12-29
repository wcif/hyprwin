using HyprWin.Core;

// Observe the moving client, since another tile may fall back independently.
internal sealed class GlideProbe(nint hwnd, Rect start)
{
    private Rect _last = start;
    private int _moves;
    public nint Hwnd => hwnd;
    public int Moves => Volatile.Read(ref _moves);

    // Called by the sampled window's thread for WM_WINDOWPOSCHANGED, including Z-only changes.
    public void Position(Rect frame)
    {
        if (frame == _last) return;
        _last = frame;
        Interlocked.Increment(ref _moves);
    }

    public bool Valid(bool ghostEnabled, bool covered, int distinct) =>
        covered ? ghostEnabled && Moves == 1 : Moves >= 4 && distinct >= 5;
}
