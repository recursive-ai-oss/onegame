using System;
using DeviceHangGame;
using OneGame.Host;

if (Environment.GetEnvironmentVariable("ONEGAME_TEST_REAL_HANG") != "1")
{
    Console.WriteLine("skipped: set ONEGAME_TEST_REAL_HANG=1 to hang the GPU for about 12 seconds");
    return 0;
}

// Lets a debugger that is not this process's ancestor attach (the kernel's ptrace scope otherwise refuses), to read the stacks of a stuck run.
if (Environment.GetEnvironmentVariable("DEVICE_HANG_PTRACE") == "1")
{
    Native.AllowDebugger();
}

// DEVICE_HANG_GRACE=off turns the engine's bounded exit off, to see what the process does without it.
if (Environment.GetEnvironmentVariable("DEVICE_HANG_GRACE") == "off")
{
    GameApp.DeviceLossExitGrace = System.Threading.Timeout.InfiniteTimeSpan;
}

// DEVICE_HANG_HANDLER=quit gives the game a DeviceLost handler that asks to quit; unset leaves it with none.
return GameApp.Run(new HangGame(Environment.GetEnvironmentVariable("DEVICE_HANG_HANDLER") == "quit"), args);

internal static partial class Native
{
    // PR_SET_PTRACER (0x59616d61) with PR_SET_PTRACER_ANY (-1).
    [System.Runtime.InteropServices.LibraryImport("libc", EntryPoint = "prctl")]
    private static partial int Prctl(int option, nint arg2, nint arg3, nint arg4, nint arg5);

    public static void AllowDebugger() => _ = Prctl(0x59616d61, -1, 0, 0, 0);
}
