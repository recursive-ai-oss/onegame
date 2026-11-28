[API reference](../../index.md) › [OneGame.Audio](../index.md) › OneGame.Audio

# PlayOptions struct

**Namespace:** `OneGame.Audio`  
**Package:** [`RecursiveAI.OneGame.Audio`](../index.md)  
**Implements:** [`IEquatable`](https://learn.microsoft.com/dotnet/api/system.iequatable-1)&lt;[`PlayOptions`](PlayOptions.md)&gt;

```csharp
public readonly struct PlayOptions : IEquatable<PlayOptions>
```

How to play a [`Sound`](Sound.md).

## Constructors

| Member | Description |
| --- | --- |
| [`PlayOptions()`](#m-ctor) | Creates options for a plain one-shot on the sfx bus. |

### <a id="m-ctor"></a>PlayOptions()

```csharp
public PlayOptions();
```

Creates options for a plain one-shot on the sfx bus.

## Properties

| Member | Description |
| --- | --- |
| [`Bus`](#m-bus) | The bus to play on. |
| [`FadeInSeconds`](#m-fadeinseconds) | Seconds to fade in from silence. |
| [`Loop`](#m-loop) | Whether to restart at the end. |
| [`Pan`](#m-pan) | Stereo position, -1 (left) to 1 (right). |
| [`Pitch`](#m-pitch) | Speed and pitch multiplier, 0.0625 to 16. |
| [`Priority`](#m-priority) | Higher priorities win when all voices are busy. |
| [`StartAtFrame`](#m-startatframe) | The audio-timeline frame to start at, for sounds that must land on a given frame; 0 plays as soon as possible. |
| [`StartOffsetFraction`](#m-startoffsetfraction) | Starts the clip this fraction of its length in (0.25 is a quarter of the way). |
| [`StartOffsetSeconds`](#m-startoffsetseconds) | Starts the clip this many seconds in, measured in the clip's own time (before [`PlayOptions.Pitch`](PlayOptions.md#m-pitch)), so layered looping beds can start out of phase. |
| [`VariablePitch`](#m-variablepitch) | Set to change the pitch later with [`AudioService.SetPitch()`](AudioService.md#m-setpitch-voiceid-float-double); a sound that starts at pitch 1 ignores later changes otherwise. |
| [`Volume`](#m-volume) | Linear volume, 0 and up. |

### <a id="m-bus"></a>Bus

```csharp
public AudioBus Bus { get; init; }
```

The bus to play on. Default [`AudioBus.Sfx`](AudioBus.md#m-sfx).

**Type:** [`AudioBus`](AudioBus.md)

### <a id="m-fadeinseconds"></a>FadeInSeconds

```csharp
public double FadeInSeconds { get; init; }
```

Seconds to fade in from silence. Default 0.

**Type:** `double`

### <a id="m-loop"></a>Loop

```csharp
public bool Loop { get; init; }
```

Whether to restart at the end. Default false.

**Type:** `bool`

### <a id="m-pan"></a>Pan

```csharp
public float Pan { get; init; }
```

Stereo position, -1 (left) to 1 (right). Default 0.

**Type:** `float`

### <a id="m-pitch"></a>Pitch

```csharp
public float Pitch { get; init; }
```

Speed and pitch multiplier, 0.0625 to 16. Default 1. The mixer converts a clip's rate to its own, and that conversion runs between a quarter and 16 times: the fastest a clip can play is `4 x mixerRate / clipRate` (about 4.35 for a 44.1 kHz clip in a 48 kHz mixer). A value outside what the clip allows, zero, or a negative one plays at the nearest allowed speed, and NaN plays at 1; it never throws.

**Type:** `float`

### <a id="m-priority"></a>Priority

```csharp
public int Priority { get; init; }
```

Higher priorities win when all voices are busy. Default 0.

**Type:** `int`

### <a id="m-startatframe"></a>StartAtFrame

```csharp
public long StartAtFrame { get; init; }
```

The audio-timeline frame to start at, for sounds that must land on a given frame; 0 plays as soon as possible. Default 0.

**Type:** `long`

### <a id="m-startoffsetfraction"></a>StartOffsetFraction

```csharp
public double StartOffsetFraction { get; init; }
```

Starts the clip this fraction of its length in (0.25 is a quarter of the way). Adds to [`PlayOptions.StartOffsetSeconds`](PlayOptions.md#m-startoffsetseconds); the same wrap and clamp rules apply. Negative and NaN count as 0. Default 0.

**Type:** `double`

### <a id="m-startoffsetseconds"></a>StartOffsetSeconds

```csharp
public double StartOffsetSeconds { get; init; }
```

Starts the clip this many seconds in, measured in the clip's own time (before [`PlayOptions.Pitch`](PlayOptions.md#m-pitch)), so layered looping beds can start out of phase. Adds to [`PlayOptions.StartOffsetFraction`](PlayOptions.md#m-startoffsetfraction). A looping sound wraps an offset past its end into the loop; a one-shot clamps it to the end, so it plays nothing and ends at once. Negative, NaN and infinite values count as 0. A fade-in starts at the offset. Default 0 (the start).

**Type:** `double`

### <a id="m-variablepitch"></a>VariablePitch

```csharp
public bool VariablePitch { get; init; }
```

Set to change the pitch later with [`AudioService.SetPitch()`](AudioService.md#m-setpitch-voiceid-float-double); a sound that starts at pitch 1 ignores later changes otherwise. Default false.

**Type:** `bool`

### <a id="m-volume"></a>Volume

```csharp
public float Volume { get; init; }
```

Linear volume, 0 and up. Default 1.

**Type:** `float`
