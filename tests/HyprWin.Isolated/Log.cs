using System.Runtime.CompilerServices;
using HyprWin.DesktopTests;

namespace HyprWin.Logging;

internal static class Log
{
    public static bool Verbose { get; set; }
    public static string FilePath { get; private set; } = null!;

    [ModuleInitializer]
    internal static void RequirePrivateDesktop()
    {
        // Flag any regression that launches a separate watchdog.
        string name = Environment.GetEnvironmentVariable("HYPRWIN_TEST_DESKTOP") ?? "";
        PrivateDesktop.Verify(name);
        FilePath = Path.Combine(Path.GetTempPath(), name, "hyprwin.log");
        if (Environment.GetCommandLineArgs() is [_, "--watchdog", var parent])
            File.WriteAllText($"{FilePath}.{parent}.watchdog", Environment.ProcessId.ToString());
    }

    public static void Open() => Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
    public static void Debug(string message) { if (Verbose) Write("DEBUG", message); }
    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) => Write("ERROR", $"{message} {e}");

    private static void Write(string level, string message)
    {
        lock (Gate) File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {level} {message}\n");
    }

    private static readonly Lock Gate = new();
}
