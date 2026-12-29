using System.Runtime.InteropServices;

namespace HyprWin.Win32;

/// <summary>Raw Win32 declarations. Names and constants match the Windows SDK headers.</summary>
internal static unsafe partial class Native
{
    [LibraryImport("wtsapi32.dll")] public static partial int WTSRegisterSessionNotification(nint hwnd, uint flags);
    [LibraryImport("wtsapi32.dll")] public static partial int WTSUnRegisterSessionNotification(nint hwnd);

    // Window messages
    public const uint WM_CLOSE = 0x10, WM_CANCELMODE = 0x1F, WM_ERASEBKGND = 0x14, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E,
        WM_QUIT = 0x12, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A, WM_HOTKEY = 0x312, WM_TIMER = 0x113, WM_APP = 0x8000,
        WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    public const int SPI_SETWORKAREA = 0x2F;

    // WinEvents
    public const uint EVENT_SYSTEM_FOREGROUND = 0x3, EVENT_SYSTEM_MOVESIZESTART = 0xA, EVENT_SYSTEM_MOVESIZEEND = 0xB,
        EVENT_SYSTEM_MINIMIZESTART = 0x16, EVENT_SYSTEM_MINIMIZEEND = 0x17,
        EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003,
        EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_OBJECT_NAMECHANGE = 0x800C,
        EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    public const uint WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;

    // Window styles and positioning
    public const uint WS_POPUP = 0x80000000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    public const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    public const uint GA_ROOT = 2, GW_OWNER = 4;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOREDRAW = 0x8, SWP_NOACTIVATE = 0x10, SWP_NOCOPYBITS = 0x100, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200, SWP_NOSENDCHANGING = 0x400, SWP_ASYNCWINDOWPOS = 0x4000;
    public const int SW_HIDE = 0, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7, SW_SHOWNA = 8;
    public const uint WPF_RESTORETOMAXIMIZED = 2, WPF_ASYNCWINDOWPLACEMENT = 4;
    public const uint LWA_ALPHA = 2;
    public const uint DT_WORDBREAK = 0x10, DT_CALCRECT = 0x400, DT_NOPREFIX = 0x800;
    public const uint MONITOR_DEFAULTTONEAREST = 2;

    public const uint RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_NOERASE = 0x20, RDW_ALLCHILDREN = 0x80, RDW_FRAME = 0x400;
    public const uint SPI_GETCLIENTAREAANIMATION = 0x1042, SPI_SETCLIENTAREAANIMATION = 0x1043;

    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14, DWMWA_USE_HOSTBACKDROPBRUSH = 17, DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    // Input
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_NOREPEAT = 0x4000;
    public const uint KEYEVENTF_KEYUP = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public nint Hwnd; public uint Message; public nint WParam, LParam; public uint Time; public POINT Pt; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint Size, Style;
        public nint WndProc;
        public int ClsExtra, WndExtra;
        public nint Instance, Icon, Cursor, Background, MenuName, ClassName, IconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public uint Length, Flags;
        public int ShowCmd;
        public POINT MinPosition, MaxPosition;
        public RECT NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO { public uint Size; public RECT Monitor, Work; public uint Flags; public fixed char Device[32]; } // MONITORINFOEXW

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT { public uint VkCode, ScanCode, Flags, Time; public nint ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT { public POINT Pt; public uint MouseData, Flags, Time; public nint ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public nint ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int Dx, Dy; public uint MouseData, Flags, Time; public nint ExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse; // the largest member, so the size is right
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint Type; public INPUTUNION U; } // Type: 0 = mouse, 1 = keyboard

    public delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);
    public delegate nint HookProc(int code, nint wParam, nint lParam);
    [return: MarshalAs(UnmanagedType.Bool)]
    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [return: MarshalAs(UnmanagedType.Bool)]
    public delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint lParam);
    public delegate void WinEventProc(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time);

    // Window queries. None of these send a message to the target, so a hung app cannot block us.
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [LibraryImport("user32.dll")] public static partial int EnumChildWindows(nint parent, EnumWindowsProc proc, nint lParam);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindow(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsZoomed(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindowEnabled(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint WindowFromPoint(POINT pt);
    [LibraryImport("user32.dll")] public static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] public static partial nint GetWindow(nint hwnd, uint cmd);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")] public static partial int GetWindowLong(nint hwnd, int index);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")] public static partial int GetWindowText(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")] public static partial int GetClassName(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)] public static partial nint FindWindowEx(nint parent, nint after, string? cls, string? title);
    [LibraryImport("user32.dll")] public static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetWindowRect(nint hwnd, out RECT rect);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial nint GetShellWindow();
    [LibraryImport("dwmapi.dll")] public static partial int DwmGetWindowAttribute(nint hwnd, int attribute, void* value, int size);

    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsHungAppWindow(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetLayeredWindowAttributes(nint hwnd, out uint key, out byte alpha, out uint flags);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool SystemParametersInfo(uint action, uint param, out int value, uint flags);

    // Window changes
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW")] public static partial int SetWindowLong(nint hwnd, int index, int value);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool RedrawWindow(nint hwnd, nint rect, nint region, uint flags);
    [LibraryImport("dwmapi.dll")] public static partial int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);
    [LibraryImport("dwmapi.dll")] public static partial int DwmFlush();
    [LibraryImport("user32.dll")] public static partial nint BeginDeferWindowPos(int count);
    [LibraryImport("user32.dll")] public static partial nint DeferWindowPos(nint batch, nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool EndDeferWindowPos(nint batch);
    internal static Action<string, nint>? TraceWrite { get; set; }
    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool NativeSetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    public static bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags)
    {
        TraceWrite?.Invoke((flags & SWP_NOZORDER) == 0 ? "SetWindowPos/Z" : nameof(SetWindowPos), hwnd);
        return NativeSetWindowPos(hwnd, after, x, y, cx, cy, flags);
    }
    [LibraryImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowPlacement(nint hwnd, in WINDOWPLACEMENT placement);
    [LibraryImport("user32.dll", EntryPoint = "ShowWindowAsync")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool NativeShowWindowAsync(nint hwnd, int cmd);
    public static bool ShowWindowAsync(nint hwnd, int cmd)
    {
        TraceWrite?.Invoke(cmd == SW_HIDE ? "ShowWindowAsync/Hide" : nameof(ShowWindowAsync), hwnd);
        return NativeShowWindowAsync(hwnd, cmd);
    }
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);

    // Our own windows
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)] public static partial ushort RegisterClassEx(in WNDCLASSEXW cls);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll", EntryPoint = "ShowWindow")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool NativeShowWindow(nint hwnd, int cmd);
    public static bool ShowWindow(nint hwnd, int cmd)
    {
        TraceWrite?.Invoke(cmd == SW_HIDE ? "ShowWindow/Hide" : nameof(ShowWindow), hwnd);
        return NativeShowWindow(hwnd, cmd);
    }
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")] public static partial nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)] public static partial int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")] public static partial nint DispatchMessage(in MSG msg);
    [LibraryImport("user32.dll")] public static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostThreadMessage(uint thread, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "SetLayeredWindowAttributes")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool NativeSetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    public static bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags)
    {
        TraceWrite?.Invoke(alpha == 0 ? "Alpha/Hide" : alpha == 255 ? "Alpha/Opaque" : nameof(SetLayeredWindowAttributes), hwnd);
        return NativeSetLayeredWindowAttributes(hwnd, key, alpha, flags);
    }
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetUpdateRect(nint hwnd, nint rect, int erase);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool InvalidateRect(nint hwnd, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);
    [LibraryImport("user32.dll")] public static partial int FillRect(nint hdc, in RECT rect, nint brush);
    [LibraryImport("user32.dll")] public static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int ReleaseDC(nint hwnd, nint hdc);
    [LibraryImport("user32.dll", EntryPoint = "DrawTextW", StringMarshalling = StringMarshalling.Utf16)] public static partial int DrawText(nint hdc, string text, int length, ref RECT rect, uint format);
    [LibraryImport("gdi32.dll")] public static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport("gdi32.dll")] public static partial int SetBkMode(nint hdc, int mode);
    [LibraryImport("gdi32.dll")] public static partial uint SetTextColor(nint hdc, uint color);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [LibraryImport("gdi32.dll")] public static partial nint CreateSolidBrush(uint color);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteObject(nint obj);

    // Monitors
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc proc, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [LibraryImport("user32.dll")] public static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] public static partial nint MonitorFromPoint(POINT pt, uint flags);
    [LibraryImport("shcore.dll")] public static partial int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTDEVICE { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTHEADER { public uint Type, Size; public nint Device, Param; }
    [LibraryImport("user32.dll")] public static partial int RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, int size);
    [LibraryImport("user32.dll")] public static partial uint GetRawInputData(nint input, uint command, RAWINPUTHEADER* header, ref uint size, uint headerSize);
    [LibraryImport("user32.dll")] public static partial int GetMessageTime();

    public struct DISPLAY_DEVICE
    {
        public uint Size;
        public fixed char Name[32], Description[128];
        public uint Flags;
        public fixed char Id[128], Key[128];
    }
    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int EnumDisplayDevices(string name, uint index, ref DISPLAY_DEVICE device, uint flags);

    [LibraryImport("advapi32.dll")] public static partial int OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32.dll")] public static partial int GetTokenInformation(nint token, int kind, void* data, uint size, out uint needed);
    [LibraryImport("advapi32.dll")] public static partial byte* GetSidSubAuthorityCount(nint sid);
    [LibraryImport("advapi32.dll")] public static partial uint* GetSidSubAuthority(nint sid, uint index);

    // Hooks and input
    [LibraryImport("user32.dll", SetLastError = true)] public static partial nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool UnhookWinEvent(nint hook);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)] public static partial nint SetWindowsHookEx(int type, HookProc proc, nint module, uint thread);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32.dll")] public static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [LibraryImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] public static partial bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool UnregisterHotKey(nint hwnd, int id);
    [LibraryImport("user32.dll")] public static partial short GetAsyncKeyState(int vk);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT pt);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetCursorPos(int x, int y);
    [LibraryImport("user32.dll")] public static partial nint SetTimer(nint hwnd, nint id, uint milliseconds, nint proc);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool KillTimer(nint hwnd, nint id);
    [LibraryImport("user32.dll", SetLastError = true)] public static partial uint SendInput(uint count, INPUT* inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }
    [LibraryImport("CoreMessaging.dll")] public static partial int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);

    // Shell
    public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA { public uint Size; public nint Hwnd; public uint CallbackMessage, Edge; public RECT Rect; public nint LParam; }

    [StructLayout(LayoutKind.Sequential)]
    public struct NOTIFYICONDATAW
    {
        public uint Size;
        public nint Hwnd;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [LibraryImport("shell32.dll")] public static partial nuint SHAppBarMessage(uint message, ref APPBARDATA data);
    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool ShellNotifyIcon(uint message, in NOTIFYICONDATAW data);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] public static partial uint RegisterWindowMessage(string name);
    [LibraryImport("user32.dll", EntryPoint = "LoadImageW")] public static partial nint LoadImage(nint module, nint name, uint type, int width, int height, uint flags);
    [LibraryImport("user32.dll")] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] public static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)][return: MarshalAs(UnmanagedType.Bool)] public static partial bool AppendMenu(nint menu, uint flags, nint id, string text);
    [LibraryImport("user32.dll")] public static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyMenu(nint menu);

    // System load
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX { public uint Length, MemoryLoad; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }

    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetSystemTimes(out long idle, out long kernel, out long user);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    // Processes
    [LibraryImport("kernel32.dll")] public static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")] public static partial nint GetModuleHandle(nint name);
    [LibraryImport("kernel32.dll")] public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref uint size);
    [LibraryImport("kernel32.dll")] public static partial uint GetConsoleProcessList(uint* pids, uint count);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] public static partial bool FreeConsole();

    /// <summary>Registers a window class. The caller must keep <paramref name="proc"/> alive for the life of the process.</summary>
    public static void RegisterClass(string name, WndProc proc)
    {
        fixed (char* p = name)
        {
            var cls = new WNDCLASSEXW
            {
                Size = (uint)sizeof(WNDCLASSEXW),
                WndProc = Marshal.GetFunctionPointerForDelegate(proc),
                Instance = GetModuleHandle(0),
                ClassName = (nint)p,
            };
            if (RegisterClassEx(cls) == 0)
                throw new System.ComponentModel.Win32Exception();
        }
    }

    public static uint SendKeys(nint extraInfo, params ReadOnlySpan<(ushort Vk, bool Up)> keys)
    {
        var inputs = stackalloc INPUT[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            inputs[i].Type = 1;
            inputs[i].U.Keyboard = new KEYBDINPUT { Vk = keys[i].Vk, Flags = keys[i].Up ? KEYEVENTF_KEYUP : 0, ExtraInfo = extraInfo };
        }
        return SendInput((uint)keys.Length, inputs, sizeof(INPUT));
    }

    /// <summary>Runs the calling thread's message loop until WM_QUIT.</summary>
    public static void RunMessageLoop()
    {
        while (GetMessage(out var msg, 0, 0, 0) > 0)
            DispatchMessage(msg);
    }
}
