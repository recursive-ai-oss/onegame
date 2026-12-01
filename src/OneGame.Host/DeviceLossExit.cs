using System.Globalization;
using OneGame.Platform;

namespace OneGame.Host;

// A driver that lost its device can block the thread that tears the window or device down, and Environment.Exit waits on it too. So a run
// that ends in a device loss is given a bounded time to finish; then the process is ended by the operating system's own exit call, after a
// bounded flush of what the run printed. Armed only by GameApp.Run, once per process.
internal static class DeviceLossExit
{
    private static int _armed;

    public static void Arm(TextWriter output, TextWriter error, TimeSpan grace)
    {
        if (grace <= TimeSpan.Zero || grace == Timeout.InfiniteTimeSpan || Interlocked.Exchange(ref _armed, 1) != 0)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            Thread.Sleep(grace);
            Flush(output, error, "error: the process did not finish closing within " + grace.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s of the lost graphics device; ending it with exit code " + ExitCodes.DeviceLost.ToString(CultureInfo.InvariantCulture) + ".");
            ProcessExit.Terminate(ExitCodes.DeviceLost);
        })
        {
            IsBackground = true,
            Name = "onegame-device-loss-exit",
        };
        thread.Start();
    }

    // Flushing a pipe whose reader has gone, or a log writer wedged in the same driver call, must not stop the exit: the flush runs on its
    // own thread and is waited for at most two seconds.
    private static void Flush(TextWriter output, TextWriter error, string message)
    {
        var flusher = new Thread(() =>
        {
            try
            {
                error.WriteLine(message);
                output.Flush();
                error.Flush();
                Console.Out.Flush();
                Console.Error.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        })
        {
            IsBackground = true,
        };
        flusher.Start();
        _ = flusher.Join(TimeSpan.FromSeconds(2));
    }
}
