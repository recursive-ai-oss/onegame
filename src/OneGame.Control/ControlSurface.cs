using System.Threading.Tasks;
using OneGame.Audio;
using OneGame.Core;
using OneGame.Host;
using OneGame.Platform;
using OneGame.UI;

namespace OneGame.Control;

/// <summary>
/// The control layer: every operation of <see cref="ControlOps"/> run against one <see cref="GameInstance"/>. The command line, the test
/// API and live control (MCP) all call <see cref="Invoke"/>; none of them reaches into the game any other way.
/// </summary>
/// <example>
/// <code>
/// var control = new ControlSurface(game, outputDirectory: "artifacts");
/// string info = control.Call("info");                                   // JSON text
/// control.Call("command_send", """{"entity":"Court","command":"Launch"}""");
/// control.Call("step", """{"frames":20}""");
/// var shot = control.Invoke("capture_frame", """{"size":"720p","path":"after.png"}""");
/// Console.WriteLine(shot.Json);                                         // path, size, sha256, tick, hash
/// </code>
/// </example>
public sealed partial class ControlSurface : IControlEndpoint
{
    private const int MaxSnapshotBytes = 64 * 1024 * 1024;
    private int _gamepad = -1;

    /// <summary>Creates a control surface over a game.</summary>
    /// <param name="game">The game to control.</param>
    /// <param name="outputDirectory">Where captures and snapshots are written and read. Relative paths in operations resolve here and may not leave it. Defaults to the current directory; the game runner passes its <c>--artifacts</c> folder.</param>
    public ControlSurface(GameInstance game, string? outputDirectory = null)
    {
        Game = game ?? throw new ArgumentNullException(nameof(game));
        OutputDirectory = Path.GetFullPath(outputDirectory ?? Directory.GetCurrentDirectory());
        Overlay = DebugOverlay.For(game);
        Overlay.AudioSource = () => Audio ?? AudioService.Active;
        // Stamp plays from the first one on, not from the first read of the log. A service named later through Audio takes over the clock.
        if (AudioService.Active is { FrameClock: null } newest)
        {
            newest.FrameClock = () => Game.Frame;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ControlOp> Operations => ControlOps.All;

    /// <inheritdoc />
    public string Instructions => "Controls one running onegame game. Call info first. Mutating tools (command_send, input_*, step) act on the live game; step advances time. State reads are JSON.";

    /// <summary>The controlled game.</summary>
    public GameInstance Game { get; }

    /// <summary>The folder operations may write to and read from.</summary>
    public string OutputDirectory { get; }

    /// <summary>Runs an operation and returns its JSON text.</summary>
    /// <param name="op">The operation's name; <see cref="Operations"/> lists them.</param>
    /// <param name="argsJson">The arguments as a JSON object, or null for none.</param>
    /// <exception cref="ControlException">The operation is unknown, its arguments are wrong, or it failed.</exception>
    public string Call(string op, string? argsJson = null) => Invoke(op, argsJson).Json;

    /// <summary>Runs an operation. <paramref name="argsJson"/> is a JSON object (or null for none). Use this over <see cref="Call"/> to get the PNG bytes of a capture.</summary>
    /// <param name="op">The operation's name.</param>
    /// <param name="argsJson">The arguments as a JSON object, or null for none.</param>
    /// <exception cref="ControlException">The operation is unknown, its arguments are wrong, or it failed.</exception>
    public ControlResult Invoke(string op, string? argsJson = null) => InvokeAsync(op, argsJson).AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Runs an operation like <see cref="Invoke"/>. Operations that read pixels back from the graphics device can take a while on a
    /// platform that cannot block (a browser page), so they finish here; everything else completes before this returns.
    /// </summary>
    /// <param name="op">The operation's name.</param>
    /// <param name="argsJson">The arguments as a JSON object, or null for none.</param>
    /// <exception cref="ControlException">The operation is unknown, its arguments are wrong, or it failed.</exception>
    public async ValueTask<ControlResult> InvokeAsync(string op, string? argsJson = null)
    {
        ArgumentNullException.ThrowIfNull(op);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new ControlException("bad_args", "The arguments are not valid JSON: " + ex.Message, ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ControlException("bad_args", "The arguments must be a JSON object.");
            }

            var a = new Args(doc.RootElement);
            if (Game.DeviceLoss is { } lost && NeedsDevice(op))
            {
                throw DeviceLostError(lost);
            }

            try
            {
                return await DispatchAsync(op, a);
            }
            catch (RecursiveAI.OneGpu.GpuDeviceLostException ex)
            {
                // A call met the loss first: the game hears about it (once) exactly as if its own frame had.
                Game.ReportDeviceLost(ex);
                throw DeviceLostError(Game.DeviceLoss!, ex);
            }
            catch (KeyNotFoundException ex)
            {
                throw new ControlException("not_found", ex.Message, ex);
            }
            catch (InvalidDataException ex)
            {
                throw new ControlException("bad_data", ex.Message, ex);
            }
            catch (ReplicaWriteException ex)
            {
                throw new ControlException("replica", ex.Message, ex);
            }
        }
    }

    // The operations that draw, read pixels back or create GPU resources. Everything else keeps working after a device loss.
    private static bool NeedsDevice(string op) => op is "capture_frame" or "capture_sequence" or "render_graph" or "pick" or "project" or "scene_models" or "environment" or "draw_view" or "shaders" or "hot_reload";

    private static ControlException DeviceLostError(DeviceLostInfo lost, Exception? inner = null) =>
        inner is null ? new("device_lost", LostText(lost)) : new("device_lost", LostText(lost), inner);

    private static string LostText(DeviceLostInfo lost) =>
        lost.Message + " The game keeps running without drawing: save and exit, or reload the page. Operations that need the graphics device fail until then.";

    private DeviceLossResult DeviceLose() => new(Game.SimulateDeviceLoss(), Game.DeviceLoss);

    private ControlResult Dispatch(string op, Args a) => op switch
    {
        "info" => Json(Info(), ControlJson.Default.InfoResult),
        "device_lose" => Json(DeviceLose(), ControlJson.Default.DeviceLossResult),
        "hash" or "reset" or "quit" or "step" or "screen_open" or "fixture_load" or "snapshot_load" => Json(Mutate(op, a), ControlJson.Default.StateResult),
        "state_query" => new ControlResult(StateQuery(a)),
        "state_patch" => Json(StatePatch(a), ControlJson.Default.PatchResult),
        "commands_list" => Json(CommandsList(a), ControlJson.Default.CommandsResultArray),
        "command_send" => Json(CommandSend(a), ControlJson.Default.SendResult),
        "net_status" => Json(Remote().Status(), ControlJson.Default.NetStatus),
        "net_wait" => Json(NetWait(a), ControlJson.Default.NetWaitResult),
        "net_diverge" => Json(NetDiverge(a), ControlJson.Default.NetDivergeResult),
        "input_pointer" => Json(InputPointer(a), ControlJson.Default.InputResult),
        "input_key" => Json(InputKey(a), ControlJson.Default.InputResult),
        "input_text" => Json(InputText(a), ControlJson.Default.InputResult),
        "input_nav" => Json(InputNav(a), ControlJson.Default.InputResult),
        "input_composition" => Json(InputComposition(a), ControlJson.Default.InputResult),
        "clipboard_get" => Json(ClipboardGet(a), ControlJson.Default.ClipboardResult),
        "clipboard_set" => Json(ClipboardSet(a), ControlJson.Default.ClipboardResult),
        "ui_scale" => Json(UiScale(a), ControlJson.Default.UiScaleResult),
        "ui_tree" => new ControlResult(UiTree(a)),
        "ui_query" => new ControlResult(UiQuery(a)),
        "ui_invoke" => Json(UiInvoke(a), ControlJson.Default.InvokeResult),
        "ui_click" => Json(UiClick(a), ControlJson.Default.InputResult),
        "ui_hit" => Json(UiHit(a), ControlJson.Default.HitResult),
        "snapshot_save" => Json(SnapshotSave(a), ControlJson.Default.SnapshotResult),
        "shaders" => Json(ShaderCheck(), ControlJson.Default.ShadersResult),
        "hot_reload" => Json(HotReload(), ControlJson.Default.HotReloadResult),
        "assets" => Json(AssetsOp(a), ControlJson.Default.AssetsResult),
        "tweens" => Json(TweensOp(a), ControlJson.Default.TweensResult),
        "pages" => new ControlResult(PagesOp()),
        "overlay" => Json(OverlayOp(a), ControlJson.Default.OverlayResult),
        "render_graph" => Json(RenderGraphReport(), ControlJson.Default.RenderGraphReport),
        "theme_lint" => Json(ThemeLintCheck(), ControlJson.Default.ThemeLintReport),
        "steam_input" => Json(SteamInputOp(a), ControlJson.Default.SteamInputReport),
        "actions" => new ControlResult(ActionsOp(a)),
        "input_pad" => Json(InputPad(a), ControlJson.Default.InputResult),
        "audio" => Json(AudioReport(a), ControlJson.Default.AudioStatus),
        "window" => Json(WindowOp(a), ControlJson.Default.WindowResult),
        "system_gestures" => Json(GestureOp(a), ControlJson.Default.GestureClaimResult),
        "input_back" => Json(InputBack(), ControlJson.Default.InputResult),
        "audio_events" => Json(AudioEvents(a), ControlJson.Default.AudioEventsResult),
        "haptics" => Json(HapticsOp(a), ControlJson.Default.HapticsResult),
        "sim_events" => SimEventsOp(a),
        "audio_capture" => Json(AudioCapture(a), ControlJson.Default.AudioCaptureResult),
        "store" when a.Str("action") == "products" => Json(StoreProducts(), ControlJson.Default.StoreProductsStatus),
        "store" => Json(StoreAction(a), ControlJson.Default.PurchaseStatus),
        "saves" => Json(SavesOp(a), ControlJson.Default.SavesResult),
        "capture_frame" => CaptureFrameAsync(a).AsTask().GetAwaiter().GetResult(),
        "capture_sequence" => Json(CaptureSequenceAsync(a).AsTask().GetAwaiter().GetResult(), ControlJson.Default.SequenceResult),
        "quality" => Json(Quality(a), ControlJson.Default.QualityResult),
        "render_scale" => Json(RenderScaleOp(a), ControlJson.Default.RenderScaleResult),
        "volumetric" => Json(VolumetricOp(a), ControlJson.Default.VolumetricResult),
        "environment" => Json(EnvironmentOp(a), ControlJson.Default.EnvironmentResult),
        "draw_view" => Json(Draw2DOp(a), ControlJson.Default.Draw2DReport),
        "particles" => Json(ParticlesOp(a), ControlJson.Default.ParticlesReport),
        "camera" or "pick" or "project" or "scene_models" => Dispatch3D(op, a),
        "input_touch" => Json(InputTouch(a), ControlJson.Default.InputResult),
        "ui_tap" => Json(UiTap(a), ControlJson.Default.InputResult),
        "app_lifecycle" => Json(AppLifecycle(a), ControlJson.Default.InputResult),
        "platform_native" => new ControlResult(PlatformNative(a)),
        _ => throw new ControlException("unknown_op", $"Unknown operation '{op}'. Known: {string.Join(", ", ControlOps.All.Select(o => o.Name))}."),
    };

    private static ControlResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        new(JsonSerializer.Serialize(value, info));

    private OneGame.Host.RemoteSession Remote() =>
        Game.Remote ?? throw new ControlException("not_connected", "This game runs its own world. Start it with --connect <address> to play on a server.");

    private NetWaitResult NetWait(Args a)
    {
        var remote = Remote();
        var tick = a.Int("tick", -1);
        if (tick < 0)
        {
            throw new ControlException("bad_args", "tick is required.");
        }

        var timeout = Math.Clamp(a.Int("timeoutMs", 10_000), 0, 120_000);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (Game.World.Tick < tick && clock.ElapsedMilliseconds < timeout && !remote.IsClosed)
        {
            Game.DrainInput();
            if (Game.World.Tick < tick)
            {
                Thread.Sleep(1);
            }
        }

        Game.Step(1);
        return new NetWaitResult(Game.World.Tick >= tick, Game.World.Tick, HashText());
    }

    private NetDivergeResult NetDiverge(Args a)
    {
        Remote();
        var e = a.Str("entity") is { } spec
            ? ResolveEntity(spec)
            : Game.World.Entities.Count > 0 ? Game.World.Entities[0] : throw new ControlException("not_found", "The replica has no entities yet; wait for the first snapshot.");
        var w = new OneGame.Core.SyncWriter(256);
        e.WriteState(w);
        var bytes = w.Written.ToArray();
        bytes[^1] ^= 0x01;
        var r = new OneGame.Core.SyncReader(bytes);
        e.ReadState(ref r);
        return new NetDivergeResult(Label(e), Game.World.Tick, HashText());
    }

    // A replica holds only what its server shows it, so its hash is the hash of that view.
    private string HashText() => (Game.Remote is { } remote ? remote.Replica.ViewHash : Game.World.ComputeHash()).ToString("x16", CultureInfo.InvariantCulture);

    private StateResult State() => new(Game.Frame, Game.World.Tick, HashText());

    private InfoResult Info() => new(
        Game.Definition.Name, Game.World.Tick, Game.Frame, HashText(), Game.Window.Width, Game.Window.Height, Game.UiScale,
        Game.Options.Headless, Game.CurrentScreen, Game.World.Entities.Count, [.. Game.ScreenNames], [.. Game.FixtureNames], Game.Stage.Name, Game.AdapterName, Game.DriftReports.Count,
        Game.Platform.Backend.ToString().ToLowerInvariant(), Game.PresentedFrames, Game.UiScaleOverride) { Atlas = AtlasReport(), Timing = TimingNow(), DeviceLost = Game.DeviceLoss };

    private AtlasInfo AtlasReport()
    {
        var art = Game.Art;
        return new AtlasInfo(
            art.Pages.PageCount, art.Pages.MaxPages, art.Pages.PageSize, art.EntryCount, art.StandaloneCount, art.StandaloneBytes, art.StandaloneLimit,
            art.Overflowed, art.Pages.Epoch, art.Refusals, art.LastRefusal);
    }

    private StateResult Mutate(string op, Args a)
    {
        switch (op)
        {
            case "step":
                var frames = a.Int("frames", 1);
                if (frames is < 1 or > 1_000_000)
                {
                    throw new ControlException("bad_args", "frames must be between 1 and 1000000.");
                }

                Game.Step(frames);
                break;
            case "screen_open":
                Game.OpenScreen(a.Required("name"));
                Game.Ui.Update();
                break;
            case "fixture_load":
                Game.LoadFixture(a.Required("name"));
                break;
            case "reset":
                Game.Reset(a.Str("seed") is { } seed ? (ulong.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : throw new ControlException("bad_args", "seed must be a whole number.")) : null);
                break;
            case "quit":
                Game.Platform.RequestQuit();
                break;
            case "snapshot_load":
                Game.LoadSnapshot(ReadSnapshotArgument(a));
                break;
            default:
                break;
        }

        return State();
    }

    // ---- state ----

    private Entity ResolveEntity(string? spec, World? world = null)
    {
        world ??= Game.World;
        if (string.IsNullOrWhiteSpace(spec))
        {
            throw new ControlException("bad_args", "entity is required: a numeric id, a type name, or Type#n.");
        }

        if (ulong.TryParse(spec, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return world.Find(new EntityId(id)) ?? throw new ControlException("not_found", $"No entity with id {id}. Present: {Describe(world.Entities)}.");
        }

        var name = spec;
        var nth = 1;
        var hash = spec.IndexOf('#', StringComparison.Ordinal);
        if (hash > 0)
        {
            name = spec[..hash];
            if (!int.TryParse(spec.AsSpan(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out nth) || nth < 1)
            {
                throw new ControlException("bad_args", $"'{spec}': after # give the position of the entity among those of that type, from 1.");
            }
        }

        var seen = 0;
        foreach (var e in world.Entities)
        {
            if ((e.TypeName == name || e.TypeName.EndsWith("." + name, StringComparison.Ordinal)) && ++seen == nth)
            {
                return e;
            }
        }

        throw new ControlException("not_found", $"No entity '{spec}'. Present: {Describe(world.Entities)}.");
    }

    private static string Describe(IReadOnlyList<Entity> entities)
    {
        if (entities.Count == 0)
        {
            return "none";
        }

        var sb = new StringBuilder();
        for (var i = 0; i < entities.Count && i < 20; i++)
        {
            sb.Append(i > 0 ? ", " : "").Append(entities[i].TypeName).Append('#').Append(entities[i].Id.Value.ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private string StateQuery(Args a)
    {
        var spec = a.Str("entity");
        var tableName = a.Str("table");

        // 'scope' reads a followed scope's replica when the game is connected; a game that runs its own world has only the one.
        var world = Game.Remote is not null && a.Has("scope") ? CommandWorld(a) : Game.World;
        if (spec is null && tableName is null)
        {
            return world.DumpJson();
        }

        string text;
        string label;
        if (tableName is not null)
        {
            if (spec is not null)
            {
                throw new ControlException("bad_args", "Give entity or table, not both.");
            }

            var table = ResolveTable(tableName, world);
            var j = new JsonOut();
            table.WriteJson(j);
            text = j.ToString();
            label = "table " + table.Name;
            if (a.Has("row"))
            {
                text = Select(text, "[" + a.Int("row", 0).ToString(CultureInfo.InvariantCulture) + "]", label);
                label += " row " + a.Int("row", 0).ToString(CultureInfo.InvariantCulture);
            }
        }
        else
        {
            var e = ResolveEntity(spec, world);
            var j = new JsonOut();
            e.WriteJson(j);
            text = j.ToString();
            label = e.TypeName;
        }

        return a.Str("property") is { } property ? Select(text, property, label) : text;
    }

    // A property is a path into the JSON of the thing queried: a name, an index into a list or table ([2]), and more names after that
    // (Fitted[0].Kind). On a list, 'count' is its length.
    private static string Select(string json, string path, string label)
    {
        using var doc = JsonDocument.Parse(json);
        var cur = doc.RootElement;
        var i = 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                i++;
                continue;
            }

            if (path[i] == '[')
            {
                var close = path.IndexOf(']', i);
                if (close < 0 || !int.TryParse(path.AsSpan(i + 1, close - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    throw new ControlException("bad_args", $"'{path}': after [ give a row or element number from 0 and close it with ].");
                }

                if (cur.ValueKind != JsonValueKind.Array)
                {
                    throw new ControlException("not_found", $"{label}: '{path[..close]}]' indexes something that is not a list or table.");
                }

                if (index >= cur.GetArrayLength())
                {
                    throw new ControlException("not_found", $"{label}: index {index} is out of range; it has {cur.GetArrayLength()} items.");
                }

                cur = cur[index];
                i = close + 1;
                continue;
            }

            var end = i;
            while (end < path.Length && path[end] is not ('.' or '['))
            {
                end++;
            }

            var name = path[i..end];
            if (cur.ValueKind == JsonValueKind.Array && name == "count")
            {
                cur = JsonDocument.Parse(cur.GetArrayLength().ToString(CultureInfo.InvariantCulture)).RootElement;
            }
            else if (cur.ValueKind == JsonValueKind.Object && cur.TryGetProperty(name, out var next))
            {
                cur = next;
            }
            else
            {
                var have = cur.ValueKind == JsonValueKind.Object ? string.Join(", ", cur.EnumerateObject().Select(p => p.Name)) : cur.ValueKind == JsonValueKind.Array ? "count and [index]" : "nothing below it";
                throw new ControlException("not_found", $"{label} has no property '{name}'. It has: {have}.");
            }

            i = end;
        }

        return cur.GetRawText();
    }

    private IHotTable ResolveTable(string name, World? world = null)
    {
        world ??= Game.World;
        foreach (var t in world.Tables)
        {
            if (t.Name == name)
            {
                return t;
            }
        }

        throw new ControlException("not_found", $"No table '{name}'. Tables: {(world.Tables.Count == 0 ? "none" : string.Join(", ", world.Tables.Select(t => t.Name)))}.");
    }

    private static string PropertyNames(Entity e)
    {
        var names = new string[e.PropertyCount];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = e.PropertyName(i);
        }

        return string.Join(", ", names);
    }

    private PatchResult StatePatch(Args a)
    {
        var property = a.Required("property");
        var value = a.Required("value");
        if (a.Str("table") is { } tableName)
        {
            var table = ResolveTable(tableName);
            var row = a.Int("row", -1);
            if (row < 0 || row >= table.Count)
            {
                throw new ControlException("not_found", $"Table {table.Name} has {table.Count} rows; row {row} does not exist. Give row from 0.");
            }

            bool done;
            try
            {
                done = Game.EditWorld(() => table.TrySetFromText(row, property, value));
            }
            catch (InvalidOperationException ex)
            {
                throw new ControlException("rejected", ex.Message, ex);
            }

            if (!done)
            {
                throw new ControlException("rejected", $"{table.Name}[{row}].{property} cannot be set to '{value}': the column is unknown, not a scalar, or the text does not parse.");
            }

            return new PatchResult($"{table.Name}[{row}]", property, value, HashText());
        }

        var e = ResolveEntity(a.Str("entity"));
        bool set;
        try
        {
            set = Game.EditWorld(() => e.TrySetFromText(property, value));
        }
        catch (InvalidOperationException ex)
        {
            throw new ControlException("rejected", ex.Message, ex);
        }

        if (!set)
        {
            throw new ControlException("rejected", $"{e.TypeName}.{property} cannot be set to '{value}': the property is unknown, not a scalar, or the text does not parse. Properties: {PropertyNames(e)}.");
        }

        return new PatchResult(Label(e), property, value, HashText());
    }

    private CommandsResult[] CommandsList(Args a)
    {
        if (a.Str("entity") is { } spec)
        {
            var e = ResolveEntity(spec);
            return [new CommandsResult(Label(e), e.TypeName, e.CommandSignatures)];
        }

        var seen = new HashSet<uint>();
        var list = new List<CommandsResult>();
        foreach (var e in Game.World.Entities)
        {
            if (seen.Add(e.TypeId))
            {
                list.Add(new CommandsResult(Label(e), e.TypeName, e.CommandSignatures));
            }
        }

        return [.. list];
    }

    private static string Label(Entity e) => e.TypeName + "#" + e.Id.Value.ToString(CultureInfo.InvariantCulture);

    // The world a command's entity is looked up in: the main one, or the replica of the scope the caller named. Sending from a replica
    // entity forwards the command to that scope's authority, which checks the connection's trust as for any player.
    private World CommandWorld(Args a)
    {
        if (!a.Has("scope"))
        {
            return Game.World;
        }

        var id = a.Int("scope", 0);
        if (Game.Remote is null)
        {
            throw new ControlException("not_connected", "scope names a followed scope, and this game runs its own world. Start it with --connect <address>.");
        }

        foreach (var r in Game.Replicas)
        {
            if (r.Id.Value == (uint)id)
            {
                return r.World;
            }
        }

        throw new ControlException("not_found", $"This game does not follow scope {id}. It follows: {string.Join(", ", Game.Replicas.Select(r => r.Id.Value))}.");
    }

    private SendResult CommandSend(Args a)
    {
        var e = ResolveEntity(a.Str("entity"), CommandWorld(a));
        var command = a.Required("command");
        var args = a.Strings("args");
        var status = e.SendFromText(command, args);
        switch (status)
        {
            case CommandStatus.UnknownCommand:
                throw new ControlException("not_found", $"{e.TypeName} has no command '{command}'. It accepts: {string.Join("; ", e.CommandSignatures)}.");
            case CommandStatus.Malformed:
                throw new ControlException("bad_args", $"The arguments [{string.Join(", ", args)}] do not fit {command}. Signatures: {string.Join("; ", e.CommandSignatures)}.");
            default:
                return new SendResult(Label(e), command, status.ToString());
        }
    }

    // ---- input ----

    private InputResult Done()
    {
        Game.DrainInput();
        return new InputResult(Game.Ui.Focused?.ToString(), Game.Ui.Hovered?.ToString(), Game.World.Tick);
    }

    private InputResult InputPointer(Args a)
    {
        var inj = Game.Platform.Injector;
        var id = Game.Window.Id;
        var x = (float)a.Double("x", Game.Platform.Input.PointerX);
        var y = (float)a.Double("y", Game.Platform.Input.PointerY);
        var button = a.Str("button") switch
        {
            null or "left" => MouseButton.Left,
            "right" => MouseButton.Right,
            "middle" => MouseButton.Middle,
            var other => throw new ControlException("bad_args", $"button is left, right or middle, got '{other}'."),
        };
        switch (a.Required("action"))
        {
            case "move":
                inj.PointerMove(id, x, y);
                break;
            case "down":
                inj.PointerMove(id, x, y);
                inj.PointerButton(id, button, true);
                break;
            case "up":
                inj.PointerMove(id, x, y);
                inj.PointerButton(id, button, false);
                break;
            case "click":
                ClickAt(x, y, button);
                break;
            case "wheel":
                inj.PointerMove(id, x, y);
                inj.Wheel(id, (float)a.Double("dx", 0), (float)a.Double("dy", 0));
                break;
            case var other:
                throw new ControlException("bad_args", $"action is move, down, up, click or wheel, got '{other}'.");
        }

        return Done();
    }

    private void ClickAt(float x, float y, MouseButton button)
    {
        var inj = Game.Platform.Injector;
        var id = Game.Window.Id;
        inj.PointerMove(id, x, y);
        inj.PointerButton(id, button, true);
        inj.PointerButton(id, button, false);
    }

    private InputResult InputKey(Args a)
    {
        var name = a.Required("key");
        if (!KeyNames.TryParse(name, out var key))
        {
            throw new ControlException("bad_args", $"'{name}' is not a key. Use a DOM name (Enter, Escape, ArrowLeft, a, F5) or a key name (Digit1, LeftShift).");
        }

        var inj = Game.Platform.Injector;
        var id = Game.Window.Id;
        var mods = new List<Key>();
        foreach (var m in a.Strings("modifiers"))
        {
            if (!KeyNames.TryParse(m, out var mk) || mk is not (Key.LeftShift or Key.LeftControl or Key.LeftAlt or Key.LeftMeta))
            {
                throw new ControlException("bad_args", $"modifier '{m}' is not Shift, Control, Alt or Meta.");
            }

            mods.Add(mk);
        }

        foreach (var m in mods)
        {
            inj.Key(id, m, true);
        }

        switch (a.Str("action"))
        {
            case null or "press":
                inj.KeyPress(id, key);
                break;
            case "down":
                inj.Key(id, key, true);
                break;
            case "up":
                inj.Key(id, key, false);
                break;
            case var other:
                throw new ControlException("bad_args", $"action is press, down or up, got '{other}'.");
        }

        for (var i = mods.Count - 1; i >= 0; i--)
        {
            inj.Key(id, mods[i], false);
        }

        return Done();
    }

    private InputResult InputText(Args a)
    {
        Game.Platform.Injector.Text(Game.Window.Id, a.Required("text"));
        return Done();
    }

    private InputResult InputComposition(Args a)
    {
        var text = a.Required("text");
        Game.Platform.Injector.Composition(
            Game.Window.Id, text, a.Str("cursorStart") is null ? null : a.Int("cursorStart", 0), a.Str("cursorEnd") is null ? null : a.Int("cursorEnd", 0));
        return Done();
    }

    private static ClipboardSelection Selection(Args a) => a.Str("selection") switch
    {
        null or "clipboard" => ClipboardSelection.Clipboard,
        "primary" => ClipboardSelection.Primary,
        var other => throw new ControlException("bad_args", $"selection is clipboard or primary, got '{other}'."),
    };

    private ClipboardResult ClipboardGet(Args a)
    {
        var selection = Selection(a);
        var text = Game.Platform.Clipboard.GetText(selection);
        return new ClipboardResult(text, Game.Platform.Clipboard.Supports(selection));
    }

    private ClipboardResult ClipboardSet(Args a)
    {
        var text = a.Required("text");
        var ok = Game.Platform.Clipboard.SetText(text, Selection(a));
        return new ClipboardResult(ok ? text : null, ok);
    }

    private InputResult InputNav(Args a)
    {
        var inj = Game.Platform.Injector;
        if (_gamepad < 0)
        {
            _gamepad = inj.GamepadConnect("Harness Gamepad");
        }

        var action = a.Required("action");
        if (!NavActions.TryParse(action, out var button))
        {
            throw new ControlException("bad_args", $"'{action}' is not a controller action. Use one of: {string.Join(", ", NavActions.Names)} (or a, b, x, y).");
        }

        inj.GamepadButton(_gamepad, button, true);
        inj.GamepadButton(_gamepad, button, false);
        return Done();
    }

    // ---- ui ----

    private UiScaleResult UiScale(Args a)
    {
        if (a.Bool("reset", false))
        {
            Game.UiScaleOverride = null;
        }
        else if (a.Has("scale"))
        {
            var scale = a.Double("scale", 0);
            if (!(scale > 0 && scale <= 16))
            {
                throw new ControlException("bad_args", "scale must be above 0 and at most 16.");
            }

            Game.UiScaleOverride = (float)scale;
        }
        else if (a.IsNull("scale"))
        {
            Game.UiScaleOverride = null;
        }

        return new UiScaleResult(Game.UiScale, Game.UiScaleOverride, Game.WindowScale);
    }

    private Element FindElement(Args a)
    {
        Game.Ui.Update();
        if (a.Str("id") is { } id)
        {
            return Game.Ui.Find(id) ?? throw new ControlException("not_found", $"No element with id '{id}'. Use ui_query to list elements, for example selector 'Button'.");
        }

        if (a.Str("selector") is { } selector)
        {
            var found = Query(selector);
            return found.Count > 0 ? found[0] : throw new ControlException("not_found", $"Nothing matches '{selector}'.");
        }

        throw new ControlException("bad_args", "Give id or selector.");
    }

    private List<Element> Query(string selector)
    {
        try
        {
            return Game.Ui.Query(selector);
        }
        catch (Exception ex) when (ex is ArgumentException or UiStyleException)
        {
            throw new ControlException("bad_args", $"Bad selector '{selector}': {ex.Message}", ex);
        }
    }

    private string UiTree(Args a)
    {
        Element? from = null;
        if (a.Str("id") is { } id)
        {
            from = Game.Ui.Find(id) ?? throw new ControlException("not_found", $"No element with id '{id}'.");
        }

        return Game.Ui.DumpJson(from, a.Bool("allStyles", false), a.Bool("children", true));
    }

    private string UiQuery(Args a)
    {
        Game.Ui.Update();
        var sb = new StringBuilder("[");
        var first = true;
        foreach (var e in Query(a.Required("selector")))
        {
            sb.Append(first ? "" : ",").Append(Game.Ui.DumpJson(e, false, false));
            first = false;
        }

        if (first && PageElementJson(a.Required("selector")) is { } pageElement)
        {
            sb.Append(pageElement);
        }

        return sb.Append(']').ToString();
    }

    private InvokeResult UiInvoke(Args a)
    {
        if (PageNameOf(a) is { } pageName && PageScreenWith(pageName) is { } invokeScreen && Game.Ui.Find(pageName) is null)
        {
            var clicked = invokeScreen.Click(pageName);
            return new InvokeResult("page:" + pageName, clicked, Game.World.Tick);
        }

        var e = FindElement(a);
        var ok = Game.Ui.Invoke(e);
        Game.Ui.Update();
        return new InvokeResult(e.ToString(), ok, Game.World.Tick);
    }

    private InputResult UiClick(Args a)
    {
        if (PageNameOf(a) is { } pageName && PageScreenWith(pageName) is { } clickScreen && Game.Ui.Find(pageName) is null)
        {
            return PageClick(clickScreen, pageName);
        }

        var e = FindElement(a);
        var b = e.AbsoluteBounds;
        var x = b.X + (b.Width / 2);
        var y = b.Y + (b.Height / 2);
        var hit = Game.Ui.HitTest(x, y);
        if (hit is null || !(hit == e || e.Contains(hit)))
        {
            throw new ControlException("obscured", $"{e} is not reachable at its center ({x:0.#}, {y:0.#}); the pointer would hit {hit?.ToString() ?? "nothing"}. Open the right screen or scroll it into view.");
        }

        ClickAt(x, y, MouseButton.Left);
        return Done();
    }

    private HitResult UiHit(Args a)
    {
        Game.Ui.Update();
        var hit = Game.Ui.HitTest((float)a.Double("x", 0), (float)a.Double("y", 0));
        return new HitResult(hit?.ToString(), hit?.Id);
    }

    // ---- snapshots ----

    // Every operation that reads or writes a file goes through here. A path is relative to the output folder and has to stay inside it,
    // whether it climbs out with "..", is absolute, or goes through a symbolic link that points elsewhere.
    private string ResolveOutput(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            throw new ControlException("bad_args", "path is empty or contains a NUL character. Give a path relative to the output folder, such as shots/a.png.");
        }

        if (Path.IsPathRooted(path))
        {
            throw new ControlException("path_outside", $"'{path}' is an absolute path. Paths are relative to the output folder {OutputDirectory}, for example shots/a.png.");
        }

        var full = Path.GetFullPath(path, OutputDirectory);
        var root = OutputDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.Ordinal))
        {
            throw new ControlException("path_outside", $"'{path}' leaves the output folder {OutputDirectory}. Paths are relative to it and may not use '..'.");
        }

        // A link inside the folder that points out of it would let a lexically clean path write elsewhere: follow each existing component.
        var real = RealPath(OutputDirectory);
        var realRoot = real.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var current = OutputDirectory;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!Directory.Exists(current) && !File.Exists(current))
            {
                break;
            }

            var resolved = RealPath(current);
            if (!resolved.StartsWith(realRoot, StringComparison.Ordinal) && !resolved.StartsWith(root, StringComparison.Ordinal))
            {
                throw new ControlException("path_outside", $"'{path}' goes through a link that leaves the output folder {OutputDirectory}.");
            }
        }

        return full;
    }

    private static string RealPath(string path)
    {
        var info = new FileInfo(path);
        try
        {
            return info.ResolveLinkTarget(true)?.FullName ?? path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    private SnapshotResult SnapshotSave(Args a)
    {
        var bytes = Game.SaveSnapshot();
        if (a.Str("path") is { } path)
        {
            var full = ResolveOutput(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
            return new SnapshotResult(full, bytes.Length, null, HashText(), Game.World.Tick);
        }

        return new SnapshotResult(null, bytes.Length, Convert.ToBase64String(bytes), HashText(), Game.World.Tick);
    }

    private byte[] ReadSnapshotArgument(Args a)
    {
        if (a.Str("path") is { } path)
        {
            var full = ResolveOutput(path);
            var info = new FileInfo(full);
            if (!info.Exists)
            {
                throw new ControlException("not_found", $"No snapshot file {full}.");
            }

            return info.Length > MaxSnapshotBytes ? throw new ControlException("too_large", "The snapshot file is larger than 64 MiB.") : File.ReadAllBytes(full);
        }

        if (a.Str("base64") is { } b64)
        {
            if (b64.Length > MaxSnapshotBytes / 3 * 4)
            {
                throw new ControlException("too_large", "The snapshot is larger than 64 MiB.");
            }

            var buffer = new byte[(b64.Length / 4 * 3) + 3];
            return Convert.TryFromBase64String(b64, buffer, out var written) ? buffer[..written] : throw new ControlException("bad_args", "base64 is not valid base64.");
        }

        throw new ControlException("bad_args", "Give path or base64.");
    }

    // ---- capture ----

    private (int W, int H, float Scale) CaptureSize(Args a)
    {
        var size = a.Str("size");
        int w = Game.Window.Width, h = Game.Window.Height;
        if (size is not null && !Resolution.TryParse(size, out w, out h))
        {
            throw new ControlException("bad_args", $"'{size}' is not a size. Use WIDTHxHEIGHT or a name: 360p 480p 720p 1080p 1440p 4k deck phone tablet.");
        }

        var scale = (float)a.Double("scale", Game.UiScale);
        return scale is > 0 and <= 16 ? (w, h, scale) : throw new ControlException("bad_args", "scale must be between 0 and 16.");
    }

    private static string Sha256(byte[] data) => Sha256Hex.Hash(data);

    /// <summary>Checks the registered shader files and the loaded asset files for edits, as the <c>shaders</c> and <c>assets</c> operations do. Cheap; call it from a game loop.</summary>
    public void PollShaders()
    {
        Reloader.Poll();
        AssetWatcher.Poll();
        PollHotReload();
    }

    private ShaderReloader? _reloader;

    private ShaderReloader Reloader => _reloader ??= new ShaderReloader(Game.HotShaders);

    /// <summary>The game's audio, for the <c>audio</c> operations. Defaults to the most recently created <see cref="AudioService"/>, so a game needs to do nothing; set it to point at another.</summary>
    public AudioService? Audio
    {
        get;
        set
        {
            field = value;
            if (value is not null)
            {
                // Bound now, so every later play carries this game's frame whatever other services exist.
                value.FrameClock = () => Game.Frame;
            }
        }
    }

    private AudioService AudioOrThrow()
    {
        var audio = Audio ?? AudioService.Active ?? throw new ControlException("no_audio", "This game has no audio service running.");
        // The process-wide newest service (a game that never set Audio) follows this game if nothing bound it yet.
        audio.FrameClock ??= () => Game.Frame;

        return audio;
    }

    private AudioStatus AudioReport(Args a)
    {
        var audio = AudioOrThrow();
        if (a.Bool("reset", false))
        {
            audio.ResetLoudness();
        }

        string? request = null;
        if (a.Has("enableMeter") || a.Has("disableMeter"))
        {
            var enable = a.Has("enableMeter");
            var index = a.Int(enable ? "enableMeter" : "disableMeter", -1);
            if (index < 0 || index >= audio.Describe().Buses.Length)
            {
                throw new ControlException("bad_args", "enableMeter and disableMeter take a bus index from 0 to " + (audio.Describe().Buses.Length - 1).ToString(CultureInfo.InvariantCulture) + ".");
            }

            // Out of slots and a full queue are different answers: the first needs a meter freed, the second a retry. Neither throws.
            request = enable
                ? audio.TryEnableBusMeter(new AudioBus(index)) switch
                {
                    BusMeterResult.Metered => "metered",
                    BusMeterResult.NoFreeSlot => "no_free_slot",
                    BusMeterResult.QueueFull => "queue_full",
                    _ => "unavailable",
                }
                : audio.DisableBusMeter(new AudioBus(index)) ? "disabled" : "queue_full";
        }

        var deviceRequest = DeviceRequest(audio, a);
        var status = audio.Describe();
        if (deviceRequest is not null && status.Device is not null)
        {
            status = status with { Device = status.Device with { Request = deviceRequest } };
        }

        return request is null ? status : status with { MeterRequest = request };
    }

    // The device-level requests of the audio operation: start audio in a page, post an iOS interruption, stop or start the device like the lifecycle does.
    private static string? DeviceRequest(AudioService audio, Args a)
    {
        string? request = null;
        if (a.Bool("unlock", false))
        {
            request = OperatingSystem.IsBrowser() ? "unlock:" + WebAudioBackend.Unlock() : "unlock:not_a_web_page";
        }

        if (a.Str("interrupt") is { } phase)
        {
            if (phase is not ("begin" or "end"))
            {
                throw new ControlException("bad_args", "interrupt is 'begin' or 'end'.");
            }

            request = AudioUnitBackend.SimulateInterruption(phase == "begin") ? "interrupt:" + phase : "interrupt:not_ios";
        }

        if (a.Has("suspend"))
        {
            audio.SetSuspended(a.Bool("suspend", false));
            request = "suspend:" + (a.Bool("suspend", false) ? "true" : "false");
        }

        return request;
    }

    private AudioCaptureResult AudioCapture(Args a)
    {
        var audio = AudioOrThrow();
        var sink = audio.Capture ?? throw new ControlException("rejected", "Audio is not in capture mode (AudioServiceOptions.Capture). A playing device can't be recorded this way.");
        var seconds = a.Double("seconds", 1);
        if (!(seconds >= 0 && seconds <= 600))
        {
            throw new ControlException("bad_args", "seconds must be between 0 and 600.");
        }

        if (a.Bool("clear", false))
        {
            sink.Clear();
        }

        if (a.Bool("reset", false))
        {
            audio.ResetLoudness();
        }

        audio.Advance((int)Math.Round(seconds * audio.Format.SampleRate));
        string? path = null;
        string? sha = null;
        var target = a.Str("path");
        if (target is not null)
        {
            path = ResolveOutput(target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var ms = new MemoryStream();
            sink.WriteWav(ms);
            File.WriteAllBytes(path, ms.ToArray());
            sha = Sha256(ms.ToArray());
        }

        var status = audio.Describe();
        return new AudioCaptureResult(target, sink.FramesCaptured, sink.FramesCaptured / (double)audio.Format.SampleRate, sink.Peak, sha, status.Loudness, status.Buses.Where(b => b.Loudness is not null).Select(b => new BusLoudnessStatus(b.Index, b.Name, b.Loudness!)).ToArray());
    }

    private OneGame.Gpu.Graph.RenderGraphReport RenderGraphReport() =>
        Game.DescribeRenderGraph() ?? throw new ControlException("no_graph", "This game has no graphics device, or its render stage does not draw with a render graph.");

    private OneGame.UI.Kit.ThemeLintReport ThemeLintCheck()
    {
        // Styles resolve on update; the tokens read are the ones in effect on the root, with the game's own overrides.
        Game.Ui.Update();
        return OneGame.UI.Kit.ThemeLint.Check(Game.Ui);
    }

    private ShadersResult ShaderCheck()
    {
        var changed = Reloader.Check();
        return new ShadersResult(Reloader.Status(), [.. changed]);
    }

    private async ValueTask<ControlResult> DispatchAsync(string op, Args a) => op switch
    {
        "capture_frame" => await CaptureFrameAsync(a),
        "capture_sequence" => Json(await CaptureSequenceAsync(a), ControlJson.Default.SequenceResult),
        _ => Dispatch(op, a),
    };

    private async ValueTask<ControlResult> CaptureFrameAsync(Args a)
    {
        // An edit made just before the capture shows in it.
        Reloader.Check();
        AssetWatcher.Check();
        CapturedFrame frame;
        int w, h;
        float scale;
        if (a.Bool("presented", false))
        {
            try
            {
                frame = await Game.CapturePresentedAsync() ?? throw new ControlException("rejected", "There is no presented frame: the game is headless or has no graphics device. Capture without 'presented' to render offscreen.");
            }
            catch (PresentedCaptureException e)
            {
                throw new ControlException("rejected", e.Message);
            }

            (w, h, scale) = (frame.Width, frame.Height, Game.UiScale);
        }
        else
        {
            (w, h, scale) = CaptureSize(a);
            frame = await Game.CaptureAsync(w, h, scale);
        }

        var png = Png.Encode(frame);
        string? written = null;
        if (a.Str("path") is { } path)
        {
            written = ResolveOutput(path);
            Directory.CreateDirectory(Path.GetDirectoryName(written)!);
            File.WriteAllBytes(written, png);
        }

        return new ControlResult(
            JsonSerializer.Serialize(new CaptureResult(written, w, h, scale, Sha256(png), frame.Renderer, Game.World.Tick, HashText()), ControlJson.Default.CaptureResult),
            png);
    }

    private async ValueTask<SequenceResult> CaptureSequenceAsync(Args a)
    {
        var (w, h, scale) = CaptureSize(a);
        var count = a.Int("count", 1);
        var every = a.Int("ticksPerFrame", 1);
        if (count is < 1 or > 3600 || every < 1)
        {
            throw new ControlException("bad_args", "count is 1..3600 and ticksPerFrame at least 1.");
        }

        var fps = a.Int("fps", Math.Max(1, GameInstance.TickRate / every));
        if (fps is < 1 or > 1000)
        {
            throw new ControlException("bad_args", "fps is 1..1000.");
        }

        var audio = Audio ?? AudioService.Active;
        var sampleRate = audio?.Format.SampleRate ?? 48_000;
        if ((long)count * sampleRate / fps > CaptureSink.MaxFrames)
        {
            throw new ControlException("too_large", "Sequence audio may not exceed the capture sample limit (ten minutes at 48 kHz).");
        }

        var relativeDir = a.Required("dir");
        var dir = ResolveOutput(relativeDir);
        var wav = ResolveOutput(Path.Combine(relativeDir, "audio.wav"));
        _ = ResolveOutput(Path.Combine(relativeDir, "video.mp4"));
        Directory.CreateDirectory(dir);
        var frames = new SequenceFrame[count];
        var renderer = "";
        using var mix = audio?.BeginMixCapture();
        long rendered = 0;
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                Game.Step(every);
            }

            var frame = await Game.CaptureAsync(w, h, scale);
            renderer = frame.Renderer;
            var png = Png.Encode(frame);
            var file = "frame-" + i.ToString("D4", CultureInfo.InvariantCulture) + ".png";
            File.WriteAllBytes(ResolveOutput(Path.Combine(relativeDir, file)), png);
            frames[i] = new SequenceFrame(file, Game.World.Tick, HashText(), Sha256(png));
            // Integer boundaries avoid accumulating rounding error at frame rates that do not divide the sample rate.
            var end = (long)(i + 1) * sampleRate / fps;
            mix?.Advance(checked((int)(end - rendered)));
            rendered = end;
        }

        var manifest = new SequenceManifest(Game.Definition.Name, w, h, scale, fps, every, renderer, frames);
        var manifestPath = ResolveOutput(Path.Combine(relativeDir, "manifest.json"));
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, ControlJson.Default.SequenceManifest));
        using (var output = File.Create(wav))
        {
            if (mix is not null)
            {
                mix.Recording.WriteWav(output);
            }
            else
            {
                // Do not install a temporary service while game views run: a game without audio must still see none.
                using var silence = AudioService.Create(new AudioServiceOptions { Capture = true });
                silence.Advance(checked((int)rendered));
                silence.Capture!.WriteWav(output);
            }
        }

        mix?.Dispose();
        var (mp4, skipped) = await SequenceVideo.MuxAsync(dir, fps, count);
        return new SequenceResult(dir, manifestPath, count, w, h, fps, wav, mp4, skipped);
    }
}

/// <summary>Reads typed arguments out of a JSON object, with errors that name the argument.</summary>
internal readonly struct Args
{
    private readonly JsonElement _o;

    public Args(JsonElement o) => _o = o;

    private bool TryGet(string name, out JsonElement v) => _o.TryGetProperty(name, out v) && v.ValueKind != JsonValueKind.Null;

    public string? Str(string name)
    {
        if (!TryGet(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => throw new ControlException("bad_args", $"{name} must be a string."),
        };
    }

    public bool Has(string name) => TryGet(name, out _);

    /// <summary>A JSON array of exactly <paramref name="count"/> numbers, or null when the argument is absent.</summary>
    public double[]? Numbers(string name, int count)
    {
        if (!TryGet(name, out var v))
        {
            return null;
        }

        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != count)
        {
            throw new ControlException("bad_args", $"{name} must be an array of {count} numbers.");
        }

        var result = new double[count];
        var i = 0;
        foreach (var item in v.EnumerateArray())
        {
            result[i++] = item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var d) && double.IsFinite(d)
                ? d
                : throw new ControlException("bad_args", $"{name} must be an array of {count} numbers.");
        }

        return result;
    }

    public bool IsNull(string name) => _o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Null;

    public string Required(string name) => Str(name) ?? throw new ControlException("bad_args", $"{name} is required.");

    public int Int(string name, int fallback) =>
        !TryGet(name, out var v) ? fallback : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : throw new ControlException("bad_args", $"{name} must be an integer.");

    public double Double(string name, double fallback) =>
        !TryGet(name, out var v) ? fallback : v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) ? n : throw new ControlException("bad_args", $"{name} must be a number.");

    public bool Bool(string name, bool fallback) =>
        !TryGet(name, out var v) ? fallback : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ControlException("bad_args", $"{name} must be true or false.");

    public string[] Strings(string name)
    {
        if (!TryGet(name, out var v))
        {
            return [];
        }

        if (v.ValueKind != JsonValueKind.Array)
        {
            throw new ControlException("bad_args", $"{name} must be an array.");
        }

        var list = new List<string>();
        foreach (var item in v.EnumerateArray())
        {
            list.Add(item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.GetRawText());
        }

        return [.. list];
    }
}
