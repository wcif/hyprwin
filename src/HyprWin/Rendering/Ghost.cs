using System.Runtime.InteropServices;
using HyprWin.Core;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.Rendering;

/// <summary>A live DWM relationship. All hosts and registrations belong to VisualThread.
/// The source is hidden only after registration and journaling of a manager-owned layer.</summary>
internal sealed unsafe partial class Ghost : VisualThread.IVisual, IDisposable
{
    private const string Class = "HyprWinThumbnail";
    private static readonly WndProc Proc = (h, msg, w, l) => msg == 0x84 ? -1 : DefWindowProc(h, msg, w, l);
    private static readonly Dictionary<Rect, Host> Hosts = [];
    private static bool _registered;
    private static int _count;
    internal static Action<nint, Rect, nint>? TraceFrame { get; set; }
    public static int Count => Volatile.Read(ref _count);

    private sealed class Host(nint hwnd)
    {
        public readonly nint Hwnd = hwnd;
        public int Users;
    }

    private readonly nint _source;
    private readonly uint _pid;
    private readonly Rect _screen;
    private readonly FrameClock? _clock;
    public Rect Screen => _screen;
    private readonly FrameSlot<(Rect Frame, byte Alpha)> _frames = new();
    private nint _thumbnail;
    private Host? _host;
    private long _last = Environment.TickCount64;
    private volatile bool _closed, _ready, _failed;
    private int _hidden;
    private volatile byte _restore = 255;
    public bool Ready => _ready && !_failed && !_closed;
    public bool Failed => _failed;
    public bool Hidden => Volatile.Read(ref _hidden) != 0;

    public Ghost(nint source, uint pid, Rect screen, FrameClock? clock = null)
    {
        (_source, _pid, _screen) = (source, pid, screen);
        _clock = clock;
        VisualThread.Add(this);
    }

    public void Publish(Rect frame, byte alpha) => _frames.Publish((frame, alpha));

    private bool Matches() => GetWindowThreadProcessId(_source, out uint pid) != 0 && pid == _pid;

    public bool Hide(byte restore)
    {
        _restore = restore;
        if (!Ready) return false;
        if (Hidden) return true;
        if (!Matches() || !SetLayeredWindowAttributes(_source, 0, 0, LWA_ALPHA))
        {
            _failed = true;
            Dispose();
            return false;
        }
        Interlocked.Exchange(ref _hidden, 1);
        if (Ready) return true;
        Reveal();
        return false;
    }

    private void Reveal()
    {
        if (Interlocked.Exchange(ref _hidden, 0) != 0 && Matches())
        {
            SetLayeredWindowAttributes(_source, 0, _restore, LWA_ALPHA);
            TraceWrite?.Invoke("Reveal", _source);
        }
    }

    public void Dispose()
    {
        // Publish closure only after alpha is restored. The visual thread can
        // wake independently and otherwise unregister while Reveal is in flight.
        Reveal();
        _closed = true;
        VisualThread.Signal();
    }

    public bool Draw(long now)
    {
        bool keep = false;
        try
        {
            if (_closed || !Matches() || now - _last > 500) return false;
            if (!_frames.Read(out var sample)) return keep = true;
            TraceWrite?.Invoke("Ghost", _source);
            _last = now;
            if (_thumbnail == 0)
            {
                if (!Hosts.TryGetValue(_screen, out _host))
                {
                    nint hwnd = CreateHost(_screen);
                    if (hwnd == 0) return false;
                    Hosts[_screen] = _host = new Host(hwnd);
                }
                _host.Users++;
                if (DwmRegisterThumbnail(_host.Hwnd, _source, out var thumbnail) != 0 || thumbnail == 0) return false;
                _thumbnail = thumbnail;
                Interlocked.Increment(ref _count);
            }
            var frame = sample.Frame.Moved(-_screen.X, -_screen.Y);
            if (frame.Width <= 0 || frame.Height <= 0) return false;
            var props = new ThumbnailProperties
            {
                Flags = 1 | 4 | 8, // omit RECTSOURCE so DWM stretches the full live source
                Destination = new RECT { Left = frame.X, Top = frame.Y, Right = frame.Right, Bottom = frame.Bottom },
                Alpha = sample.Alpha,
                Visible = 1,
            };
            if (DwmUpdateThumbnailProperties(_thumbnail, props) != 0) return false;
            if (!_ready)
            {
                if (!IsWindowVisible(_host!.Hwnd)) ShowWindow(_host.Hwnd, SW_SHOWNA);
                TraceWrite?.Invoke("ThumbnailReady", _source);
                _ready = true;
                _clock?.RequestFrame();
            }
            else if (Hidden)
            {
                TraceFrame?.Invoke(_source, sample.Frame, _thumbnail);
                TraceWrite?.Invoke("ThumbnailFrame", _source);
            }
            return keep = true;
        }
        finally
        {
            if (!keep)
            {
                _failed = !_closed;
                Reveal();
                if (_thumbnail != 0)
                {
                    DwmUnregisterThumbnail(_thumbnail);
                    TraceWrite?.Invoke("ThumbnailRemoved", _source);
                    Interlocked.Decrement(ref _count);
                }
                if (_host != null && --_host.Users == 0)
                {
                    Hosts.Remove(_screen);
                    DestroyWindow(_host.Hwnd);
                }
            }
        }
    }

    private static nint CreateHost(Rect screen)
    {
        if (!_registered) { RegisterClass(Class, Proc); _registered = true; }
        nint hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            Class, "", WS_POPUP, screen.X, screen.Y, screen.Width, screen.Height, 0, 0, GetModuleHandle(0), 0);
        if (hwnd == 0) return 0;
        if (SetProp(hwnd, "NonRudeHWND", 1) != 0 && TransparentBacking(hwnd, screen)) return hwnd;
        DestroyWindow(hwnd);
        return 0;
    }

    // Supply transparent pixels everywhere that is not covered by a thumbnail.
    private static bool TransparentBacking(nint hwnd, Rect screen)
    {
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint bitmap = 0, previous = 0;
        try
        {
            var header = new BitmapInfo { Size = 40, Width = screen.Width, Height = -screen.Height, Planes = 1, Depth = 32 };
            bitmap = CreateDIBSection(dc, header, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) return false;
            NativeMemory.Clear((void*)bits, (nuint)screen.Width * (nuint)screen.Height * 4);
            previous = SelectObject(dc, bitmap);
            POINT origin = default, destination = new() { X = screen.X, Y = screen.Y };
            POINT size = new() { X = screen.Width, Y = screen.Height };
            uint blend = 0x01FF0000; // AC_SRC_OVER, constant alpha 255, AC_SRC_ALPHA
            return UpdateLayeredWindow(hwnd, 0, destination, size, dc, origin, 0, blend, 2) != 0;
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public RECT Destination, Source;
        public byte Alpha;
        public int Visible, ClientOnly;
    }

    [StructLayout(LayoutKind.Sequential, Size = 44)]
    private struct BitmapInfo { public uint Size; public int Width, Height; public ushort Planes, Depth; }

    [LibraryImport("user32.dll", EntryPoint = "SetPropW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetProp(nint hwnd, string key, nint value);
    [LibraryImport("user32.dll")]
    private static partial int UpdateLayeredWindow(nint hwnd, nint target, in POINT destination,
        in POINT size, nint dc, in POINT origin, uint color, in uint blend, uint flags);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, in BitmapInfo header, uint mode, out nint bits, nint section, uint offset);
    [LibraryImport("dwmapi.dll")] private static partial int DwmRegisterThumbnail(nint destination, nint source, out nint handle);
    [LibraryImport("dwmapi.dll")] private static partial int DwmUpdateThumbnailProperties(nint handle, in ThumbnailProperties properties);
    [LibraryImport("dwmapi.dll")] private static partial int DwmUnregisterThumbnail(nint handle);
}
