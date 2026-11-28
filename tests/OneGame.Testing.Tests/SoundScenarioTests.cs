using System.Runtime.CompilerServices;
using System.Text.Json;
using OneGame.Audio;
using OneGame.Core;
using OneGame.Host;
using OneGame.Platform;
using OneGame.UI;

namespace OneGame.Testing.Tests;

[Collection("AudioService.Active")]
public class SoundScenarioTests
{
    private static string Clip([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "testdata", "audio", "burst-silence.ogg"));

    // Plays the clip when the space bar reaches the game, as a game plays a click for an action of its own.
    private sealed class ClickGame(AudioService audio) : GameDefinition
    {
        private readonly Sound _click = audio.LoadSound(File.OpenRead(Clip()), "click.ogg");

        public override string Name => "ClickGame";

        public override void RegisterEntities(EntityRegistry registry)
        {
        }

        public override void Setup(World world)
        {
        }

        public override void DefineScreens(ScreenSet screens) => screens.Add("main", _ => Ui.Column(Ui.Label("x")));

        public override void OnInput(GameInstance game, in PlatformEvent input)
        {
            if (input.Kind == PlatformEventKind.KeyDown && input.Key == Key.Space)
            {
                audio.Play(_click);
            }
            else if (input.Kind == PlatformEventKind.KeyDown && input.Key == Key.Enter)
            {
                audio.Play(_click, new PlayOptions { StartOffsetSeconds = 0.01, StartOffsetFraction = 0.5 });
            }
        }
    }

    private static AudioService Audio() => AudioService.Create(new AudioServiceOptions { Capture = true, Device = new AudioDeviceOptions { SampleRate = 48_000, Channels = 2 } });

    [Fact]
    public void AScenarioAssertsWhichSoundsPlayedAndHowOften()
    {
        const string yaml = """
            name: clicks
            steps:
              - press: Space
              - step: 5
              - press: Space
              - step: 1
            expect:
              - sound: { name: click }                       # at least once
              - sound: { name: click, count: 2 }
              - sound: { name: click.ogg, min: 1, max: 2 }   # the file name works too
              - sound: { name: click, count: 1, frames: 3 }  # only the second press is within the last 3 frames
              - sound: { name: coin, count: 0 }
            """;
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        cluster.Client.Control.Audio = audio; // other tests in this process also look for the newest service; this one is ours
        var result = cluster.Run(ScenarioParser.Parse(yaml));
        var json = JsonSerializer.Serialize(result, ScenarioJson.Default.ScenarioResult);
        Assert.True(result.Passed, json);

        // The audio event log is part of the result.
        Assert.NotNull(result.Sounds);
        Assert.Equal(2, result.Sounds!.Length);
        Assert.All(result.Sounds, s => Assert.Equal("click.ogg", s.Sound));
        Assert.True(result.Sounds[1].Frame > result.Sounds[0].Frame);
        Assert.Contains("\"sounds\":[{\"sequence\":", json);
    }

    [Fact]
    public void ThePlayOffsetReachesTheLogTheOpAndTheExpectation()
    {
        const string yaml = """
            name: offsets
            steps:
              - press: Space
              - press: Enter
              - step: 2
            expect:
              - sound: { name: click, count: 2 }
              - sound: { name: click, count: 1, offset: 0.01 }
              - sound: { name: click, count: 1, offset: 0.01, offset-fraction: 0.5 }
              - sound: { name: click, count: 0, offset: 0.02 }
            """;
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        cluster.Client.Control.Audio = audio;
        var result = cluster.Run(ScenarioParser.Parse(yaml));
        var json = JsonSerializer.Serialize(result, ScenarioJson.Default.ScenarioResult);
        Assert.True(result.Passed, json);
        Assert.Equal(0, result.Sounds![0].StartOffsetSeconds);
        Assert.Equal(0.01, result.Sounds[1].StartOffsetSeconds);
        Assert.Equal(0.5, result.Sounds[1].StartOffsetFraction);
        // Only the sound with an offset names one; the plain sound's JSON is as before.
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(json, "startOffsetSeconds"));

        var op = cluster.Client.Call("audio_events", """{"since":0}""");
        Assert.Contains("\"startOffsetFraction\":0.5", op);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(op, "startOffsetSeconds"));
    }

    [Fact]
    public void AMissingSoundFailsWithTheCountItSaw()
    {
        const string yaml = """
            name: no-clicks
            steps:
              - step: 2
            expect:
              - sound: { name: click }
              - sound: { name: click, count: 3 }
            """;
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        cluster.Client.Control.Audio = audio;
        var result = cluster.Run(ScenarioParser.Parse(yaml));
        Assert.False(result.Passed);
        var json = JsonSerializer.Serialize(result, ScenarioJson.Default.ScenarioResult);
        Assert.Contains("sound click was played 0 times, expected at least 1", json);
        Assert.Contains("sound click was played 0 times, expected exactly 3", json);
    }

    [Fact]
    public void SoundsBeforeTheScenarioDoNotCount()
    {
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        cluster.Client.Control.Audio = audio;
        cluster.Client.Call("input_key", """{"key":"Space"}""");
        cluster.Client.Step(1);
        var result = cluster.Run(ScenarioParser.Parse("name: later\nsteps:\n  - step: 1\nexpect:\n  - sound: { name: click, count: 0 }\n"));
        Assert.True(result.Passed, JsonSerializer.Serialize(result, ScenarioJson.Default.ScenarioResult));
    }

    [Fact]
    public void ALongRunOfScenariosStillSeesEveryLateSound()
    {
        // The first scenario asks for more sounds than the mixer's command queue holds while nothing renders; without a reset per scenario the
        // next one's sounds are refused and count as not started.
        var heavy = "name: heavy\nsteps:\n" + string.Concat(Enumerable.Repeat("  - press: Space\n  - step: 1\n", 1200));
        const string late = "name: late\nsteps:\n  - press: Space\n  - step: 1\nexpect:\n  - sound: { name: click, count: 1 }\n";
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        cluster.Client.Control.Audio = audio;
        cluster.Run(ScenarioParser.Parse(heavy));
        var result = cluster.Run(ScenarioParser.Parse(late));
        Assert.True(result.Passed, JsonSerializer.Serialize(result, ScenarioJson.Default.ScenarioResult));
        Assert.All(result.Sounds!, s => Assert.True(s.Started));
    }

    [Fact]
    public void TheUiScaleOverrideDoesNotCarryIntoTheNextScenario()
    {
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        var first = cluster.Run(ScenarioParser.Parse("name: scaled\nsteps:\n  - ui-scale: 2\n  - step: 1\n"));
        Assert.True(first.Passed, JsonSerializer.Serialize(first, ScenarioJson.Default.ScenarioResult));
        Assert.Equal(2f, cluster.Client.Game.UiScaleOverride);
        var second = cluster.Run(ScenarioParser.Parse("name: plain\nsteps:\n  - step: 1\n"));
        Assert.True(second.Passed);
        Assert.Null(cluster.Client.Game.UiScaleOverride);
    }

    [Fact]
    public void ManyScenariosAtTheDefaultVoiceLimitAllStartEverySound()
    {
        // 12 scenarios of 40 sounds each is 480 voices against a pool of 64: only a per-scenario reset keeps each one's plays started.
        using var audio = Audio();
        using var cluster = TestCluster.Start(new ClickGame(audio), new TestOptions { Width = 320, Height = 200, Gpu = GpuMode.Off });
        cluster.Client.Control.Audio = audio;
        for (var n = 0; n < 12; n++)
        {
            var yaml = $"name: s{n}\nsteps:\n" + string.Concat(Enumerable.Repeat("  - press: Space\n  - step: 1\n", 40)) + "expect:\n  - sound: { name: click, count: 40 }\n";
            var result = cluster.Run(ScenarioParser.Parse(yaml));
            Assert.True(result.Passed, $"scenario {n}: " + JsonSerializer.Serialize(result, ScenarioJson.Default.ScenarioResult));
            Assert.All(result.Sounds!, x => Assert.True(x.Started));
        }
    }
}
