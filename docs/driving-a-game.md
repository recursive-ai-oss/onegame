# Driving a game

onegame has no editor. You build a game, run it, look at it, poke it and replay it through one set of operations that comes in three forms: the `onegame` command line, a C# test API, and a live connection (MCP) to a running Debug build. This page shows each, in the order you usually need them. The operation list and JSON shapes are in `docs/interfaces/control.md`.

## 1. Make and run a game

Install the command once with `dotnet tool install -g RecursiveAI.OneGame.Cli`; a game it creates builds from nuget.org (`Sdk="RecursiveAI.OneGame.Sdk/<version>"` in its project file). Inside an engine checkout, `onegame new shop --engine <checkout>` makes a game that builds against the checkout's projects instead.

```
onegame new shop            # shop/: shop.csproj, Program.cs, Game.cs, scenarios/, README.md
cd shop
onegame build --json        # {"ok":true,"errors":0,"warnings":0,...}
onegame run --headless --frames 60 --json
#  {"ok":true,"game":"shop","frames":60,"tick":60,"hash":"...","width":1280,"height":720}
```

A game is a `GameDefinition` (entities, `Setup`, screens, fixtures) plus entity classes: synced state as partial properties, commands as methods, simulation in `OnTick`, views as `[View]` members. The scaffold shows all of it in 40 lines. Warnings are errors; a sim or view rule you break is a compile error with an `OG....` id and a message that says the fix.

Fonts: put `.ttf`/`.otf` files in a `fonts/` folder next to the game (or override `DefineFonts`). With fonts the 2D renderer draws the UI through the GPU, using the shaders the engine compiles during its own build; without fonts a plain preview is drawn, enough to check layout. SVG art goes in `DefineArt`.

## 2. Scenarios: tests as text

`scenarios/*.yaml`, one file per case:

```yaml
name: click-button
window: 320x200            # optional; also fixture, snapshot, seed
steps:
  - click: add             # an element id; or {selector: "Button"} or {x: 10, y: 20}; at a position also button: left|right|middle
  - pointer: { action: down, x: 20, y: 30 }   # mouse down, move, up or click at window coordinates; button: left (default), right or middle
  - pointer: { action: move, x: 90, y: 30 }   # a drag is down, any number of moves, up
  - pointer: { action: up, x: 90, y: 30 }
  - step: 1                # frames
  - command: { entity: Counter, name: Increment, args: [5] }
  - set: { entity: Counter, property: Count, value: 40 }
  - set: { table: lanes, row: 2, property: Heat, value: 7 }   # one cell of a [HotData] table
  - press: Tab             # keys, also: type: "text", nav: next, wheel, screen, fixture, snapshot, reset: 77, ui-scale: 1.5, invoke
  - steam-input: { connect: 3 }          # the stand-in Steam Input controller (ONEGAME_STEAM_INPUT=fake): connect, disconnect, press, release, analog + x/y; runs 2 frames
  - steam-input: { press: map_select }
  - action: jump           # an input action by name, as the keyboard would: also {name: move, x: 1, y: 0}, {name: move, state: down|up}
  - pad: { button: south } # the harness's virtual gamepad; also {axis: leftx, value: 1}; press: {key: d, state: down|up} holds a key
  - assets: { reload: art/ship.png }   # check files now / reload one / apply-data (staged YAML); expect with asset: {path, state, version}
  - overlay: on            # show the debug panel in later captures: on, off or toggle (see Debug overlay below)
  - nav: start             # a controller button: up down left right next previous activate cancel, or any button by name (start, back, west, north, x, y, left_stick...)
expect:
  - state: { entity: Counter, property: Count, equals: 3 }
  - state: { entity: Ship, property: Fitted.count, equals: 2 }   # a SyncList: count, [index], or the whole list as JSON
  - state: { table: lanes, row: 2, property: Heat, equals: 7 }
  - ui: { id: count, text: "Count: 3" }       # or selector + count/contains/visible/enabled/focused/pressed
  - steam-input: { set: Map, controllers: 1, down: map_select, keyboard: false }   # active action set, pads, held actions, on-screen keyboard (docs/interfaces/steam.md)
  - particles: { emitter: sparks, min: 50, max: 100 }  # live particles in the frame just drawn (an emitter's name, or all); count, min, max; see docs/particles.md
  - sound: { name: coin, count: 1, frames: 5 }  # the game played the clip loaded as "coin" (or coin.ogg) once in the last 5 frames; also min, max; no bounds = at least once; `offset: 0.5` and `offset-fraction: 0.25` count only plays started that far into the clip (see `PlayOptions.StartOffsetSeconds`)
  - haptic: { kind: tick, count: 1, frames: 5 }  # Haptics.Tick() was requested once in the last 5 frames (kind optional; also min, max); recorded on desktop too
  - action: { name: move, held: true, x: 1 }   # an action's current state (also pressed, released, y)
  - asset: { path: art/ship.png, state: ready, version: 1 }
  - tick: 3
  - capture: { reference: refs/main.png, size: 320x200, tolerance: 2, max-diff: 0.001 }
```

**Visibility.** `ui: {id: child, visible: true}` means the element and every ancestor are shown: all visible flags/bindings are true, with no `display: none` or `visibility: hidden`. A hidden panel makes its children report hidden too, even if a child explicitly sets `visibility: visible`. This is also the `hidden` state returned by `ui_query` and `ui_tree`. It does not test opacity, clipping, occlusion or whether the box is on screen.

**Scenario isolation.** `onegame test` keeps the game and its graphics resources alive between scenarios. It resets the world, but cannot infer defaults for fields outside it. Override `GameDefinition.OnScenarioStarting(GameInstance game)` to reset view-side settings, selections, animation clocks and services to their starting values. The runner calls it once before each scenario's seed, fixture, snapshot, screen and steps, then rebuilds the current screen so its builder sees those defaults. This hook runs in `onegame test`, browser scenarios and `TestCluster.Run` (which keeps the caller's world rather than resetting it). An in-scenario `reset:` still resets only the world and does not call the hook. The default hook does nothing; games with view-side state must supply it. For example:

```csharp
public override void OnScenarioStarting(GameInstance game)
{
    selectedItem = null;
    animationSeconds = 0;
    showHints = true;
}
```

**Events.** `event:` counts the one-shot sim events the game emitted since the scenario began, by type name and optionally by payload fields: `event: { name: WallDone, count: 2, where: { Cell: 12 } }` (`count`, `min` or `max`; at least one when none is given). The `sim_events` operation lists them live. See [events.md](events.md).

**Sounds.** A scenario can assert what the game played without a sound device: `sound:` counts the sounds the game asked the audio service for since the scenario began (earlier ones don't count), matched by the name the clip was loaded under (`audio.LoadSound(stream, "coin")`; a file extension in that name is optional in the scenario). `frames: N` counts only those requested in the last N frames. Every scenario result carries the whole event log as `sounds` (sequence, frame, sound, bus, volume, loop, music, started, and `startOffsetSeconds`/`startOffsetFraction` when non-zero), and the `audio_events` operation reads it live. Name clips when loading them: the default name is `sound`.

**Input and assets.** `action:` and `pad:` drive the game's input actions and a virtual gamepad ([input.md](input.md)); the live operations `actions` (list or drive actions) and `input_pad` do the same over live control. Changes show after the next `step:`. `assets:` and `asset:` check and reload loaded files, and the `assets` operation lists them with their version and state. A 2D game's drawing is visible through `draw_view` (sprites and text drawn last frame, the camera, screen to world conversion). Hot reload works in a running Debug game: save the picture and the next `capture_frame` shows it ([assets.md](assets.md)).

`onegame test --json` runs them all (and the project's C# tests; `--no-unit` skips those). A failing expectation reports `expected` and `actual` with the line. Unknown keys are errors with a line number. Run one with `onegame test --scenario scenarios/x.yaml`. `onegame test --update-references` creates missing capture references and rewrites changed ones; look at them before committing. With `--json`, the result has `references: {created: [...], updated: [...]}` (absolute paths) and each such expectation carries `referenceAction`.

**Addressing state.** `entity:` is a numeric id, a type name (the first of that type) or `Type#n` (the nth, from 1). `property:` is a path into that entity's JSON: a name (`Gold`), an index into a list (`Fitted[0]`), more names after it (`Fitted[0].Kind`), and on a list `count` for its length. A bare list name reads the whole list as JSON text. A hot table is addressed by its name (`[HotData(Name = "lanes")]`, default the struct's name) with `table:` instead of `entity:`; `row:` (from 0) picks a row and `property:` is then a column (without `row:`, a path into the whole table such as `[2].Heat` or `count`). `set:` writes one scalar (number, bool, string, `Fixed` like `12.5`, enum by number) of an entity property or of a table cell; lists and nested values cannot be set. `set:` changes state outside commands, so a running recording ends its segment and continues from the edited state, and replay reproduces the hashes.

From C#:

```csharp
using var cluster = TestCluster.Start(new ShopGame(), new TestOptions { Width = 320, Height = 200 });
cluster.Client.Click("buy").Step(2);
Assert.Equal("2", cluster.Client.Get("Shop", "Stock"));
Determinism.RunTwice(() => new ShopGame(), drive, 120).ThrowIfDifferent();
Determinism.SnapshotRestore(() => new ShopGame(), drive, 120, splitFrame: 50).ThrowIfDifferent();
Determinism.Replay(() => new ShopGame(), drive, 120).ThrowIfDifferent();
```

## 3. Look at it

```
onegame capture --out shots/main.png --size 1080p --scale 2 --after 30 --json
onegame capture --sequence shots/run --count 60 --every 2        # frame-0000.png ... + manifest.json
onegame lint-theme --json                                    # WCAG AA contrast of the UI theme; exit 1 and the failing token pairs when one fails
```

Sizes: `360p 720p 1080p 1440p 4k deck phone tablet` or `WxH`. Open the PNG and look at it: a hash that matches proves repeatability, not that the picture is right. The JSON says which renderer made it (`cpu` or the GPU's name). `ONEGPU_VALIDATION=1` turns on the Vulkan validation layer.

## 4. Record and replay

```
onegame run --headless -- --scenario scenarios/click-button.yaml --record run.ogrp --artifacts .
onegame replay run.ogrp --json      # {"ok":true,"identical":true,"ticks":2,"commands":2,"finalHash":"..."}
```

A replay that diverges exits 1 and names the first tick and the hashes. Recordings start from a snapshot, so a bug found in a live session can be replayed after the fix. A recording is a session: one segment per world the run used. A game that starts a new campaign (`Game.Reset(seed)`), a scenario `reset:`, `fixture:` or `snapshot:`, and a `set:` or `state_patch` (a change outside commands) each end a segment and start the next from the new state, seed included, so replay reproduces the run exactly; the replay summary reports `segments`, and a divergence names the `segment`. In code: `game.StartSessionRecording()`, `RecordingFile.Save(session, path)`, `game.Replay(session)`. A single-segment session is the plain recording file older tools read. A `set:` while commands are queued and a recording runs is rejected (step first). The scenario's own start state counts, so a scenario `fixture:`/`seed:`/`snapshot:` is recorded too. A replay of a recording with no ticks and no commands exits 1 (`identical:false`) because nothing was compared; `--record` itself fails with `record_empty` when a scenario ran ticks but the recording holds none.

Ids may contain `/` (the kit makes ids like `qty/track`) and, in a selector, any other character escaped with a backslash (`#a\.b`). A selector that does not parse is a failed step or expectation with its line and reason (`bad_args: Bad selector ...`), never a crash.

## 5. Drive a running game (MCP)

Debug builds listen on a local socket: `onegame run -- --live` (add `--realtime` to let it run on its own; otherwise it waits for `step`). Point an MCP client at the stdio bridge:

```json
{ "mcpServers": { "shop": { "command": "onegame", "args": ["mcp", "--project", "."] } } }
```

`--project` starts the game and bridges to it; `--socket <path>` attaches to a given one; with neither, the bridge attaches to the only live game. Tools: the game lists every one it offers, with a description and a JSON schema each, through MCP `tools/list` (the engine's own plus whatever the game adds), so ask it rather than relying on a list here. The core ones are described in [docs/interfaces/control.md](interfaces/control.md); the everyday ones are `info`, `state_query`, `state_patch`, `command_send`, `input_key`, `ui_tree`, `ui_click`, `step`, `snapshot_save`, `snapshot_load` and `capture_frame`. A typical session: `info` → `state_query` → `ui_click` → `step 10` → `ui_tree` → `capture_frame`. Errors come back as `{"error":{"code","message"}}` with a stable code. Release builds contain none of this.

## 6. Run it in a window

`onegame run` without `--headless` opens a real window on Wayland or X11, or Cocoa on a Mac (`--backend wayland|x11|cocoa`, `--display NAME`, `--present vsync|lowlatency|immediate`). Add `--live` to drive it exactly like a headless one while it presents:

```
onegame run -- --live /tmp/shop.sock --realtime --backend x11 --display :88
onegame mcp --socket /tmp/shop.sock     # then: info, ui_click, input_text, clipboard_set, capture_frame {"presented":true}
```

`window` reads and sets the window's placement: with no arguments it returns `x`, `y`, `width`, `height` (the normal rectangle in screen pixels; `x` and `y` are absent on Wayland, where the compositor places windows), `state` (`normal`, `maximized`, `fullscreen`), the current `clientWidth`/`clientHeight`, `canPlace`, `workAreas`, and `text`, the placement as a settings string. Any of `x`, `y`, `width`, `height`, `state` changes just those fields; `text` applies a whole placement, so `{"text":"100,80,1280x720,maximized"}` restores what an earlier read returned. A position no screen would show is moved onto one. Headless runs keep the value in memory.

`capture_frame` renders offscreen at any size; with `"presented": true` it returns the frame the window actually shows. `input_*` operations go through the same queue as the keyboard and mouse, so a text field cannot tell them apart; `input_composition` plays an input method's pre-edit text and `clipboard_get`/`clipboard_set` read and write the system clipboard (paste with `input_key` `v` + `Control`). With no display (a CI machine) run headless, or start `Xvfb :88 -noreset` for a window.

`environment` tunes a 3D scene live: `{"fog":true,"fogColor":[0.45,0.55,0.7],"fogStart":10,"fogEnd":90,"fogMaxDensity":0.9}` turns distance fog on, `fogMode` (`linear`, `exp`, `exp2`, `height`) with `fogDensity`, `fogHeightBase` and `fogHeightFalloff` picks another fog curve, `{"blend":0.5}` moves the scene halfway from its first environment map to its second (`Environment.NextMap`), and `intensity` and `yaw` scale and turn the environment light. It returns the values in force. A game that sets the same fields from its own code each frame overrides what you send, so tune with the game's own setting held still; then `capture_frame` to look.

### Shader hot reload

In a development build, a game that registered its material shaders (`docs/interfaces/render2d.md`) picks up edits to the `.hlsl` file while it runs; no restart, and the tick and frame counts carry on. `capture_frame` and `shaders` check the files first, so edit, then capture, and the frame shows the change. The `shaders` result lists each shader with `state`:

```
{"shaders":[{"name":"glow","path":"Shaders/Glow.hlsl","state":"ok","reloads":2}],"changed":["glow"]}
{"shaders":[{"name":"glow","state":"incompatible","message":"The shader's interface changed, so it cannot replace the running one: Params.P changed array length from 2 to 3. Rebuild the project to use it."}]}
{"shaders":[{"name":"glow","state":"compile_error","problems":[{"file":"Shaders/Glow.hlsl","line":21,"column":48,"code":"OSH0200","message":"Expected ';' ..."}]}]}
```

On `incompatible` or `compile_error` the previous shader keeps drawing; fix the file and the next check recovers. A changed cbuffer layout, vertex input or binding needs a rebuild. Exports and Release builds have none of this.

### Debug overlay

A development build of a windowed game has an on-screen panel in the top-right corner. Press **F3**, or hold **Back and Start** on a gamepad, to show or hide it. It lists the frame interval (current, min, avg, max over the last 60 frames, with a small bar chart), the CPU time of the frame split into simulation and drawing (with a second bar chart: blue is simulation), the GPU time of the longest passes where the backend has timestamps (Vulkan; Metal and WebGPU show `gpu n/a`), the tick and entity count, the network round trip, bytes in and out per second and drift when the game is connected with `--connect`, and the audio device's backend, underruns, peak and frames written and played. The panel is drawn over the finished frame and reads only what the `info`, `net_status` and `audio` operations already report, so it changes no state and the hash is the same with it on or off.

```
ONEGAME_OVERLAY=on ./Shop                              # shown from the first frame
ONEGAME_OVERLAY_KEY=Backquote ./Shop                   # another key; "none" turns the key off
ONEGAME_OVERLAY_CHORD=LeftShoulder+RightShoulder ./Shop    # another pad chord; "none" turns it off
```

A toggle is swallowed, so the game never sees F3. From a scenario or MCP: `overlay: on|off|toggle`, or the `overlay` operation (`visible`, `toggle`, `masked`, `key`, `chord`; it returns the panel's text as `lines`). Captures include the panel while it is shown. While it is shown `Draw2D.DebugVisible` is true, so a view can also draw debug geometry (the navigation example draws blocked cells and paths this way, see [navigation.md](navigation.md); the physics example draws collision shapes and contacts, see [physics.md](physics.md)). A headless run masks every figure that depends on the machine or the moment (frame times, rates, audio counters) as `--`, so a capture is the same everywhere (`masked: false` shows them; masked panels leave out the CPU and GPU lines, and the `overlay` operation's `timing` object always has the numbers). Frames are timed only while the panel is shown (`GameInstance.Timings`, a fixed ring; a hidden panel costs no timestamps and no allocation). The panel needs the default 2D stage, and its text is rebuilt four times a second (about 10 KB allocated at each rebuild, nothing between). Exports and Release builds do not contain it: the export fails with `dev_tools_present` if any program file mentions it.

## 7. Servers and clusters

A game with a dedicated server (`onegame new shop --server` adds `server/`, a small project that compiles the game's `Sim.cs`) runs as separate processes on a real network:

```
onegame export --server --project server --out ./srv     # NativeAOT linux-x64 server, same JSON report as a game export
onegame run -- --connect udp://127.0.0.1:7777 --headless --live /tmp/p1.sock --realtime   # a client on the server's world
```

A cluster file names the processes; `onegame cluster` starts, inspects and stops them, and every node has its own live socket:

```yaml
name: shop
nodes:
  - { name: arena, role: server, exe: srv/shop-server-1.0.0-linux-x64/shopServer, listen: udp+ws, scopes: [{ id: 1, seed: 7 }] }
  - { name: p1, role: client, exe: bin/shop, connect: arena, transport: udp, net: { latencyMs: 100, lossRate: 0.02 } }
  - { name: p2, role: client, exe: bin/shop, connect: arena, transport: ws }
```

```
onegame cluster up --spec cluster.yaml --json      # pids, sockets, bound ports
onegame cluster call p1 command_send '{"entity":"Counter","command":"Increment","args":["1"]}'
onegame cluster hashes --json                      # every replica against its server at the same tick; exit 1 on a mismatch or drift
onegame cluster test scenarios/two-players.yaml --spec cluster.yaml   # up, run, down
onegame cluster down
onegame mcp --cluster .onegame-cluster             # one MCP server for all nodes; every tool takes a node argument
```

In C#: `TestCluster.Launch(spec)` returns a `ProcessCluster` (`Call`, `WaitForTick`, `Hashes`, `Run(scenario)`, `Down`). A cluster scenario aims steps and expectations at nodes with `node:`; `wait`, `agree` and `drift` are its own verbs. `docs/interfaces/cluster.md` has the details.

### Keys: networking is encrypted

Every link between a client and a server (and between servers) is encrypted and authenticated. A server has a key pair; a client pins the server's **public** key and keeps its own key, which names the player. Nothing to set up while you develop:

```
onegame server run --config server/server.yaml --listen udp:7777   # makes a development key on first use and logs a warning
onegame run -- --connect udp://127.0.0.1:7777                      # pins that key and keeps a development player key
onegame cluster up --spec cluster.yaml                             # one development key per node, in the cluster's own folder
```

Development keys live in a per-user folder outside your game (`ONEGAME_KEYS` changes it) and are marked so that a real server refuses them. For a real server:

```
onegame keys --out ~/secrets --name arena --json    # {"ok":true,"privateFile":".../arena.key","publicFile":".../arena.pub","publicKey":"..."}
srv/shopServer --listen udp:7777 --key ~/secrets/arena.key --game-id shop/1
bin/shop --connect udp://host:7777 --server-key <the 43-character public key or the .pub file> --identity me.key --game-id shop/1
```

**The `.key` file is your secret.** Keep it on the server, outside the repository (`onegame keys` writes a `.gitignore` for `*.key`); `onegame export` refuses to build when a content folder holds one. Ship only the public key in a client build: `NetSecurity.ForClient([PeerKey.Parse("...")], "shop/1", identity)`. A server key can be replaced without a flag day: give the server both keys (`--key new --key old`) and clients both public keys (`--server-key new,old`). A client's key file is the player: keep it in the save folder, and expect that a copy of it is a copy of the player. Servers see a different key for the same player (derived per server), so hosts cannot link a player across servers by their key.

In code, a server reads `ClientRequest.Key` in `ServerHost.Authenticate` and maps it with a `PlayerRegistry` to a player id that survives reconnects (the Lanterns sample does this and saves the table). `NetSecurity.Insecure` and `--insecure` exist for tests and local tools; a real server refuses them unless the process says it is a development run (`ONEGAME_DEV=1`). A server with no key and no development run fails at start with a message that says what to do. A WebSocket server behind `wss://` needs a TLS certificate: that is the operator's step (a reverse proxy that terminates TLS in front of it); the web security wiring is described where the WebSocket transport is documented. If a game checks a Steam or other login ticket, bind it to the session (`INetConnection.ChannelBinding`) as `transport-security.md` section 6 says.

## 8. Ship it

```
onegame export --target linux-x64 --steam --json     # a folder and a .tar.gz under ./export, nothing else in them
onegame export --target win-x64 --json              # a folder and a .zip
onegame export --target osx --json                  # Game.app (ad-hoc signed) and a .tar.gz, on an Apple-silicon Mac
```

The JSON lists every file with its size and hash, and the warnings worth acting on. Release builds only; see `docs/exporting.md`.

## Exit codes

0 ok, 1 a check failed (scenario, replay, tests), 2 bad command line, 3 build failed, 4 could not run, 5 the option needs a Debug build.

## Reference

The API behind these commands is in the reference: [OneGame.Testing](api/OneGame.Testing/index.md) (`TestCluster`, scenarios), [OneGame.Control](api/OneGame.Control/index.md) (operations) and [OneGame.Live](api/OneGame.Live/index.md).

### Recording a clip with sound

Call `capture_sequence` through live control, for example `{"dir":"clip","count":120,"ticksPerFrame":1,"fps":60,"size":"720p"}`, or run a development build with `--sequence clip --count 120 --every 1 --artifacts <output-folder> --json`. The reply includes `wav` alongside the PNG directory and manifest, plus `mp4` when ffmpeg on PATH successfully encoded video with audio. Otherwise `mp4SkipReason` explains the skip; no external tool is needed for the PNGs or WAV. ffmpeg is optional and is not shipped with the engine.

The WAV starts at the first frame and contains exactly the captured playback span, rounded down by less than one sample if necessary. It records the game's mix, including silence, not the microphone. During capture the device is silenced and the mixer advances by exact sample counts instead of wall time, so the same initial state and sounds give identical WAV bytes in headless and stepped runs. Use the default fps (tick rate / ticks per frame) for normal-speed playback. Existing PNG reference images and simulation step counts are unchanged.
