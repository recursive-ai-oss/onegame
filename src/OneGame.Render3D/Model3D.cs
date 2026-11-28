using OneGame.Gltf;
using RecursiveAI.OneGpu;

namespace OneGame.Render3D;

/// <summary>A drawable triangle list of a mesh, with its GPU buffers and material.</summary>
public sealed class Primitive3D
{
    internal Primitive3D(GltfPrimitive source, GpuBuffer vertices, GpuBuffer indices, IndexFormat format, Material3D material)
    {
        Source = source;
        Vertices = vertices;
        Indices = indices;
        IndexFormat = format;
        IndexCount = (uint)source.Indices.Length;
        Material = material;
        SetBounds(source.Bounds.Min, source.Bounds.Max);
    }

    // A primitive of a dynamic mesh: its data lives in the buffers only, and a later update may replace them.
    internal Primitive3D(GpuBuffer vertices, GpuBuffer indices, IndexFormat format, uint indexCount, Material3D material, Vector3 min, Vector3 max)
    {
        Source = Empty;
        Vertices = vertices;
        Indices = indices;
        IndexFormat = format;
        IndexCount = indexCount;
        Material = material;
        SetBounds(min, max);
    }

    private static readonly GltfPrimitive Empty = new();

    /// <summary>The imported primitive (an empty one for a <see cref="DynamicMesh3D"/>).</summary>
    public GltfPrimitive Source { get; }

    internal GpuBuffer Vertices { get; set; }

    internal GpuBuffer Indices { get; set; }

    internal IndexFormat IndexFormat { get; set; }

    internal uint IndexCount { get; set; }

    internal Vector3 BoundsMin { get; private set; }

    internal Vector3 BoundsMax { get; private set; }

    internal void SetBounds(Vector3 min, Vector3 max)
    {
        BoundsMin = min;
        BoundsMax = max;
        Center = (min + max) * 0.5f;
        Radius = Vector3.Distance(min, max) * 0.5f;
    }

    internal Material3D Material { get; }

    /// <summary>Centre of the bounding sphere, in mesh space.</summary>
    internal Vector3 Center { get; private set; }

    internal float Radius { get; private set; }

    /// <summary>The packed rest-pose vertices, kept only for primitives with morph targets.</summary>
    internal byte[]? BaseVertices { get; set; }
}

/// <summary>Which side of <see cref="Material3D.ViewTintEdge"/> a view-angle tint colours.</summary>
public enum ViewTintZone3D
{
    /// <summary>Surfaces seen at a grazing angle, where the facing value is below the edge (outside a cone around the normal).</summary>
    OutsideCone = 0,

    /// <summary>Surfaces seen head on, where the facing value is above the edge (inside the cone).</summary>
    InsideCone = 1,
}

/// <summary>The texture slots of a <see cref="Material3D"/> that <see cref="Material3D.SetTexture"/> can replace.</summary>
public enum MaterialSlot3D
{
    /// <summary>Base colour (sRGB colour; multiplied by the base colour factor).</summary>
    BaseColor = 0,

    /// <summary>Metallic (blue) and roughness (green).</summary>
    MetallicRoughness = 1,

    /// <summary>Tangent-space normal map.</summary>
    Normal = 2,

    /// <summary>Occlusion (red).</summary>
    Occlusion = 3,

    /// <summary>Emissive colour (multiplied by <see cref="Material3D.Emissive"/>).</summary>
    Emissive = 4,
}

/// <summary>
/// A material on the GPU: constants and textures bound as one group. Its <see cref="Style"/> picks physically based, cel-shaded or flat
/// lighting, and its outline settings add a silhouette line; changes apply to the next frame. Emissive light, opacity and textures can be
/// changed at any time without reloading the model.
/// </summary>
public sealed class Material3D
{
    private readonly GpuDevice _device;
    private readonly Renderer3D _renderer;
    private readonly Model3D _owner;
    private readonly BindGroupEntry[] _entries;
    private readonly bool _blendAtLoad;
    private GpuBindGroup _group;
    private MaterialConstants _constants;
    private MaterialStyle3D _style;
    private int _bands = 3;
    private float _softness = 0.04f;
    private float _highlight = 0.5f;
    private float _outlineWidth;
    private Vector3 _outlineColor = new(0.02f, 0.02f, 0.03f);
    private Vector3 _emissive;
    private float _emissiveStrength = 1f;
    private float _opacity = 1f;
    private bool _reflect;
    private bool _fogExempt;
    private float _reflectStrength = 1f;
    private Vector2 _scroll;
    private Vector3 _tintColor = Vector3.One;
    private float _tintStrength;
    private float _tintEdge = 0.66f;
    private float _tintSoftness = 0.02f;
    private float _tintPower = 1f;
    private ViewTintZone3D _tintZone;
    private float _tintOpacity = -1f;

    internal Material3D(Renderer3D renderer, Model3D owner, string name, in MaterialConstants constants, GpuBuffer buffer, GpuBindGroup group, BindGroupEntry[] entries, bool blend, bool doubleSided, bool mask)
    {
        _device = renderer.Device;
        _renderer = renderer;
        _owner = owner;
        _constants = constants;
        _entries = entries;
        _emissive = new Vector3(constants.Emissive.X, constants.Emissive.Y, constants.Emissive.Z);
        Name = name;
        Constants = buffer;
        _group = group;
        _blendAtLoad = blend;
        DoubleSided = doubleSided;
        Mask = mask;
    }

    /// <summary>The material's name in the glTF file (empty for the default material).</summary>
    public string Name { get; }

    /// <summary>Number of texture layers chosen per vertex (see <see cref="Renderer3D.CreateLayeredMaterial"/>); 0 for an ordinary material.</summary>
    public int LayerCount { get; internal set; }

    internal GpuBuffer Constants { get; }

    internal GpuBindGroup Group => _group;

    /// <summary>Drawn in the blended pass (far to near, no depth write): a glTF BLEND material, or any material made translucent with <see cref="Opacity"/>.</summary>
    internal bool Blend => _blendAtLoad || _opacity < 1f;

    internal bool DoubleSided { get; }

    /// <summary>Whether the material shows the planar reflection (strength above zero).</summary>
    internal bool Reflective => _reflect && _reflectStrength > 0f;

    /// <summary>Alpha-tested: the shadow and depth passes need the base colour texture to cut holes.</summary>
    internal bool Mask { get; }

    /// <summary>The lighting model.</summary>
    public MaterialStyle3D Style { get => _style; set => Set(ref _style, value); }

    /// <summary>Toon: number of light steps (2 to 8).</summary>
    public int ToonBands { get => _bands; set => Set(ref _bands, Math.Clamp(value, 2, 8)); }

    /// <summary>Toon: width of the transition between two steps, as a fraction of one step (0 is a hard edge).</summary>
    public float ToonSoftness { get => _softness; set => Set(ref _softness, Math.Clamp(value, 0f, 0.5f)); }

    /// <summary>Toon: strength of the hard specular highlight (0 none).</summary>
    public float ToonHighlight { get => _highlight; set => Set(ref _highlight, Math.Max(value, 0f)); }

    /// <summary>Outline thickness in pixels of the render target (0 draws none). Works with every style; it needs smooth vertex normals.</summary>
    public float OutlineWidth { get => _outlineWidth; set => Set(ref _outlineWidth, Math.Clamp(value, 0f, 32f)); }

    /// <summary>Outline colour, linear RGB.</summary>
    public Vector3 OutlineColor { get => _outlineColor; set => Set(ref _outlineColor, value); }

    /// <summary>Emitted colour, linear RGB (the file's emissive factor times its strength at load). It is multiplied by the emissive texture and by <see cref="EmissiveStrength"/>.</summary>
    public Vector3 Emissive { get => _emissive; set => Set(ref _emissive, Vector3.Max(value, Vector3.Zero)); }

    /// <summary>A multiplier on <see cref="Emissive"/> (1 by default), for pulsing or fading a glow without touching its colour.</summary>
    public float EmissiveStrength { get => _emissiveStrength; set => Set(ref _emissiveStrength, Math.Max(value, 0f)); }

    /// <summary>
    /// 1 (default) draws the material as the file says; below 1 it multiplies the alpha and moves the material to the blended pass, which sorts
    /// far to near and writes no depth, as for a glTF BLEND material. Translucent materials cast no shadows and have no outline.
    /// </summary>
    public float Opacity { get => _opacity; set => Set(ref _opacity, Math.Clamp(value, 0f, 1f)); }

    /// <summary>
    /// Opts the material in to planar reflection: its specular light comes from the scene mirrored about <see cref="Scene3D.Reflection"/>'s
    /// plane (one horizontal plane per frame) instead of the environment alone, where the mirror image has something to show. The material
    /// itself is left out of the mirror image. Meant for flat, horizontal, usually blended surfaces such as water; it affects PBR style only.
    /// Costs one extra scene pass, only while a material that opts in is drawn.
    /// </summary>
    public bool PlanarReflection { get => _reflect; set => Set(ref _reflect, value); }

    /// <summary>
    /// How much of the mirror image replaces the environment's specular light, 0 to 1 (default 1). The share also falls with roughness
    /// (it is strength times one minus roughness), so rough surfaces keep the blurred environment. The Fresnel term is the usual one: grazing views
    /// reflect more.
    /// </summary>
    public float ReflectionStrength { get => _reflectStrength; set => Set(ref _reflectStrength, float.IsNaN(value) ? 1f : Math.Clamp(value, 0f, 1f)); }

    /// <summary>
    /// A constant texture-space velocity, in texture units per second, added to every texture's coordinates of this material after its own
    /// transform: the water drifts when <see cref="Scene3D.Time"/> advances. (0, 0) by default, which changes nothing. Textures need a
    /// repeating sampler (the glTF default) to scroll without a seam.
    /// </summary>
    public Vector2 UvScroll { get => _scroll; set => Set(ref _scroll, value); }

    /// <summary>
    /// How strongly the base colour is blended toward <see cref="ViewTintColor"/> by the angle between the surface normal and the view
    /// direction, 0 to 1 (0 by default: off, and the output is identical to a material without a tint). Per pixel, with f the clamped dot
    /// product of the shading normal and the direction from this pixel to the camera (v is per fragment, not the camera's forward vector;
    /// the normal is the normal-mapped one when the material has a normal map, so the edge shimmers with ripples, and on a two-sided material it is
    /// flipped toward the viewer first, so front and back views tint alike), k = smoothstep(<see cref="ViewTintEdge"/> - <see cref="ViewTintSoftness"/>,
    /// <see cref="ViewTintEdge"/> + <see cref="ViewTintSoftness"/>, f) (a hard step at <c>ViewTintEdge</c> when the softness is 0); the weight is k
    /// for <see cref="ViewTintZone3D.InsideCone"/> and 1 - k for <see cref="ViewTintZone3D.OutsideCone"/>, raised to <see cref="ViewTintPower"/>;
    /// the colour becomes <c>lerp(base, tint, strength * weight)</c>. For a Snell's window seen from under water, set the edge to cos(48.6 degrees) = 0.66 and tint outside the cone with a small
    /// softness; for a soft Fresnel-like rim tint use an edge of 0, a softness near 1 and a power of 2 or more. Applies to the PBR and toon
    /// styles (flat and unlit surfaces have no lit normal and ignore it). Every <c>ViewTint*</c> property is a write to the material's constant buffer
    /// and nothing else: no pipeline, shader or bind group is rebuilt, so toggling the strength every frame is cheap.
    /// </summary>
    public float ViewTintStrength { get => _tintStrength; set => Set(ref _tintStrength, float.IsNaN(value) ? 0f : Math.Clamp(value, 0f, 1f)); }

    /// <summary>The colour the base colour is blended toward by <see cref="ViewTintStrength"/>, linear RGB (white by default).</summary>
    public Vector3 ViewTintColor { get => _tintColor; set => Set(ref _tintColor, Vector3.Max(value, Vector3.Zero)); }

    /// <summary>The facing value (cosine of the angle between normal and view direction, 0 to 1) at the middle of the tint's edge. Default 0.66 (about 48.6 degrees, the edge of Snell's window).</summary>
    public float ViewTintEdge { get => _tintEdge; set => Set(ref _tintEdge, float.IsNaN(value) ? 0.66f : Math.Clamp(value, 0f, 1f)); }

    /// <summary>Half the width of the edge's transition, in facing units, 0 to 1. 0 makes a sharp cone; larger values fade it. Default 0.02.</summary>
    public float ViewTintSoftness { get => _tintSoftness; set => Set(ref _tintSoftness, float.IsNaN(value) ? 0.02f : Math.Clamp(value, 0f, 1f)); }

    /// <summary>An exponent on the tint weight (default 1; at least 0.01). Above 1 pulls the tint toward its extreme, which makes a rim tint fall off like Fresnel.</summary>
    public float ViewTintPower { get => _tintPower; set => Set(ref _tintPower, float.IsNaN(value) ? 1f : Math.Clamp(value, 0.01f, 32f)); }

    /// <summary>
    /// The opacity the surface moves toward where it is tinted, 0 to 1, or any negative value (the default, -1) to leave the alpha alone:
    /// alpha becomes <c>lerp(alpha, ViewTintOpacity, strength * weight)</c>, the same share that blends the colour. Use it so water reads as a
    /// near-opaque mirror outside Snell's window and a clearer window inside. It only has an effect on a material drawn in the blended pass
    /// (a glTF BLEND material, or <see cref="Opacity"/> below 1); an opaque or cut-out material ignores it. The per-model-instance opacity still multiplies.
    /// </summary>
    public float ViewTintOpacity { get => _tintOpacity; set => Set(ref _tintOpacity, float.IsNaN(value) || value < 0f ? -1f : Math.Min(value, 1f)); }

    /// <summary>Which side of the edge is tinted (<see cref="ViewTintZone3D.OutsideCone"/> by default).</summary>
    public ViewTintZone3D ViewTintZone { get => _tintZone; set => Set(ref _tintZone, value); }

    /// <summary>
    /// Leaves the material out of <see cref="Scene3D.Fog"/> (false by default). Use it for a backdrop layer that must keep its own colours: a sky
    /// dome or skybox mesh, distant mountains painted into the sky. The material is still lit, tone mapped and depth tested as usual.
    /// </summary>
    public bool FogExempt { get => _fogExempt; set => Set(ref _fogExempt, value); }

    /// <summary>
    /// Replaces one texture of this material, for example with the target of an <see cref="Offscreen3D"/> built with <c>sampled: true</c>, so a
    /// portal window shows another view. The texture keeps being used until <see cref="ResetTexture"/>; it must outlive the frames that draw it.
    /// Rendered targets are tone-mapped already: show one through <see cref="MaterialSlot3D.Emissive"/> (base colour black) or the
    /// <see cref="MaterialStyle3D.Flat"/> style on the base colour slot. Use an <c>Rgba8UnormSrgb</c> target so sampling returns linear light.
    /// </summary>
    /// <param name="slot">Which texture to replace.</param>
    /// <param name="texture">A texture with <see cref="TextureUsage.Sampled"/>.</param>
    public void SetTexture(MaterialSlot3D slot, GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        Rebind(slot, texture);
    }

    /// <summary>Puts back the texture the file gave (or the plain white one) in a slot.</summary>
    /// <param name="slot">Which texture to restore.</param>
    public void ResetTexture(MaterialSlot3D slot) => Rebind(slot, null);

    private void Rebind(MaterialSlot3D slot, GpuTexture? texture)
    {
        var binding = (uint)slot + 1;
        var index = Array.FindIndex(_entries, e => e.Binding == binding);
        _originalTextures ??= new GpuTexture?[5];
        if (texture is null)
        {
            if (_originalTextures[(int)slot] is not { } original)
            {
                return;
            }

            _entries[index] = BindGroupEntry.ForTexture(binding, original);
            _originalTextures[(int)slot] = null;
        }
        else
        {
            _originalTextures[(int)slot] ??= _entries[index].Texture;
            _entries[index] = BindGroupEntry.ForTexture(binding, texture);
        }

        var made = _renderer.CreateMaterialGroup(_entries);
        _renderer.Retire(_group);
        _owner.Disown(_group);
        _owner.Own(made);
        _group = made;
    }

    private GpuTexture?[]? _originalTextures;

    internal Model3D OwnerModel => _owner;

    // Switches the base colour to a texture array whose layer each vertex picks (Pbr.hlsl, BaseSample).
    internal void SetLayers(GpuTexture texture, GpuSampler sampler, int count)
    {
        _constants.Flags.Z = 1;
        LayerCount = count;
        _entries[Array.FindIndex(_entries, e => e.Binding == 11)] = BindGroupEntry.ForTexture(11, texture, new TextureViewDesc { Kind = TextureViewKind.D2Array });
        _entries[Array.FindIndex(_entries, e => e.Binding == 12)] = BindGroupEntry.ForSampler(12, sampler);
        var c = _constants;
        c.StyleA = new Vector4((float)(int)_style, _bands, _softness, _highlight);
        c.Emissive = new Vector4(_emissive * _emissiveStrength, 1f - _opacity);
        _device.WriteBuffer(Constants, 0, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<MaterialConstants>(in c)));
        var made = _renderer.CreateMaterialGroup(_entries);
        _renderer.Retire(_group);
        _owner.Disown(_group);
        _owner.Own(made);
        _group = made;
    }

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        var c = _constants;
        c.StyleA = new Vector4((float)(int)_style, _bands, _softness, _highlight);
        c.StyleB = new Vector4(_outlineWidth, 0, 0, 0);
        c.OutlineColor = new Vector4(_outlineColor, 1f);
        c.Emissive = new Vector4(_emissive * _emissiveStrength, 1f - _opacity);
        c.WaterA = new Vector4(_reflect ? _reflectStrength : 0f, _scroll.X, _scroll.Y, 0f);
        c.Flags.Y = _fogExempt ? 1u : 0u;
        c.TintA = new Vector4(_tintColor, _tintStrength);
        c.TintC = new Vector4(_tintOpacity, 0f, 0f, 0f);
        c.TintB = new Vector4(_tintEdge, _tintSoftness, _tintPower, _tintZone == ViewTintZone3D.InsideCone ? 1f : 0f);
        _device.WriteBuffer(Constants, 0, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<MaterialConstants>(in c)));
    }
}

/// <summary>A glTF model uploaded to the GPU: meshes, materials and textures. Create it with <see cref="Renderer3D.Upload"/>.</summary>
public sealed class Model3D : IDisposable
{
    private readonly List<IDisposable> _owned = [];

    private bool _disposed;

    // The renderer to tell when this model is disposed (set for models made by Renderer3D.Upload).
    internal Renderer3D? Tracker { get; init; }

    internal Model3D(GltfModel source, int scene)
    {
        Source = source;
        Scene = scene;
    }

    /// <summary>The imported model.</summary>
    public GltfModel Source { get; }

    /// <summary>The glTF scene being drawn.</summary>
    public int Scene { get; }

    /// <summary>The materials of the model, in glTF order (the last one is the default material primitives without a material use).</summary>
    public IReadOnlyList<Material3D> Materials { get; internal set; } = [];

    /// <summary>The first material with this name (the glTF material name), or null. Use it to opt a loaded file's materials in to <see cref="Material3D.PlanarReflection"/> or <see cref="Material3D.UvScroll"/>.</summary>
    /// <param name="name">The material name, compared exactly.</param>
    public Material3D? FindMaterial(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var m in Materials)
        {
            if (m.Name == name)
            {
                return m;
            }
        }

        return null;
    }

    /// <summary>Sets the style of every material of the model.</summary>
    /// <param name="style">The lighting model.</param>
    public void SetStyle(MaterialStyle3D style)
    {
        foreach (var m in Materials)
        {
            m.Style = style;
        }
    }

    internal void InvalidateBounds() => _restBounds = null;

    private Matrix4x4[]? _restWorlds;
    private (Vector3 Min, Vector3 Max)? _restBounds;

    /// <summary>World matrix of every node in the rest pose.</summary>
    internal Matrix4x4[] RestWorlds
    {
        get
        {
            if (_restWorlds is null)
            {
                var worlds = new Matrix4x4[Source.Nodes.Length];
                Source.CreateRestPose().ComputeWorld(Source, worlds);
                _restWorlds = worlds;
            }

            return _restWorlds;
        }
    }

    /// <summary>Box around every drawn primitive in the rest pose.</summary>
    internal (Vector3 Min, Vector3 Max) RestBounds
    {
        get
        {
            if (_restBounds is null)
            {
                var min = new Vector3(float.MaxValue);
                var max = new Vector3(float.MinValue);
                foreach (var n in DrawNodes)
                {
                    foreach (var p in Meshes[Source.Nodes[n].Mesh]!)
                    {
                        var b = (Min: p.BoundsMin, Max: p.BoundsMax);
                        for (var c = 0; c < 8; c++)
                        {
                            var corner = new Vector3((c & 1) == 0 ? b.Min.X : b.Max.X, (c & 2) == 0 ? b.Min.Y : b.Max.Y, (c & 4) == 0 ? b.Min.Z : b.Max.Z);
                            var w = Vector3.Transform(corner, RestWorlds[n]);
                            min = Vector3.Min(min, w);
                            max = Vector3.Max(max, w);
                        }
                    }
                }

                _restBounds = min.X > max.X ? (Vector3.Zero, Vector3.Zero) : (min, max);
            }

            return _restBounds.Value;
        }
    }

    internal Primitive3D[]?[] Meshes { get; set; } = [];

    internal int[] DrawNodes { get; set; } = [];

    /// <summary>Number of triangles drawn per frame at rest.</summary>
    public int TriangleCount
    {
        get
        {
            var n = 0;
            foreach (var node in DrawNodes)
            {
                foreach (var p in Meshes[Source.Nodes[node].Mesh]!)
                {
                    n += (int)p.IndexCount / 3;
                }
            }

            return n;
        }
    }

    internal T Own<T>(T resource)
        where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    internal void Disown(IDisposable resource) => _owned.Remove(resource);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Tracker?.Untrack(this);
        foreach (var o in _owned)
        {
            o.Dispose();
        }

        _owned.Clear();
    }
}
