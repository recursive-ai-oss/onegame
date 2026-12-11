# onegame

**A C# game engine with no editor: a game is plain C# and text assets that you create, run, test, replay and export from the command line, with client-server sync built in.** Source generators and analyzers check the game at build time, every build is NativeAOT-ready, and the same game runs on Windows, Linux (including the Steam Deck), macOS, Android, iOS and the web.

![The lanterns sample: a networked 3D game, players collecting glowing lanterns on an island](https://raw.githubusercontent.com/recursive-ai-oss/onegame/main/samples/lanterns/scenarios/refs/island-720p.png)

The engine ships as several packages. A game gets them through `onegame new`, which writes a project on the `RecursiveAI.OneGame.Sdk` MSBuild SDK at the same version as the tool; optional parts such as physics are added with `dotnet add package`.

```
dotnet tool install -g RecursiveAI.OneGame.Cli     # the onegame command
onegame new mygame
cd mygame
onegame run --headless --frames 60 --json         # build and run; drop --headless for a window
onegame test --json                                # the scenarios in scenarios/
onegame export --target linux                      # or win, osx: a NativeAOT build in ./export
```

`onegame new` writes a ship you fly with the keyboard or a gamepad; one class holds its synced state, its commands, its deterministic simulation and its view:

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

Guides, samples, examples and the API reference: <https://github.com/recursive-ai-oss/onegame>.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
