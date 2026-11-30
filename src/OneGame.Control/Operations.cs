using System.Threading.Tasks;
using System.Text.Json.Serialization;

namespace OneGame.Control;

/// <summary>A control operation failed in a way the caller can act on. <see cref="Code"/> is stable; the message says what to change.</summary>
public sealed class ControlException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ControlException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Creates the exception.</summary>
    public ControlException(string code, string message, Exception inner)
        : base(message, inner)
    {
        Code = code;
    }

    /// <summary>A short stable identifier such as <c>unknown_op</c>, <c>bad_args</c>, <c>not_found</c> or <c>rejected</c>.</summary>
    public string Code { get; }
}

/// <summary>One operation of the control layer: the name every face uses, what it does, and its arguments as a JSON schema.</summary>
/// <param name="Name">The operation name, also the MCP tool name.</param>
/// <param name="Description">What it does, for a client reading the tool list.</param>
/// <param name="InputSchema">JSON schema of the arguments object.</param>
/// <param name="ChangesState">True when the operation can change the simulation (as opposed to only reading it).</param>
public sealed record ControlOp(string Name, string Description, string InputSchema, bool ChangesState);

/// <summary>Anything the MCP face can drive: a list of operations and a way to run one. A game's <see cref="ControlSurface"/> is one; a server's is another.</summary>
public interface IControlEndpoint
{
    /// <summary>The operations, each of which is an MCP tool.</summary>
    IReadOnlyList<ControlOp> Operations { get; }

    /// <summary>A sentence or two for a connecting client: where to start and what changes state.</summary>
    string Instructions { get; }

    /// <summary>Runs an operation; <paramref name="argsJson"/> is a JSON object or null.</summary>
    /// <param name="op">The operation's name.</param>
    /// <param name="argsJson">The arguments as a JSON object, or null.</param>
    /// <exception cref="ControlException">The operation is unknown, its arguments are wrong, or it failed.</exception>
    ControlResult Invoke(string op, string? argsJson = null);

    /// <summary>Runs an operation; operations that wait for the graphics device finish here without blocking the caller.</summary>
    /// <param name="op">The operation's name.</param>
    /// <param name="argsJson">The arguments as a JSON object, or null.</param>
    ValueTask<ControlResult> InvokeAsync(string op, string? argsJson = null) => ValueTask.FromResult(Invoke(op, argsJson));
}

/// <summary>What an operation returns: a JSON text and, for captures, the PNG bytes.</summary>
/// <param name="Json">The result object as JSON text.</param>
/// <param name="Png">PNG bytes of a captured frame, when the operation made one.</param>
public sealed record ControlResult(string Json, byte[]? Png = null);

/// <summary>Result of <c>info</c>, the operation to call first: which game this is, where it is in time, and what it is drawing with.</summary>
/// <param name="Game">The game's name.</param>
/// <param name="Tick">The world's simulation tick.</param>
/// <param name="Frame">Frames run (a frame is one tick plus UI and drawing).</param>
/// <param name="Hash">The state hash of all synced state, 16 hex digits.</param>
/// <param name="Width">Window width in pixels.</param>
/// <param name="Height">Window height in pixels.</param>
/// <param name="Scale">The UI scale in effect.</param>
/// <param name="Headless">True when there is no window (tests and servers).</param>
/// <param name="Screen">The name of the open UI screen, or null.</param>
/// <param name="Entities">How many entities the world holds.</param>
/// <param name="Screens">Names that <c>screen_open</c> accepts.</param>
/// <param name="Fixtures">Names that <c>fixture_load</c> accepts.</param>
/// <param name="Stage">The name of the render stage drawing the game.</param>
/// <param name="Adapter">The graphics adapter's name, or null when drawing on the CPU.</param>
/// <param name="Drift">Drift reports filed by the local replica; it must stay 0.</param>
/// <param name="Backend">The platform backend, such as <c>headless</c>, <c>x11</c> or <c>wayland</c> (the platform backend's name in lower case).</param>
/// <param name="Presented">Frames presented to the window so far.</param>
/// <param name="ScaleOverride">The UI scale set by <c>ui_scale</c>, or null when the scale follows the window.</param>
public sealed record InfoResult(
    string Game, long Tick, long Frame, string Hash, int Width, int Height, float Scale, bool Headless, string? Screen,
    int Entities, string[] Screens, string[] Fixtures, string Stage, string? Adapter, int Drift, string Backend, long Presented, float? ScaleOverride = null)
{
    /// <summary>Gets the art atlas: pages, entries, standalone textures and how many images were refused. Null when the sender predates it.</summary>
    public AtlasInfo? Atlas { get; init; }

    /// <summary>Gets frame timing as <c>overlay</c> reports it; present only while timing runs (the debug panel is visible).</summary>
    public TimingReport? Timing { get; init; }

    /// <summary>Gets what happened to the graphics device when it was lost (backend, operation, reason); null while it is fine. Once set, every operation that needs the device answers <c>device_lost</c>.</summary>
    public OneGame.Host.DeviceLostInfo? DeviceLost { get; init; }
}

/// <summary>Result of <c>device_lose</c>.</summary>
/// <param name="Simulated">True when this call made the device behave as lost; false when it already was, or the device layer cannot simulate a loss.</param>
/// <param name="DeviceLost">The loss as the game saw it, or null when the device is still fine.</param>
public sealed record DeviceLossResult(bool Simulated, OneGame.Host.DeviceLostInfo? DeviceLost);

/// <summary>The art atlas (SVG and image pages) as reported by <c>info</c>.</summary>
/// <param name="Pages">Pages in use.</param>
/// <param name="MaxPages">Pages the atlas may grow to.</param>
/// <param name="PageSize">Page edge in pixels.</param>
/// <param name="Entries">Rasterized entries held, on pages and standalone.</param>
/// <param name="Standalone">Standalone textures held (big rasters and overflow from full pages).</param>
/// <param name="StandaloneBytes">GPU bytes the standalone textures take.</param>
/// <param name="StandaloneLimit">The standalone texture budget in bytes.</param>
/// <param name="Overflowed">Rasters that got their own texture because every page was in use in the frame, since start.</param>
/// <param name="PageClears">Pages cleared to make room, since start.</param>
/// <param name="Refusals">Images that could not be drawn (atlas full for the frame, too large, undecodable), since start. Anything above zero is a defect.</param>
/// <param name="LastRefusal">What the latest refusal was, or null.</param>
public sealed record AtlasInfo(
    int Pages, int MaxPages, int PageSize, int Entries, int Standalone, long StandaloneBytes, long StandaloneLimit, long Overflowed, int PageClears, long Refusals, string? LastRefusal);

/// <summary>Result of <c>ui_scale</c>: the scale in effect, the override (null when following the window) and the window's own scale.</summary>
/// <param name="Scale">The UI scale in effect.</param>
/// <param name="Override">The scale set by this operation, or null when the UI follows the window's scale.</param>
/// <param name="WindowScale">The window's own scale factor (HiDPI).</param>
public sealed record UiScaleResult(float Scale, float? Override, float WindowScale);

/// <summary>Result of <c>net_wait</c>: whether the tick was reached before the timeout, and where the replica is.</summary>
/// <param name="Reached">True when the replica reached the tick.</param>
/// <param name="Tick">The replica's tick now.</param>
/// <param name="Hash">Its state hash now.</param>
public sealed record NetWaitResult(bool Reached, long Tick, string Hash);

/// <summary>Result of <c>net_diverge</c>: which entity was corrupted in the local replica.</summary>
/// <param name="Entity">The entity, as <c>Type#id</c>.</param>
/// <param name="Tick">The replica's tick.</param>
/// <param name="Hash">The replica's hash after the change.</param>
public sealed record NetDivergeResult(string Entity, long Tick, string Hash);

/// <summary>Result of <c>clipboard_get</c> and <c>clipboard_set</c>. <c>Text</c> is null when the clipboard holds no text.</summary>
/// <param name="Text">The clipboard text, or null.</param>
/// <param name="Ok">True when the clipboard is supported and the call worked.</param>
public sealed record ClipboardResult(string? Text, bool Ok);

/// <summary>Result of <c>step</c>, <c>hash</c> and the operations that change the world (<c>screen_open</c>, <c>fixture_load</c>, <c>reset</c>, <c>snapshot_load</c>).</summary>
/// <param name="Frame">Frames run so far.</param>
/// <param name="Tick">The world's tick afterwards.</param>
/// <param name="Hash">The state hash afterwards; equal hashes at equal ticks mean equal state.</param>
public sealed record StateResult(long Frame, long Tick, string Hash);

/// <summary>Result of <c>state_patch</c>: a synced property written directly, bypassing commands (for building a situation in a test).</summary>
/// <param name="Entity">The entity patched, as <c>Type#id</c> (or <c>Table[row]</c> for a hot table).</param>
/// <param name="Property">The property.</param>
/// <param name="Value">The value now stored, as text.</param>
/// <param name="Hash">The state hash after the patch.</param>
public sealed record PatchResult(string Entity, string Property, string Value, string Hash);

/// <summary>Result of <c>command_send</c>: <c>Queued</c> means it runs on the next tick.</summary>
/// <param name="Entity">The entity addressed, as <c>Type#id</c>.</param>
/// <param name="Command">The command name.</param>
/// <param name="Status">What became of it: the command status's name, <c>Queued</c> when accepted. An unknown command or arguments that do not fit are errors instead.</param>
public sealed record SendResult(string Entity, string Command, string Status);

/// <summary>One entity type's commands, as <c>commands_list</c> reports them (shown with the first entity of that type).</summary>
/// <param name="Entity">The entity, as <c>Type#id</c>.</param>
/// <param name="Type">The entity type name.</param>
/// <param name="Commands">Each command with its parameter signature.</param>
public sealed record CommandsResult(string Entity, string Type, string[] Commands);

/// <summary>Result of the input operations (<c>input_key</c>, <c>input_pointer</c>, <c>ui_click</c> and the like).</summary>
/// <param name="Focused">The focused UI element, or null.</param>
/// <param name="Hovered">The element under the pointer, or null.</param>
/// <param name="Tick">The world's tick; input is applied at the next frame, so step to see its effect.</param>
public sealed record InputResult(string? Focused, string? Hovered, long Tick);

/// <summary>Result of <c>ui_invoke</c>: the element's default action run without pointer events.</summary>
/// <param name="Target">The element, as its id or description.</param>
/// <param name="Invoked">True when the element had an action to run.</param>
/// <param name="Tick">The world's tick.</param>
public sealed record InvokeResult(string Target, bool Invoked, long Tick);

/// <summary>Result of <c>ui_hit</c>: the element a pointer event at a position would reach.</summary>
/// <param name="Element">The element's description, or null when nothing is there.</param>
/// <param name="Id">Its id, or null.</param>
public sealed record HitResult(string? Element, string? Id);

/// <summary>Result of <c>capture_frame</c>. The PNG itself travels beside the JSON (<see cref="ControlResult.Png"/>) or in <paramref name="Path"/>.</summary>
/// <param name="Path">The file written under the output folder, or null when none was asked for.</param>
/// <param name="Width">Pixel width.</param>
/// <param name="Height">Pixel height.</param>
/// <param name="Scale">The UI scale used.</param>
/// <param name="Sha256">Hash of the PNG bytes; the same state on the same renderer gives the same hash.</param>
/// <param name="Renderer">What drew it, such as <c>2d</c> or <c>cpu</c>.</param>
/// <param name="Tick">The world's tick when it was taken.</param>
/// <param name="Hash">The state hash when it was taken.</param>
public sealed record CaptureResult(string? Path, int Width, int Height, float Scale, string Sha256, string Renderer, long Tick, string Hash);

/// <summary>One frame of a captured sequence.</summary>
/// <param name="File">The PNG's file name, relative to the sequence folder.</param>
/// <param name="Tick">The world's tick for this frame.</param>
/// <param name="Hash">The state hash at that tick.</param>
/// <param name="Sha256">Hash of the PNG bytes.</param>
public sealed record SequenceFrame(string File, long Tick, string Hash, string Sha256);

/// <summary>The manifest of a captured sequence (also written to <c>manifest.json</c> beside the frames).</summary>
/// <param name="Game">The game's name.</param>
/// <param name="Width">Pixel width of each frame.</param>
/// <param name="Height">Pixel height of each frame.</param>
/// <param name="Scale">The UI scale.</param>
/// <param name="Fps">Frames per second of the playback the sequence is meant for.</param>
/// <param name="TicksPerFrame">Simulation ticks between captured frames.</param>
/// <param name="Renderer">What drew the frames.</param>
/// <param name="Frames">The frames in order.</param>
public sealed record SequenceManifest(
    string Game, int Width, int Height, float Scale, int Fps, int TicksPerFrame, string Renderer, SequenceFrame[] Frames);

/// <summary>Result of <c>capture_sequence</c>: numbered PNGs, a manifest, mixed WAV audio and optional video.</summary>
/// <param name="Directory">The folder written, under the output folder.</param>
/// <param name="Manifest">The manifest file's path.</param>
/// <param name="Frames">How many frames were captured.</param>
/// <param name="Width">Pixel width of each frame.</param>
/// <param name="Height">Pixel height of each frame.</param>
/// <param name="Fps">Playback frames per second.</param>
/// <param name="Wav">Path of the mixed audio, including silence.</param>
/// <param name="Mp4">Path of the muxed video, or null when skipped.</param>
/// <param name="Mp4SkipReason">Why no video was produced, or null on success.</param>
public sealed record SequenceResult(string Directory, string Manifest, int Frames, int Width, int Height, int Fps,
    string? Wav = null, string? Mp4 = null, string? Mp4SkipReason = null);

/// <summary>Result of <c>snapshot_save</c>: the world written as a snapshot, which <c>snapshot_load</c> (or a scenario's <c>snapshot</c> step) restores exactly.</summary>
/// <param name="Path">The file written under the output folder, or null when the snapshot came back inline.</param>
/// <param name="Bytes">The snapshot's size.</param>
/// <param name="Base64">The snapshot as base64 when no path was given, otherwise null.</param>
/// <param name="Hash">The state hash at the time.</param>
/// <param name="Tick">The world's tick at the time.</param>
public sealed record SnapshotResult(string? Path, int Bytes, string? Base64, string Hash, long Tick);

/// <summary>Result of <c>audio_capture</c>: what the capture sink holds after the advance.</summary>
/// <param name="Path">The WAV file written under the output folder, or null.</param>
/// <param name="Frames">Frames recorded since the sink was last cleared.</param>
/// <param name="Seconds">The same in seconds.</param>
/// <param name="Peak">The highest sample magnitude recorded.</param>
/// <param name="Sha256">Hash of the WAV file, when written.</param>
/// <param name="Loudness">The output loudness now.</param>
/// <param name="BusLoudness">The loudness of each metered bus, measured before ducking.</param>
public sealed record AudioCaptureResult(string? Path, int Frames, double Seconds, float Peak, string? Sha256, OneGame.Audio.LoudnessStatus Loudness, BusLoudnessStatus[] BusLoudness);

/// <summary>One metered bus in <see cref="AudioCaptureResult"/>.</summary>
/// <param name="Index">The bus index.</param>
/// <param name="Name"><c>music</c>, <c>sfx</c>, <c>ui</c> or null.</param>
/// <param name="Loudness">Its loudness since the last reset, measured before ducking and the master stage.</param>
public sealed record BusLoudnessStatus(int Index, string? Name, OneGame.Audio.LoudnessStatus Loudness);

/// <summary>Source-generated JSON metadata for control results; nothing here uses reflection.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InfoResult))]
[JsonSerializable(typeof(DeviceLossResult))]
[JsonSerializable(typeof(OneGame.Steam.Input.SteamInputReport))]
[JsonSerializable(typeof(AudioEventsResult))]
[JsonSerializable(typeof(HapticsResult))]
[JsonSerializable(typeof(WindowResult))]
[JsonSerializable(typeof(GestureClaimResult))]
[JsonSerializable(typeof(StateResult))]
[JsonSerializable(typeof(UiScaleResult))]
[JsonSerializable(typeof(PatchResult))]
[JsonSerializable(typeof(SendResult))]
[JsonSerializable(typeof(CommandsResult))]
[JsonSerializable(typeof(CommandsResult[]))]
[JsonSerializable(typeof(InputResult))]
[JsonSerializable(typeof(InvokeResult))]
[JsonSerializable(typeof(HitResult))]
[JsonSerializable(typeof(ClipboardResult))]
[JsonSerializable(typeof(CaptureResult))]
[JsonSerializable(typeof(SequenceManifest))]
[JsonSerializable(typeof(SequenceResult))]
[JsonSerializable(typeof(SnapshotResult))]
[JsonSerializable(typeof(OneGame.Host.NetStatus))]
[JsonSerializable(typeof(NetWaitResult))]
[JsonSerializable(typeof(NetDivergeResult))]
[JsonSerializable(typeof(ShadersResult))]
[JsonSerializable(typeof(HotReloadResult))]
[JsonSerializable(typeof(AssetsResult))]
[JsonSerializable(typeof(TweensResult))]
[JsonSerializable(typeof(OverlayResult))]
[JsonSerializable(typeof(TimingReport))]
[JsonSerializable(typeof(OneGame.Gpu.Graph.RenderGraphReport))]
[JsonSerializable(typeof(OneGame.UI.Kit.ThemeLintReport))]
[JsonSerializable(typeof(OneGame.Audio.AudioStatus))]
[JsonSerializable(typeof(OneGame.Purchases.PurchaseStatus))]
[JsonSerializable(typeof(StoreProductsStatus))]
[JsonSerializable(typeof(AudioCaptureResult))]
[JsonSerializable(typeof(CameraResult))]
[JsonSerializable(typeof(PickResult))]
[JsonSerializable(typeof(ProjectResult))]
[JsonSerializable(typeof(SceneModelsResult))]
[JsonSerializable(typeof(Draw2DReport))]
[JsonSerializable(typeof(ParticlesReport))]
[JsonSerializable(typeof(BusLoudnessStatus))]
[JsonSerializable(typeof(QualityResult))]
[JsonSerializable(typeof(EnvironmentResult))]
[JsonSerializable(typeof(RenderScaleResult))]
[JsonSerializable(typeof(VolumetricResult))]
[JsonSerializable(typeof(EnvironmentLoadResult))]
[JsonSerializable(typeof(SavesResult))]
public sealed partial class ControlJson : JsonSerializerContext
{
}

/// <summary>The operation table. Every face (CLI, test API, MCP) is a view of this list.</summary>
public static partial class ControlOps
{
    private static string NavActionList => "\"" + string.Join("\",\"", NavActions.Names) + "\"";

    private const string NoArgs = """{"type":"object","properties":{}}""";

    /// <summary>All operations.</summary>
    public static IReadOnlyList<ControlOp> All { get; } =
    [
        new("info", "Describe the running game: tick, frame, state hash, window size, the open screen, and the screens and fixtures it declares.", NoArgs, false),
        new("hash", "The current tick and the 64-bit state hash (hex).", NoArgs, false),
        new("state_query",
            "Read synced state as JSON. With no arguments: the whole world (entities and tables). With entity: that entity. With property too: just that value. 'entity' is a numeric id, a type name (first of that type) or 'Type#n' (nth of that type, from 1). With table (a hot table's name) instead of entity: the table's rows, one row with 'row' (from 0). 'property' is a path: a name, [index] into a list or table, and names after it (Fitted[0].Kind); on a list, 'count' is its length. For a game connected with --connect, 'scope' reads that followed scope's replica instead of the main one.",
            """{"type":"object","properties":{"scope":{"type":"integer"},"entity":{"type":"string"},"table":{"type":"string"},"row":{"type":"integer","minimum":0},"property":{"type":"string"}}}""", false),
        new("state_patch",
            "Set one scalar synced property from text (numbers, bool, string, Fixed like '12.5'; enums by number). Give entity, or table and row (a hot table's name and a row from 0) with property as the column. The change bypasses commands; a recording that is running continues from the edited state, so replay includes it. Step first if commands are queued.",
            """{"type":"object","properties":{"entity":{"type":"string"},"table":{"type":"string"},"row":{"type":"integer","minimum":0},"property":{"type":"string"},"value":{"type":"string"}},"required":["property","value"]}""", true),
        new("commands_list", "List the commands an entity accepts, with parameter types. Without 'entity', every entity type present.",
            """{"type":"object","properties":{"entity":{"type":"string"}}}""", false),
        new("command_send",
            "Send a command to an entity as a player would. It is queued and runs on the next tick (use step). 'args' are the parameters as strings, in order. For a game connected with --connect, 'scope' picks which followed scope's entity is commanded (default: the main scope); the command goes to that scope's authority, which applies its usual trust checks.",
            """{"type":"object","properties":{"scope":{"type":"integer"},"entity":{"type":"string"},"command":{"type":"string"},"args":{"type":"array","items":{"type":"string"}}},"required":["entity","command"]}""", true),
        new("net_status", "The connection of a game started with --connect: transport state, the replica's state, tick and hash, resyncs, drift count, and round-trip time, loss and retransmits. Fails with 'not_connected' for a game that runs its own world.", NoArgs, false),
        new("net_wait", "Pump the connection until the replica reaches 'tick' (a server tick number), or for 'timeoutMs' (default 10000, at most 120000). Returns whether it got there, and the tick and hash.",
            """{"type":"object","properties":{"tick":{"type":"integer","minimum":0},"timeoutMs":{"type":"integer","minimum":0,"maximum":120000}},"required":["tick"]}""", false),
        new("net_diverge", "Test hook: corrupt a replica entity locally (flip a bit of its serialized state) so that drift detection can be exercised. 'entity' defaults to the first entity. The replica reports drift at the server's next hash check.",
            """{"type":"object","properties":{"entity":{"type":"string"}}}""", true),
        new("input_pointer",
            "Inject pointer input through the platform event queue. action: move, down, up, click, wheel. Positions are window pixels.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["move","down","up","click","wheel"]},"x":{"type":"number"},"y":{"type":"number"},"button":{"type":"string","enum":["left","right","middle"]},"dx":{"type":"number"},"dy":{"type":"number"}},"required":["action"]}""", true),
        new("input_key", "Inject a key. key is a DOM name (Enter, Escape, Tab, ArrowLeft, a, F5, ' ') or a key name (Digit1). action: press (default), down, up. modifiers: Shift, Control, Alt, Meta held during the press.",
            """{"type":"object","properties":{"key":{"type":"string"},"action":{"type":"string","enum":["press","down","up"]},"modifiers":{"type":"array","items":{"type":"string"}}},"required":["key"]}""", true),
        new("input_text", "Inject typed text (a TextInput event).", """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}""", true),
        new("input_composition", "Inject an input method's pre-edit text (a TextComposition event), as an IME does while composing. An empty text ends the composition; send the finished text with input_text.",
            """{"type":"object","properties":{"text":{"type":"string"},"cursorStart":{"type":"integer"},"cursorEnd":{"type":"integer"}},"required":["text"]}""", true),
        new("clipboard_get", "Read the system clipboard's text (null when empty). selection: clipboard (default) or primary (X11 only).",
            """{"type":"object","properties":{"selection":{"type":"string","enum":["clipboard","primary"]}}}""", false),
        new("clipboard_set", "Put text on the system clipboard, so a paste (Control+V) can be tested. selection: clipboard (default) or primary (X11 only).",
            """{"type":"object","properties":{"text":{"type":"string"},"selection":{"type":"string","enum":["clipboard","primary"]}},"required":["text"]}""", false),
        new("input_nav", "Inject a controller button on a virtual gamepad. Actions: up, down, left, right, next, previous, activate, cancel; or any button by name: south east west north (a b x y), left_shoulder right_shoulder, back, start, guide, left_stick right_stick, dpad_up dpad_down dpad_left dpad_right, misc1, touchpad, paddle1..paddle4. The button is pressed and released.",
            """{"type":"object","properties":{"action":{"type":"string","enum":[__NAV__]}},"required":["action"]}""".Replace("__NAV__", NavActionList), true),
        new("ui_scale", "Read or set the UI scale override. With scale (a number above 0, at most 16) the UI is laid out at that scale instead of the window's; with scale null, or reset true, it follows the window again. Returns the scale in effect.",
            """{"type":"object","properties":{"scale":{"type":["number","null"],"exclusiveMinimum":0,"maximum":16},"reset":{"type":"boolean"}}}""", false),
        new("step", "Run frames. Each frame handles input, runs one 60 Hz tick and updates the UI. Returns the new tick and state hash.",
            """{"type":"object","properties":{"frames":{"type":"integer","minimum":1,"maximum":1000000}}}""", true),
        new("ui_tree", "Dump the UI tree as JSON (kind, id, classes, states, text, boxes, computed style). 'id' limits it to a subtree.",
            """{"type":"object","properties":{"id":{"type":"string"},"allStyles":{"type":"boolean"},"children":{"type":"boolean"}}}""", false),
        new("ui_query", "Find UI elements by selector (Kind, #id, .class, :hover, :focus, descendant and > combinators). Returns each match without children.",
            """{"type":"object","properties":{"selector":{"type":"string"}},"required":["selector"]}""", false),
        new("ui_invoke", "Click a UI element without a pointer, by id or selector (first match).",
            """{"type":"object","properties":{"id":{"type":"string"},"selector":{"type":"string"}}}""", true),
        new("ui_click", "Click the center of a UI element with real pointer events (move, down, up), by id or selector (first match).",
            """{"type":"object","properties":{"id":{"type":"string"},"selector":{"type":"string"}}}""", true),
        new("ui_hit", "The element a pointer event at this position would reach.",
            """{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"]}""", false),
        new("screen_open", "Replace the UI with a declared screen.", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""", true),
        new("fixture_load", "Replace the world with a declared fixture.", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""", true),
        new("reset", "Start a new game: a fresh world from the game's setup, optionally with another seed. A recording that is running keeps both worlds.", """{"type":"object","properties":{"seed":{"type":"integer","minimum":0}}}""", true),
        new("snapshot_save", "Write the world as a snapshot to 'path' (under the output folder), or return it as base64 when no path is given.",
            """{"type":"object","properties":{"path":{"type":"string"}}}""", false),
        new("snapshot_load", "Replace the world with a snapshot, from 'path' or 'base64'.",
            """{"type":"object","properties":{"path":{"type":"string"},"base64":{"type":"string"}}}""", true),
        new("shaders",
            "Hot-reload status of the game's registered shaders. Checks their files first: a changed one is recompiled and, when its interface still matches, swapped in; otherwise the old shader keeps running and the state says why (compile_error with file and line, or incompatible).",
            NoArgs, true),
        new("hot_reload",
            "Development hot reload status. A game started by 'onegame run' applies code edits while it runs: active, how many edits were applied (applied) and which types they changed, the state of the last one (applied, rude = needs a restart, error = does not compile, restarted = restarted after a rude edit with the world kept) and its message, and replaySafe (false once an edit was applied: recordings made across an edit and hashes compared with a clean run will not reproduce). Shows a pending edit first.",
            NoArgs, true),
        new("render_graph",
            "Describe the render graph of the last frame drawn: every pass in order (type, what it reads and writes, whether it was culled, GPU time in microseconds when measured), every texture and buffer (format, size, lifetime, which allocation it shares), and totals (memory in use versus memory without sharing). Draws one frame offscreen first if none was drawn. Fails with 'no_graph' without a graphics device.",
            NoArgs, false),
        new("theme_lint",
            "Check the UI theme in effect for legibility: WCAG 2.x AA contrast of every text, state and indicator color pair the kit draws (text 4.5:1; disabled text and indicators such as the focus ring 3:1), using the tokens as the cascade resolved them, game overrides included. Returns passed, the number of pairs checked, the failing pairs (token names, colors, ratio, required) worst first, and every pair.",
            NoArgs, false),
        new("capture_frame",
            "Render the current state offscreen to a PNG. size is WxH or a name (360p 720p 1080p 1440p 4k deck phone tablet); scale is the UI scale. With 'path' the file is written under the output folder. With presented=true, a windowed game instead returns the frame it presents to its window (the swapchain image, at the window's size; size and scale are ignored).",
            """{"type":"object","properties":{"size":{"type":"string"},"scale":{"type":"number"},"path":{"type":"string"},"presented":{"type":"boolean"}}}""", false),
        new("capture_sequence",
            "Run frames and capture each one: 'count' captures, 'ticksPerFrame' ticks between them. Writes frame-NNNN.png, manifest.json and sample-aligned mixed audio.wav into 'dir' under the output folder. If ffmpeg is on PATH, also writes video.mp4 with audio; otherwise reports a skip reason.",
            """{"type":"object","properties":{"dir":{"type":"string"},"count":{"type":"integer","minimum":1,"maximum":3600},"ticksPerFrame":{"type":"integer","minimum":1},"size":{"type":"string"},"scale":{"type":"number"},"fps":{"type":"integer","minimum":1,"maximum":1000}},"required":["dir","count"]}""", true),
        new("audio",
            "The mixing state of the game's audio as JSON: every bus (volume, mute, low-pass, high-pass, reverb, ducking), the master limiter and its gain reduction, the loudness at the output (momentary, short-term and integrated LUFS, true peak dBTP, seconds measured; null while silent), and the music track's position and length. With reset=true the loudness measurement starts over first, so a scene can be measured from its beginning. enableMeter=BUS or disableMeter=BUS moves a per-bus loudness meter, and meterRequest in the answer says what came of it: metered, no_free_slot (every slot is used by another bus; freeBusMeters is 0), queue_full (a slot is free; try again), unavailable (this service measures no buses) or disabled. Fails with 'no_audio' when the game runs no audio service. The device section says where the sound goes: backend, the device's own state (started, paused, awaiting_gesture, interrupted), underruns, frames written and frames the device has taken, and the peak among them (0 = only silence reached the device). unlock=true asks a web page to start audio (works only after a user gesture; the answer is in device.request); interrupt=begin|end posts an iOS audio-session interruption; suspend=true|false stops or starts the device as the app lifecycle does.",
            """{"type":"object","properties":{"reset":{"type":"boolean"},"enableMeter":{"type":"integer","minimum":0},"disableMeter":{"type":"integer","minimum":0},"unlock":{"type":"boolean"},"interrupt":{"type":"string","enum":["begin","end"]},"suspend":{"type":"boolean"}}}""", false),
        new("audio_capture",
            "For a game whose audio runs on the capture sink (no device): render 'seconds' of audio (default 1) and report the frames, peak and loudness. With 'path' the whole recording is written as a WAV under the output folder, with its SHA-256. clear=true empties the recording first; reset=true restarts the loudness measurement. Fails with 'rejected' when audio plays on a device.",
            """{"type":"object","properties":{"seconds":{"type":"number","minimum":0,"maximum":600},"path":{"type":"string"},"clear":{"type":"boolean"},"reset":{"type":"boolean"}}}""", true),
        ..QualityOps,
        ..Scene3DOps,
        ..Draw2DOps,
        ..ParticleOps,
        ..TouchOps,
        ..StoreOps,
        ..SaveOps,
        ..SteamInputOps,
        ..ActionOps,
        ..AudioEventOps,
        ..HapticOps,
        new("device_lose",
            "Test hook: make the graphics device behave as if the driver had reset it, so a game's DeviceLost handler and its save-and-exit or reload path can be rehearsed. Returns {simulated, deviceLost}. Afterwards every operation that needs the device (capture_frame, capture_sequence, render_graph, pick, project, scene_models, environment, draw_view, shaders, hot_reload) answers the error 'device_lost', while step, state, input and saves keep working. info reports deviceLost. Debug builds only, like all control.",
            NoArgs, false),
        ..SimEventOps,
        ..WindowOps,
        ..GestureOps,
        ..AssetOps,
        ..TweenOps,
        ..PageOps,
        ..OverlayOps,
        new("quit", "Ask the game to exit.", NoArgs, false),
    ];
}
