using System.Runtime.InteropServices;

namespace HyprWin.Win32;

/// <summary>Tells the taskbar to get out of the way of a window. It only does so by itself for windows without a title bar.</summary>
internal static class Taskbar
{
    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList2
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
    }

    internal sealed class Connection(Func<Action<nint, bool>> create)
    {
        private Action<nint, bool>? _mark;
        public void Reset() => _mark = null;

        public void Mark(nint hwnd, bool fullscreen)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    (_mark ??= create())(hwnd, fullscreen);
                    return;
                }
                catch (Exception e) when (e is COMException or InvalidComObjectException or NotImplementedException or InvalidCastException)
                {
                    Reset();
                    Logging.Log.Debug($"Taskbar unavailable: {e.Message}");
                }
            }
        }
    }

    // Explorer can stall. The COM reference lives and is replaced on its own STA.
    private static readonly System.Collections.Concurrent.BlockingCollection<(nint Window, bool Full)> Requests = new();

    static Taskbar()
    {
        var worker = new Thread(() =>
        {
            var shell = new Connection(() =>
            {
                var list = (ITaskbarList2)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!)!;
                list.HrInit();
                return list.MarkFullscreenWindow;
            });
            foreach (var (hwnd, full) in Requests.GetConsumingEnumerable())
            {
                if (hwnd == 0) shell.Reset();
                else if (Native.IsWindow(hwnd)) shell.Mark(hwnd, full);
            }
        })
        { IsBackground = true, Name = "taskbar" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    public static void Reset() => Requests.Add(default);
    public static void MarkFullscreen(nint hwnd, bool fullscreen) => Requests.Add((hwnd, fullscreen));
}
