using RecursiveAI.OneGpu;

namespace OneGame.Host;

/// <summary>
/// What a game is told when its graphics device is lost (a driver reset, the GPU removed, the browser destroying the device).
/// See <c>docs/device-loss.md</c>.
/// </summary>
/// <param name="Backend">The graphics backend that lost the device: <c>Vulkan</c>, <c>Metal</c> or <c>WebGpu</c>.</param>
/// <param name="Operation">The call that met the loss first (for example <c>vkQueueSubmit2</c>), or null when the device's own signal came first.</param>
/// <param name="Reason">Why, in words: <c>Reported</c> (the driver said so), <c>NoProgress</c> (no work finished within the device's loss timeout), <c>Destroyed</c> (the browser destroyed it), <c>Simulated</c> (a test asked for it) or <c>Unknown</c>.</param>
/// <param name="Message">A sentence for a log or a player.</param>
public sealed record DeviceLostInfo(string Backend, string? Operation, string Reason, string Message);

// The seam to the device layer's own loss signal, so the rest of the host
// only sees plain data and exceptions.
internal static class DeviceLink
{
    public static bool IsLost(GpuDevice device) =>
        device.IsLost;

    public static string ReasonOf(GpuDeviceLostException ex) =>
        ex.Reason.ToString();

    /// <summary>The device options for a game; a null timeout keeps the device layer's default no-progress bound.</summary>
    public static GpuDeviceOptions Options(bool validation, string applicationName, TimeSpan? lostTimeout) =>
        new() { Validation = validation, ApplicationName = applicationName, LostTimeout = lostTimeout };

    /// <summary>The exception the device recorded for its loss, if it has one.</summary>
    public static GpuDeviceLostException? ErrorOf(GpuDevice device) =>
        device.LostError;

    /// <summary>Asks the device to behave as if it had been lost.</summary>
    public static void Simulate(GpuDevice device) => device.SimulateLoss();

    /// <summary>Calls <paramref name="onLost"/> when the device is lost, on whatever thread found out (at once when it already is).</summary>
    public static IDisposable Watch(GpuDevice device, Action<GpuDeviceLostException> onLost)
        => new Watcher(device, onLost);

    private sealed class Watcher : IDisposable
    {
        private readonly GpuDevice _device;
        private readonly EventHandler<GpuDeviceLostEventArgs> _handler;

        public Watcher(GpuDevice device, Action<GpuDeviceLostException> onLost)
        {
            _device = device;
            _handler = (_, e) => onLost(e.Error);
            device.Lost += _handler;
        }

        public void Dispose() => _device.Lost -= _handler;
    }
}
