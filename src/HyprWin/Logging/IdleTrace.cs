using System.Diagnostics;
using HyprWin.Rendering;
using HyprWin.Win32;

namespace HyprWin.Logging;

// Opt-in review only. Keep I/O and formatting off the window and visual threads.
internal static class IdleTrace
{
    private readonly record struct Entry(long Time, int Thread, string Name, nint Window, uint Detail);
    private static Action<string, nint, uint>? _event;

    public static void Event(string name, nint hwnd = 0, uint detail = 0) => _event?.Invoke(name, hwnd, detail);

    public static async Task Capture(string path, int milliseconds = 300000)
    {
        var entries = System.Threading.Channels.Channel.CreateBounded<Entry>(8192);
        int dropped = 0;
        long start = Stopwatch.GetTimestamp();
        void Record(string name, nint hwnd, uint detail)
        {
            if (!entries.Writer.TryWrite(new(Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId, name, hwnd, detail)))
                Interlocked.Increment(ref dropped);
        }
        try
        {
            using var writer = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            writer.WriteLine("elapsed_ms thread operation hwnd_hex detail");
            writer.Flush();
            _event = Record;
            Native.TraceWrite = (name, hwnd) => Record(name, hwnd, 0);
            do
            {
                await Task.Delay(Math.Min(500, milliseconds)).ConfigureAwait(false);
                while (entries.Reader.TryRead(out var entry))
                    writer.WriteLine(FormattableString.Invariant($"{Stopwatch.GetElapsedTime(start, entry.Time).TotalMilliseconds:F2} {entry.Thread} {entry.Name} {entry.Window:X} {entry.Detail}"));
                writer.Flush();
            } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < milliseconds);
            writer.WriteLine($"# thumbnails={Ghost.Count} dropped={dropped}");
        }
        catch (Exception e) { Log.Warn($"Could not save review trace: {e.Message}"); }
        finally { Native.TraceWrite = null; _event = null; }
    }
}
