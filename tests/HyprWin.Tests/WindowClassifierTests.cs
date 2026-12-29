using HyprWin.Core;

namespace HyprWin.Tests;

public class WindowClassifierTests
{
    private const uint Normal = 0x14CF0000;  // WS_OVERLAPPEDWINDOW | WS_VISIBLE | WS_CLIPSIBLINGS
    private const uint Dialog = 0x94C800C4;  // caption and system menu, no sizing frame
    private const uint Popup = 0x94000000;   // no caption, no frame
    private const uint Topmost = 0x8, ToolWindow = 0x80, AppWindow = 0x40000, NoActivate = 0x08000000;

    [Theory]
    [InlineData("Untitled - Notepad", "Notepad", "notepad.exe", Normal, 0u, false, WindowKind.Tile)]
    [InlineData("App", "Chrome_WidgetWin_1", "app.exe", Normal, ToolWindow | AppWindow, false, WindowKind.Tile)]
    [InlineData("Save As", "#32770", "notepad.exe", Normal, 0u, true, WindowKind.Float)]
    [InlineData("About", "Whatever", "app.exe", Dialog, 0u, false, WindowKind.Float)]
    [InlineData("Picture in picture", "Chrome_WidgetWin_1", "chrome.exe", Normal, Topmost, false, WindowKind.Float)]
    [InlineData("Calculator", "ApplicationFrameWindow", "calculatorapp.exe", Normal, 0u, false, WindowKind.Float)] // rule
    [InlineData("", "Notepad", "notepad.exe", Normal, 0u, false, WindowKind.Ignore)]
    [InlineData("Tool", "Transient", "app.exe", Popup | 0x40000, 0u, false, WindowKind.Float)]
    [InlineData("Splash", "Splash", "app.exe", Popup, 0u, false, WindowKind.Ignore)]
    [InlineData("Palette", "Palette", "app.exe", Normal, ToolWindow, false, WindowKind.Ignore)]
    [InlineData("On-screen keyboard", "Osk", "osk.exe", Normal, NoActivate, false, WindowKind.Ignore)]
    [InlineData("Taskbar", "Shell_TrayWnd", "explorer.exe", Normal, 0u, false, WindowKind.Ignore)]
    [InlineData("Program Manager", "Progman", "explorer.exe", Normal, 0u, false, WindowKind.Ignore)]
    [InlineData("Start", "Whatever", "StartMenuExperienceHost.exe", Normal, 0u, false, WindowKind.Ignore)]
    public void Classifies(string title, string cls, string process, uint style, uint exStyle, bool owned, WindowKind expected) =>
        Assert.Equal(expected, WindowClassifier.Classify(new WindowInfo(title, cls, process, style, exStyle, owned), new Config()));

    [Theory]
    [InlineData("SearchUI.exe", 0u)]
    [InlineData("GameBar.exe", 0u)]
    [InlineData("app.exe", AppWindow | NoActivate)]
    public void Shell_and_nonactivating_windows_are_protected_even_with_explicit_rules(string process, uint style)
    {
        var config = new Config { WindowRules = [new(WindowKind.Tile)] };
        Assert.Equal(WindowKind.Ignore, WindowClassifier.Classify(new("Popup", "Window", process, Normal, style, false), config));
    }

    [Fact]
    public void Rules_cannot_make_shell_windows_managed()
    {
        var config = new Config { WindowRules = [new(WindowKind.Tile, Process: "explorer.exe")] };
        Assert.Equal(WindowKind.Ignore, WindowClassifier.Classify(new("Taskbar", "Shell_TrayWnd", "explorer.exe", Normal, 0, false), config));
    }
}
