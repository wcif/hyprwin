using static HyprWin.Win32.Native;

namespace HyprWin.Win32;

/// <summary>
/// Opacity for other programs' windows. That needs the layered style, and changing a style sends messages to the
/// window and waits for the answer, so <see cref="Add"/> and <see cref="Remove"/> must not run on the main thread.
/// </summary>
internal static class Layered
{
    // An app-owned, constant-alpha surface can join a workspace slide without
    // changing its style. Never take over color keys or per-pixel transparency.
    public static bool SimpleAlpha(nint hwnd, byte value) =>
        GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags) && flags == LWA_ALPHA && alpha == value;

    /// <returns>False if the app already uses the style for itself, hangs, or Windows does not allow it.</returns>
    public static bool Add(nint hwnd, byte alpha)
    {
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((style & WS_EX_LAYERED) != 0 || IsHungAppWindow(hwnd)) return false;
        TraceWrite?.Invoke("LayerAdd", hwnd);
        SetWindowLong(hwnd, GWL_EXSTYLE, style | (int)WS_EX_LAYERED);
        if (SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA)) return true;
        if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0) Remove(hwnd);
        return false;
    }

    public static void Remove(nint hwnd)
    {
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA); // first: this alone already makes it fully visible
        if (IsHungAppWindow(hwnd)) return;
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) & ~(int)WS_EX_LAYERED);
        TraceWrite?.Invoke("LayerRemoveRedraw", hwnd);
        RedrawWindow(hwnd, 0, 0, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_FRAME);
    }
}
