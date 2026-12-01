#if ONEGPU_LOST_API
using OneGame.Core;
using OneGame.Host;
using OneGame.UI;
using RecursiveAI.OneGpu;

namespace OneGame.Control.Tests;

/// <summary>The device's own loss signal (raised on any thread) reaches the game once, on the game's thread, on a real software device.</summary>
[Collection("AudioService.Active")]
public class DeviceLossSignalTests
{
    private sealed class QuietGame : GameDefinition
    {
        public override string Name => "QuietGame";

        public override void RegisterEntities(EntityRegistry registry) => OneGame.Generated.OneGame_Control_Tests.EntityTypes.Register(registry);

        public override void Setup(World world) => world.Add(new LossCounter());

        public override void DefineScreens(ScreenSet screens) => screens.Add("main", _ => Ui.Column(Ui.Label("x")));
    }

    private static GpuDevice Software()
    {
        Environment.SetEnvironmentVariable("ONEGPU_ADAPTER", "software");
        return GpuBackends.CreateDevice(new GpuDeviceOptions { ApplicationName = "loss test" });
    }

    [Fact]
    public void ASimulatedLossFiresTheEventOnceAndEveryGpuPathAfterItFailsFast()
    {
        using var device = Software();
        using var game = GameInstance.Create(new QuietGame(), new GameOptions { Headless = true, Width = 128, Height = 96, Device = device });
        var events = new List<DeviceLostInfo>();
        game.DeviceLost += events.Add;
        Assert.Equal(128, game.Capture(128, 96).Width);

        Assert.True(game.SimulateDeviceLoss());
        var info = Assert.Single(events);
        Assert.Equal("Simulated", info.Reason);
        Assert.Equal("Vulkan", info.Backend);

        Assert.Throws<GpuDeviceLostException>(() => game.Capture(128, 96));
        Assert.Equal("device_lost", Assert.Throws<ControlException>(() => new ControlSurface(game).Call("capture_frame", """{"width":64,"height":64}""")).Code);
        game.Step(20);
        Assert.Equal(20, game.World.Tick);
        Assert.Single(events);
    }

    [Fact]
    public void ALossFoundOnAnotherThreadIsRaisedOnTheGameThreadAtItsNextFrame()
    {
        using var device = Software();
        using var game = GameInstance.Create(new QuietGame(), new GameOptions { Headless = true, Width = 128, Height = 96, Device = device });
        var raisedOn = new List<int>();
        game.DeviceLost += _ => raisedOn.Add(Environment.CurrentManagedThreadId);
        game.Capture(128, 96);

        var other = new Thread(device.SimulateLoss);
        other.Start();
        other.Join();
        Assert.Empty(raisedOn);
        game.Step(1);
        Assert.Equal([Environment.CurrentManagedThreadId], raisedOn);
        game.Step(5);
        Assert.Single(raisedOn);
    }

    [Fact]
    public void ADeviceAlreadyLostWhenTheInstanceStartsIsReportedAtTheFirstCapture()
    {
        using var device = Software();
        device.SimulateLoss();
        using var game = GameInstance.Create(new QuietGame(), new GameOptions { Headless = true, Width = 128, Height = 96, Device = device });
        var events = new List<DeviceLostInfo>();
        game.DeviceLost += events.Add;
        Assert.Throws<GpuDeviceLostException>(() => game.Capture(128, 96));
        Assert.Single(events);
        Assert.Equal("Simulated", events[0].Reason);
    }
}
#endif
