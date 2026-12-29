namespace HyprWin.Core;

public enum WindowKind { Ignore, Float, Tile }

/// <summary>What classification needs to know about a visible top-level window.</summary>
public sealed record WindowInfo(string Title, string Class, string Process, uint Style, uint ExStyle, bool HasOwner);

/// <summary>Decides whether a window is tiled, left floating, or not touched at all.</summary>
public static class WindowClassifier
{
    private const uint
        WS_CHILD = 0x40000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000,
        WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;

    // Shell surfaces: moving any of these breaks the desktop, so no rule may override this list.
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland",
        "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd", "Shell_InputSwitchTopLevelWindow",
        "#32768", "#32769", "tooltips_class32", "SysShadow",
    };

    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "SearchHost.exe", "SearchApp.exe",
        "SearchUI.exe", "ShellHost.exe", "Widgets.exe", "GameBar.exe", "GameBarFTServer.exe",
        "TextInputHost.exe", "LockApp.exe", "LogonUI.exe", "consent.exe", "ScreenClippingHost.exe",
        "winlogon.exe", "csrss.exe", "dwm.exe",
    };

    public static bool IsShellClass(string name) => ShellClasses.Contains(name);

    public static WindowKind Classify(WindowInfo w, Config config)
    {
        bool Has(uint flag) => (w.Style & flag) == flag;
        bool HasEx(uint flag) => (w.ExStyle & flag) != 0;

        if (Has(WS_CHILD) || IsShellClass(w.Class) || ShellProcesses.Contains(w.Process))
            return WindowKind.Ignore;
        if (HasEx(WS_EX_NOACTIVATE) || (HasEx(WS_EX_TOOLWINDOW) && !HasEx(WS_EX_APPWINDOW)))
            return WindowKind.Ignore;
        // Menus, splash screens and drop-downs have neither a caption nor a sizing frame.
        if (w.Title.Length == 0 || (!Has(WS_CAPTION) && !Has(WS_THICKFRAME)))
            return WindowKind.Ignore;

        if (config.WindowRules.LastOrDefault(r => r.Kind is not null && r.Matches(w))?.Kind is { } kind)
            return kind;
        if (Has(0x80000000) || w.HasOwner || w.Class == "#32770" || !Has(WS_THICKFRAME) || HasEx(WS_EX_TOPMOST))
            return WindowKind.Float;
        return WindowKind.Tile;
    }
}
