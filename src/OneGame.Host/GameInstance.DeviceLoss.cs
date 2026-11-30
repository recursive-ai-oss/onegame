using RecursiveAI.OneGpu;

namespace OneGame.Host;

// A lost graphics device (driver reset, GPU removed, browser destroyed it) must not hang the game. The loss is noticed in two ways: a GPU
// call throws GpuDeviceLostException, or the device's own signal fires (possibly on another thread). Both end in one place,
// ReportDeviceLost, which runs on the game's thread, raises DeviceLost once, and from then on the instance makes no more GPU calls.
// The window, input, simulation, saves and the non-GPU control operations keep working.
public sealed partial class GameInstance
{
    private DeviceLostInfo? _loss;
    private bool _lossUnhandled;
    private volatile GpuDeviceLostException? _lostSignal;
    private IDisposable? _lostWatch;

    /// <summary>
    /// Raised once, on the game's thread, when the graphics device is lost, whichever call met the loss first (drawing, presenting, a capture,
    /// creating a resource, an environment load) or the device's own signal. Save the game here, then leave or restart: the engine does not rebuild
    /// the device. After the loss the instance makes no more GPU calls, and everything else keeps running. With no handler the instance
    /// prints a message and asks to quit, and <see cref="GameApp.Run(GameDefinition, string[])"/> returns <see cref="ExitCodes.DeviceLost"/>. See <c>docs/device-loss.md</c>.
    /// </summary>
    public event Action<DeviceLostInfo>? DeviceLost;

    /// <summary>True once the graphics device has been lost (and <see cref="DeviceLost"/> has been raised).</summary>
    public bool IsDeviceLost => DeviceLoss is not null;

    /// <summary>What was lost and why; null while the device is fine. Reading it picks up a loss the device signalled from another thread, so call it on the game's thread.</summary>
    public DeviceLostInfo? DeviceLoss
    {
        get
        {
            PollDeviceLoss();
            return _loss;
        }
    }

    /// <summary>
    /// Tells the instance that a GPU call of the game's own threw <see cref="GpuDeviceLostException"/>, so the loss reaches <see cref="DeviceLost"/>
    /// even when the engine's own calls never met it. Safe to call more than once; only the first raises the event. Call it on the game's thread.
    /// </summary>
    /// <param name="error">The exception the game caught.</param>
    public void ReportDeviceLost(GpuDeviceLostException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (_loss is not null)
        {
            return;
        }

        var backend = (_device ?? Options.Device)?.Backend.ToString() ?? "unknown";
        var reason = DeviceLink.ReasonOf(error);
        var info = new DeviceLostInfo(backend, error.Operation, reason, $"The graphics device was lost ({backend}, {reason}{(error.Operation is { } op ? ", " + op : "")}): {error.Message}");
        _loss = info;
        _gpuError = info.Message;
        _lostSignal = null;
        _lostWatch?.Dispose();
        _lostWatch = null;
        if (DeviceLost is { } handler)
        {
            handler(info);
        }
        else
        {
            // Nobody handles it: leave cleanly rather than draw nothing forever. GameApp.Run reports the message and the exit code.
            _lossUnhandled = true;
            Platform.RequestQuit();
        }
    }

    /// <summary>
    /// Makes the device behave as if the driver had reset: the same signal, exceptions and non-blocking cleanup as a real loss. For tests and
    /// for rehearsing a game's recovery path. Where the device layer has no such hook the engine alone behaves as if the device were lost (the
    /// event fires and no further GPU call is made). Returns false when there is no device or the device is already lost.
    /// </summary>
    public bool SimulateDeviceLoss()
    {
        var device = _device ?? Options.Device;
        if (device is null || _loss is not null)
        {
            return false;
        }

        if (DeviceLink.Simulate(device))
        {
            PollDeviceLoss();
        }
        else
        {
            ReportDeviceLost(new GpuDeviceLostException("A device loss was simulated.", "SimulateDeviceLoss"));
        }

        return true;
    }

    /// <summary>True when the loss was raised and no <see cref="DeviceLost"/> handler took it, so the instance asked to quit.</summary>
    internal bool DeviceLossUnhandled => _lossUnhandled;

    // The cheap check every frame and control call makes: one volatile read. The device's signal may arrive on any thread; it is
    // parked here and raised on the game's.
    internal void PollDeviceLoss()
    {
        if (_loss is null && (_lostSignal ?? (_device is { } d ? DeviceLink.ErrorOf(d) : null)) is { } error)
        {
            ReportDeviceLost(error);
        }
    }

    private void WatchDevice(GpuDevice device)
    {
        _lostWatch?.Dispose();
        _lostWatch = DeviceLink.Watch(device, e => _lostSignal = e);
    }

    private GpuDeviceLostException LostError(string what)
    {
        var message = _loss is { } l ? $"{what}: {l.Message}" : $"{what}: the graphics device was lost.";
        return _loss?.Operation is { } operation ? new GpuDeviceLostException(message, operation) : new GpuDeviceLostException(message);
    }
}
