using System.Runtime.InteropServices;

namespace OneGame.Platform;

/// <summary>
/// Ends the process at once, without running managed shutdown, finalizers or native library teardown. A graphics driver whose device was lost
/// can block the thread that closes its window or device, and <see cref="Environment.Exit(int)"/> then waits on it too; the operating system's own
/// exit call does not.
/// </summary>
public static partial class ProcessExit
{
    /// <summary>
    /// Ends the process with <paramref name="code"/> immediately (<c>_exit</c> on Linux, macOS, iOS and Android; <c>TerminateProcess</c> on Windows). Nothing is
    /// flushed first: write and flush what must be kept before calling. Does not return on a platform that has the call.
    /// </summary>
    /// <param name="code">The process exit code.</param>
    /// <returns>False in a browser page, where a process cannot end itself; true is never returned because the process is gone.</returns>
    public static bool Terminate(int code)
    {
        if (OperatingSystem.IsBrowser())
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            _ = TerminateProcess(GetCurrentProcess(), (uint)code);
        }
        else
        {
            _Exit(code);
        }

        return true;
    }

    [LibraryImport("libc", EntryPoint = "_exit")]
    private static partial void _Exit(int code);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCurrentProcess")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", EntryPoint = "TerminateProcess")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);
}
