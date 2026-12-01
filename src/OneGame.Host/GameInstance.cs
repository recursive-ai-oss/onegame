using System.Threading.Tasks;
using System.Diagnostics;
using OneGame.Core;
using RecursiveAI.OneGpu;
using OneGame.Gpu.Graph;
using OneGame.Atlas;
using RecursiveAI.OneGpu.Vulkan;
using OneGame.Render2D;
using OneGame.Text;
using OneGame.Platform;
using OneGame.Sync;
using OneGame.UI;

namespace OneGame.Host;

/// <summary>How the host picks a graphics device.</summary>
public enum GpuMode
{
    /// <summary>Use a device if one can be created; otherwise render captures on the CPU.</summary>
    Auto,

    /// <summary>Never create a device. Captures are rendered on the CPU.</summary>
    Off,

    /// <summary>Fail if no device can be created.</summary>
    Required,
}

/// <summary>Options of a <see cref="GameInstance"/>.</summary>
public sealed record GameOptions
{
    /// <summary>
    /// The command line the game was started with, for <see cref="GameInstance.Args"/>. <see cref="GameApp.Run(GameDefinition, string[])"/> sets it;
    /// a test sets it to try a game's own options.
    /// </summary>
    public GameArgs Args { get; init; } = GameArgs.Empty;

    /// <summary>No window: events come only from injection and nothing is presented.</summary>
    public bool Headless { get; init; }

    /// <summary>Window (or virtual window) width in pixels.</summary>
    public int Width { get; init; } = 1280;

    /// <summary>Window (or virtual window) height in pixels.</summary>
    public int Height { get; init; } = 720;

    /// <summary>UI scale for a headless instance. A real window uses the scale the OS reports.</summary>
    public float Scale { get; init; } = 1f;

    /// <summary>Replaces the definition's seed when set.</summary>
    public ulong? Seed { get; init; }

    /// <summary>
    /// Graphics device policy: <see cref="GpuMode.Auto"/> uses a device when one can be made, <see cref="GpuMode.Off"/> renders
    /// captures on the CPU, <see cref="GpuMode.Required"/> fails without a device.
    /// </summary>
    public GpuMode Gpu { get; init; } = GpuMode.Auto;

    /// <summary>Which windowing system a windowed instance uses. Auto picks Wayland, then X11. Ignored when <see cref="Headless"/>.</summary>
    public PlatformBackendKind Backend { get; init; } = PlatformBackendKind.Auto;

    /// <summary>The display to open the window on: an X display name (<c>:1</c>) or a Wayland socket name. The environment decides when null.</summary>
    public string? DisplayName { get; init; }

    /// <summary>How the swapchain paces presentation. <see cref="PresentMode.Vsync"/> (the default) is always available; the other two fall back to it where the system lacks them.</summary>
    public PresentMode PresentMode { get; init; } = PresentMode.Vsync;

    /// <summary>
    /// False runs frames (simulation, input, layout) without drawing them to the window; captures still render offscreen. A web page whose
    /// browser cannot present WebGPU canvases (headless Chrome on a software adapter) runs this way under test.
    /// </summary>
    public bool PresentFrames { get; init; } = true;

    /// <summary>
    /// Connect to a server instead of running a world of its own. The game's world is then a replica of the server's scope: the server
    /// runs the simulation, commands are forwarded to it, and state cannot be written locally.
    /// </summary>
    public ConnectOptions? Connect { get; init; }

    /// <summary>
    /// A graphics device the host already made. A browser creates its device asynchronously, before the game starts, and hands it in here;
    /// the instance then uses it and leaves its disposal to the host.
    /// </summary>
    public GpuDevice? Device { get; init; }

    /// <summary>
    /// How long the graphics device may go without finishing any submitted work before it is declared lost (<c>NoProgress</c>), when the engine
    /// creates the device. Null keeps the device layer's default (10 seconds); <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> turns the bound off.
    /// The environment variable <c>ONEGPU_DEVICE_LOST_TIMEOUT</c> (seconds; 0 or inf for none) overrides it. A driver that reports the loss itself
    /// (<c>VK_ERROR_DEVICE_LOST</c>) is found at once whatever this says. Has no effect on a device passed in <see cref="Device"/>. See <c>docs/device-loss.md</c>.
    /// </summary>
    public TimeSpan? DeviceLostTimeout { get; init; }

    /// <summary>The id of the canvas element a web page draws to. Only used in a browser.</summary>
    public string? CanvasId { get; init; }

    /// <summary>Where the 2D renderer gets its compiled shaders. When null, the renderer's own shaders, compiled during the build, are used.</summary>
    public IShaderSource? Shaders { get; init; }

    /// <summary>
    /// Where the game keeps its saves and settings. When null the host picks: the <c>--data</c> folder or <c>ONEGAME_DATA_DIR</c> if given,
    /// otherwise memory for a headless or unpresented run (a test never touches a player's files), IndexedDB in a browser, and a folder
    /// under the user's local application data elsewhere. See <see cref="GameStorage"/>.
    /// </summary>
    public OneGame.Storage.IByteStore? Storage { get; init; }

    /// <summary>A folder for the game's saves and settings, overriding the default choice (the <c>--data</c> argument).</summary>
    public string? DataDirectory { get; init; }

    /// <summary>
    /// Keep saves and settings in the platform's persistent store even for a headless or unpresented run (the <c>--persist-data</c>
    /// argument). Tests that must see a save survive a restart or a page reload use it.
    /// </summary>
    public bool PersistData { get; init; }

    /// <summary>
    /// Where the window, the graphics device and the swapchain live. When set, a windowed instance borrows them from the host and gives them
    /// back when it is disposed, so the next instance on the same host starts drawing without building them again. Null (the default for
    /// <see cref="GameInstance.Create"/>) gives the instance its own, closed with it. <see cref="GameApp.Run(GameDefinition, string[])"/> passes <see cref="GameHost.Shared"/>.
    /// Ignored by a headless instance and by one given a <see cref="Device"/>.
    /// </summary>
    public GameHost? Host { get; init; }
}

/// <summary>A captured frame: RGBA8 pixels, top row first.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Rgba">Pixels, <c>Width × Height × 4</c> bytes.</param>
/// <param name="Renderer">Where the pixels were made: the adapter name, or <c>cpu</c>.</param>
public sealed record CapturedFrame(int Width, int Height, byte[] Rgba, string Renderer);

/// <summary>
/// One running game: the world, the UI tree, the window and event queue, and the render stage, advanced one frame at a time.
/// Each frame handles input, runs one fixed simulation tick and brings the UI up to date. A windowed instance also draws and
/// presents. Everything the harness does to a game goes through this type.
/// </summary>
/// <remarks>
/// <see cref="GameApp.Run(GameDefinition, string[])"/> makes one for you. Make your own with <see cref="Create"/> in tests or tools: a headless
/// instance has no window, takes injected input, and renders captures offscreen.
/// </remarks>
/// <example>
/// Drive a game headlessly, as a unit test would:
/// <code>
/// using var game = GameInstance.Create(new MyGame(), new GameOptions { Headless = true, Width = 800, Height = 600 });
/// game.Step(10);                                   // ten frames, one simulation tick each
/// var ship = (Ship)game.World.Entities[0];
/// ship.Send.Steer(1, 0, false);                    // commands are how a view or test changes the world
/// game.Step(5);
/// var frame = game.Capture(800, 600);              // CapturedFrame.Rgba holds the pixels
/// </code>
/// </example>
public sealed partial class GameInstance : IDisposable
{
    /// <summary>Simulation ticks per second of a realtime run.</summary>
    public const int TickRate = 60;

    private const int MinFrameMilliseconds = 4;

    private ScreenSet _screenSet = new();
    private readonly FixtureSet _fixtureSet = new();
    private readonly EntityRegistry _registry = new();
    private readonly IRenderStage _stage;
    private GpuDevice? _device;
    private string? _gpuError;
    private bool _gpuTried;
    private GpuSwapchain? _swapchain;
    private bool _swapchainSrgb;
    private readonly GameHost? _host;
    private readonly StickNavigator _stick = new();
    private bool _grabNext;
    private Task<CapturedFrame>? _grab;
    private PresentedCaptureFailure _presentSkip;
    private bool _disposed;
    private Cluster? _cluster;
    private AuthorityScope? _scope;
    private ReplicaScope _replica = null!;
    private RemoteSession? _remote;
    private long _remoteTick = -1;

    private GameInstance(GameDefinition definition, GameOptions options)
    {
        Definition = definition;
        Options = options;
        definition.RegisterEntities(_registry);
        definition.DefineScreens(_screenSet);
        definition.DefineActions(Actions);
        definition.DefineFixtures(_fixtureSet);
        var fonts = new FontLibrary();
        definition.DefineFonts(fonts);
        var haveFonts = fonts.FaceCount > 0;
        var measurer = haveFonts ? new FontTextMeasurer(fonts) : null;
        var art = new ArtAtlas { Warning = static message => Console.Error.WriteLine("onegame: " + message) };
        Art = art;
        Fonts = fonts;
        definition.DefineArt(art);
        var shaders = options.Shaders ?? GeneratedShaders.Instance;
        HotShaders = new HotShaders();
        Assets = new Assets(definition.CreateAssetSource());
        _stage = definition.CreateRenderStage(new HostResources(haveFonts ? fonts : null, measurer, art, shaders) { HotShaders = HotShaders, Assets = Assets });
        if (_stage is Render2DStage pageStage)
        {
            pageStage.Pages = Pages;
        }

        if (options.Host is { } host && !options.Headless && options.Device is null)
        {
            _host = host;
            (Platform, Window) = host.Acquire(options, definition.Name);
            if (host.Device is { } stale && DeviceLink.IsLost(stale))
            {
                // A device lost during an earlier run is not reused; this run makes a new one.
                host.DiscardLostDevice();
            }

            if (host.Device is { } shared && options.Gpu != GpuMode.Off)
            {
                _gpuTried = true;
                _device = shared;
                WatchDevice(shared);
                _swapchain = host.TakeSwapchain(out _swapchainSrgb, out _swapchainMode);
                if (_swapchain is { } kept && (kept.Width != (uint)Math.Max(1, Window.Width) || kept.Height != (uint)Math.Max(1, Window.Height)))
                {
                    // The window was resized while no game was running; its resize events went with the previous run.
                    kept.Resize((uint)Math.Max(1, Window.Width), (uint)Math.Max(1, Window.Height));
                }
            }
        }
        else
        {
            Platform = PlatformApp.Create(new PlatformOptions
            {
                Backend = options.Headless ? PlatformBackendKind.Headless : options.Backend,
                DisplayName = options.Headless ? null : options.CanvasId ?? options.DisplayName,
                // Android hands gamepads over as input events; there are no device files to scan.
                EnableGamepadDevices = !options.Headless && !OneGame.Platform.RunningOn.Android,
            });
            Window = Platform.CreateWindow(new WindowOptions { Title = definition.Name, Width = options.Width, Height = options.Height });
        }

        Ui = new UiTree(measurer) { ArtSizes = new OneGame.Text.ArtAtlasSizes(art) };
        if (!options.Headless && Platform.Clipboard.IsAvailable)
        {
            // The kit's text fields copy and paste through the window system's clipboard.
            OneGame.UI.Kit.UiKit.SetTreeClipboard(Ui, new SystemClipboard(Platform.Clipboard));
        }

        Seed = options.Seed ?? definition.Seed;
        if (options.Connect is { } connect)
        {
            AttachRemote(connect);
        }
        else
        {
            Attach(NewWorld(null));
        }

        definition.Style(Ui);
        SyncViewport();
        OpenScreen(_screenSet.Names.Any(n => n == "main") ? "main" : _screenSet.Names.Count > 0 ? _screenSet.Names[0] : throw new InvalidOperationException($"{definition.Name} declares no screens. Add one named \"main\" in DefineScreens."));
    }

    /// <summary>Creates an instance. Disposing it closes the window and the device.</summary>
    /// <param name="definition">The game.</param>
    /// <param name="options">Window size, GPU policy, seed and so on; a headless instance when null.</param>
    public static GameInstance Create(GameDefinition definition, GameOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        options ??= new GameOptions { Headless = true };
        var host = options.Headless || options.Device is not null ? null : options.Host;
        host?.ThrowIfBusy();
        try
        {
            return new GameInstance(definition, options);
        }
        catch
        {
            // A game that fails to start must not leave the host marked as busy; whatever the failed start took from it is closed.
            host?.Abort();
            throw;
        }
    }

    /// <summary>Raised after the world is replaced by a reset, a fixture or a snapshot load. Recorders reattach here.</summary>
    public event Action<World>? WorldReplaced;

    /// <summary>Raised after <see cref="EditWorld"/> changed the world outside the simulation. Session recorders start a new segment here.</summary>
    public event Action<World>? WorldEdited;

    /// <summary>Raised after every simulation tick with the world that ran it. Recorders use it to log state hashes; keep handlers cheap.</summary>
    public event Action<World>? TickCompleted;

    /// <summary>The game's definition.</summary>
    public GameDefinition Definition { get; }

    /// <summary>The options the instance was created with.</summary>
    public GameOptions Options { get; private set; }

    /// <summary>
    /// The command line this game was started with, including the options it declared in <see cref="GameDefinition.OptionNames"/>. It is
    /// the same in debug and release builds. Read it from view and host code (screens, <c>OnEachFrame</c>, the host); sim code must not,
    /// because the command line is not part of the synced state or the recording.
    /// </summary>
    public GameArgs Args => Options.Args;

    /// <summary>The authority world: the state the simulation runs on. Read it through this property rather than keeping the reference: it changes when a snapshot or fixture is loaded.</summary>
    public World World { get; private set; } = null!;

    /// <summary>The game's input actions, declared in <see cref="GameDefinition.DefineActions"/>. Updated once per frame before <see cref="GameDefinition.OnEachFrame"/>; read them from view code and send commands. Actions never write synced state.</summary>
    public ActionMap Actions { get; } = new();

    /// <summary>The single-player cluster: one authority node holding <see cref="World"/> and one local replica of it. Rebuilt whenever the world is replaced.</summary>
    /// <exception cref="ReplicaWriteException">The game is connected to a server and has no cluster of its own.</exception>
    public Cluster Cluster => _cluster ?? throw RemoteOnly("has no local cluster");

    /// <summary>The authority scope that owns <see cref="World"/>. Recordings start here.</summary>
    /// <exception cref="ReplicaWriteException">The game is connected to a server and has no authority scope.</exception>
    public AuthorityScope Scope => _scope ?? throw RemoteOnly("has no authority scope");

    /// <summary>The connection to the server when the game was started with <see cref="GameOptions.Connect"/>; null for a game that runs its own world.</summary>
    public RemoteSession? Remote => _remote;

    /// <summary>The local replica of the world, kept in step by the cluster. Its hash must equal the authority's at every tick; drift is reported by <see cref="DriftReports"/>.</summary>
    public ReplicaScope Replica => _replica;

    /// <summary>Every scope this game follows: <see cref="Replica"/> first, then the ones named in <see cref="ConnectOptions.AlsoScopes"/>.</summary>
    public IReadOnlyList<ReplicaScope> Replicas => _remote is { } r ? r.Replicas : [_replica];

    /// <summary>Drift reports filed so far by the local replica; empty while replica and authority agree.</summary>
    public IReadOnlyList<DriftReport> DriftReports => _remote is { } r ? r.DriftReports : _cluster!.DriftReports;

    /// <summary>The seed of the current run.</summary>
    public ulong Seed { get; private set; }

    /// <summary>The retained UI tree of the current screen. Screens built in <see cref="GameDefinition.DefineScreens"/> are mounted here.</summary>
    public UiTree Ui { get; }

    /// <summary>The platform app (window, events, injection).</summary>
    public PlatformApp Platform { get; }

    /// <summary>The game window: its size in pixels, UI scale and safe area. A headless instance has a virtual one.</summary>
    public Window Window { get; }

    /// <summary>
    /// The number of frames run so far, counting from 0 at creation. Frames and simulation ticks advance together while the game
    /// runs on its own world.
    /// </summary>
    public long Frame { get; private set; }

    private Func<long>? _frameClock;

    /// <summary>The shaders the game's render stage registered for hot reload. A development build recompiles them when their files change.</summary>
    public HotShaders HotShaders { get; }

    /// <summary>Save slots, settings and files for this game. See <see cref="GameStorage"/> and <c>docs/saves.md</c>.</summary>
    public GameStorage Storage => _storage ??= new GameStorage(this);

    private GameStorage? _storage;

    /// <summary>The UI's SVG and image atlas. Call <see cref="ArtAtlas.Preload(IEnumerable{string}, float)"/> before a screen opens so its art is ready on the first draw.</summary>
    public ArtAtlas Art { get; }

    /// <summary>The game's fonts, as <see cref="GameDefinition.DefineFonts"/> filled them.</summary>
    public FontLibrary Fonts { get; }

    /// <summary>The game's asset service: load textures, data, sounds and models by path. Textures are uploaded through the 2D stage's renderer. See <c>docs/interfaces/assets.md</c>.</summary>
    public Assets Assets { get; }

    /// <summary>True once the window was closed or a quit was requested.</summary>
    public bool QuitRequested => Platform.QuitRequested || Window.IsClosed;

    /// <summary>The name of the screen that is open.</summary>
    public string? CurrentScreen { get; private set; }

    /// <summary>Names of the declared screens.</summary>
    public IReadOnlyList<string> ScreenNames => _screenSet.Names;

    /// <summary>Names of the declared fixtures.</summary>
    public IReadOnlyList<string> FixtureNames => _fixtureSet.Names;

    /// <summary>The render stage.</summary>
    public IRenderStage Stage => _stage;

    /// <summary>Why no graphics device exists, when <see cref="Options"/> allowed one; null otherwise.</summary>
    public string? GpuError => _gpuError;

    /// <summary>The name of the graphics adapter in use, or null while none has been created.</summary>
    public string? AdapterName => _device?.Adapter.Name;

    /// <summary>Frames drawn to the window and handed to the display so far. Stays 0 in a headless instance, with no graphics device, and while the window is minimized.</summary>
    public long PresentedFrames { get; private set; }

    /// <summary>The system clipboard (a private in-process one when headless). Text fields use it for copy and paste.</summary>
    public PlatformClipboard Clipboard => Platform.Clipboard;

    private float? _uiScaleOverride;

    /// <summary>The scale the window system (or <see cref="GameOptions.Scale"/> for a headless run) asks for, before any <see cref="UiScaleOverride"/>.</summary>
    public float WindowScale => Options.Headless ? Options.Scale : Window.Scale;

    /// <summary>
    /// The current UI scale: <see cref="UiScaleOverride"/> when set, otherwise the window's scale. Layout, hit-testing, drawing and
    /// captures that do not name a scale all use it.
    /// </summary>
    public float UiScale => _uiScaleOverride ?? WindowScale;

    /// <summary>
    /// A UI scale chosen by the player (a settings screen's "UI size") that replaces the window's. Null follows the window, including
    /// later changes of the window's scale. The UI is laid out again at once. Not part of the simulation, so it is not recorded.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 0 (exclusive) and 16.</exception>
    public float? UiScaleOverride
    {
        get => _uiScaleOverride;
        set
        {
            if (value is { } v && !(v > 0 && v <= MaxUiScale))
            {
                throw new ArgumentOutOfRangeException(nameof(value), v, "The UI scale override must be above 0 and at most 16, or null to follow the window.");
            }

            if (_uiScaleOverride == value)
            {
                return;
            }

            _uiScaleOverride = value;
            SyncViewport();
            Ui.Update();
        }
    }

    private const float MaxUiScale = 16f;

    private World NewWorld(Action<World>? populate, ulong? seed = null)
    {
        var world = new World(seed ?? Seed, _registry);
        Definition.RegisterSystems(world);
        if (populate is null)
        {
            Definition.Setup(world);
        }
        else
        {
            populate(world);
        }

        return world;
    }

    /// <summary>Builds a world the way the game does (registry, tables, systems) and fills it with the game's starting state. Replays run on such a world.</summary>
    public World CreateWorld() => _remote is null ? NewWorld(null) : throw RemoteOnly("cannot build a starting world");

    /// <summary>Builds an empty world with the game's registry and systems, the starting point for a replay or a snapshot load.</summary>
    public World CreateBlankWorld() => NewWorld(static _ => { });

    private static ReplicaWriteException RemoteOnly(string what) =>
        new($"This game is connected to a server: it {what}. The server owns the world; send commands instead, or start the game without --connect.");

    private void AttachRemote(ConnectOptions connect)
    {
        var view = new World(Seed, _registry, WorldRole.Replica);
        Definition.RegisterSystems(view);
        var extra = new List<World>();
        foreach (var _ in connect.AlsoScopes)
        {
            var w = new World(Seed, _registry, WorldRole.Replica);
            Definition.RegisterSystems(w);
            extra.Add(w);
        }

        _remote = new RemoteSession(connect, view, extra);
        _replica = _remote.Replica;
        World = view;
        _remote.Pump();
    }

    private void Attach(World world)
    {
        World = world;
        var cluster = new Cluster(new ClusterOptions());
        _cluster = cluster;
        var node = cluster.AddNode("game");
        _scope = cluster.AddScope(node, new ScopeId(1), world);
        var view = new World(Seed, _registry, WorldRole.Replica);
        Definition.RegisterSystems(view);
        _replica = cluster.AddLocalReplica(_scope, view);
        cluster.Settle();
    }

    private void Replace(World world)
    {
        Attach(world);
        WorldReplaced?.Invoke(world);
    }

    /// <summary>Starts recording the run from the current state. Stop the recorder to get the <see cref="Recording"/>; replay it with <see cref="Replay(Recording, Action{World})"/>.</summary>
    /// <exception cref="InvalidOperationException">Commands are queued; step once first.</exception>
    public Recorder StartRecording(RecordingOptions? options = null) => Scope.StartRecording(options ?? new RecordingOptions { CheckpointInterval = 1 });

    /// <summary>
    /// Starts recording the session from the current state and keeps going across world replacements (resets, fixtures, loaded saves),
    /// so the result replays a run that starts new games. Stop the recorder to get the <see cref="SessionRecording"/>; replay it with <see cref="Replay(SessionRecording)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Commands are queued; step once first.</exception>
    public SessionRecorder StartSessionRecording(RecordingOptions? options = null) => new(this, options ?? new RecordingOptions { CheckpointInterval = 1 });

    /// <summary>Replays every segment of a session, each on a fresh world, and stops at the first divergence. The running game is left alone.</summary>
    public SessionReplayResult Replay(SessionRecording session)
    {
        ArgumentNullException.ThrowIfNull(session);
        long ticks = 0;
        var verified = 0;
        ulong final = 0;
        for (var i = 0; i < session.Segments.Count; i++)
        {
            var r = Replay(session.Segments[i]);
            ticks += r.TicksRun;
            verified += r.CheckpointsVerified;
            final = r.FinalHash;
            if (!r.Ok)
            {
                return new SessionReplayResult(false, ticks, verified, final, i, r.Divergence);
            }
        }

        return new SessionReplayResult(true, ticks, verified, final, -1, null);
    }

    /// <summary>Replays a recording on a fresh world built like the game's and compares the hashes. The running game is left alone.</summary>
    public ReplayResult Replay(Recording recording, Action<World>? onTick = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        // The world's seed decides random streams that did not exist yet when the snapshot was taken, so replay builds the world with the recorded seed.
        return Replayer.Replay(recording, NewWorld(static _ => { }, recording.Seed), new ReplayOptions { OnTick = onTick });
    }

    /// <summary>
    /// Replaces the game's session while the window, device and renderer stay as they are: the current server connection (if any) is closed and
    /// the game starts over, either as a replica of the scope <paramref name="connect"/> names or, with null, as a new world of its own.
    /// Nothing of the old world or session is kept. Raises <see cref="WorldReplaced"/>, and <see cref="Options"/> then carries the new
    /// <see cref="GameOptions.Connect"/>. The open screen is left alone; reopen one with <see cref="OpenScreen"/> if it shows session state.
    /// </summary>
    /// <param name="connect">The server to play on, or null for a local game.</param>
    /// <exception cref="ObjectDisposedException">The instance was disposed.</exception>
    public void SwitchConnection(ConnectOptions? connect)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _remote?.Close();
        _remote = null;
        _remoteTick = -1;
        _cluster = null;
        _scope = null;
        Options = Options with { Connect = connect };
        if (connect is { } c)
        {
            AttachRemote(c);
            WorldReplaced?.Invoke(World);
        }
        else
        {
            Replace(NewWorld(null));
        }
    }

    /// <summary>Starts a new game: a fresh world filled by <see cref="GameDefinition.Setup"/>, optionally with a different seed.</summary>
    /// <param name="seed">The seed of the random streams; the game's own seed when null.</param>
    public void Reset(ulong? seed = null)
    {
        if (_remote is not null)
        {
            throw RemoteOnly("cannot be reset");
        }

        if (seed is { } s)
        {
            Seed = s;
        }

        Replace(NewWorld(null));
    }

    /// <summary>
    /// Runs a change to the world that does not go through commands or ticks (the harness's state patch), and tells session recorders
    /// about it: the recording continues from the edited state, so replay reproduces it.
    /// </summary>
    /// <param name="edit">Changes the world; returns false when it changed nothing.</param>
    /// <returns>What <paramref name="edit"/> returned.</returns>
    /// <exception cref="InvalidOperationException">A session is being recorded and commands are queued for the next tick: step first, because a recording cannot restart from a state that holds queued commands.</exception>
    public bool EditWorld(Func<bool> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (WorldEdited is not null && World.PendingCommandCount > 0)
        {
            throw new InvalidOperationException("Commands are queued for the next tick and a recording is running. Step once before editing state, so the recording can continue from the edited state.");
        }

        if (!edit())
        {
            return false;
        }

        WorldEdited?.Invoke(World);
        return true;
    }

    /// <summary>Replaces the world with one filled by a named fixture.</summary>
    /// <param name="name">A fixture declared in <see cref="GameDefinition.DefineFixtures"/>.</param>
    /// <exception cref="KeyNotFoundException">No fixture has that name.</exception>
    public void LoadFixture(string name)
    {
        if (_remote is not null)
        {
            throw RemoteOnly("cannot load fixtures");
        }

        if (!_fixtureSet.TryGet(name, out var populate))
        {
            throw new KeyNotFoundException($"No fixture named '{name}'. Declared: {string.Join(", ", _fixtureSet.Names)}.");
        }

        Replace(NewWorld(populate));
    }

    /// <summary>Replaces the world with the state in a save (see <see cref="SaveFile"/>).</summary>
    /// <exception cref="InvalidDataException">The save is malformed, damaged or from an unsupported version.</exception>
    public void LoadSnapshot(ReadOnlySpan<byte> snapshot)
    {
        var result = TryLoadSnapshot(snapshot);
        if (result.Status != SaveStatus.Ok)
        {
            throw new InvalidDataException($"The save could not be loaded: {result.Status} ({result.Detail}).");
        }
    }

    /// <summary>
    /// Like <see cref="LoadSnapshot"/> but reports a refused save instead of throwing. The world is built fresh and swapped in only when
    /// the load worked, so a refused save leaves the running game untouched.
    /// </summary>
    public LoadResult TryLoadSnapshot(ReadOnlySpan<byte> snapshot)
    {
        if (_remote is not null)
        {
            throw RemoteOnly("cannot load snapshots");
        }

        var world = NewWorld(static _ => { });
        var result = SaveFile.Load(snapshot, world);
        if (result.Status == SaveStatus.Ok)
        {
            Seed = world.Seed;
            Replace(world);
        }

        return result;
    }

    /// <summary>Writes the current world as a save file (header, hashes, snapshot).</summary>
    public byte[] SaveSnapshot() => SaveFile.Write(World);

    /// <summary>Replaces the UI with a declared screen.</summary>
    /// <param name="name">A screen declared in <see cref="GameDefinition.DefineScreens"/>.</param>
    /// <exception cref="KeyNotFoundException">No screen has that name.</exception>
    public void OpenScreen(string name)
    {
        if (!_screenSet.TryGet(name, out var build))
        {
            throw new KeyNotFoundException($"No screen named '{name}'. Declared: {string.Join(", ", _screenSet.Names)}.");
        }

        Ui.Root.Clear();
        Ui.Root.Add(build(this));
        CurrentScreen = name;
    }

    /// <summary>
    /// Declares the screens again from the game's current code and rebuilds the open screen, so an edit to <see cref="GameDefinition.DefineScreens"/>
    /// shows on the next frame. Development hot reload calls it after it applies an edit; the world is not touched. The screen's own UI state
    /// (focus, scroll position, typed text) starts over.
    /// </summary>
    public void RefreshScreens()
    {
        var screens = new ScreenSet();
        Definition.DefineScreens(screens);
        _screenSet = screens;
        var current = CurrentScreen;
        OpenScreen(current is not null && screens.Names.Contains(current) ? current : screens.Names.Contains("main") ? "main" : screens.Names.Count > 0 ? screens.Names[0] : throw new InvalidOperationException($"{Definition.Name} declares no screens. Add one named \"main\" in DefineScreens."));
    }

    /// <summary>Resizes the window (or the virtual window of a headless run) and lets the UI lay out at the new size.</summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    public void Resize(int width, int height)
    {
        Window.RequestSize(width, height);
        DrainInput();
    }

    private void SyncViewport() => Ui.SetViewport(Window.Width, Window.Height, UiScale);

    /// <summary>Runs <paramref name="frames"/> frames: input, one tick, UI update (and drawing when windowed).</summary>
    public void Step(int frames = 1)
    {
        for (var i = 0; i < frames && !QuitRequested; i++)
        {
            RunFrame(1);
        }
    }

    /// <summary>Handles all pending input without running a tick. Control operations call this after injecting input so its effect is visible at once.</summary>
    public void DrainInput()
    {
        OneGame.Platform.Haptics.FrameClock = _frameClock ??= () => Frame;
        _remote?.Pump();
        Platform.PumpEvents();
        while (Platform.TryGetEvent(out var e))
        {
            Handle(e);
        }

        Ui.Update();
        SyncTextInput();
    }

    // Tells the platform when a text field gains or loses focus and where its caret is, so an input method can follow it.
    private void SyncTextInput()
    {
        if (Ui.TextInputArea is { } r)
        {
            var area = ((int)MathF.Round(r.X), (int)MathF.Round(r.Y), (int)MathF.Round(r.Width), (int)MathF.Round(r.Height));
            if (!Window.TextInputActive || Window.TextInputArea != area)
            {
                Window.SetTextInput(true, area.Item1, area.Item2, area.Item3, area.Item4);
            }
        }
        else if (Window.TextInputActive)
        {
            Window.SetTextInput(false);
        }
    }

    /// <summary>How far a realtime run is between the last tick and the next, from 0 to just under 1. Stages draw between ticks with it; stepped runs and captures show whole ticks (0).</summary>
    public Fixed FrameAlpha { get; private set; }

    /// <summary>
    /// True while the app is in the background (the platform reported <see cref="AppLifecycleState.Paused"/>). A realtime run stops its clock
    /// then, so the simulation does not move while nobody can see it; stepping through live control still works.
    /// </summary>
    public bool Suspended { get; private set; }

    /// <summary>
    /// The tweens of this game's UI: style transitions and the ones game code starts. The host advances them once per frame by the view time that passed
    /// (the ticks shown plus <see cref="FrameAlpha"/>, at the simulation's rate), so a stepped run and a recorded one move them the same way and a paused
    /// or backgrounded game holds them still. Tweens are view-only: nothing here is simulation state, so hashes and replays do not depend on them.
    /// </summary>
    public OneGame.Tweens.TweenSet Tweens => Ui.Tweens;

    private double _lastViewTime = double.NaN;

    // View time is the shown tick plus how far past it the frame is. A world that starts over (a lower tick) only moves the baseline.
    private void AdvanceViewClock()
    {
        var now = (World.Tick + FrameAlpha.ToSingle()) / (double)TickRate;
        if (now > _lastViewTime)
        {
            if (!double.IsNaN(_lastViewTime))
            {
                Tweens.Advance(now - _lastViewTime);
                AdvancePages(now - _lastViewTime);
            }
        }

        _lastViewTime = now;
    }

    /// <summary>
    /// Moves the tweens (style transitions included) forward by <paramref name="seconds"/> of view time without running the simulation, then lays the UI out again.
    /// The harness uses it to look at a transition at exact points; a game has no reason to call it.
    /// </summary>
    /// <param name="seconds">View time to add; zero or more.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public void AdvanceView(double seconds)
    {
        // A style change made since the last frame has to be seen first, so its transition starts before time moves.
        Ui.Update();
        Tweens.Advance(seconds);
        AdvancePages(seconds);
        Ui.Update();
        Redraw();
    }

    private void DropSwapchain()
    {
        // After a loss the swapchain is released with the device; touching it would only wait on a GPU that is gone.
        if (_loss is null)
        {
            try
            {
                _stage.ReleaseTargets(null);
                _swapchain?.Dispose();
            }
            catch (GpuDeviceLostException ex)
            {
                ReportDeviceLost(ex);
            }
        }

        _swapchain = null;
    }

    private void ReleaseTargetsGuarded()
    {
        if (_loss is not null)
        {
            return;
        }

        try
        {
            _stage.ReleaseTargets(null);
        }
        catch (GpuDeviceLostException ex)
        {
            ReportDeviceLost(ex);
        }
    }

    /// <summary>
    /// CPU frame times of the last frames. Off until <see cref="FrameTimings.Enabled"/> is set (the debug panel does it while shown); a frame
    /// then costs a few timestamps and no allocation.
    /// </summary>
    public FrameTimings Timings { get; } = new();

    private readonly List<PassTime> _passTimes = [];

    /// <summary>
    /// Reads how long the GPU spent on each pass of the newest finished frame, from the stage's render graph. It is safe to call while a frame is
    /// being drawn (the debug panel does). The times trail the frame being drawn by a frame or two.
    /// </summary>
    /// <param name="passes">Receives the passes that have a time, in frame order (cleared first).</param>
    /// <returns><see cref="GpuTimingStatus.Ready"/> when times were read; <see cref="GpuTimingStatus.Unsupported"/> on a backend without timestamps.</returns>
    public GpuTimingStatus ReadGpuTimings(List<GpuPassTime> passes)
    {
        ArgumentNullException.ThrowIfNull(passes);
        passes.Clear();
        if (_device is null || _loss is not null || _stage.Graph is not { Frame: > 0 } graph)
        {
            return GpuTimingStatus.None;
        }

        if (!_device.Capabilities.Timestamps)
        {
            return GpuTimingStatus.Unsupported;
        }

        _passTimes.Clear();
        graph.ReadPassTimes(_passTimes);
        foreach (var p in _passTimes)
        {
            passes.Add(new GpuPassTime(p.Name, p.Microseconds));
        }

        return GpuTimingStatus.Ready;
    }

    private void RunFrame(int ticks)
    {
        OneGame.Platform.Haptics.FrameClock = _frameClock ??= () => Frame;
        PollDeviceLoss();
        var timed = Timings.Enabled;
        var started = timed ? Stopwatch.GetTimestamp() : 0;
        long simStart = 0, simEnd = 0, drawStart = 0;
        DrainInput();
        if (Actions.FollowsScreens)
        {
            Actions.ActivateForScreen(CurrentScreen);
        }

        Actions.KeyboardCaptured = Ui.TextInputArea is not null;
        Actions.Update(Platform.Input, Window.Width, Window.Height);
        try
        {
            Definition.OnEachFrame(this);
        }
        catch (GpuDeviceLostException ex)
        {
            // The game made a GPU call of its own in its frame hook.
            ReportDeviceLost(ex);
        }

        if (_stick.Tick(out var repeat))
        {
            Ui.Dispatch(repeat);
        }

        if (timed)
        {
            simStart = Stopwatch.GetTimestamp();
        }

        if (_remote is { } remote)
        {
            // The server runs the ticks; a frame takes in whatever arrived.
            remote.Pump();
            Definition.OnFrame(this);
            if (World.Tick != _remoteTick)
            {
                _remoteTick = World.Tick;
                TickCompleted?.Invoke(World);
            }
        }
        else
        {
            for (var t = 0; t < ticks; t++)
            {
                _cluster!.Step(1);
                TickCompleted?.Invoke(World);
            }
        }

        if (timed)
        {
            simEnd = Stopwatch.GetTimestamp();
        }

        Frame++;
        AdvanceViewClock();
        try
        {
            Assets.Update();
        }
        catch (GpuDeviceLostException ex)
        {
            ReportDeviceLost(ex);
        }

        if (Options.Headless)
        {
            Ui.Update();
        }
        else
        {
            if (timed)
            {
                drawStart = Stopwatch.GetTimestamp();
            }

            Present();
        }

        // The frame's views have read the pointer edges by now.
        Platform.Input.EndFrame();
        if (timed)
        {
            Timings.Record(Frame, started, simStart, simEnd, drawStart, Stopwatch.GetTimestamp());
        }
    }

    /// <summary>
    /// Sees every platform event before the game does; returning true consumes it. Development tools use it for their own keys, so
    /// a toggle never reaches the game. Null in a release build.
    /// </summary>
    public PlatformEventFilter? InputFilter { get; set; }

    private void Handle(in PlatformEvent e)
    {
        if (InputFilter is { } filter && filter(e))
        {
            return;
        }

        // Actions see every event first so a press shorter than a frame is not lost; a pending rebinding swallows input.
        Actions.KeyboardCaptured = Ui.TextInputArea is not null;
        if (Actions.Observe(e))
        {
            return;
        }

        switch (e.Kind)
        {
            case PlatformEventKind.WindowResized:
                SyncViewport();
                if (_loss is null)
                {
                    try
                    {
                        _stage.ReleaseTargets(null);
                        _swapchain?.Resize((uint)Math.Max(1, e.Width), (uint)Math.Max(1, e.Height));
                    }
                    catch (GpuDeviceLostException ex)
                    {
                        ReportDeviceLost(ex);
                    }
                }

                return;
            case PlatformEventKind.WindowScaleChanged:
                SyncViewport();
                return;
            case PlatformEventKind.WindowCloseRequested:
                // The surface goes before the window it was made on; nothing presents to a closed window afterwards.
                if (_loss is null)
                {
                    try
                    {
                        _device?.WaitIdle();
                    }
                    catch (GpuDeviceLostException ex)
                    {
                        ReportDeviceLost(ex);
                    }

                    DropSwapchain();
                }

                Window.Close();
                return;
            case PlatformEventKind.SurfaceLost:
                DropSwapchain();
                return;
            case PlatformEventKind.SurfaceCreated:
                // The next draw makes a swapchain on the new surface.
                ReleaseTargetsGuarded();
                return;
            case PlatformEventKind.AppLifecycle:
                Suspended = e.Lifecycle == AppLifecycleState.Paused;
                if (e.Lifecycle is AppLifecycleState.Paused or AppLifecycleState.Resumed)
                {
                    // Leaving the foreground releases the audio hardware; coming back starts it again where the sound left off.
                    OneGame.Audio.AudioService.Active?.SetSuspended(Suspended);
                }

                if (e.Lifecycle == AppLifecycleState.LowMemory)
                {
                    ReleaseTargetsGuarded();
                }

                Definition.OnInput(this, e);
                return;
            case PlatformEventKind.BackRequested:
                // The game sees back first. Unhandled, it closes the topmost UI layer, and with nothing left to close it leaves the app.
                if (Definition.OnBack(this))
                {
                    return;
                }

                if (!Ui.Dispatch(UiEvent.Cancel()))
                {
                    Platform.RequestQuit();
                }

                return;
        }

        if (e.Kind == PlatformEventKind.GamepadAxisMoved && _stick.OnAxis(e, out var stickNav))
        {
            Ui.Dispatch(stickNav);
            return;
        }

        if (RoutePages(e))
        {
            return;
        }

        if (InputRouter.TryTranslate(e, out var ui) && Ui.Dispatch(ui))
        {
            return;
        }

        Definition.OnInput(this, e);
    }

    /// <summary>Runs in real time until the window closes or <paramref name="maxFrames"/> frames have run (0 = no limit). One call to <paramref name="beforeFrame"/> runs before each frame, for live control.</summary>
    public void RunRealtime(long maxFrames = 0, Action? beforeFrame = null)
    {
        var step = Stopwatch.Frequency / TickRate;
        var clock = Stopwatch.StartNew();
        long owed = 0;
        var last = clock.ElapsedTicks;
        var started = Frame;
        _realtime = true;
        while (!QuitRequested && (maxFrames == 0 || Frame - started < maxFrames))
        {
            beforeFrame?.Invoke();
            var now = clock.ElapsedTicks;
            owed = Math.Min(owed + (now - last), step * 5);
            last = now;
            if (Suspended)
            {
                // In the background: keep taking in events, but neither tick nor draw, and owe nothing when the app returns.
                owed = 0;
                DrainInput();
                Platform.PumpEvents(50);
                continue;
            }

            var ticks = 0;
            while (owed >= step)
            {
                owed -= step;
                ticks++;
            }

            var presented = PresentedFrames;
            var frameStart = now;
            FrameAlpha = Fixed.FromRatio(owed, step);
            RunFrame(ticks);
            if (Options.Headless)
            {
                Thread.Sleep(1);
            }
            else if (PresentedFrames == presented)
            {
                // Nothing was drawn (no device, or minimized), so nothing paced the frame: wait for the next tick, waking for input.
                var waitMs = (int)((step - owed) * 1000 / Stopwatch.Frequency);
                if (waitMs > 0)
                {
                    // A frame held back for the display's answer is retried as soon as the answer arrives, not at the next tick.
                    Platform.PumpEvents(Math.Min(waitMs, PresentThrottled ? 2 : 16));
                }
            }
            else if (Options.PresentMode != PresentMode.Immediate)
            {
                // Vsync paces a real display, but a software presenter returns at once; a frame never takes less than a few
                // milliseconds so an unthrottled one cannot spin a core at hundreds of frames per second.
                var spentMs = (int)((clock.ElapsedTicks - frameStart) * 1000 / Stopwatch.Frequency);
                if (spentMs < MinFrameMilliseconds)
                {
                    Platform.PumpEvents(MinFrameMilliseconds - spentMs);
                }
            }
        }

        _realtime = false;
    }

    private Stopwatch? _hostClock;
    private long _hostOwed;
    private long _hostLast;

    /// <summary>True while a harness holds a hosted page still: frames still draw, but the simulation does not advance.</summary>
    public bool HostPaused { get; set; }

    /// <summary>
    /// Runs one frame of a realtime run for a host that owns the loop (a browser's animation-frame callback): the ticks the clock owes since
    /// the last call, then drawing. Passing <paramref name="paused"/> draws without advancing the simulation, which is how a harness holds a page still.
    /// </summary>
    public void RunHostedFrame(bool paused = false)
    {
        if (_captures > 0)
        {
            // A capture is waiting for the device (a browser answers it a few frames later) and has the viewport and the renderer for now;
            // the page's next animation frame draws.
            return;
        }

        var step = Stopwatch.Frequency / TickRate;
        _hostClock ??= Stopwatch.StartNew();
        var now = _hostClock.ElapsedTicks;
        _hostOwed = Math.Min(_hostOwed + (now - _hostLast), step * 5);
        _hostLast = now;
        var ticks = 0;
        while (_hostOwed >= step)
        {
            _hostOwed -= step;
            ticks++;
        }

        if (paused)
        {
            ticks = 0;
            _hostOwed = 0;
        }

        FrameAlpha = Fixed.FromRatio(_hostOwed, step);
        RunFrame(ticks);
    }

    private void EnsureDevice()
    {
        if (_gpuTried || Options.Gpu == GpuMode.Off)
        {
            return;
        }

        _gpuTried = true;
        if (Options.Device is { } given)
        {
            _device = given;
            WatchDevice(given);
            return;
        }

        try
        {
            LegacyGpuEnvironment.Apply();
            if (!GpuBackends.IsAvailable)
            {
                throw new GpuUnsupportedException(GpuBackends.UnavailableReason);
            }

            _device = GpuBackends.CreateDevice(DeviceLink.Options(Environment.GetEnvironmentVariable("ONEGPU_VALIDATION") == "1", Definition.Name, Options.DeviceLostTimeout));
            WatchDevice(_device);
            _host?.SetDevice(_device);
        }
        catch (GpuException ex)
        {
            _gpuError = ex.Message;
            if (Options.Gpu == GpuMode.Required)
            {
                throw;
            }
        }
    }

    /// <summary>Draws and presents the current state in a windowed instance. Does nothing in a headless one.</summary>
    public void Redraw()
    {
        if (!Options.Headless)
        {
            Present();
        }
    }

    // Stepped runs (tests, scenarios, captures) present on every step and may wait for the display; only a run paced by the clock
    // must never stop ticking because of one.
    private bool _realtime;
    private bool _acquireMissed;

    // On Wayland the driver's vsync (FIFO) present waits inside the call for the compositor's frame callback, and a compositor that is not
    // drawing the window (covered, minimized) never sends it: the thread running the simulation would park. So vsync there is done by
    // the host instead: queue-replacing presents that never wait, paced by the window's own frame callbacks (Window.PresentWouldBlock).
    // Stepped runs keep the driver's own vsync: they present once per step and nothing there can be starved of ticks.
    private PresentMode SwapchainPresentMode(NativeWindowKind kind) =>
        _realtime && kind == NativeWindowKind.Wayland && Options.PresentMode == PresentMode.Vsync ? PresentMode.LowLatency : Options.PresentMode;

    private PresentMode _swapchainMode;

    /// <summary>True while the last frame was not drawn because the window system is not showing the window.</summary>
    public bool PresentThrottled { get; private set; }

    private GpuSwapchain EnsureSwapchain()
    {
        if (_swapchain is not null)
        {
            return _swapchain;
        }

        var h = Window.NativeHandle;
        _swapchainMode = SwapchainPresentMode(h.Kind);
        var source = h.Kind switch
        {
            NativeWindowKind.X11 => SurfaceSource.X11(h.Display, h.Window),
            NativeWindowKind.Wayland => SurfaceSource.Wayland(h.Display, h.Window),
            NativeWindowKind.Browser => SurfaceSource.Canvas(Options.CanvasId ?? "onegame-canvas"),
            NativeWindowKind.Cocoa => SurfaceSource.MetalLayer(h.Window),
            NativeWindowKind.Android => SurfaceSource.Android(h.Window),
            NativeWindowKind.MetalLayer => SurfaceSource.MetalLayer(h.Window),
            _ => SurfaceSource.Win32(h.Display, h.Window),
        };
        _swapchainSrgb = _stage.RequiresSrgb;
        return _swapchain = _device!.CreateSwapchain(source, new SwapchainDesc((uint)Window.Width, (uint)Window.Height) { Srgb = _swapchainSrgb, PresentMode = _swapchainMode });
    }

    // The format an offscreen capture renders in. The renderers keep per-format state, and the art atlas hands each upload to exactly one
    // of them, so a capture in another format than the window's would see none of the art the window drew first. Rendering in the
    // swapchain's own format keeps one renderer; the readback swaps the channels.
    private GpuFormat CaptureFormat()
    {
        var fallback = _stage.RequiresSrgb ? GpuFormat.Rgba8UnormSrgb : GpuFormat.Rgba8Unorm;
        if (_device is null || !Options.PresentFrames || Window.NativeHandle.Kind == NativeWindowKind.None || Window.IsMinimized)
        {
            return fallback;
        }

        var format = EnsureSwapchain().Format;
        return format is GpuFormat.Bgra8Unorm or GpuFormat.Bgra8UnormSrgb or GpuFormat.Rgba8Unorm or GpuFormat.Rgba8UnormSrgb ? format : fallback;
    }

    private void Present()
    {
        var list = Ui.Frame();
        _presentSkip = PresentedCaptureFailure.None;
        if (_loss is not null)
        {
            // Nothing is drawn after a loss; the UI above still updated, so the game stays usable.
            _presentSkip = PresentedCaptureFailure.DeviceLost;
            return;
        }

        try
        {
            PresentCore(list);
        }
        catch (GpuDeviceLostException ex)
        {
            _presentSkip = PresentedCaptureFailure.DeviceLost;
            ReportDeviceLost(ex);
        }
    }

    private void PresentCore(DisplayList list)
    {
        EnsureDevice();
        if (!Options.PresentFrames || _device is null || Window.IsClosed || Window.NativeHandle.Kind == NativeWindowKind.None)
        {
            _presentSkip = PresentedCaptureFailure.NoWindow;
            return;
        }

        if (Window.IsMinimized)
        {
            _presentSkip = PresentedCaptureFailure.Minimized;
            return;
        }

        // A run that starts stepping and then turns realtime (or back) changes how vsync must be done on Wayland: remake the swapchain.
        if (_swapchain is not null && (_swapchainMode != SwapchainPresentMode(Window.NativeHandle.Kind) || _swapchainSrgb != _stage.RequiresSrgb))
        {
            DropSwapchain();
        }

        var swapchain = EnsureSwapchain();

        // A window the system has stopped drawing (covered, minimized) can park the driver's present for as long as it stays hidden.
        // Drawing waits; this thread keeps simulating and serving the network.
        if (_realtime && Window.PresentWouldBlock(Options.PresentMode == PresentMode.Vsync))
        {
            PresentThrottled = true;
            _presentSkip = PresentedCaptureFailure.WindowNotDrawn;
            return;
        }

        PresentThrottled = false;
        try
        {
            // A short wait covers ordinary pacing; after a miss the next tries don't wait at all, so a stalled display costs one short
            // wait rather than one per frame.
            if (_realtime)
            {
                swapchain.AcquireTimeout = _acquireMissed ? TimeSpan.Zero : TimeSpan.FromMilliseconds(100);
            }

            var acquired = swapchain.TryAcquire(out var backbuffer);
            _acquireMissed = acquired != AcquireStatus.Ready;
            if (acquired == AcquireStatus.Ready)
            {
                if (_realtime)
                {
                    Window.OnPresenting();
                }

                _stage.Render(_device, backbuffer, new FrameInfo(Window.Width, Window.Height, UiScale, World.Tick, list, World, FrameAlpha));
                if (_grabNext)
                {
                    // The read starts now, while the image is still ours; a browser finishes it later.
                    _grabNext = false;
                    _grab = ReadBackbufferAsync(backbuffer).AsTask();
                }

                swapchain.Present();
                PresentedFrames++;
            }
            else
            {
                _presentSkip = PresentedCaptureFailure.NoBackbuffer;
            }
        }
        catch (GpuSurfaceLostException)
        {
            _presentSkip = PresentedCaptureFailure.SurfaceLost;
            // The system took the surface before the platform's event reached us; the event follows and a new surface gets a new swapchain.
            DropSwapchain();
        }
    }

    private async ValueTask<CapturedFrame> ReadBackbufferAsync(GpuTexture backbuffer)
    {
        var w = (int)backbuffer.Width;
        var h = (int)backbuffer.Height;
        var pixels = new byte[checked(w * h * 4)];
        await _device!.ReadTextureAsync(backbuffer, 0, 0, pixels);
        if (backbuffer.Format is GpuFormat.Bgra8Unorm or GpuFormat.Bgra8UnormSrgb)
        {
            for (var i = 0; i + 3 < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }
        }

        return new CapturedFrame(w, h, pixels, _device.Adapter.Name);
    }

    /// <summary>
    /// Draws the current state to the window once more and returns what was presented: the swapchain image itself, at the window's size and
    /// scale. Returns null for a headless instance or one without a graphics device or window, where there is nothing to present.
    /// </summary>
    /// <exception cref="PresentedCaptureException">The game has a window and a device but no frame could be presented (see <see cref="PresentedCaptureException.Reason"/>).</exception>
    public CapturedFrame? CapturePresented() => CapturePresentedAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>Like <see cref="CapturePresented"/>, for platforms that cannot wait for the graphics device (a browser page).</summary>
    /// <exception cref="PresentedCaptureException">The game has a window and a device but no frame could be presented.</exception>
    public async ValueTask<CapturedFrame?> CapturePresentedAsync()
    {
        if (Options.Headless)
        {
            return null;
        }

        PollDeviceLoss();
        if (_loss is not null)
        {
            throw LostError("A presented capture needs the graphics device");
        }

        DrainInput();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            // A realtime run that missed an acquire stops waiting for the next ones; a capture is worth a full wait.
            _acquireMissed = false;
            _grab = null;
            _grabNext = true;
            Present();
            _grabNext = false;
            if (_grab is not null)
            {
                try
                {
                    return await _grab;
                }
                catch (GpuDeviceLostException ex)
                {
                    ReportDeviceLost(ex);
                    throw;
                }
            }

            if (_presentSkip == PresentedCaptureFailure.DeviceLost)
            {
                throw LostError("A presented capture needs the graphics device");
            }

            if (_presentSkip == PresentedCaptureFailure.NoWindow)
            {
                return null;
            }

            if (_presentSkip is PresentedCaptureFailure.Minimized or PresentedCaptureFailure.WindowNotDrawn)
            {
                break;
            }
        }

        throw new PresentedCaptureException(_presentSkip);
    }

    /// <summary>
    /// Renders the current state at a given size and UI scale into pixels. The UI is laid out for the capture size and put back
    /// afterwards. Uses the graphics device when there is one and the stage's CPU path otherwise.
    /// </summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="scale">UI scale.</param>
    /// <param name="shown">The world the render stage draws; the game's own when null. A test passes a replica's world to check what that node would show.</param>
    /// <exception cref="ArgumentOutOfRangeException">The size is not positive or larger than 16384.</exception>
    public CapturedFrame Capture(int width, int height, float scale = 1f, World? shown = null) =>
        CaptureAsync(width, height, scale, shown).AsTask().GetAwaiter().GetResult();

    /// <summary>Like <see cref="Capture"/>, for platforms that cannot wait for the graphics device (a browser page).</summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="scale">UI scale.</param>
    /// <param name="shown">The world to draw; the game's own when null.</param>
    /// <exception cref="ArgumentOutOfRangeException">The size is not positive or larger than 16384.</exception>
    public async ValueTask<CapturedFrame> CaptureAsync(int width, int height, float scale = 1f, World? shown = null)
    {
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "A capture size must be between 1 and 16384 pixels and the scale positive.");
        }

        PollDeviceLoss();
        if (_loss is not null)
        {
            throw LostError("A capture needs the graphics device");
        }

        DrainInput();
        var pixels = new byte[checked(width * height * 4)];
        Ui.SetViewport(width, height, scale);
        _captures++;
        try
        {
            var list = SettleUi();
            var info = new FrameInfo(width, height, scale, (shown ?? World).Tick, list, shown ?? World);
            EnsureDevice();
            string renderer;
            if (_device is null)
            {
                _stage.RenderToPixels(pixels, info);
                renderer = "cpu";
            }
            else
            {
                using var target = _device.CreateTexture(new TextureDesc((uint)width, (uint)height, CaptureFormat(), TextureUsage.RenderTarget | TextureUsage.CopySource) { Label = "capture" });
                _stage.Render(_device, target, info);
                pixels = (await ReadBackbufferAsync(target)).Rgba;
                _stage.ReleaseTargets(target);
                _stage.PaintOver(pixels, info);
                renderer = _device.Adapter.Name;
            }

            return new CapturedFrame(width, height, pixels, renderer);
        }
        catch (GpuDeviceLostException ex)
        {
            ReportDeviceLost(ex);
            throw;
        }
        finally
        {
            _captures--;
            SyncViewport();
            SettleUi();
        }
    }

    private int _captures;

    // Bindings run before layout, so one that reads another element's bounds sees the previous layout. After a viewport
    // change, frame again until the display list stops changing (bounded, in case a binding never settles).
    private DisplayList SettleUi()
    {
        var list = Ui.Frame();
        for (var i = 0; i < 8; i++)
        {
            var version = list.Version;
            list = Ui.Frame();
            if (list.Version == version)
            {
                break;
            }
        }

        return list;
    }

    /// <summary>
    /// Describes the render graph of the last frame the render stage drew (passes, resources, GPU time). When nothing has been drawn yet, draws
    /// one frame offscreen at the window's size first. Returns null without a graphics device or when the stage does not use a render graph.
    /// </summary>
    public RenderGraphReport? DescribeRenderGraph()
    {
        PollDeviceLoss();
        if (_loss is not null)
        {
            throw LostError("The render graph needs the graphics device");
        }

        if (_stage.Graph is not { Frame: > 0 })
        {
            Capture(Math.Max(Window.Width, 1), Math.Max(Window.Height, 1), UiScale);
        }

        return _stage.Graph?.Describe();
    }

    /// <summary>Validation messages the graphics layer collected since the last call; empty when validation is off or nothing was reported.</summary>
    public string[] TakeGpuValidationMessages() => _loss is not null ? [] : _device?.TakeValidationMessages() ?? [];

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PollDeviceLoss();
        _lostWatch?.Dispose();
        _lostWatch = null;
        _remote?.Close();
        var lost = _loss is not null;
        if (!lost)
        {
            try
            {
                _device?.WaitIdle();
            }
            catch (GpuDeviceLostException)
            {
                lost = true;
            }
        }

        if (_host is { } host)
        {
            // The window, device and swapchain go back to the host; only what belongs to this game is destroyed.
            DisposeGpuParts(lost);
            var kept = _swapchain;
            _swapchain = null;
            host.Return(kept, _swapchainSrgb, _swapchainMode, lost);
            return;
        }

        if (!lost)
        {
            _swapchain?.Dispose();
        }

        DisposeGpuParts(lost);
        // The window system connection closes while the graphics driver is still loaded: the driver hooks display close on the
        // connection, and destroying the device's instance can unload it (the surface already went with the swapchain above).
        Platform.Dispose();
        if (Options.Device is null)
        {
            _device?.Dispose();
        }
    }

    // A lost device frees what was made from it when it is disposed; the pieces still try, in case the loss was only reported late.
    private void DisposeGpuParts(bool lost)
    {
        try
        {
            (_stage as IDisposable)?.Dispose();
            Assets.Dispose();
        }
        catch (GpuDeviceLostException) when (lost)
        {
        }
    }
}
