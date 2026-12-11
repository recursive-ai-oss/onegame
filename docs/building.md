# Working on the engine

Requires the .NET SDK pinned in `global.json`.

```
dotnet build OneGame.slnx
dotnet test --solution OneGame.slnx
```

Build output goes to `artifacts/` at the repository root; set `ONEGAME_ARTIFACTS` to put it elsewhere. Shaders are compiled during the build by `RecursiveAI.OneShader.Build`, and audio decoding and mixing come from `RecursiveAI.OneAudio`; both restore from nuget.org. Native AOT publishing on Linux needs `clang` and `zlib1g-dev`.

To create games against a checkout instead of the packages: `dotnet run --project src/OneGame.Cli -- new mygame --dir ../mygame --engine .` (or set `ONEGAME_ROOT` to the checkout). Such a game references the engine's projects instead of packages.

## Layout

- `src/`: the engine, one project per area, the `OneGame.Generators` analyzers and source generators, and the `onegame` command in `OneGame.Cli`.
- `tests/`: one test project per area, plus `OneGame.AotSmoke`, a native-AOT app that touches every runtime assembly.
- `samples/`: the sample games.
- `examples/`: small one-feature examples.
- `build/`: the MSBuild targets games import.
- `tools/`: CI and device scripts, and `OneGame.ApiDocs`, which writes `docs/api/`.
- `docs/`: documentation; `docs/api/` is the generated API reference; `docs/interfaces/` holds the contracts between engine areas, for people working on the engine itself.

## Build rules

- Only code from the one\* family ships: projects under `src/` and `samples/` may reference the one\* libraries and nothing else, and the build fails otherwise (`build/PackageGuard.targets`). Test and tool projects may use any package.
- Warnings are errors, nullable is on, builds are deterministic, and every shipping project is checked by the AOT and trim analyzers.
