# render3d — the 3D renderer

`OneGame.Render3D` draws glTF models with metallic-roughness PBR on the render graph (`render-graph.md`). It uses only `gpu.md` and `gltf.md`;
its shaders are HLSL compiled during the build (`src/OneGame.Render3D/Shaders`).

```csharp
using var renderer = new Renderer3D(device);
using Model3D model = renderer.Upload(GltfLoader.LoadFile("helmet.glb"));      // buffers, materials, textures with mips (colour textures sRGB)
using EnvironmentMap env = renderer.CreateEnvironment(HdrImage.Decode(bytes));   // Radiance .hdr panorama; filtered on the GPU at first use
var scene = new Scene3D { Camera = Camera3D.Frame(min, max, yaw: 25, pitch: 10, aspect) };
ModelInstance3D instance = scene.Add(model);                                      // own pose: instance.Animate(clip, seconds); blending, state machines and IK: ../animation.md
scene.Lights.Add(Light3D.Point(position, color, candela, range));
scene.Environment.Map = env;
renderer.Render(graph, scene, targetHandle, width, height, targetFormat);         // adds passes to a graph that has begun a frame
```

Offscreen capture: `new Offscreen3D(renderer, w, h).Capture(scene)` returns RGBA8. CLI: `onegame view model.glb --out view.png --size 1280x720
[--yaw --pitch --camera N --env pano.hdr --exposure --tonemap neutral|aces|none --bloom --animation --time --no-ibl]`, with `--json`.

## Passes (names as `render_graph` shows them)

`brdf_lut` and `env_*` (once, compute) → `shadows` (only with shadow-casting lights) → `depth_normal_prepass` (with SSAO or light shafts on), `ssao`, `ssao_blur` (only with SSAO on), `light_shafts` (only with light shafts, see Light shafts) → `cluster_lights` (compute, only with punctual lights) → `planar_reflection` (only while a material opts in, see Planar reflection) → `forward` (opaque and masked sorted near to far, instanced opaque, outlines, backdrop, then blended surfaces far to near; MSAA with resolve) → `light_shafts_composite` (adds the shafts onto the lit scene) → `bloom_down_i` / `bloom_up_i` → `tonemap` (writes the whole target, or the `scene_scaled` image below full render scale) → `scene_upscale` (only below full render scale).
A later 2D pass must declare `ReadWrite` on the target; `Render3DStage` (Host) does this.

## Quality

`Scene3D.Quality` (low, medium, high (default), ultra) is a **cap**; features stay opt-in. `Samples` 0 takes the level's count. `QualitySettings.For(level)`:

| Level | Shadow tile | Cascades | PCF | SSAO | MSAA | Bloom | Env cube | Reflection image |
|---|---|---|---|---|---|---|---|---|
| low | 512 | 2 | 1 tap | off | 1 | off | 64 | off |
| medium | 1024 | 3 | 1 tap | 8 samples, half res | 4 | on | 128 | 0.5x |
| high | 2048 | 4 | 3x3 | 14 samples | 4 | on | 256 | 0.75x |
| ultra | 4096 | 4 | 5x5 | 24 samples | 8 | on | 512 | 1x |

MSAA is 1, 4 or 8 (a request for 2 uses 4: many formats lack it). `CreateEnvironment` with size 0 follows the level and is rebuilt when the level changes.
Harness: control op `environment` (`fog`, `fogColor`, `fogStart`, `fogEnd`, `fogMaxDensity`, `blend`, `intensity`, `yaw`; reads and sets them, returns the values; the game may overwrite them next frame if it sets them itself); control op `quality` (`level`, `ssao`, `ssaoRadius`; returns the settings, last-frame stats and live pass names); `onegame view --quality L --shadows --ssao --ssao-radius R --style pbr|toon|flat --outline PX`.

## Render scale

`Scene3D.RenderScale` (default 1; `SceneView3D.RenderScale` copies it into the scene each `Build`) draws the whole 3D frame at that share of the target's width and height and stretches it over the target: it is the cheapest lever on frame time, since the cost of shadows, lighting, SSAO, bloom and tone mapping follows the pixel count. Values from 0.25 (`Renderer3D.MinRenderScale`) to 1 are used as given; below 0.25 is 0.25; 1, above 1 and NaN mean full size. It can change every frame (a graph texture of the new size is pooled on first use; nothing is created per frame afterwards).

- **Full size is the old frame**: no extra pass, no extra image, the same pixels (`RenderScaleTests.FullScaleAddsNoPassAndSizesTheSceneImageToTheTarget`).
- **Below it**: every pass of the 3D frame runs at `round(w * scale) x round(h * scale)` (`FrameStats3D.RenderWidth/RenderHeight`), `tonemap` writes it into a transient `scene_scaled` image of the target's format, and a `scene_upscale` pass samples it bilinearly into the target. The filter works on tone-mapped display values. 2D and UI passes added after the 3D frame (the host's stage does) draw over the full-size result, so text and icons stay sharp. The camera keeps the target's aspect ratio, so the framing is the same at any scale.
- **Window coordinates are unchanged.** `SceneView3D.TryProject/Ray/Pick`, `WorldAnchor`, the `camera`, `project` and `pick` ops and captures all take and give pixels of the target; nothing in them reads the scale. Sizes given in screen pixels inside the 3D frame (outline width, debug line and point widths, billboard pixel sizes) are in pixels of the smaller image, so they grow by `1 / scale` on screen.
- **The scaled scene image** is exposed for later passes of the same graph frame: `Renderer3D.SceneColor` (a `GraphTexture`, valid until that graph executes; read it with `builder.Read`), with `SceneColorWidth/Height`. Below full scale it is the `scene_scaled` image the 3D frame produced, before the upscale and before anything 2D or UI is drawn; at full scale it is the target passed to `Render` itself, which later passes overwrite. A pass that blurs what is behind a panel reads it and upsamples to the panel.
- **Harness**: control op `render_scale` (`scale` 0.25..1 sets it on the view and the scene; returns `scale`, `renderWidth`, `renderHeight` of the last frame). A game that sets `scene.RenderScale` itself in `UpdateScene` overwrites the op's value every frame.

Tests: `RenderScaleTests` (no pass at 1, half-size image, clamping and rounding, other target formats, sampled views, 0 B steady frames, the exposed image), `RenderScaleGameTests` (a game with a label: window-pixel projection and ray equal at both scales, the label identical to the full-size frame, the op).

## Fog

`Scene3D.Fog` (`FogSettings`): `Enabled` (off by default, and then the output is identical to a build without fog), `Color` (linear), `MaxDensity` (0..1, the cap on every mode), and a `Mode` (`FogMode`):

- `Linear` (default): `Start`, `End`. The amount is linear in the distance from the camera (view depth with an orthographic camera): 0 at `Start`, `MaxDensity` at `End`, constant beyond. This mode's output is unchanged from earlier versions.
- `Exponential`: `1 - exp(-Density * d)`. `ExponentialSquared`: `1 - exp(-(Density * d)^2)`. `Density` is per world unit; 0 draws no fog.
- `Height`: exponential fog whose density falls off with world height, `Density * exp(-HeightFalloff * (y - HeightBase))`, integrated in closed form along the ray from the camera to the surface, so fog pools in low ground and a camera above it sees through it (`HeightFalloff` 0 equals `Exponential`; exponents are clamped to stay finite; with an orthographic camera the ray length is the view depth).

A surface is `colour * (1 - amount) + Color * amount`, in HDR before tone mapping. It is a per-frame constant (in the frame constants, `Frame.hlsli`: `FogAmount`, `ApplyFog`; the mode is `FogRange.w`, the exponential and height settings are `FogParams`), so changing it never touches meshes, pipelines or the GPU memory, and steady frames still allocate nothing. Every surface shader applies it: PBR, toon, flat and unlit, outlines, masked and blended surfaces (blended ones fade by their own alpha), instanced draws and dynamic meshes (they share the shader); billboards fade by coverage and additive quads fade out instead of turning into fog.

**Backdrop layers.** The environment backdrop or flat colour and debug geometry are never fogged. A sky dome, skybox mesh or painted distant mountains are ordinary meshes, so they opt out per material with `Material3D.FogExempt = true` (`Pbr.hlsl`: `SurfaceFog`, material flag `Flags.y`); they keep their own lit colour while everything else fogs. To make far terrain meet the sky, set `Color` to the sky colour at the horizon, and `MaxDensity` below 1 when the horizon should stay faintly visible. Not built: tinting by view direction.

The `environment` op reads and sets `fogMode` (`linear`, `exp`, `exp2`, `height`), `fogDensity`, `fogHeightBase` and `fogHeightFalloff` beside the earlier fields. Tests: `FogTests` (linear, unchanged), `FogModeTests` (each mode against its formula, the exempt material, per-instance shadows).

`ModelInstance3D.CastShadows` (default true; `ModelOptions.CastShadows` for `SceneWriter.Model`) leaves one instance out of the shadow passes while it is still drawn and still receives shadows (translucent instances never cast). Per-instance opacity is `ModelInstance3D.Opacity` (below 1 draws in the blended pass).

## Light shafts

Lights scattering through the air, so a sun through a gap in a wall or a lamp's cone shows as a beam and whatever blocks the light leaves a dark shaft in it. Opt-in twice: `Scene3D.Volumetric` (`VolumetricSettings`: `Enabled`, `Density`, `Intensity`, `Anisotropy`, `MaxDistance`, `LinkToFog`) and, per light, `Light3D.Volumetric = true` (plus `VolumetricIntensity`, a multiplier on that light's shafts). Directional, spot and point lights all work; at most `Renderer3D.MaxVolumetricLights` (4) opted-in lights are used per frame, in light order. A light with `CastShadows` is integrated through its shadow maps (cascades, spot map, point faces); a light without it fills its whole cone or reach evenly. A game that fills the scene from a `SceneView3D` sets the flags in `Render3DStage.UpdateScene` (`scene.Lights[i].Volumetric = true`), after the view has built the lights.

- **Technique.** A ray march per pixel, not a froxel volume: the shadow maps are already in a form a ray can look up directly, memory stays at one small image, lights of every kind use the same code, and the quality ladder has two plain levers. The `depth_normal_prepass` (shared with SSAO when both run) gives each pixel's view distance; `light_shafts` marches from the camera to that surface (or `MaxDistance` for sky) with a per-pixel jitter, single scattering, a Henyey-Greenstein phase function and extinction `exp(-Density * distance)`, at a fraction of the frame size; `light_shafts_composite` adds the result onto the lit scene with a 4x4 tent filter weighted by surface-distance difference, so a shaft does not bleed over a nearer object's edge. Shafts come before bloom and tone mapping, so a bright beam can bloom. They show over surfaces, the backdrop and blended surfaces alike; the planar reflection does not contain them.
- **Units.** Scattered radiance per step is `Density * phase * light colour * falloff * shadow * step length`, so a sun of 3 lux with `Density` 0.03 and `Intensity` 3 to 5 gives clear beams, and lamps need their candela over the distance squared like any light (the lamp counts as one unit wide, so the air at its surface does not blow up). `Density` also dims light on its way to the camera: visible depth is about `1 / Density`.
- **Keep `MaxDistance` at or below `Shadows.MaxDistance`.** A directional light is unshadowed beyond its last cascade, so air past it would glow evenly.
- **Fog.** `LinkToFog` multiplies each sample by one minus the fog amount at that point (`FogAmount` in `Frame.hlsli`), so shafts fade where the fog has taken over and any fog mode added to that function applies with no change here. The fog colour itself is not added: it is already in the surfaces.
- **Quality.** `QualitySettings.VolumetricSteps` / `VolumetricScale`: low none, medium 16 steps at a quarter of the frame, high 24 at half, ultra 48 at half. With `Scene3D.RenderScale` below 1 the marched image is a share of the scaled frame.
- **Zero cost when unused.** With `Enabled` false, no light opted in, `Density` or `Intensity` 0, or the Low level: no pass, no prepass (unless SSAO), no image, the same pixels (`ShaftTests.OffAddsNoPassAndKeepsThePixels`). `FrameStats3D.Volumetric` says whether the passes ran. Steady frames allocate nothing, including while the settings change every frame.
- **Harness.** Control op `volumetric` (`enabled`, `density`, `intensity`, `anisotropy`, `maxDistance`, `linkToFog`, and `light` + `lightEnabled` / `lightIntensity` by index in the scene's light list; returns the settings, whether the level allows shafts, whether the last frame ran them, and every light). A game that sets these in `UpdateScene` overwrites the op every frame.
- **Not built.** Temporal accumulation (the grain is smoothed spatially only), shadowed shafts from lights beyond the shadow budget (they fill evenly), local fog volumes and density noise, shafts in the planar reflection, a Metal or WebGPU timing, and a `SceneWriter` call (use `UpdateScene`).

Tests: `ShaftTests` (off identical and pass-free, light through a slit and dark where the wall blocks it, fog link, spot cone and pillar shadow, half render scale, the ladder, light budget, 0 B steady frames), `VolumetricGameTests` (the op on a running game). References `shafts_off`, `shafts_slit`, `shafts_slit_half`, `shafts_spot` are lavapipe images.

## Planar reflection and UV scroll

For water and polished floors. `Material3D.PlanarReflection = true` opts a material in; `Scene3D.Reflection.Height` is the world height (y) of the one mirror plane (always horizontal; `Reflection.Enabled` switches the feature off for the scene). Load a file, then opt its materials in by glTF name: `model.FindMaterial("Water")!.PlanarReflection = true` (the importer does not read glTF `extras`, so there is no authoring-side switch). `ReflectionStrength` (0..1, default 1) scales the effect per material.

- **What is drawn.** While a visible material (regular or instanced draw) opts in, the graph gets a `planar_reflection` pass before `forward`: the scene seen from the camera mirrored about the plane, into `reflection_hdr` (single-sampled, sized by the quality level: off at low, 0.5x, 0.75x and 1x of the frame at medium, high and ultra). It holds the backdrop, opaque and blended surfaces, instanced batches, directional and spot shadows, fog and the mirrored camera's view-dependent shading. It leaves out the opted-in surfaces themselves (no water in the water), everything below the plane (cut in the pixel shader with a world-height test), outlines, billboards and debug geometry. Clustered point and spot lights do not light it (their grid belongs to the main view); directional lights do. Blended surfaces keep the main view's far-to-near order, which is only approximate from the mirror. A camera at or below the plane gets no pass, and neither does a frame with no opted-in material in view.
- **Zero cost when unused.** No pass, no image, no extra binding work: set 0 always carries a binding for the image, and a 1x1 placeholder fills it, so the shader path is one uniform branch. Frames without an opt-in are unchanged (the renderer's reference images are byte-identical).
- **Shading.** In the forward pass the opted-in PBR surface projects its world position through the mirrored view-projection, reads the image there, and replaces the environment's specular light with it by `ReflectionStrength * (1 - roughness)`, faded out over the last 1/16 of the image edge (where the mirror has nothing). The split-sum Fresnel term (`f0 * A + B`) still scales it, so grazing angles reflect more, and the environment's intensity and occlusion do not apply to the already lit image. A normal map shifts the lookup by 0.05 of its horizontal tilt, so ripples distort the picture. Roughness does not blur the image, it fades to the blurred environment. Toon, flat and unlit surfaces ignore it.
- **Cost and limits.** One more scene draw at the image size (the camera's instances are culled again for the mirror frustum). One plane per frame, horizontal only.

`Material3D.UvScroll` (texture units per second, default zero) is added to every texture coordinate of the material after its own `KHR_texture_transform`: `uv + UvScroll * Scene3D.Time`. The renderer keeps no clock of its own, so the game sets `Scene3D.Time` (seconds, a double; a tick count over the tick rate keeps captures and replays exact). Nothing else changes per frame; a zero velocity changes no output. The 32-bit offset loses precision after many hours of `Time`; wrap it (a texture with the glTF default repeat sampler is seamless at any whole-unit wrap). `FrameStats3D.PlanarReflection` tells whether the pass ran. Tests: `WaterReflectionTests` (analytic projection of the mirrored box within 3 px, instanced batches with shadows and fog, plane height, pass gating by material, level, switch and camera side, quality sizes, scroll offsets, 0 B steady frames, `pond_reflection` reference).

## Frame time

`Renderer3D.LastStats` carries the cost of rendering next to the counts, so a game can profile with no window and no readback:

- `CpuFrameMs`: the `Render` call (scene preparation, uploads, declaring passes) plus the graph's `Execute` that follows (recording every pass, submit), measured with `Stopwatch`. Until the graph has executed it is the build part alone. The graph is shared, so passes other stages added (2D, UI) are in the execute part.
- `GpuFrameMs`: GPU time of the newest *finished* frame of the graph, from the first timed pass's start to the last timed pass's end (gaps between passes count; 2D and UI passes in the same graph count). Reading never waits for the GPU and never submits: a frame still running is skipped for an older one, so on a real GPU the value is usually one or two frames behind (up to three at most, the timing ring is four deep); a device that finishes work at submit, such as lavapipe, can answer for the frame just rendered. `GpuFrameIndex` is the `RenderGraph.Frame` number the value belongs to (compare with `graph.Frame`).
- **Unavailable is `null`** (and `GpuFrameIndex` 0): the device has no timestamp queries (`Capabilities.Timestamps` false: Metal and WebGPU today), `RenderGraphOptions.Timing` is off, or nothing has finished yet. `CpuFrameMs` is always set once a frame has been rendered. `default(FrameStats3D)` reads as unavailable.
- `Renderer3D.ReadGpuPassTimes(List<PassTime>)` copies the per-pass GPU times of the same finished frame (`planar_reflection`, `forward`, `bloom_down_0`, ...) into a list you reuse. These are the graph's existing pass timestamps, so exposing them costs no extra queries.

Two guards keep the numbers honest. An interval whose end stamp is below its start (some drivers stamp the end of an almost empty pass first, and a counter narrower than 64 bits wraps) counts as zero instead of becoming about 1.8e13 ms in an unsigned subtraction. And the graph keeps the newest resolved frame (and the newest usable span) in its own copy, because a ring slot is reused three frames on whether or not anyone read it; on a busy GPU the slot of the only finished frame used to be recycled before a poll found it, which made `GpuFrameMs` null on about one frame in a hundred. Now it is a value from the first finished frame on. Test: `LongRunsNeverWrapAndNeverLoseTheFrameTime` (`ONEGAME_TIMING_FRAMES` sets the length), `GraphTimingTests`.

Cost: the timestamps are the graph's own (a pair per pass, a pool created once per graph); reading is a poll of query results with no allocation, so steady frames allocate 0 B whether or not the stats are read. A game that wants no timing at all creates its graph with `RenderGraphOptions.Timing = false`. Tests: `FrameTimingTests` (positive values within a few frames, no waiting, null with timing off, 0 B with and without reads, the reflection pass in the GPU time).

## Environment crossfade

`scene.Environment.NextMap` and `Blend` (0..1) fade from `Map` to a second `EnvironmentMap`: the visible backdrop, the diffuse irradiance and the specular prefiltered light are all `first * (1 - Blend) + second * Blend`. Both maps are filtered once, when first used (`renderer.PrepareEnvironment` does it ahead of time, for example at load); changing `Blend` costs one more cube sample per pixel (none at 0) and refilters nothing, and the weight can change every frame without allocating. `Intensity`, `Yaw` and `BackgroundBlur` are shared by both maps. A day cycle over keyframes A, B, C, D, E: show `Map = A, NextMap = B` and raise `Blend` to 1; then set `Map = B, NextMap = C, Blend = 0` (the picture is identical, test `SwappingKeyframesAtTheBoundaryChangesNothing`) and carry on. Sun and moon are the game's: set the directional light's colour, intensity and direction from the same time of day (they are not part of the environment). Maps of different size are fine; both are bound at once, so keep the keyframes to a handful.

## Environments over several frames

`CreateEnvironment` plus `PrepareEnvironment` costs 50 to 240 ms on the render thread (the panorama's half-float conversion and upload, then about twenty filter passes). `renderer.CreateEnvironmentAsync(image, options)` does the same work without a hitch and returns an `EnvironmentLoad`:

```csharp
var load = renderer.CreateEnvironmentAsync(HdrImage.Decode(bytes), new EnvironmentLoadOptions { Size = 256 });
// each frame the game keeps drawing its current map; Renderer3D.Render advances the load
if (load.IsReady) { scene.Environment.NextMap = load.Take(); scene.Environment.Blend = 0; /* then raise Blend to 1 */ }
```

- **Stages.** (1) *Converting*: half-float conversion on a thread-pool thread; in a browser (one thread) in slices of `ConvertPixelsPerFrame`. (2) *Uploading*: the panorama goes up in row bands of at most `UploadBytesPerFrame`. (3) *Filtering*: the same graph passes as the synchronous path, added a few per frame until the next would pass `GpuBudget` filter samples (a step always runs at least one pass, so a single pass is the smallest unit). Defaults (40 M samples, 1 MiB) keep the worst frame near 1.3 ms on an RTX 4070 and RADV for a 2048x1024 panorama at size 256.
- **Result.** Identical to the synchronous path (same shaders, same parameters); tests compare captures within 1/255 and find 0. A face size of 0 follows quality; if the level changes mid-load the filtering starts again at the new size, so the map never rebuilds itself on first use.
- **Ownership.** The load owns the map until `Take()`. `Dispose` cancels a running load, and frees a finished map that was never taken; `Cancel` only stops a running one. Freed textures go through the renderer's deferred release, so frames in flight are safe. Disposing the renderer abandons any load still running. Threading: use a load from the render thread; the panorama array must not change until the load is ready.
- **Frames.** Several renders in one graph frame advance a load once. Steady frames before and after allocate nothing; while a load runs, a frame allocates (pass closures).
- **Stage and harness.** `Render3DStage.AdoptEnvironment(load, EnvironmentSlot.Map | NextMap)` swaps a ready load in at the start of a frame and retires the map it replaces. The `environment` op takes `load` (a `.hdr` in the output folder) or `sky` (a procedural panorama of that width), `size`, `into` (`next` or `map`) and `cancel`, and returns `load: { state, progress, slot, error }`.
- **Web.** WebGPU runs the same code with conversion in slices; `tests/OneGame.Render3D.WebRunner` case `envload` checks it against the synchronous result in headless Chrome.

## Shadows

`Light3D.CastShadows = true` on directional (cascaded: practical split, `Shadows.SplitLambda` 0.75, `MaxDistance` 60, texel-snapped), spot (one tile) and point lights (six faces). All tiles share one depth atlas sampled with a comparison sampler. The atlas belongs to the renderer, not to a graph: every view the renderer draws (the main scene and each `Offscreen3D`) uses the same texture, one after another on the queue, so sixteen sampled views with shadows reserve one atlas (192 MiB at High for a directional and a point light) instead of sixteen. It only grows for a given tile size (a frame with fewer tiles uses the first cells), is replaced when the tile size or the needed layout changes, and is released after 240 renders in a row with no shadows (`SharedAtlasTests`); normal-offset (`Shadows.NormalOffset`) plus slope bias remove acne. Budget: 8 shadowed lights and 16 tiles per frame; extra lights are lit without shadows. Blended materials cast none.

## SSAO

`Scene3D.Ssao.Enabled` (also needs a level that allows it), `Radius`: depth and normal prepass, hemisphere samples, bilateral blur; half resolution at low and medium. It dims indirect light only.

## Styles

`Material3D` (`Model3D.Materials`; `Model3D.SetStyle(style)` sets all): `Style` pbr, toon (`ToonBands` 2..8, `ToonSoftness`, `ToonHighlight`) or flat (base colour unlit); `OutlineWidth` pixels and `OutlineColor` work with every style (inverted hull; needs smooth normals).

## Instancing

`scene.AddInstanced(model, capacity)` returns an `InstanceBatch3D` (`Add/Set/RemoveAt/Clear/Items/Touch`, `Visible`, `CastShadows`, per-copy tint). One instanced draw per primitive; copies are culled on the CPU against the camera and every shadow view, and only visible ones are uploaded (10,000 trees: 3 draws). Limits: rest pose only (no skin, animation, morphs), uniform unmirrored scale, not pickable. Entity views use `SceneWriter.Instance` (`scene3d.md`).

### Skinned instancing (crowds)

`scene.AddSkinnedInstanced(model, capacity)` returns an `InstanceBatch3D` with `Posed == true` when the model has a skin; `Add(transform, pose, tint)`, `Set(index, transform, pose, tint)` and `SetPose(index, pose)` give each copy its own `NodePose` (an `Animator`'s, or `AnimationClip.Apply` into a pose). The pose is read at the call (one pass over the nodes and skins: joint world * inverse bind per joint, stored with the copy), so the caller may reuse its pose object; copies added without a pose, or from `Add(transform, tint)`, stand in the rest pose. Everything else is the plain batch: copies are culled on the CPU against the camera and each shadow tile (the sphere is the rest bounds grown by `BoundsMargin`, 0.5 by default, so reaching limbs are not cut off), cast and receive shadows, take fog, toon style, outlines, tints and the layered-material flag, and cost one draw per primitive per view. A crowd of 500 Fox models: 1 draw for the camera plus 1 per shadow tile, against 500 per view as separate models.

How it works: each surviving copy's palette (joints x 4 `float4` rows, the layout of the regular joint upload) is appended to the renderer's joint storage buffer the first time any view needs the copy that frame, and the copy's instance record carries the palette's first joint (`InstanceGpu.Skin.x`, a 5th instance attribute, 80 B per instance). The vertex shader adds that to the node's own offset (`ObjInfo.x`) and skins as for a regular skinned draw, with an identity object matrix (glTF 2.0 3.7.3: a skinned mesh ignores its node's transform). Per-frame cost on the CPU is the palette copy of the visible copies (64 B per joint) plus the batch's `Add` evaluations; no allocation once the arrays have grown.

Limits: nodes without a skin and morph targets stay at the rest pose in a posed batch; the transform must be uniform and unmirrored; copies cannot be picked (the `pick` op sees entity models only); a very different animation from the rest pose may need a larger `BoundsMargin`. Entity views use `SceneWriter.Instance(name, transform, pose, tint)`.

## Billboards

`Scene3D.Billboards` holds `BillboardBatch3D`s: lists of `Billboard3D` camera-facing quads (position, size, rotation, linear RGBA that may exceed 1, texture rectangle, additive flag) over one `BillboardTexture3D` (`renderer.CreateBillboardTexture`, premultiplied in linear light on upload; `BeginCreateBillboardTexture` does the premultiply on pool threads and `Complete()` only uploads, byte-identical, inline in the browser; null shows `renderer.SoftSpot`). They are drawn at the end of the `forward` pass, after blended surfaces: depth tested (`Less`), no depth write, one instanced draw per batch from one shared vertex buffer written once per frame. Blended quads of a batch are sorted far to near by view depth (`Array.Sort` on reused arrays); a batch with only additive quads keeps the caller's order. Blend is `One, OneMinusSrcAlpha` with additive quads writing alpha 0, so both kinds share one pipeline. Quads are not culled, lit, shadowed or pickable, and no depth fade (soft particles) is applied. `FrameStats3D.Billboards` counts them. Shader: `Billboard.hlsl`, layout set 0 = frame constants, set 1 = texture and sampler. Steady frames allocate nothing (test: 2,000 quads in two batches).

## Runtime materials: emissive, opacity, textures

A material changes without reloading the model; each setter applies to the next frame.

- `Material3D.Emissive` (linear RGB, the file's factor times its strength at load) and `EmissiveStrength` (a multiplier, 1 by default), for glows that pulse or fade.
- `Material3D.ViewTintStrength` (0..1, default 0 = off, identical output) blends the base colour toward `ViewTintColor` (linear RGB) by the facing term f = saturate(n.v), with n the normal-mapped normal flipped toward the viewer: k = smoothstep(`ViewTintEdge` - `ViewTintSoftness`, `ViewTintEdge` + `ViewTintSoftness`, f) (a hard step at the edge when the softness is 0); weight = k for `ViewTintZone` `InsideCone`, 1 - k for `OutsideCone` (default), raised to `ViewTintPower`; colour = lerp(base, tint, strength * weight). Snell's window from under water: edge 0.66 (cos 48.6 degrees), softness 0.02, `OutsideCone` for the reflective ring (or `InsideCone` to tint the window itself). `ViewTintOpacity` (default -1 = alpha unchanged) moves alpha toward the given opacity by the same share, `lerp(alpha, opacity, strength * weight)`, for blended materials only (mirror outside the window, clear inside). n is the shading normal: normal-mapped when the material has a normal map (the edge ripples with it), and on a two-sided material flipped toward the viewer first (`front ? n : -n`), so front and back views tint alike. v is per fragment (fragment to camera; the camera direction for an orthographic view), not the camera forward vector. Every `ViewTint*` set is a constant-buffer write only (`Material3D.Set`): no pipeline, shader or bind group changes, because a pipeline is keyed by pass kind, blend, side, winding, instancing, mask and sample count, and style and tint live in the constants. A soft rim tint: edge 0, softness 1, power 2 or more. PBR and toon only (flat and unlit return before a lit normal exists); applied to the base colour before lighting, so a metal tints its specular colour. Constants `TintA`/`TintB` in the material buffer (`Pbr.hlsl`: `ViewTint`). Tests: `ViewTintTests` (unused = identical, edge position within 3 px, sharp vs soft band, power), `RunViewTint` in the browser runner (`?tint=1`).
- `Material3D.Opacity` (0..1) and `ModelInstance3D.Opacity` (0..1, per instance; the two multiply). Below 1 a surface goes to the same path as a glTF BLEND material: drawn after the opaque surfaces and the sky, sorted far to near by its centre, no depth write, alpha blend (`BlendState.AlphaBlend`), no shadow and no outline. Back at 1 it returns to the opaque path. The shader reads the material's `1 - opacity` from `Emissive.w` and the instance's from bits of `ObjInfo.z`, so zeroed constants mean opaque. Instanced batches keep their per-copy tint.
- `Material3D.SetTexture(MaterialSlot3D, GpuTexture)` / `ResetTexture(slot)` replace one texture (base colour, metallic-roughness, normal, occlusion, emissive) by rebuilding the material's bind group; the old group is freed at the start of the next render.

## A view inside a view (portal windows, monitors, mirrors)

```csharp
using var portal = new Offscreen3D(renderer, 512, 288, GpuFormat.Rgba8UnormSrgb, sampled: true);   // a render target shaders may sample
window.Materials[0].SetTexture(MaterialSlot3D.Emissive, portal.Target);                            // the surface shows it (base colour black, emissive 1)
// each frame, before the main scene is rendered:
portal.Render(otherPlace);                                                                          // its own Scene3D and camera
```

`Offscreen3D.Render` runs its own render graph frame and submits it, so the main frame (`Render3DStage` or `renderer.Render`) that samples `Target` comes later in submission order; the backend inserts the layout change when the material's group is bound. Models, textures and buffers are the ones both scenes share: nothing is uploaded per frame, only the portal's draws, lights and passes are recorded again. Costs: one more set of passes per portal per frame at the portal's resolution, and its own `Scene3D` (quality, MSAA, post settings). The image is tone-mapped already, so show it through the emissive slot with a black base colour (or the flat style on the base colour slot). One level only: a portal scene may not contain a surface that samples the same target, and two views of one renderer cannot be recorded into one graph frame (the renderer keeps one frame's constants at a time), which is why the portal has its own frame. A game that draws the portal from `Render3DStage.UpdateScene` renders it there, before the main frame is recorded. Memory: a portal's own graph pools its small targets (scene image, depth, bloom) and `Dispose` releases them and the renderer's bind groups that named them; the shadow atlas is shared (see Shadows), so create and dispose in a loop leaves reserved memory flat. A portal that needs neither shadows nor ambient occlusion simply has a scene without them (`CastShadows` off, `Ssao.Enabled` off, or a lower `Quality`) and uses none of that memory. `Scene3D.RenderScale` applies to a portal too.

## Meshes built at run time

For content a game makes while running (streamed voxel chunks, procedural terrain): `renderer.CreateMaterial(name, MaterialAlpha3D.Opaque|Mask|Blend, doubleSided, baseColor)` makes a shared `Material3D` without a glTF file (set textures, emissive, opacity, style on it as usual; materials live as long as the renderer; make a few). `renderer.CreateMesh(material, vertices, indices, name)` returns a `DynamicMesh3D`: `Update(vertices, indices)` replaces the geometry, `Dispose()` frees it, and `Model` is a `Model3D` that `scene.Add` draws like any model (so labels, opacity, transforms, shadows, blending and the quality ladder all work). Vertices are `MeshVertex3D` (position, normal, uv, linear RGBA colour multiplied into the base colour); indices are a triangle list.

**Layered materials (many block textures, one draw).** `renderer.CreateLayeredMaterial(name, width, height, layers, alpha, doubleSided, baseColor, alphaCutoff, mipmaps)` takes one tightly packed RGBA8 (sRGB) image per layer, all of one size, and returns a `Material3D` (`LayerCount` > 0) whose base colour is a texture array. Each vertex picks its layer: `MeshVertex3D.Layer` (the five-argument constructor or the init property). A glTF mesh can do the same with the first component of `TEXCOORD_1`. Why the second texture coordinate and not a new vertex attribute: dynamic and glTF meshes already carry it in the packed 64-byte vertex, so the pipelines, shadow and instanced draws, and every vertex buffer stay as they are. The layer is the nearest whole number (out-of-range values use the first or last layer), so give all three vertices of a triangle the same one. Sampling is nearest and repeats inside the layer (coordinates beyond 0..1 tile the image; a greedy-meshed quad can run 0..8); layers never blend, mips included (`mipmaps` builds a box-averaged chain per layer, picked without blending between levels; pass false to keep every texel sharp at any distance). Only the base colour is layered; the other texture slots stay white. Style, outline, fog, shadows (masked casters read the layer's alpha), instancing, planar reflection and alpha modes work as for any material. In the shader the material uses set 2 bindings 11 (`Texture2DArray`) and 12 (sampler) and `Flags.z = 1`. A draw is one per mesh, so a chunked world costs one draw per chunk instead of one per chunk and texture.


- **Memory:** vertex and index buffers are sized in classes (at most 12.5% slack). An update that fits (and is not under half the capacity) keeps its buffers and costs one copy through the device's reused staging memory; otherwise new buffers are made and the old ones go through the device's deferred destruction, which waits for the submissions that may still read them. Creating thousands of meshes in one frame is fine: the uploads go through the device's bounded staging (`gpu.md`), so the call that overruns it waits for earlier copies to drain (a burst takes some milliseconds longer, and uses 32 MiB of staging, not the burst's size); all of them are drawn from the next frame. Otherwise nothing waits for the GPU (no idle waits), and the device's sub-allocator reuses freed ranges. `device.MemoryStats` (`ReservedBytes`, `UsedBytes`, `Allocations`; Vulkan only, zeros elsewhere) is the tally the soak test holds flat.
- **Allocation:** the pack buffers are reused, so an update allocates nothing once they are big enough; creating a mesh allocates its small managed objects. Steady frames with an unchanged set allocate zero bytes.
- **Not built:** triangle picking of these meshes (a game picks with its own structure), skinning, morphing, mesh LOD, one draw for many chunks. Each mesh is one draw (plus its shadow draws), so a few thousand live meshes is the design size. Call from the thread that renders; build the vertices anywhere.

## Conventions

- Matrices are `System.Numerics` (row vectors, right-handed, depth 0..1). Cameras look down their -Z. Panorama: `u = atan2(d.x, -d.z)/2pi + 1 (wrapping)`, `v = acos(d.y)/pi`; `Environment3D.Yaw` turns it.
- Shading follows glTF 2.0 Appendix B. Dielectric F0 comes from `ior`. Occlusion dims indirect light only. Double-sided flips the normal on back faces; mirrored nodes use a flipped-winding pipeline.
- Lights are scene-referred: lux (directional) and candela (point, spot) used as radiometric units; spot cone and range window follow KHR_lights_punctual. Exposure is a plain multiplier.
- Clustered lights: 64-pixel tiles, 24 exponential depth slices, up to 63 lights per cluster, 512 lights per frame; directional lights are always applied.
- IBL: specular cube (256 default, roughness = mip / (mips-1)), irradiance cube 32 (mean radiance, i.e. E/pi), BRDF table 128 (`Rgba16Float`, two channels used).
- Tone mapping: Khronos PBR Neutral (default), ACES rational fit, or clamp. 8-bit UNorm targets are encoded in the shader, sRGB targets by the hardware.
- Skinning on the GPU (joint matrices from `GltfSkin.ComputeJointMatrices`); morph targets blended on the CPU into a per-instance vertex buffer (`ModelInstance3D` is `IDisposable` for that). Lines and points are not drawn.
- Steady frames allocate zero managed bytes (test).

## Not built

KHR_materials clearcoat/transmission/sheen/specular/volume are parsed but not rendered; no depth prepass without SSAO; barriers are whole-resource.

## Host

`Render2DStage.AddScenePasses` is the hook; `Render3DStage` (Host) owns a `Renderer3D` and a `Scene3D`; a game returns it from `CreateRenderStage`.

## Reference renders

`testdata/render3d/cases.json` lists eight Khronos sample scenes (camera, lights, pose, environment); `testdata/render3d/ref/` holds the 480x360 images the Khronos glTF Sample Viewer drew for them (black-box output, `tools/reference3d/shoot.mjs`). `ReferenceTests` compares on model pixels with edges eroded: mean difference under 6 of 255 and p95 under 28, or 11 and 45 for scenes lit by an image-based environment (filtering differs between renderers; the reasons are in the test). The panorama centre looks down +Z, the front of a glTF model seen from the default camera. Needs `ONEGAME_GLTF_SAMPLES` (`tools/fetch-gltf-samples.sh`) and `ONEGAME_ENV_DIR` (a Poly Haven 1k studio panorama); cases are skipped without them.

## Debug drawing

`scene.Debug` is a reusable `DebugDraw3D` list. Fill it each frame and call `Clear()` before refilling.
`Line(from, to, color, width = 1, units = DebugSize3D.Pixels, mode = DebugDepth3D.DepthTested)`,
`Point(position, color, size = 4, units = DebugSize3D.Pixels, mode = DebugDepth3D.DepthTested)` and
`Arrow(from, to, color, width = 1, units = DebugSize3D.Pixels, mode = DebugDepth3D.DepthTested)`
use `Vector3` positions and linear straight-alpha `Vector4` colours. `DebugSize3D.World` sizes are world units.
Lines are camera-facing quads, points are squares, arrows have a shaft and a screen-facing triangular head.
Depth-tested primitives test the scene depth without writing it; `AlwaysOnTop` primitives draw last.
Storage grows and is reused. Each nonempty depth mode uses one instanced draw, independent of primitive count.
Debug drawing is unlit HDR geometry after surfaces, before post-processing; graph reports name it `forward + debug3d`.
Direct lists are unconditional; the host view helpers are gated by `SceneView3D.DebugVisible` (off by default).

```csharp
scene.Debug.Clear();
scene.Debug.Line(new Vector3(-2, 0, 0), new Vector3(2, 0, 0),
    new Vector4(1, 0, 0, 0.5f), width: 3);
scene.Debug.Arrow(Vector3.Zero, Vector3.UnitY, Vector4.One,
    width: 0.02f, units: DebugSize3D.World, mode: DebugDepth3D.AlwaysOnTop);
```

Sizes are full widths/diameters, not radii. Points are camera-facing squares. Arrowheads are six widths long,
capped at half the projected shaft length. Lines clip their centreline at the camera near plane; a line with no
projected length produces no pixels. Colours must be finite with alpha in 0..1; positions must be finite and
sizes finite and positive (`ArgumentOutOfRangeException` otherwise). Alpha blends in submission order within
each mode, without depth writes or distance sorting. Like other scene data, fill and render on the render thread.
`Renderer3D.DebugDrawCalls` reports the last frame's zero, one or two debug draws. `DebugDraw3D.Append` copies
another reusable list, for producers that collect geometry separately. Warming storage includes the CPU lists,
upload buffer and pipelines for the modes/sample counts in use.
