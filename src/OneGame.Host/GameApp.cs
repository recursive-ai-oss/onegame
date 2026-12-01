using System.Buffers;
using OneGame.Core;
using OneGame.Net;
using RecursiveAI.OneGpu;
using OneGame.Platform;

namespace OneGame.Host;

/// <summary>Process exit codes shared by games and the <c>onegame</c> command.</summary>
public static class ExitCodes
{
    /// <summary>Success: the run completed and every check passed.</summary>
    public const int Ok = 0;

    /// <summary>The run completed but a check failed (a scenario expectation, a replay mismatch, a test).</summary>
    public const int Failed = 1;

    /// <summary>Bad command line: an unknown or malformed option.</summary>
    public const int Usage = 2;

    /// <summary>The build failed, so nothing was run.</summary>
    public const int BuildFailed = 3;

    /// <summary>The game or tool crashed or could not start (no display, no project, unreadable file).</summary>
    public const int RuntimeError = 4;

    /// <summary>The requested feature exists only in development builds and this build has none of it.</summary>
    public const int NoDevTools = 5;

    /// <summary>The graphics device was lost (a driver reset, the GPU removed) before the run ended. The game was told through <see cref="GameInstance.DeviceLost"/> and had the chance to save; see <c>docs/device-loss.md</c>.</summary>
    public const int DeviceLost = 6;
}

/// <summary>The command line of a game: <c>--name value</c>, <c>--name=value</c> and bare <c>--flag</c>.</summary>
public sealed class GameArgs
{
    private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

    /// <summary>Parses arguments. Anything not starting with <c>--</c> and not the value of an option is a positional argument.</summary>
    /// <param name="args">The raw arguments.</param>
    public GameArgs(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(a);
                continue;
            }

            var eq = a.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                _values[a[2..eq]] = a[(eq + 1)..];
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                _values[a[2..]] = args[++i];
            }
            else
            {
                _values[a[2..]] = null;
            }
        }

        Positional = positional;
    }

    /// <summary>A command line with nothing on it.</summary>
    public static GameArgs Empty { get; } = new([]);

    /// <summary>Arguments that are not options.</summary>
    public IReadOnlyList<string> Positional { get; }

    /// <summary>The option names given.</summary>
    public IEnumerable<string> Names => _values.Keys;

    /// <summary>Whether the option was given, with or without a value.</summary>
    /// <param name="name">The option name without the leading dashes.</param>
    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>The option's value, or null if absent or bare.</summary>
    /// <param name="name">The option name without the leading dashes.</param>
    public string? Get(string name) => _values.GetValueOrDefault(name);

    /// <summary>The option as a non-negative integer, or <paramref name="fallback"/> when absent.</summary>
    /// <exception cref="FormatException">The value is not an integer.</exception>
    public long GetInt(string name, long fallback)
    {
        var v = Get(name);
        if (v is null)
        {
            return fallback;
        }

        return long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0
            ? n
            : throw new FormatException($"--{name} needs a whole number, got '{v}'.");
    }
}

/// <summary>
/// The hook through which development builds add their tools (live control, scenarios, capture, replay). Release builds never set
/// <see cref="GameApp.DevTools"/>, so none of that code is part of them.
/// </summary>
public interface IDevTools
{
    /// <summary>Runs a development command line against a game and returns the exit code.</summary>
    int Run(GameInstance game, GameArgs args, TextWriter output);

    /// <summary>Called for every game started without development options, so tools such as the on-screen overlay work in an ordinary run.</summary>
    /// <param name="game">The game about to run.</param>
    void Attach(GameInstance game)
    {
    }
}

/// <summary>A look at a platform event before the game handles it.</summary>
/// <param name="e">The event.</param>
/// <returns>True to consume the event.</returns>
public delegate bool PlatformEventFilter(in PlatformEvent e);

/// <summary>The entry point of a game: parse the command line, create the instance, run it.</summary>
/// <example>
/// <code>
/// internal static class Program
/// {
///     // The exit code is one of <see cref="ExitCodes"/>; return it so scripts and CI see failures.
///     internal static int Main(string[] args) =&gt; GameApp.Run(new MyGame(), args);
/// }
/// </code>
/// </example>
public static class GameApp
{
    private static readonly string[] BaseOptions = ["headless", "frames", "size", "scale", "seed", "json", "gpu", "backend", "display", "present", "connect", "scope", "also-scopes", "name", "net", "realtime", "until-tick", "no-present", "persist-data", "data", "server-key", "identity", "insecure", "game-id", "server-id"];

    /// <summary>
    /// Set by development builds before <see cref="Run(GameDefinition, string[])"/> so the extra options work. A release build leaves it
    /// null, and those options then fail with <see cref="ExitCodes.NoDevTools"/>.
    /// </summary>
    public static Func<IDevTools>? DevTools { get; set; }

    /// <summary>
    /// True keeps the window, graphics device and swapchain of a windowed run alive after <see cref="Run(GameDefinition, string[])"/> returns, so a later
    /// call in the same process starts drawing at once; they close when the process exits or at <see cref="GameHost.Release"/>. Set it to false before the first run
    /// to give every run a window of its own that closes with it. The default is true on every desktop OS. On macOS the runs are on the main thread, as AppKit requires of any window, and a game may call
    /// <see cref="GameHost.Release"/> there before <c>Main</c> returns to close the window early (the process-exit handler leaves macOS windows to the system). Headless runs and phones are not affected. See <c>docs/interfaces/host-lifetime.md</c>.
    /// </summary>
    public static bool ReuseWindow
    {
        get => _reuseWindow ?? true;
        set => _reuseWindow = value;
    }

    private static bool? _reuseWindow;

    /// <summary>
    /// How long a run that ended in a lost graphics device may take to finish before <see cref="Run(GameDefinition, string[])"/> ends the process itself with
    /// <see cref="ExitCodes.DeviceLost"/> (default 5 seconds). A driver whose device was lost can block the thread that closes the window or device, and the
    /// process would otherwise stay alive; after a bounded flush of what the run printed, the operating system's exit call ends it. The clock starts when the
    /// run ends in a loss, or at once when the game has no <see cref="GameInstance.DeviceLost"/> handler. <see cref="Timeout.InfiniteTimeSpan"/> turns it off
    /// (a test host that must survive the call, or a program that starts another run in the same process). See <c>docs/device-loss.md</c>.
    /// </summary>
    public static TimeSpan DeviceLossExitGrace { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs a game. Options: <c>--headless</c>, <c>--frames N</c> (stop after N frames), <c>--size 1280x720</c>, <c>--scale 1.5</c>
    /// (headless UI scale), <c>--seed N</c>, <c>--gpu auto|off|required</c>, <c>--backend wayland|x11|cocoa</c> and <c>--display NAME</c> (which window system and display
    /// a windowed run opens on; the environment decides without them), <c>--present vsync|lowlatency|immediate</c>, <c>--json</c> (print one result object),
    /// <c>--connect udp://host:port|ws://host:port</c> (play on a server: the world is a replica of its scope), with <c>--scope N</c>, <c>--name N</c> and
    /// <c>--net latency=100,loss=0.02</c> (network conditions on this client's traffic). <c>--realtime</c> makes a headless run follow the clock instead of
    /// running its frames as fast as it can, and <c>--until-tick N</c> (a connected client; implies <c>--realtime</c>) stops once the replica reaches tick N or the
    /// connection closes; a release build has no live control, so this is how a connected client is run and checked. <c>--data FOLDER</c> keeps
    /// saves and settings in that folder, and <c>--persist-data</c> keeps them in the platform's persistent store even when headless.
    /// </summary>
    /// <param name="game">The game to run.</param>
    /// <param name="args">The command line, normally the <c>args</c> of <c>Main</c>.</param>
    /// <returns>An exit code from <see cref="ExitCodes"/>: 0 when the run completed.</returns>
    public static int Run(GameDefinition game, string[] args)
    {
        // A Windows release has no console window of its own; print to the terminal it was started from, when there is one.
        _ = OneGame.Platform.ParentConsole.Attach();
        return Run(game, args, Console.Out, Console.Error);
    }

    /// <summary>Runs a game with explicit output streams, so a test or tool can capture what a command line run would print.</summary>
    /// <param name="game">The game to run.</param>
    /// <param name="args">The command line; see <see cref="Run(GameDefinition, string[])"/> for the options.</param>
    /// <param name="output">Receives results (and the <c>--json</c> object).</param>
    /// <param name="error">Receives diagnostics.</param>
    /// <returns>An exit code from <see cref="ExitCodes"/>.</returns>
    public static int Run(GameDefinition game, string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(args);
        var json = Array.IndexOf(args, "--json") >= 0;
        GameArgs parsed;
        GameOptions options;
        try
        {
            parsed = new GameArgs(args);
            options = ParseOptions(parsed);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return Fail(json, output, error, ExitCodes.Usage, "bad_args", ex.Message);
        }

        // Options the game declared are its own: they work in every build and never reach the development tools. Everything else that is
        // not an engine option is a development option, so a misspelt one is still refused rather than ignored.
        var declared = game.OptionNames;
        foreach (var name in declared)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith('-') || name.Contains('=', StringComparison.Ordinal) || name.Any(char.IsWhiteSpace))
            {
                return Fail(json, output, error, ExitCodes.Usage, "bad_game_option", $"GameDefinition.OptionNames has '{name}'. Give names without dashes, spaces or '=', for example \"level\".");
            }
        }

        options = options with { Args = parsed };
        var extra = parsed.Names.Where(n => Array.IndexOf(BaseOptions, n) < 0 && !declared.Contains(n)).ToArray();
        if (extra.Length > 0 && DevTools is null)
        {
            var own = declared.Count == 0 ? "" : $" This game's own options are {string.Join(", ", declared.Select(n => "--" + n))}.";
            return Fail(json, output, error, ExitCodes.NoDevTools, "no_dev_tools",
                $"{string.Join(", ", extra.Select(n => "--" + n))}: this build has no development tools, and the game does not declare the option (GameDefinition.OptionNames). Build the Debug configuration (or set OneGameDev=true).{own}");
        }

        if (OperatingSystem.IsBrowser())
        {
            // A browser cannot block: the page creates the GPU device asynchronously and drives the frames, so Main returns at once.
            BrowserHost.Start(game, options, parsed, extra.Length > 0 ? DevTools : null, output);
            return ExitCodes.Ok;
        }

        if (ReuseWindow && !options.Headless && !OneGame.Platform.RunningOn.Android && !OperatingSystem.IsIOS())
        {
            options = options with { Host = GameHost.Shared };
        }

        try
        {
            using var instance = GameInstance.Create(game, options);
            instance.LossExit = () => DeviceLossExit.Arm(output, error, DeviceLossExitGrace);
            if (extra.Length > 0)
            {
                var devCode = DevTools!().Run(instance, parsed, output);
                if (instance.DeviceLoss is not null)
                {
                    // Development runs meet the same drivers: a lost device ends the process the same bounded way.
                    DeviceLossExit.Arm(output, error, DeviceLossExitGrace);
                }

                return devCode;
            }

            DevTools?.Invoke().Attach(instance);
            var frames = parsed.GetInt("frames", 0);
            var untilTick = parsed.GetInt("until-tick", 0);
            if (untilTick > 0 && options.Connect is null)
            {
                return Fail(json, output, error, ExitCodes.Usage, "bad_args", "--until-tick only applies with --connect <address>.");
            }

            if (options.Headless && (parsed.Has("realtime") || untilTick > 0))
            {
                var run = 0L;
                while (!instance.QuitRequested && (frames == 0 || run++ < frames) && instance.Remote is not { IsClosed: true } && (untilTick == 0 || instance.World.Tick < untilTick))
                {
                    instance.RunRealtime(1);
                }
            }
            else if (options.Headless)
            {
                instance.Step((int)Math.Min(frames, int.MaxValue));
            }
            else
            {
                instance.RunRealtime(frames);
            }

            if (instance.DeviceLoss is { } loss)
            {
                // The teardown that follows is what a lost driver can wedge: the exit is armed before it starts.
                DeviceLossExit.Arm(output, error, DeviceLossExitGrace);
                // The game had its chance to save in its DeviceLost handler; the run ends with its own code so scripts can tell it from a crash.
                return Fail(json, output, error, ExitCodes.DeviceLost, "device_lost", loss.Message + (instance.DeviceLossUnhandled ? " The game has no DeviceLost handler, so it closed." : ""));
            }

            WriteSummary(instance, json, output);
            return ExitCodes.Ok;
        }
        catch (Exception ex) when (ex is Platform.PlatformException or GpuException or IOException or InvalidOperationException)
        {
            return Fail(json, output, error, ExitCodes.RuntimeError, "runtime_error", ex.Message);
        }
    }

    // --server-key takes public keys or .pub files (comma separated, preferred first). --identity names this player's key file: used if it
    // exists, made and saved if not, so the same file is the same player on every run. Without --server-key the connection fails with a
    // typed error that says how to get one; --insecure is the explicit opt-out for tests and local tools.
    private static NetSecurity? ParseSecurity(GameArgs a)
    {
        if (a.Has("insecure"))
        {
            // A command line can reach a shipped game from outside (a launch link, a shortcut), so dropping encryption is for development runs only,
            // the same rule a server follows.
            if (Environment.GetEnvironmentVariable("ONEGAME_DEV") != "1")
            {
                throw new FormatException("--insecure turns off encryption and authentication and is only for development runs (set ONEGAME_DEV=1, which 'onegame run' does). Pin the server's key with --server-key <public key or .pub file> instead.");
            }

            return NetSecurity.Insecure;
        }

        var trusted = new List<PeerKey>();
        if (a.Get("server-key") is { } list)
        {
            foreach (var item in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                trusted.Add(ReadPublicKey(item));
            }
        }

        NetKeyPair? identity = null;
        if (a.Get("identity") is { } file)
        {
            try
            {
                if (File.Exists(file))
                {
                    identity = NetKeyPair.Load(file);
                }
                else
                {
                    identity = NetKeyPair.Generate();
                    identity.Save(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyFormatException)
            {
                throw new FormatException($"--identity '{file}': {ex.Message}");
            }
        }

        return NetSecurity.ForClient(trusted, a.Get("game-id") ?? "", identity, a.Get("server-id"));
    }

    private static PeerKey ReadPublicKey(string text)
    {
        if (PeerKey.TryParse(text, out var key))
        {
            return key;
        }

        try
        {
            // A .pub file holds the key on one line; a .key file also holds the private half, and its public line is used.
            foreach (var line in File.ReadAllLines(text))
            {
                var t = line.Trim();
                if (t.StartsWith("public:", StringComparison.Ordinal))
                {
                    t = t[7..].Trim();
                }

                if (t.Length > 0 && t[0] != '#' && !t.StartsWith("private:", StringComparison.Ordinal))
                {
                    return PeerKey.Parse(t);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyFormatException)
        {
            throw new FormatException($"--server-key '{text}' is neither a public key (43 characters) nor a readable key file: {ex.Message}");
        }

        throw new FormatException($"--server-key '{text}' holds no public key.");
    }

    private static GameOptions ParseOptions(GameArgs a)
    {
        var o = new GameOptions { Headless = a.Has("headless") };
        if (a.Get("size") is { } size)
        {
            var (w, h) = Resolution.Parse(size);
            o = o with { Width = w, Height = h };
        }

        if (a.Get("scale") is { } scale)
        {
            o = o with { Scale = float.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : throw new FormatException($"--scale needs a positive number, got '{scale}'.") };
        }

        if (a.Has("seed"))
        {
            o = o with { Seed = (ulong)a.GetInt("seed", 0) };
        }

        if (a.Get("backend") is { } backend)
        {
            o = o with
            {
                Backend = backend switch
                {
                    "wayland" => PlatformBackendKind.Wayland,
                    "x11" => PlatformBackendKind.X11,
                    "cocoa" => PlatformBackendKind.Cocoa,
                    var other => throw new FormatException($"--backend is wayland, x11 or cocoa, got '{other}'."),
                },
            };
        }

        if (a.Has("no-present"))
        {
            o = o with { PresentFrames = false };
        }

        if (a.Has("persist-data"))
        {
            o = o with { PersistData = true };
        }

        if (a.Get("data") is { Length: > 0 } dataDirectory)
        {
            o = o with { DataDirectory = dataDirectory };
        }

        if (a.Get("display") is { } display)
        {
            o = o with { DisplayName = display };
        }

        if (a.Get("present") is { } present)
        {
            o = o with
            {
                PresentMode = present switch
                {
                    "vsync" => PresentMode.Vsync,
                    "lowlatency" => PresentMode.LowLatency,
                    "immediate" => PresentMode.Immediate,
                    var other => throw new FormatException($"--present is vsync, lowlatency or immediate, got '{other}'."),
                },
            };
        }

        if (a.Get("connect") is { } address)
        {
            o = o with
            {
                Connect = new ConnectOptions
                {
                    Address = address,
                    Scope = (uint)a.GetInt("scope", 1),
                    AlsoScopes = a.Get("also-scopes") is { } also ? [.. also.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => uint.Parse(t, CultureInfo.InvariantCulture))] : [],
                    Name = a.Get("name") ?? "client",
                    Conditions = a.Get("net") is { } net ? RemoteSession.ParseConditions(net) : null,
                    Security = ParseSecurity(a),
                },
            };
        }
        else if (a.Has("scope") || a.Has("also-scopes") || a.Has("net") || a.Has("name") || a.Has("server-key") || a.Has("identity") || a.Has("insecure") || a.Has("game-id") || a.Has("server-id"))
        {
            throw new FormatException("--scope, --also-scopes, --name, --net, --server-key, --identity, --server-id, --insecure and --game-id only apply with --connect <address>.");
        }

        return a.Get("gpu") switch
        {
            null or "auto" => o,
            "off" => o with { Gpu = GpuMode.Off },
            "required" => o with { Gpu = GpuMode.Required },
            var other => throw new FormatException($"--gpu is auto, off or required, got '{other}'."),
        };
    }

    private static void WriteSummary(GameInstance g, bool json, TextWriter output)
    {
        var hash = g.World.ComputeHash().ToString("x16", CultureInfo.InvariantCulture);
        if (!json)
        {
            output.WriteLine($"{g.Definition.Name}: {g.Frame} frames, tick {g.World.Tick}, hash {hash}");
            return;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);
            w.WriteString("game", g.Definition.Name);
            w.WriteBoolean("headless", g.Options.Headless);
            w.WriteNumber("frames", g.Frame);
            w.WriteNumber("tick", g.World.Tick);
            w.WriteString("hash", hash);
            if (g.Remote is { } remote)
            {
                // What a connected client shows at exit: the same fields as the live net_status, so a cluster can compare it with its server.
                var net = remote.Status();
                w.WriteString("connection", net.Connection);
                w.WriteNumber("scope", net.Scope);
                w.WriteString("replica", net.Replica);
                w.WriteString("viewHash", net.Hash);
                w.WriteNumber("localPort", net.LocalPort);
                w.WriteNumber("resyncs", net.Resyncs);
                w.WriteNumber("drift", net.Drift);
                w.WriteStartArray("followed");
                foreach (var f in net.Followed)
                {
                    w.WriteStartObject();
                    w.WriteNumber("scope", f.Scope);
                    w.WriteString("replica", f.Replica);
                    w.WriteNumber("tick", f.Tick);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            if (g.Definition.OptionNames.Any(g.Args.Has))
            {
                // The game's own options that were given, so a script can check what the game received.
                w.WriteStartObject("gameOptions");
                foreach (var name in g.Definition.OptionNames.Where(g.Args.Has))
                {
                    w.WriteString(name, g.Args.Get(name) ?? "");
                }

                w.WriteEndObject();
            }

            w.WriteNumber("width", g.Window.Width);
            w.WriteNumber("height", g.Window.Height);
            w.WriteEndObject();
        }

        output.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    /// <summary>Prints a structured error (a JSON object with <c>ok:false</c>) or a plain message, and returns the exit code.</summary>
    /// <param name="json">True to print a JSON object to <paramref name="output"/>; false to print plain text to <paramref name="error"/>.</param>
    /// <param name="output">The result stream.</param>
    /// <param name="error">The diagnostics stream.</param>
    /// <param name="exitCode">The code to return, from <see cref="ExitCodes"/>.</param>
    /// <param name="code">A short machine-readable error name.</param>
    /// <param name="message">What went wrong and what to do.</param>
    /// <returns><paramref name="exitCode"/>.</returns>
    public static int Fail(bool json, TextWriter output, TextWriter error, int exitCode, string code, string message)
    {
        if (json)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteBoolean("ok", false);
                w.WriteStartObject("error");
                w.WriteString("code", code);
                w.WriteString("message", message);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            output.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        else
        {
            error.WriteLine($"error: {message}");
        }

        return exitCode;
    }
}
