using HyprWin.Core;
using static HyprWin.Win32.Native;

namespace HyprWin.Win32;

/// <summary>Read-only questions about any window on the desktop.</summary>
internal static unsafe class Window
{
    /// <summary>On screen: visible, not minimized, and not cloaked (e.g. on another virtual desktop).</summary>
    public static bool IsShown(nint hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        return !IsCloaked(hwnd);
    }

    public static bool IsCloaked(nint hwnd)
    {
        int cloaked = 0;
        return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    public static Rect OuterRect(nint hwnd) => GetWindowRect(hwnd, out var r) ? ToRect(r) : default;

    private static readonly EnumWindowsProc CheckPaint = (child, pending) =>
    {
        if (!IsWindowVisible(child) || !GetUpdateRect(child, 0, 0)) return true;
        *(bool*)pending = true;
        return false;
    };

    public static bool ChildPaintPending(nint hwnd)
    {
        bool pending = false;
        EnumChildWindows(hwnd, CheckPaint, (nint)(&pending));
        return pending;
    }

    /// <summary>The bounds the user sees. GetWindowRect also includes the invisible resize border.</summary>
    public static Rect Frame(nint hwnd)
    {
        RECT r;
        return DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &r, sizeof(RECT)) == 0 ? ToRect(r) : OuterRect(hwnd);
    }

    public static string ClassName(nint hwnd)
    {
        var buffer = stackalloc char[256];
        return new(buffer, 0, GetClassName(hwnd, buffer, 256));
    }

    public static WindowInfo Info(nint hwnd)
    {
        string title = Title(hwnd);
        string cls = ClassName(hwnd);
        string process = ProcessName(hwnd);
        // UWP apps live inside a frame owned by ApplicationFrameHost; the app itself is a child window.
        if (process.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
            && FindWindowEx(hwnd, 0, "Windows.UI.Core.CoreWindow", null) is var core and not 0)
            process = ProcessName(core);
        return new WindowInfo(title, cls, process,
            (uint)GetWindowLong(hwnd, GWL_STYLE), (uint)GetWindowLong(hwnd, GWL_EXSTYLE), GetWindow(hwnd, GW_OWNER) != 0);
    }

    private static readonly uint? OwnIntegrity = Integrity((uint)Environment.ProcessId);

    public static bool HigherIntegrity(nint hwnd) =>
        GetWindowThreadProcessId(hwnd, out uint pid) != 0 && Integrity(pid) > OwnIntegrity;

    private static uint? Integrity(uint pid)
    {
        const uint QueryLimited = 0x1000, TokenQuery = 8;
        const int TokenIntegrityLevel = 25;
        var process = OpenProcess(QueryLimited, false, pid);
        if (process == 0) return null;
        try
        {
            if (OpenProcessToken(process, TokenQuery, out var token) == 0) return null;
            try
            {
                byte* label = stackalloc byte[256];
                if (GetTokenInformation(token, TokenIntegrityLevel, label, 256, out _) == 0) return null;
                var sid = *(nint*)label;
                uint count = *GetSidSubAuthorityCount(sid);
                return count == 0 ? null : *GetSidSubAuthority(sid, count - 1);
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    public static string Title(nint hwnd)
    {
        var buffer = stackalloc char[256];
        return new string(buffer, 0, GetWindowText(hwnd, buffer, 256));
    }

    private static string ProcessName(nint hwnd)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000; // also granted for elevated processes
        GetWindowThreadProcessId(hwnd, out uint pid);
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0) return "";
        var buffer = stackalloc char[1024];
        uint length = 1024;
        bool ok = QueryFullProcessImageName(process, 0, buffer, ref length);
        CloseHandle(process);
        return ok ? Path.GetFileName(new string(buffer, 0, (int)length)) : "";
    }

    public static Rect ToRect(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
}
