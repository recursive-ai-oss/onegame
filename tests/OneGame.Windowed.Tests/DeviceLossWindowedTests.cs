using OneGame.Control.Tests;
using OneGame.Host;
using OneGame.Platform;
using OneGame.Platform.Tests;

namespace OneGame.Windowed.Tests;

/// <summary>A device lost while a window is open: the present path tells the game once, then the window and the simulation keep going.</summary>
[Collection("run loops")]
public sealed class DeviceLossWindowedTests : IClassFixture<XvfbFixture>
{
    private readonly XvfbFixture _xvfb;

    public DeviceLossWindowedTests(XvfbFixture xvfb) => _xvfb = xvfb;

    [Fact]
    public void AFrameThatMeetsTheLossRaisesTheEventOnceAndTheWindowKeepsRunningWithoutTheDevice() => MainThread.Run(() =>
    {
        Assert.SkipUnless(_xvfb.Display is not null, "Xvfb is not installed");
        var device = new FakeLostDevice();
        using var game = GameInstance.Create(new WindowedGame(), new GameOptions { Width = 320, Height = 200, Backend = PlatformBackendKind.X11, DisplayName = _xvfb.Display, Device = device });
        var events = new List<DeviceLostInfo>();
        game.DeviceLost += events.Add;

        game.Step(1);
        var info = Assert.Single(events);
        Assert.Equal("fake_CreateSwapchain", info.Operation);
        var calls = device.Calls;

        game.Step(60);
        Assert.Equal(61, game.World.Tick);
        Assert.Equal(0, game.PresentedFrames);
        Assert.Equal(calls, device.Calls);
        Assert.Single(events);
        Assert.False(game.QuitRequested);
        Assert.Throws<RecursiveAI.OneGpu.GpuDeviceLostException>(() => game.CapturePresented());
        Assert.Equal(calls, device.Calls);
    });

    [Fact]
    public void WithoutAHandlerTheRealtimeLoopEndsInsteadOfSpinning() => MainThread.Run(() =>
    {
        Assert.SkipUnless(_xvfb.Display is not null, "Xvfb is not installed");
        var device = new FakeLostDevice();
        using var game = GameInstance.Create(new WindowedGame(), new GameOptions { Width = 320, Height = 200, Backend = PlatformBackendKind.X11, DisplayName = _xvfb.Display, Device = device });
        game.RunRealtime(maxFrames: 600);
        Assert.True(game.QuitRequested);
        Assert.True(game.Frame < 600);
        Assert.True(game.IsDeviceLost);
    });

    [Fact]
    public void ADeviceLostInOneRunIsNotReusedAndTheNextRunOnTheSameHostDrawsAgain() => MainThread.Run(() =>
    {
        Assert.SkipUnless(_xvfb.Display is not null, "Xvfb is not installed");
        // The software adapter unless a run names another (ONEGAME_WINDOWED_ADAPTER=discrete runs this on the real GPU).
        Environment.SetEnvironmentVariable("ONEGPU_ADAPTER", Environment.GetEnvironmentVariable("ONEGAME_WINDOWED_ADAPTER") is { Length: > 0 } chosen ? chosen : "software");
        Environment.SetEnvironmentVariable("ONEGPU_VALIDATION", "1");
        using var host = new GameHost();
        GameOptions Options() => new() { Width = 320, Height = 200, Gpu = GpuMode.Required, Backend = PlatformBackendKind.X11, DisplayName = _xvfb.Display, Host = host };
        static void Draw(GameInstance g)
        {
            for (var i = 0; i < 300 && g.PresentedFrames < 3; i++)
            {
                g.Step();
                Thread.Sleep(2);
            }

            Assert.True(g.PresentedFrames >= 3, $"only {g.PresentedFrames} frames were presented");
        }

        string? firstAdapter;
        using (var first = GameInstance.Create(new WindowedGame(), Options()))
        {
            var events = new List<DeviceLostInfo>();
            first.DeviceLost += events.Add;
            Draw(first);
            firstAdapter = first.AdapterName;
            if (Environment.GetEnvironmentVariable("ONEGAME_WINDOWED_ADAPTER") == "discrete")
            {
                Assert.DoesNotContain("llvmpipe", firstAdapter);
                TestContext.Current.SendDiagnosticMessage("adapter: " + firstAdapter);
            }
            Assert.True(first.SimulateDeviceLoss());
#if ONEGPU_LOST_API
            Assert.Equal("Simulated", events[0].Reason);
#endif
            var shown = first.PresentedFrames;
            first.Step(30);
            Assert.Equal(shown, first.PresentedFrames);
            Assert.Single(events);
        }

        // The lost device went back to the host as lost and was dropped; the window stayed.
        Assert.True(host.HasWindow);
        Assert.False(host.HasDevice);

        using var second = GameInstance.Create(new WindowedGame(), Options());
        Draw(second);
        Assert.False(second.IsDeviceLost);
        Assert.Equal(firstAdapter, second.AdapterName);
        Assert.Equal("WindowedGame", second.Capture(160, 100) is { Width: 160 } ? "WindowedGame" : "");
        Assert.Empty(second.TakeGpuValidationMessages());
    });
}
