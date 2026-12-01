[API reference](../../index.md) › [OneGame.Platform](../index.md) › OneGame.Platform

# ProcessExit static class

**Namespace:** `OneGame.Platform`  
**Package:** [`RecursiveAI.OneGame.Platform`](../index.md)

```csharp
public static class ProcessExit
```

Ends the process at once, without running managed shutdown, finalizers or native library teardown. A graphics driver whose device was lost can block the thread that closes its window or device, and [`Environment.Exit()`](https://learn.microsoft.com/dotnet/api/system.environment.exit(system) then waits on it too; the operating system's own exit call does not.

## Methods

| Member | Description |
| --- | --- |
| [`Terminate(int)`](#m-terminate-int) | Ends the process with `code` immediately (`_exit` on Linux, macOS, iOS and Android; `TerminateProcess` on Windows). |

### <a id="m-terminate-int"></a>Terminate(int)

```csharp
public static bool Terminate(int code);
```

Ends the process with `code` immediately (`_exit` on Linux, macOS, iOS and Android; `TerminateProcess` on Windows). Nothing is flushed first: write and flush what must be kept before calling. Does not return on a platform that has the call.

**Parameters**

- `code` (`int`): The process exit code.

**Returns:** `bool` — False in a browser page, where a process cannot end itself; true is never returned because the process is gone.
