[API reference](../../index.md) › [OneGame.Host](../index.md) › OneGame.Host

# DeviceLostInfo record

**Namespace:** `OneGame.Host`  
**Package:** [`RecursiveAI.OneGame.Host`](../index.md)  
**Implements:** [`IEquatable`](https://learn.microsoft.com/dotnet/api/system.iequatable-1)&lt;[`DeviceLostInfo`](DeviceLostInfo.md)&gt;

```csharp
public sealed record DeviceLostInfo : IEquatable<DeviceLostInfo>
```

What a game is told when its graphics device is lost (a driver reset, the GPU removed, the browser destroying the device). See `docs/device-loss.md`.

## Constructors

| Member | Description |
| --- | --- |
| [`DeviceLostInfo(string, string?, string, string)`](#m-ctor-string-string-string-string) | What a game is told when its graphics device is lost (a driver reset, the GPU removed, the browser destroying the device). |

### <a id="m-ctor-string-string-string-string"></a>DeviceLostInfo(string, string?, string, string)

```csharp
public DeviceLostInfo(string Backend, string? Operation, string Reason, string Message);
```

What a game is told when its graphics device is lost (a driver reset, the GPU removed, the browser destroying the device). See `docs/device-loss.md`.

**Parameters**

- `Backend` (`string`): The graphics backend that lost the device: `Vulkan`, `Metal` or `WebGpu`.
- `Operation` (`string?`): The call that met the loss first (for example `vkQueueSubmit2`), or null when the device's own signal came first.
- `Reason` (`string`): Why, in words: `Reported` (the driver said so), `NoProgress` (no work finished within the device's loss timeout), `Destroyed` (the browser destroyed it), `Simulated` (a test asked for it) or `Unknown`.
- `Message` (`string`): A sentence for a log or a player.

## Properties

| Member | Description |
| --- | --- |
| [`Backend`](#m-backend) | The graphics backend that lost the device: `Vulkan`, `Metal` or `WebGpu`. |
| [`Message`](#m-message) | A sentence for a log or a player. |
| [`Operation`](#m-operation) | The call that met the loss first (for example `vkQueueSubmit2`), or null when the device's own signal came first. |
| [`Reason`](#m-reason) | Why, in words: `Reported` (the driver said so), `NoProgress` (no work finished within the device's loss timeout), `Destroyed` (the browser destroyed it), `Simulated` (a test asked for it) or `Unknown`. |

### <a id="m-backend"></a>Backend

```csharp
public string Backend { get; init; }
```

The graphics backend that lost the device: `Vulkan`, `Metal` or `WebGpu`.

**Type:** `string`

### <a id="m-message"></a>Message

```csharp
public string Message { get; init; }
```

A sentence for a log or a player.

**Type:** `string`

### <a id="m-operation"></a>Operation

```csharp
public string? Operation { get; init; }
```

The call that met the loss first (for example `vkQueueSubmit2`), or null when the device's own signal came first.

**Type:** `string?`

### <a id="m-reason"></a>Reason

```csharp
public string Reason { get; init; }
```

Why, in words: `Reported` (the driver said so), `NoProgress` (no work finished within the device's loss timeout), `Destroyed` (the browser destroyed it), `Simulated` (a test asked for it) or `Unknown`.

**Type:** `string`
