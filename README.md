# onegame

[Website](https://recursiveai.org/onegame/) · [Docs](https://recursiveai.org/onegame/docs/) · [Cookbook](https://recursiveai.org/onegame/cookbook/)

**A C# game engine with no editor: a game is plain C# and text assets that
you create, run, test, replay and export from the command line, with
client-server sync built in.** Source generators and analyzers check the
game at build time, every build is NativeAOT-ready, and the same game runs on
Windows, Linux (including the Steam Deck), macOS, Android, iOS and the web.

[![NuGet](https://img.shields.io/nuget/v/RecursiveAI.OneGame.Cli?label=onegame)](https://www.nuget.org/packages/RecursiveAI.OneGame.Cli)
[![CI](https://github.com/recursive-ai-oss/onegame/actions/workflows/ci.yml/badge.svg)](https://github.com/recursive-ai-oss/onegame/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](#getting-started)
[![License](https://img.shields.io/badge/license-MIT%20OR%20Apache--2.0-blue)](#license)

<p>
  <img alt="The lanterns sample: a networked 3D game, players collecting glowing lanterns on an island, with a leaderboard" src="https://raw.githubusercontent.com/recursive-ai-oss/onegame/main/samples/lanterns/scenarios/refs/island-720p.png" width="49%">
  <img alt="The bricks sample: a brick-breaker level with score, lives and a pause button" src="https://raw.githubusercontent.com/recursive-ai-oss/onegame/main/samples/bricks/scenarios/refs/play-level7-720p.png" width="49%">
</p>

Two of the sample games: [lanterns](samples/lanterns), a networked 3D game
across two island servers, and [bricks](samples/bricks), a brick-breaker
with levels in YAML.

## Getting started

You need the .NET SDK 10.0.403 or later. A NativeAOT export also needs the
platform's C++ linker (`clang` and `zlib1g-dev` on Linux, the Visual Studio
C++ tools on Windows).

```
dotnet tool install -g RecursiveAI.OneGame.Cli     # the onegame command
onegame new mygame
cd mygame
onegame run --headless --frames 60 --json         # build and run; drop --headless for a window
onegame test --json                                # the scenarios in scenarios/
onegame export --target linux                      # or win, osx: a NativeAOT build in ./export
```

The headless run prints one line of JSON, with a hash of the world state
that is the same on every run:

```
{"ok":true,"game":"mygame","headless":true,"frames":60,"tick":60,"hash":"90d13e44d198338e","width":1280,"height":720}
```

`onegame new` writes a ship you fly with the keyboard or a gamepad. This is
its entity: one class holds the synced state, the commands that change it,
the deterministic simulation and the view. The generator writes the change
tracking, codecs, deltas and snapshots; the analyzers turn the simulation
and view rules into compile errors.

```csharp
/// <summary>A ship. Synced state is fixed-point and changes only through commands; the view draws it from art/ship.png and never writes state.</summary>
[Entity]
public partial class Ship : Entity, IView2D
{
    [Synced] public partial Fixed X { get; private set; }
    [Synced] public partial Fixed Y { get; private set; }
    [Synced] public partial int Dx { get; private set; }
    [Synced] public partial int Dy { get; private set; }
    [Synced] public partial bool Boost { get; private set; }

    [Command]
    public void Steer(int dx, int dy, bool boost) => (Dx, Dy, Boost) = (dx, dy, boost);

    // Runs once per fixed simulation tick: deterministic code only (no floats, clocks or I/O in synced state).
    protected override void OnTick()
    {
        var speed = Boost ? Fixed.FromInt(3) : Fixed.FromRatio(3, 2);
        X += speed * Dx;
        Y += speed * Dy;
    }

    // View code reads state and never writes it. The picture is an asset: edit art/ship.png while the game runs and it changes.
    [View]
    public void Draw(Draw2D d) =>
        d.Sprite("art/ship.png", new Vector2(X.ToSingle(), Y.ToSingle()), scale: 2, tint: Boost ? Color.Rgb(0xFFD080) : Color.White);

    [View]
    public string Label() => $"x {X.ToInt()}  y {Y.ToInt()}";
}
```

[Your first game](docs/first-game.md) walks through every file it writes.

## Why onegame

- **Code and text, nothing else.** No editor, scene files or binary project
  formats: a game is C#, images, models and YAML, so it diffs, reviews and
  merges like any other code. Assets and C# reload while the game runs
  ([hot reload](docs/hot-reload.md)).
- **Drivable from a terminal.** The `onegame` command, a C# test API and a
  live-control protocol (MCP) build, run, inspect, capture and replay a
  game, with JSON output, so a script, CI or an AI coding assistant can play
  it and check what happened ([driving a game](docs/driving-a-game.md)).
- **Multiplayer in the engine.** Clients and servers run the same stack, so
  state syncs between processes with prediction, authority transfer and
  drift detection; dedicated servers load plugins.
- **A whole engine.** 2D sprites and text, physically based 3D with glTF and
  skeletal animation, physics, navigation, particles, tweens, screens in HTML
  and CSS, audio, saves, Steam and in-app purchases. Optional parts are added
  with `dotnet add package`, for example `RecursiveAI.OneGame.Physics`.
- **Ships everywhere from one command.** NativeAOT builds for Windows, Linux
  and macOS, and Android, iOS, web (WebGPU) and dedicated-server exports
  ([exporting](docs/exporting.md)).

## Where to go

- **Learning it:** [your first game](docs/first-game.md), then
  [2D](docs/2d.md), [input](docs/input.md), [assets](docs/assets.md),
  [screens and UI](docs/ui-guide.md), [pages in HTML and CSS](docs/pages.md),
  [3D animation](docs/animation.md), [physics](docs/physics.md),
  [navigation](docs/navigation.md), [tweens](docs/tweens.md),
  [particles](docs/particles.md), [saves](docs/saves.md),
  [graphics device loss](docs/device-loss.md).
- **Testing and shipping:** [driving a game](docs/driving-a-game.md)
  (scenarios, replays, captures, live control),
  [exporting](docs/exporting.md), [checking on real devices](docs/devices.md).
- **Code to copy:** [examples](examples/README.md), one feature each in a few
  dozen lines with scenarios CI runs, and the sample games in
  [samples/](samples).
- **API reference:** [docs/api](docs/api/index.md), generated from the
  built packages.
- **Upgrading from 1.x:** [migrating to 2.0](docs/migrating-to-2.0.md).
- **Working on the engine:** [building and layout](docs/building.md).
- **What changed:** [CHANGELOG.md](CHANGELOG.md).

## License

Licensed under either of [MIT](LICENSE-MIT) or [Apache-2.0](LICENSE-APACHE)
at your option.

Copyright (c) Recursive AI, LLC.
