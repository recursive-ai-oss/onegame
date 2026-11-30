[API reference](../../index.md) › [OneGame.Control](../index.md) › OneGame.Control

# DeviceLossResult record

**Namespace:** `OneGame.Control`  
**Package:** [`RecursiveAI.OneGame.Control`](../index.md)  
**Implements:** [`IEquatable`](https://learn.microsoft.com/dotnet/api/system.iequatable-1)&lt;[`DeviceLossResult`](DeviceLossResult.md)&gt;

```csharp
public sealed record DeviceLossResult : IEquatable<DeviceLossResult>
```

Result of `device_lose`.

## Constructors

| Member | Description |
| --- | --- |
| [`DeviceLossResult(bool, DeviceLostInfo?)`](#m-ctor-bool-devicelostinfo) | Result of `device_lose`. |

### <a id="m-ctor-bool-devicelostinfo"></a>DeviceLossResult(bool, DeviceLostInfo?)

```csharp
public DeviceLossResult(bool Simulated, DeviceLostInfo? DeviceLost);
```

Result of `device_lose`.

**Parameters**

- `Simulated` (`bool`): True when this call made the device behave as lost; false when it already was, or the device layer cannot simulate a loss.
- `DeviceLost` ([`DeviceLostInfo`](../../OneGame.Host/OneGame.Host/DeviceLostInfo.md)?): The loss as the game saw it, or null when the device is still fine.

## Properties

| Member | Description |
| --- | --- |
| [`DeviceLost`](#m-devicelost) | The loss as the game saw it, or null when the device is still fine. |
| [`Simulated`](#m-simulated) | True when this call made the device behave as lost; false when it already was, or the device layer cannot simulate a loss. |

### <a id="m-devicelost"></a>DeviceLost

```csharp
public DeviceLostInfo? DeviceLost { get; init; }
```

The loss as the game saw it, or null when the device is still fine.

**Type:** [`DeviceLostInfo`](../../OneGame.Host/OneGame.Host/DeviceLostInfo.md)?

### <a id="m-simulated"></a>Simulated

```csharp
public bool Simulated { get; init; }
```

True when this call made the device behave as lost; false when it already was, or the device layer cannot simulate a loss.

**Type:** `bool`
