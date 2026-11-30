using System.Text.Json;
using OneGame.Core;
using OneGame.Host;
using OneGame.UI;
using RecursiveAI.OneGpu;

namespace OneGame.Control.Tests;

[Entity]
public partial class LossCounter : Entity
{
    [Synced] public partial int N { get; set; }

    protected override void OnTick() => N++;
}

/// <summary>A lost graphics device reaches the game once, from whichever path met it, and nothing hangs or touches the device afterwards.</summary>
[Collection("AudioService.Active")]
public class DeviceLossTests
{
    private sealed class LossGame : GameDefinition
    {
        public bool ThrowInFrame;

        public override string Name => "LossGame";

        public override void RegisterEntities(EntityRegistry registry) => OneGame.Generated.OneGame_Control_Tests.EntityTypes.Register(registry);

        public override void Setup(World world) => world.Add(new LossCounter());

        public override void DefineScreens(ScreenSet screens) => screens.Add("main", _ => Ui.Column(Ui.Label("x")));

        public override void OnEachFrame(GameInstance game)
        {
            if (ThrowInFrame)
            {
                // A game that makes a GPU call of its own in its frame hook.
                throw new GpuDeviceLostException("a model upload met the reset", "fake_CreateBuffer");
            }
        }
    }

    private static (GameInstance Game, FakeLostDevice Device, List<DeviceLostInfo> Events) Start(LossGame? game = null, bool handler = true)
    {
        var device = new FakeLostDevice();
        var instance = GameInstance.Create(game ?? new LossGame(), new GameOptions { Headless = true, Width = 160, Height = 100, Device = device });
        var events = new List<DeviceLostInfo>();
        if (handler)
        {
            instance.DeviceLost += events.Add;
        }

        return (instance, device, events);
    }

    [Fact]
    public void ACaptureThatMeetsTheLossRaisesTheEventOnceAndLaterCapturesNeverTouchTheDevice()
    {
        var (game, device, events) = Start();
        using var _ = game;
        var ex = Assert.Throws<GpuDeviceLostException>(() => game.Capture(160, 100));
        var info = Assert.Single(events);
        Assert.Equal("Vulkan", info.Backend);
        Assert.Equal("fake_CreateTexture", info.Operation);
        Assert.True(game.IsDeviceLost);
        Assert.NotNull(ex.Operation);

        var calls = device.Calls;
        Assert.Throws<GpuDeviceLostException>(() => game.Capture(160, 100));
        Assert.Throws<GpuDeviceLostException>(() => game.DescribeRenderGraph());
        Assert.Equal(calls, device.Calls);
        Assert.Single(events);
    }

    [Fact]
    public void ALossInTheGamesOwnFrameHookIsTheEventAndTheFramesKeepRunning()
    {
        var (game, device, events) = Start(new LossGame { ThrowInFrame = true });
        using var _ = game;
        game.Step(30);
        Assert.Single(events);
        Assert.Equal("fake_CreateBuffer", events[0].Operation);
        Assert.Equal(30, game.World.Tick);
        Assert.Equal(0, device.Calls);
    }

    [Fact]
    public void TicksStateAndNonGpuOperationsKeepWorkingAfterTheLoss()
    {
        var (game, device, events) = Start();
        using var _ = game;
        var surface = new ControlSurface(game);
        game.ReportDeviceLost(new GpuDeviceLostException("reset", "vkQueueSubmit2"));
        game.ReportDeviceLost(new GpuDeviceLostException("reset again", "vkQueueSubmit2"));
        Assert.Single(events);

        game.Step(10);
        Assert.Equal(10, game.World.Tick);
        Assert.Equal(10, JsonDocument.Parse(surface.Call("state_query", """{"entity":"LossCounter","property":"N"}""")).RootElement.GetInt32());
        var step = JsonDocument.Parse(surface.Call("step", """{"frames":5}""")).RootElement;
        Assert.Equal(15, step.GetProperty("tick").GetInt64());
        Assert.Contains("hash", surface.Call("hash"));

        // A save made after the loss is the way back: it loads into a fresh game.
        game.Storage.QuickSave("after the loss");
        game.Step(3);
        game.Storage.QuickLoad();
        Assert.Equal(15, game.World.Tick);

        var info = JsonDocument.Parse(surface.Call("info")).RootElement;
        Assert.Equal("Vulkan", info.GetProperty("deviceLost").GetProperty("backend").GetString());
        Assert.Equal("vkQueueSubmit2", info.GetProperty("deviceLost").GetProperty("operation").GetString());
        Assert.Equal(0, device.Calls);
    }

    [Theory]
    [InlineData("capture_frame")]
    [InlineData("capture_sequence")]
    [InlineData("render_graph")]
    [InlineData("pick")]
    [InlineData("project")]
    [InlineData("scene_models")]
    [InlineData("environment")]
    [InlineData("draw_view")]
    [InlineData("shaders")]
    [InlineData("hot_reload")]
    public void AGpuOperationAnswersDeviceLostAtOnceWithoutTouchingTheDevice(string op)
    {
        var (game, device, events) = Start();
        using var _ = game;
        var surface = new ControlSurface(game);
        game.ReportDeviceLost(new GpuDeviceLostException("reset"));
        var ex = Assert.Throws<ControlException>(() => surface.Call(op, """{"frames":2,"stepFrames":1}"""));
        Assert.Equal("device_lost", ex.Code);
        Assert.Contains("save", ex.Message);
        Assert.Equal(0, device.Calls);
        Assert.Single(events);
    }

    [Fact]
    public void AControlCaptureThatMeetsTheLossFirstFailsWithDeviceLostAndTheGameHearsOfItOnce()
    {
        var (game, device, events) = Start();
        using var _ = game;
        var surface = new ControlSurface(game);
        var ex = Assert.Throws<ControlException>(() => surface.Call("capture_frame", """{"width":64,"height":64}"""));
        Assert.Equal("device_lost", ex.Code);
        Assert.Single(events);
        var calls = device.Calls;
        Assert.Equal("device_lost", Assert.Throws<ControlException>(() => surface.Call("capture_frame", """{"width":64,"height":64}""")).Code);
        Assert.Equal(calls, device.Calls);
        Assert.Single(events);
    }

#if !ONEGPU_LOST_API
    [Fact]
    public void TheDeviceLoseOperationRehearsesALossWhereTheDeviceHasNoHook()
    {
        var (game, device, events) = Start();
        using var _ = game;
        var surface = new ControlSurface(game);
        var answer = JsonDocument.Parse(surface.Call("device_lose")).RootElement;
        Assert.True(answer.GetProperty("simulated").GetBoolean());
        Assert.Equal("SimulateDeviceLoss", answer.GetProperty("deviceLost").GetProperty("operation").GetString());
        Assert.Single(events);
        Assert.False(JsonDocument.Parse(surface.Call("device_lose")).RootElement.GetProperty("simulated").GetBoolean());
        Assert.Equal("device_lost", Assert.Throws<ControlException>(() => surface.Call("capture_frame", "{}")).Code);
        Assert.Equal(0, device.Calls);
    }
#endif

    [Fact]
    public void AnUnhandledLossAsksTheGameToQuitAndTheMessageIsKept()
    {
        var (game, _, events) = Start(new LossGame { ThrowInFrame = true }, handler: false);
        using var _ = game;
        Assert.False(game.QuitRequested);
        game.Step(3);
        Assert.Empty(events);
        Assert.True(game.QuitRequested);
        Assert.Contains("graphics device was lost", game.GpuError);
    }

    [Fact]
    public void GameAppEndsAnUnhandledLossWithItsOwnExitCodeAndMessage()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = GameApp.Run(new LossGame { ThrowInFrame = true }, ["--headless", "--frames", "5"], output, error);
        Assert.Equal(ExitCodes.DeviceLost, code);
        Assert.Equal(6, ExitCodes.DeviceLost);
        Assert.Contains("graphics device was lost", error.ToString());
        Assert.Contains("no DeviceLost handler", error.ToString());
    }

    [Fact]
    public void TheJsonRunResultCarriesTheDeviceLostCode()
    {
        var output = new StringWriter();
        var code = GameApp.Run(new LossGame { ThrowInFrame = true }, ["--headless", "--frames", "5", "--json"], output, new StringWriter());
        Assert.Equal(ExitCodes.DeviceLost, code);
        Assert.Equal("device_lost", JsonDocument.Parse(output.ToString()).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void TheLossCheckAllocatesNothingOnASteadyFrame()
    {
        var (game, _, _) = Start();
        using var _ = game;
        game.Step(50);
        var before = GC.GetAllocatedBytesForCurrentThread();
        game.Step(100);
        var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        Assert.True(perFrame < 2048, $"{perFrame} bytes per frame");
    }
}
