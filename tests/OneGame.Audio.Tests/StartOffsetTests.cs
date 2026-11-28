namespace OneGame.Audio.Tests;

/// <summary>Start offsets: where in the clip the first rendered frame comes from, through the service and oneaudio's mixer.</summary>
public class StartOffsetTests
{
    private const int Rate = 48_000;
    private const int ClipFrames = 1000;

    // Mono centred sources are scaled by the equal-power pan law.
    private const double Centre = 0.70710678;

    private static AudioService Service() => AudioService.Create(new AudioServiceOptions
    {
        Capture = true,
        Limiter = OutputLimiterMode.Clamp,
        Device = new AudioDeviceOptions { SampleRate = Rate, Channels = 2 },
    });

    // A ramp: frame i holds i + 1 (in 16-bit units), so every frame is distinct and the source position can be read back from the output.
    private static Sound LoadRamp(AudioService s) => s.LoadSound(new MemoryStream(RampWav()));

    private static byte[] RampWav()
    {
        var wav = RealMixerTests.Wav(0, ClipFrames);
        for (var i = 0; i < ClipFrames; i++)
        {
            BitConverter.TryWriteBytes(wav.AsSpan(44 + (i * 2)), (short)(i + 1));
        }

        return wav;
    }

    // The source frame each of the first output frames came from, read back through the ramp.
    private static int[] Positions(AudioService s, int count)
    {
        var all = s.Capture!.Samples;
        var result = new int[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = (int)Math.Round((all[i * 2] / Centre * 32768) - 1);
        }

        return result;
    }

    private static int[] Expected(int start, int count, bool loop) =>
        [.. Enumerable.Range(0, count).Select(i => loop ? (start + i) % ClipFrames : start + i)];

    [Fact]
    public void ALoopStartsAtTheOffsetInSeconds()
    {
        using var s = Service();
        s.Play(LoadRamp(s), new PlayOptions { Loop = true, StartOffsetSeconds = 300.0 / Rate });
        s.Advance(2400);
        // Positions continue past the clip's end by wrapping to its start.
        Assert.Equal(Expected(300, 2400, loop: true), Positions(s, 2400));
    }

    [Fact]
    public void AFractionAndSecondsAdd()
    {
        using var s = Service();
        s.Play(LoadRamp(s), new PlayOptions { Loop = true, StartOffsetFraction = 0.25, StartOffsetSeconds = 100.0 / Rate });
        s.Advance(64);
        Assert.Equal(Expected(350, 64, loop: true), Positions(s, 64));
    }

    [Fact]
    public void ALoopWrapsAnOffsetPastItsEnd()
    {
        using var s = Service();
        s.Play(LoadRamp(s), new PlayOptions { Loop = true, StartOffsetSeconds = 2500.0 / Rate });
        s.Advance(1200);
        Assert.Equal(Expected(500, 1200, loop: true), Positions(s, 1200));
    }

    [Fact]
    public void AOneShotPlaysTheRestOfTheClipFromTheOffset()
    {
        using var s = Service();
        s.Play(LoadRamp(s), new PlayOptions { StartOffsetFraction = 0.9 });
        s.Advance(300);
        var all = s.Capture!.Samples;
        Assert.Equal(Expected(900, 100, loop: false), Positions(s, 100));
        for (var i = 100; i < 300; i++)
        {
            Assert.Equal(0f, all[i * 2]);
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(5.0)]
    public void AOneShotOffsetAtOrPastTheEndPlaysNothing(double fraction)
    {
        using var s = Service();
        var voice = s.Play(LoadRamp(s), new PlayOptions { StartOffsetFraction = fraction });
        Assert.True(voice.IsValid);
        s.Advance(1200);
        Assert.All(s.Capture!.Samples.ToArray(), v => Assert.Equal(0f, v));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void BadOffsetsCountAsZero(double value)
    {
        using var s = Service();
        s.Play(LoadRamp(s), new PlayOptions { StartOffsetSeconds = value, StartOffsetFraction = value });
        s.Advance(64);
        Assert.Equal(Expected(0, 64, loop: false), Positions(s, 64));
        Assert.Equal(0, s.GetPlayLog()[0].StartOffsetSeconds);
    }

    [Fact]
    public void WithoutAnOffsetTheOutputIsByteIdentical()
    {
        float[] Run(PlayOptions options)
        {
            using var s = Service();
            s.Play(LoadRamp(s), options);
            s.Advance(2400);
            return s.Capture!.Samples.ToArray();
        }

        var plain = Run(new PlayOptions { Loop = true });
        Assert.Equal(plain, Run(new PlayOptions { Loop = true, StartOffsetSeconds = 0, StartOffsetFraction = 0 }));
        Assert.Equal(Expected(0, 2400, loop: true), PositionsOf(plain, 2400));
    }

    private static int[] PositionsOf(float[] samples, int count) =>
        [.. Enumerable.Range(0, count).Select(i => (int)Math.Round((samples[i * 2] / Centre * 32768) - 1))];

    [Fact]
    public void TheOffsetIsInThePlayLogOnlyWhenItIsNotZero()
    {
        using var s = Service();
        var ramp = LoadRamp(s);
        s.Play(ramp);
        s.Play(ramp, new PlayOptions { Loop = true, StartOffsetSeconds = 0.5, StartOffsetFraction = 0.25 });
        var log = s.GetPlayLog();
        Assert.Equal(0, log[0].StartOffsetSeconds);
        Assert.Equal(0.5, log[1].StartOffsetSeconds);
        Assert.Equal(0.25, log[1].StartOffsetFraction);

        var plainJson = System.Text.Json.JsonSerializer.Serialize(log[0], PlayLogJson.Default.PlayedSound);
        var offsetJson = System.Text.Json.JsonSerializer.Serialize(log[1], PlayLogJson.Default.PlayedSound);
        Assert.DoesNotContain("startOffset", plainJson);
        Assert.Contains("\"startOffsetSeconds\":0.5", offsetJson);
        Assert.Contains("\"startOffsetFraction\":0.25", offsetJson);
    }
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(PlayedSound))]
internal sealed partial class PlayLogJson : System.Text.Json.Serialization.JsonSerializerContext;
