using System.ComponentModel;
using System.Runtime.InteropServices;
using static HyprWin.Win32.Native;

namespace HyprWin.DesktopTests;

// Launch the fixture on a separate, invisible Win32 desktop. This scopes enumeration, hooks and
// every worker thread to the fixture. Never switch the interactive desktop or send global input.
internal static unsafe partial class PrivateDesktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        public int Size;
        public nint Reserved;
        public char* Desktop;
        public nint Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedData, Stdin, Stdout, Stderr;
    }

    private struct Child { public nint Process, Thread; public uint ProcessId, ThreadId; }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION. The parent alone holds the job handle.
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ProcessLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public fixed ulong IoCounters[6];
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial nint CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetInformationJobObject(nint job, int type, in JobLimits limits, int size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("user32.dll", EntryPoint = "CreateDesktopW", SetLastError = true)]
    private static partial nint CreateDesktop(char* name, nint device, nint mode, uint flags, uint access, nint security);

    [LibraryImport("user32.dll")]
    private static partial int CloseDesktop(nint desktop);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true)]
    private static partial int CreateProcess(nint application, char* command, nint processSecurity, nint threadSecurity,
        int inherit, uint flags, nint environment, nint directory, in Startup startup, out Child child);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint timeout);

    [LibraryImport("kernel32.dll")]
    private static partial int GetExitCodeProcess(nint process, out int code);

    public static System.Diagnostics.Process OpenClient(string name, int terminal = 0) =>
        Start(name, terminal == 0 ? $"\"{Environment.ProcessPath}\" --client {name}"
            : $"\"{Environment.SystemDirectory}\\cmd.exe\" /d /q /k title HyprWinConsole{terminal}", terminal != 0);

    public static System.Diagnostics.Process OpenNotepad(string name) =>
        Start(name, $"\"{Environment.SystemDirectory}\\notepad.exe\"", false);

    private static System.Diagnostics.Process Start(string name, string command, bool newConsole)
    {
        fixed (char* desktopName = name, line = (command + '\0').ToCharArray())
        {
            var startup = new Startup { Size = sizeof(Startup), Desktop = desktopName };
            if (CreateProcess(0, line, 0, 0, 0, newConsole ? 0x10u : 0u /* CREATE_NEW_CONSOLE */, 0, 0, startup, out var child) == 0)
                throw new Win32Exception();
            try { return System.Diagnostics.Process.GetProcessById((int)child.ProcessId); }
            finally
            {
                CloseHandle(child.Thread);
                CloseHandle(child.Process);
            }
        }
    }

    public static int Run(string mode = "--fixture", int seconds = 0)
    {
        string name = $"HyprWin-{Guid.NewGuid():N}";
        string command = $"\"{Environment.ProcessPath}\" {mode} {name} {seconds}";
        fixed (char* desktopName = name, line = (command + '\0').ToCharArray())
        {
            nint desktop = CreateDesktop(desktopName, 0, 0, 0, 0x000F01FF, 0);
            if (desktop == 0) throw new Win32Exception();
            try
            {
                nint job = CreateJobObject(0, 0);
                if (job == 0) throw new Win32Exception();
                try
                {
                    const int ExtendedLimitInformation = 9, KillOnJobClose = 0x2000, Suspended = 4;
                    var limits = new JobLimits { Flags = KillOnJobClose };
                    if (SetInformationJobObject(job, ExtendedLimitInformation, limits, sizeof(JobLimits)) == 0)
                        throw new Win32Exception();
                    var startup = new Startup { Size = sizeof(Startup), Desktop = desktopName };
                    if (CreateProcess(0, line, 0, 0, 1, Suspended, 0, 0, startup, out var child) == 0)
                        throw new Win32Exception();
                    try
                    {
                        // No fixture code runs until the whole future process tree is contained.
                        if (AssignProcessToJobObject(job, child.Process) == 0)
                        {
                            var error = new Win32Exception();
                            using var process = System.Diagnostics.Process.GetProcessById((int)child.ProcessId);
                            process.Kill();
                            throw error;
                        }
                        if (ResumeThread(child.Thread) == uint.MaxValue) throw new Win32Exception();
                        if (WaitForSingleObject(child.Process, checked((uint)(60 + seconds) * 1000)) != 0)
                            throw new TimeoutException($"Private desktop watchdog expired after {60 + seconds}s");
                        if (GetExitCodeProcess(child.Process, out int code) == 0) throw new Win32Exception();
                        return code;
                    }
                    finally
                    {
                        CloseHandle(child.Thread);
                        CloseHandle(child.Process);
                    }
                }
                finally { CloseHandle(job); }
            }
            finally { CloseDesktop(desktop); }
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetThreadDesktop(uint id);

    [LibraryImport("user32.dll", EntryPoint = "GetUserObjectInformationW")]
    private static partial int GetUserObjectInformation(nint handle, int index, char* name, int size, out int needed);

    public static void Verify(string name)
    {
        char* buffer = stackalloc char[256];
        if (!name.StartsWith("HyprWin-", StringComparison.Ordinal) ||
            GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, buffer, 512, out _) == 0 ||
            new string(buffer) != name)
            throw new InvalidOperationException("Refusing to run outside the private desktop");
    }
}
