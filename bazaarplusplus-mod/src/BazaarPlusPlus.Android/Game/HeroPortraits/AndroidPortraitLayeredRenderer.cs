using BazaarPlusPlus.Android.GameInterop.HeroPortraits;
using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSpine;
using Il2CppSpine.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using Float2 = System.Numerics.Vector2;
using Float3 = System.Numerics.Vector3;
using Float4 = System.Numerics.Vector4;
using NativeCollections = Il2CppSystem.Collections.Generic;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.Game.HeroPortraits;

// A disjoint GPU mask keeps the breakout mesh out of the strict interior that the native renderer owns.
internal sealed class AndroidPortraitLayeredRenderer : IDisposable
{
    private const int MaxVertices = 100_000;

    private readonly record struct Key(Layout Layout, Float2 A, Float2 B, Float2 C);

    private readonly record struct Weighted(Float3 Weights, Float2 Uv);

    private sealed record Template(Key Key, Weighted[] Vertices);

    private readonly SkeletonAnimation _skeleton;
    private readonly UpdateBonesDelegate _updateRoles;
    private readonly SkeletonRenderer.InstructionDelegate _render;
    private readonly MeshGenerator _generator = new();
    private readonly SkeletonRendererInstruction _instruction = new();
    private readonly NativeCollections.List<Slot> _separators = new();
    private readonly List<(SubmeshInstruction Instruction, Layout Layout)> _items = new();
    private readonly Dictionary<int, Material> _materialsBySource = new();
    private readonly Dictionary<Key, LinkedListNode<Template>> _cache = new();
    private readonly LinkedList<Template> _recent = new();
    private readonly Mesh _source;
    private readonly Mesh _mesh;
    private readonly MeshRenderer _renderer;
    private readonly GameObject _object,
        _ringObject;
    private readonly Sprite _ring;
    private readonly Dictionary<string, Layout> _regions;
    private readonly Dictionary<IntPtr, int> _pages;
    private readonly Dictionary<(IntPtr, int), Layout?> _attachments = new();
    private readonly Plane _bottom;
    private readonly PortraitFrameGeometry _opening;
    private readonly PortraitComposition _fit;
    private readonly NativeCollections.List<Vector3> _positions = new(),
        _normals = new(),
        _sourceNormals = new();
    private readonly NativeCollections.List<Vector2> _uvs = new(),
        _uv2 = new(),
        _uv3 = new();
    private readonly NativeCollections.List<Vector4> _tangents = new(),
        _sourceTangents = new();
    private readonly NativeCollections.List<Color32> _colors = new();
    private readonly NativeCollections.List<Material> _materials = new();
    private readonly List<NativeCollections.List<int>> _triangles = new();
    private readonly List<Weighted> _weights = new();
    private readonly MaterialPropertyBlock _properties = new();
    private readonly Vertex[] _a = new Vertex[64],
        _b = new Vertex[64],
        _outside = new Vertex[64];
    private readonly Vertex[] _boxA = new Vertex[64],
        _boxB = new Vertex[64];
    private int _submesh,
        _work,
        _cachedVertices;
    private bool _disposed,
        _suppressed = true;

    internal bool Failed { get; private set; }
    internal int PartCount => _positions.Count == 0 ? 1 : 2;

    // In the interop assemblies even Unity vector arithmetic invokes IL2CPP.
    // Clip and interpolate with managed vectors, crossing only at the mesh buffers.
    private static Float2 Read(Vector2 v) => new(v.x, v.y);

    private static Float3 Read(Vector3 v) => new(v.x, v.y, v.z);

    private static Float4 Read(Vector4 v) => new(v.x, v.y, v.z, v.w);

    private static Float4 Read(Color32 color) => new(color.r, color.g, color.b, color.a);

    private static Vector2 Write(Float2 v) => new() { x = v.X, y = v.Y };

    private static Vector3 Write(Float3 v) =>
        new()
        {
            x = v.X,
            y = v.Y,
            z = v.Z,
        };

    private static Vector4 Write(Float4 v) =>
        new()
        {
            x = v.X,
            y = v.Y,
            z = v.Z,
            w = v.W,
        };

    private static Color32 WriteColor(Float4 color)
    {
        static byte Channel(float value) => (byte)Math.Clamp(MathF.Round(value), 0, 255);
        return new Color32
        {
            r = Channel(color.X),
            g = Channel(color.Y),
            b = Channel(color.Z),
            a = Channel(color.W),
        };
    }

    private readonly struct Plane(float a, float b, float c, bool uv = false)
    {
        internal float Distance(Vertex p) =>
            uv ? a * p.Uv.X + b * p.Uv.Y + c : a * p.Position.X + b * p.Position.Y + c;
    }

    private struct Vertex
    {
        internal Float3 Position,
            Normal;
        internal Float2 Uv,
            Uv2,
            Uv3;
        internal Float4 Tangent;
        internal Float4 Color;

        internal static Vertex Lerp(Vertex a, Vertex b, float t) =>
            new()
            {
                Position = Float3.Lerp(a.Position, b.Position, t),
                Normal = Float3.Lerp(a.Normal, b.Normal, t),
                Uv = Float2.Lerp(a.Uv, b.Uv, t),
                Uv2 = Float2.Lerp(a.Uv2, b.Uv2, t),
                Uv3 = Float2.Lerp(a.Uv3, b.Uv3, t),
                Tangent = Float4.Lerp(a.Tangent, b.Tangent, t),
                Color = Float4.Lerp(a.Color, b.Color, t),
            };

        internal static Vertex Apply(
            Weighted p,
            Vertex a,
            Vertex b,
            Vertex c,
            MeshGenerator.Settings settings
        )
        {
            var w = p.Weights;
            return new Vertex
            {
                Position = a.Position * w.X + b.Position * w.Y + c.Position * w.Z,
                Uv = p.Uv,
                Color = a.Color * w.X + b.Color * w.Y + c.Color * w.Z,
                Uv2 = settings.tintBlack ? a.Uv2 * w.X + b.Uv2 * w.Y + c.Uv2 * w.Z : default,
                Uv3 = settings.tintBlack ? a.Uv3 * w.X + b.Uv3 * w.Y + c.Uv3 * w.Z : default,
                Normal = settings.addNormals
                    ? a.Normal * w.X + b.Normal * w.Y + c.Normal * w.Z
                    : default,
                Tangent = settings.calculateTangents
                    ? a.Tangent * w.X + b.Tangent * w.Y + c.Tangent * w.Z
                    : default,
            };
        }
    }

    private sealed class Layout
    {
        internal readonly PortraitBreakoutRegion Region;
        internal readonly PortraitFrameGeometry[] Rectangles;
        internal readonly List<int>[] Rows = Enumerable
            .Range(0, 16)
            .Select(_ => new List<int>())
            .ToArray();
        internal readonly uint[] Seen;
        internal uint Stamp;

        internal Layout(PortraitBreakoutRegion region)
        {
            Region = region;
            Rectangles = region.Rectangles();
            Seen = new uint[Rectangles.Length];
            for (var i = 0; i < Rectangles.Length; i++)
            for (var row = Row(Rectangles[i].Bottom); row <= Row(Rectangles[i].Top); row++)
                Rows[row].Add(i);
        }

        internal int Row(float v) =>
            Math.Max(0, Math.Min(15, (int)((v - Region.Uv.Bottom) * 16 / Region.Uv.Height)));
    }

    private AndroidPortraitLayeredRenderer(
        SkeletonAnimation skeleton,
        PortraitBreakoutPlan plan,
        PortraitComposition fit
    )
    {
        _skeleton = skeleton;
        _updateRoles =
            DelegateSupport.ConvertDelegate<UpdateBonesDelegate>(
                (Action<ISkeletonAnimation>)UpdateRoles
            )
            ?? throw new InvalidOperationException("Could not bind the portrait update callback.");
        _render =
            DelegateSupport.ConvertDelegate<SkeletonRenderer.InstructionDelegate>(
                (Action<SkeletonRendererInstruction>)Render
            ) ?? throw new InvalidOperationException("Could not bind the portrait mesh callback.");
        _opening = plan.Frame;
        _fit = fit;
        _regions = plan.Regions.ToDictionary(
            r => r.Part,
            r => new Layout(r),
            StringComparer.Ordinal
        );
        _pages = AndroidPortraitPoseCapture
            .Pages(skeleton)
            .Select((page, i) => (page, i))
            .ToDictionary(p => p.page.Pointer, p => p.i);
        _bottom = new Plane(0, fit.Scale, fit.Y - plan.Frame.Bottom - plan.Frame.Height * 0.08f);
        try
        {
            _source = new Mesh { name = "BPP_PortraitNativeGeometry" };
            _mesh = new Mesh
            {
                name = "BPP_PortraitRegionGeometry",
                indexFormat = IndexFormat.UInt32,
            };
            _object = new GameObject("BPP_PortraitRegions");
            _object.layer = skeleton.gameObject.layer;
            _object.transform.SetParent(skeleton.transform, false);
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.sortingLayerID = 0;
            _renderer.sortingOrder = 2;
            _renderer.forceRenderingOff = true;
            _ring = CreateRing(plan.Frame, fit, out var bounds);
            _ringObject = new GameObject("BPP_PortraitExteriorMask");
            _ringObject.layer = skeleton.gameObject.layer;
            _ringObject.transform.SetParent(skeleton.transform, false);
            _ringObject.transform.localPosition = bounds.center;
            _ringObject.transform.localScale = new Vector3(bounds.width, bounds.height, 1);
            var mask = _ringObject.AddComponent<SpriteMask>();
            mask.sprite = _ring;
            mask.alphaCutoff = 0.5f;
            mask.isCustomRangeActive = true;
            mask.frontSortingLayerID = mask.backSortingLayerID = 0;
            mask.frontSortingOrder = 3;
            mask.backSortingOrder = 1;
            _mesh.MarkDynamic();
            _source.MarkDynamic();
        }
        catch
        {
            DestroyGeometry();
            throw;
        }
    }

    internal static AndroidPortraitLayeredRenderer? TryCreate(
        SkeletonAnimation skeleton,
        PortraitBreakoutPlan plan,
        PortraitComposition fit
    )
    {
        if (plan.Regions.Length == 0)
            return null;
        var view = new AndroidPortraitLayeredRenderer(skeleton, plan, fit);
        try
        {
            skeleton.singleSubmesh = false;
            skeleton.disableRenderingOnOverride = false;
            skeleton.GetComponent<MeshRenderer>().enabled = true;
            skeleton.updateWhenInvisible = UpdateMode.FullUpdate;
            skeleton.add_UpdateComplete(view._updateRoles);
            skeleton.add_GenerateMeshOverride(view._render);
            view.RefreshRoles();
            skeleton.LateUpdateMesh();
            if (view.Failed)
                throw new InvalidOperationException(
                    "The portrait region geometry could not be built."
                );
            return view;
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }

    internal void SuppressRendering(bool suppress)
    {
        _suppressed = suppress;
        if (PortraitObject.Alive(_renderer))
            _renderer.forceRenderingOff = suppress || Failed;
    }

    private void UpdateRoles(ISkeletonAnimation animation)
    {
        if (_disposed || Failed)
            return;
        try
        {
            RefreshRoles();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void RefreshRoles()
    {
        _separators.Clear();
        Layout? previous = null;
        var first = true;
        var order = _skeleton.Skeleton.DrawOrder;
        var items = order.Items;
        for (var i = 0; i < order.Count; i++)
        {
            var slot = items[i];
            if (AndroidPortraitPoseCapture.Drawable(slot))
            {
                var current = Region(slot);
                if (!first && !ReferenceEquals(previous, current))
                    _separators.Add(slot);
                previous = current;
                first = false;
            }
        }
    }

    private Layout? Region(Slot slot)
    {
        var key = (slot.Attachment.Pointer, slot.Data.Index);
        if (!_attachments.TryGetValue(key, out var layout))
        {
            _regions.TryGetValue(
                AndroidPortraitPoseCapture.PartKey(slot.Data.Index, slot.Attachment.Name),
                out layout
            );
            _attachments.Add(key, layout);
        }
        if (layout == null)
            return null;
        var attachment = slot.Attachment;
        var quad = attachment.TryCast<RegionAttachment>();
        var mesh = attachment.TryCast<MeshAttachment>();
        if (quad?.Sequence != null || mesh?.Sequence != null)
            return null;
        var region = (quad?.Region ?? mesh?.Region)?.TryCast<AtlasRegion>();
        return
            region != null
            && _pages.TryGetValue(region.page.Pointer, out var page)
            && page == layout.Region.Page
            ? layout
            : null;
    }

    private void Render(SkeletonRendererInstruction _)
    {
        if (_disposed || Failed)
            return;
        try
        {
            var settings = new MeshGenerator.Settings
            {
                pmaVertexColors = _skeleton.pmaVertexColors,
                zSpacing = _skeleton.zSpacing,
                useClipping = _skeleton.useClipping,
                tintBlack = _skeleton.tintBlack,
                calculateTangents = _skeleton.calculateTangents,
                addNormals = _skeleton.addNormals,
            };
            _generator.settings = settings;
            MeshGenerator.GenerateSkeletonRendererInstruction(
                _instruction,
                _skeleton.Skeleton,
                _skeleton.CustomSlotMaterials,
                _separators,
                true
            );
            if (_skeleton.CustomMaterialOverride.Count != 0)
                MeshGenerator.TryReplaceMaterials(
                    _instruction.submeshInstructions,
                    _skeleton.CustomMaterialOverride
                );
            _generator.Begin();
            _items.Clear();
            var instructions = _instruction.submeshInstructions;
            var instructionItems = instructions.Items;
            var slots = _skeleton.Skeleton.DrawOrder.Items;
            for (var i = 0; i < instructions.Count; i++)
            {
                var item = instructionItems[i];
                if (item.rawVertexCount == 0 || !PortraitObject.Alive(item.material))
                    continue;
                Layout? layout = null;
                var count = 0;
                for (var slot = item.startSlot; slot < item.endSlot; slot++)
                    if (AndroidPortraitPoseCapture.Drawable(slots[slot]))
                    {
                        layout = Region(slots[slot]);
                        count++;
                    }
                if (count != 1 || layout == null)
                    continue;
                _generator.AddSubmesh(item, true);
                _items.Add((item, layout));
            }
            if (_items.Count == 0)
            {
                _mesh.Clear();
                return;
            }
            if (_generator.VertexCount > 30_000 || instructions.Count > 1024)
                throw new InvalidOperationException("Portrait source geometry exceeds its limit.");
            if (settings.addNormals || settings.calculateTangents)
            {
                _generator.FillVertexData(_source);
                _generator.FillTriangles(_source);
                _generator.FillLateVertexData(_source);
                if (settings.addNormals)
                    _source.GetNormals(_sourceNormals);
                if (settings.calculateTangents)
                    _source.GetTangents(_sourceTangents);
            }
            _work = 0;
            _positions.Clear();
            _uvs.Clear();
            _colors.Clear();
            _uv2.Clear();
            _uv3.Clear();
            _normals.Clear();
            _tangents.Clear();
            _materials.Clear();
            foreach (var indices in _triangles)
                indices.Clear();
            // Interop properties return native proxies. Fetch them once per mesh,
            // outside the per-triangle clipping and interpolation loops.
            var buffers = _generator.Buffers;
            var positions = buffers.vertexBuffer;
            var uvs = buffers.uvBuffer;
            var colors = buffers.colorBuffer;
            var dark2 = settings.tintBlack ? _generator.UV2 : null;
            var dark3 = settings.tintBlack ? _generator.UV3 : null;
            Vertex ReadVertex(int id) =>
                new()
                {
                    Position = Read(positions[id]),
                    Uv = Read(uvs[id]),
                    Color = Read(colors[id]),
                    Uv2 = dark2 == null ? default : Read(dark2[id]),
                    Uv3 = dark3 == null ? default : Read(dark3[id]),
                    Normal = settings.addNormals ? Read(_sourceNormals[id]) : default,
                    Tangent = settings.calculateTangents ? Read(_sourceTangents[id]) : default,
                };
            for (var sub = 0; sub < _items.Count; sub++)
            {
                var (item, layout) = _items[sub];
                var indices = _generator.submeshes.Items[sub];
                var indexCount = indices.Count;
                if (indexCount == 0)
                    continue;
                var material = Masked(item.material);
                if (
                    _materials.Count == 0
                    || !PortraitObject.Same(_materials[_materials.Count - 1], material)
                )
                {
                    _materials.Add(material);
                    while (_triangles.Count < _materials.Count)
                        _triangles.Add(new NativeCollections.List<int>());
                }
                _submesh = _materials.Count - 1;
                var faces = indices.Items;
                for (var i = 0; i < indexCount; i += 3)
                {
                    if (
                        Inside(positions[faces[i]])
                        && Inside(positions[faces[i + 1]])
                        && Inside(positions[faces[i + 2]])
                    )
                        continue;
                    var a = ReadVertex(faces[i]);
                    var b = ReadVertex(faces[i + 1]);
                    var c = ReadVertex(faces[i + 2]);
                    var template = GetTemplate(new Key(layout, a.Uv, b.Uv, c.Uv));
                    for (var vertex = 0; vertex < template.Length; vertex += 3)
                    {
                        for (var corner = 0; corner < 3; corner++)
                            _a[corner] = Vertex.Apply(template[vertex + corner], a, b, c, settings);
                        var count = layout.Region.BottomCrop ? Clip(_a, 3, _b, _bottom, true) : 3;
                        Emit(layout.Region.BottomCrop ? _b : _a, count, settings);
                    }
                }
            }
            _mesh.Clear();
            _mesh.SetVertices(_positions);
            _mesh.SetUVs(0, _uvs);
            _mesh.SetColors(_colors);
            if (settings.tintBlack)
            {
                _mesh.SetUVs(1, _uv2);
                _mesh.SetUVs(2, _uv3);
            }
            if (settings.addNormals)
                _mesh.SetNormals(_normals);
            if (settings.calculateTangents)
                _mesh.SetTangents(_tangents);
            _mesh.subMeshCount = _materials.Count;
            for (var i = 0; i < _materials.Count; i++)
                _mesh.SetTriangles(_triangles[i], i, false);
            _mesh.RecalculateBounds();
            _renderer.SetSharedMaterials(_materials);
            var main = _skeleton.GetComponent<MeshRenderer>();
            if (main.HasPropertyBlock())
            {
                main.GetPropertyBlock(_properties);
                if (_properties.HasFloat(Shader.PropertyToID("_StencilComp")))
                    throw new InvalidOperationException(
                        "Portrait property block overrides its mask."
                    );
                _renderer.SetPropertyBlock(_properties);
            }
            else
                _renderer.SetPropertyBlock(null);
            _renderer.forceRenderingOff = _suppressed;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void Fail(Exception ex)
    {
        Failed = true;
        if (PortraitObject.Alive(_renderer))
            _renderer.forceRenderingOff = true;
        if (PortraitObject.Alive(_mesh))
            _mesh.Clear();
        BppLog.DebugEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.hero_portrait.mesh_failed"),
            ex,
            () => []
        );
    }

    private bool Inside(Vector3 position) =>
        _opening.Contains(position.x * _fit.Scale + _fit.X, position.y * _fit.Scale + _fit.Y);

    private Weighted[] GetTemplate(Key key)
    {
        if (_cache.TryGetValue(key, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Vertices;
        }
        _weights.Clear();
        _a[0] = new Vertex { Position = Float3.UnitX, Uv = key.A };
        _a[1] = new Vertex { Position = Float3.UnitY, Uv = key.B };
        _a[2] = new Vertex { Position = Float3.UnitZ, Uv = key.C };
        var minX = Math.Min(key.A.X, Math.Min(key.B.X, key.C.X));
        var maxX = Math.Max(key.A.X, Math.Max(key.B.X, key.C.X));
        var minY = Math.Min(key.A.Y, Math.Min(key.B.Y, key.C.Y));
        var maxY = Math.Max(key.A.Y, Math.Max(key.B.Y, key.C.Y));
        var layout = key.Layout;
        if (++layout.Stamp == 0)
        {
            Array.Clear(layout.Seen, 0, layout.Seen.Length);
            layout.Stamp = 1;
        }
        for (var row = layout.Row(minY); row <= layout.Row(maxY); row++)
            foreach (var id in layout.Rows[row])
            {
                if (++_work > 500_000)
                    throw new InvalidOperationException(
                        "Portrait clipping work exceeds its limit."
                    );
                if (layout.Seen[id] == layout.Stamp)
                    continue;
                layout.Seen[id] = layout.Stamp;
                var r = layout.Rectangles[id];
                if (r.Right <= minX || r.Left >= maxX || r.Top <= minY || r.Bottom >= maxY)
                    continue;
                Array.Copy(_a, _boxA, 3);
                var count = Clip(_boxA, 3, _boxB, new Plane(1, 0, -r.Left, true), true);
                count = Clip(_boxB, count, _boxA, new Plane(-1, 0, r.Right, true), true);
                count = Clip(_boxA, count, _boxB, new Plane(0, 1, -r.Bottom, true), true);
                count = Clip(_boxB, count, _boxA, new Plane(0, -1, r.Top, true), true);
                for (var i = 1; i < count - 1; i++)
                {
                    _weights.Add(new(_boxA[0].Position, _boxA[0].Uv));
                    _weights.Add(new(_boxA[i].Position, _boxA[i].Uv));
                    _weights.Add(new(_boxA[i + 1].Position, _boxA[i + 1].Uv));
                }
            }
        var vertices = _weights.ToArray();
        // A moving native clip can keep producing new UV keys, so evict old templates to keep animation running.
        if (vertices.Length <= MaxVertices)
        {
            while (_recent.Count >= 8192 || _cachedVertices + vertices.Length > MaxVertices)
            {
                var last = _recent.Last!;
                _cachedVertices -= last.Value.Vertices.Length;
                _cache.Remove(last.Value.Key);
                _recent.RemoveLast();
            }
            _cachedVertices += vertices.Length;
            _cache.Add(key, _recent.AddFirst(new Template(key, vertices)));
        }
        return vertices;
    }

    private Sprite CreateRing(PortraitFrameGeometry frame, PortraitComposition fit, out Rect bounds)
    {
        var points = new List<PortraitPoint>
        {
            new(frame.Left + frame.Bevel, frame.Bottom),
            new(frame.Right - frame.Bevel, frame.Bottom),
            new(frame.Right, frame.Bottom + frame.Bevel),
        };
        for (var i = PortraitFrameGeometry.ArchSegments; i >= 0; i--)
        {
            var x = frame.Left + frame.Width * i / PortraitFrameGeometry.ArchSegments;
            points.Add(new(x, frame.Roof(x)));
        }
        points.Add(new(frame.Left, frame.Bottom + frame.Bevel));
        var planes = points
            .Select(
                (p, i) =>
                {
                    var next = points[(i + 1) % points.Count];
                    var a = -(next.Y - p.Y);
                    var b = next.X - p.X;
                    return new Plane(
                        a * fit.Scale,
                        b * fit.Scale,
                        a * (fit.X - p.X) + b * (fit.Y - p.Y)
                    );
                }
            )
            .ToArray();
        bounds = Rect.MinMaxRect(
            (frame.Left - frame.Width * PortraitBreakoutPlan.SideLimit - fit.X) / fit.Scale,
            (frame.Bottom - fit.Y) / fit.Scale,
            (frame.Right + frame.Width * PortraitBreakoutPlan.SideLimit - fit.X) / fit.Scale,
            (frame.Top + frame.Height * PortraitBreakoutPlan.TopLimit - fit.Y) / fit.Scale
        );
        var rectangle = bounds;
        var vertices = new List<Vector2>();
        var triangles = new List<ushort>();
        void Add(Vertex[] polygon, int count)
        {
            if (count < 3)
                return;
            var start = vertices.Count;
            for (var i = 0; i < count; i++)
                vertices.Add(
                    new Vector2(
                        (polygon[i].Position.X - rectangle.xMin)
                            / rectangle.width
                            * Texture2D.whiteTexture.width,
                        (polygon[i].Position.Y - rectangle.yMin)
                            / rectangle.height
                            * Texture2D.whiteTexture.height
                    )
                );
            for (var i = 1; i < count - 1; i++)
            {
                triangles.Add((ushort)start);
                triangles.Add((ushort)(start + i));
                triangles.Add((ushort)(start + i + 1));
            }
        }
        var corners = new[]
        {
            new Float3(bounds.xMin, bounds.yMin, 0),
            new Float3(bounds.xMax, bounds.yMin, 0),
            new Float3(bounds.xMax, bounds.yMax, 0),
            new Float3(bounds.xMin, bounds.yMax, 0),
        };
        foreach (var indices in new[] { new[] { 0, 1, 2 }, new[] { 2, 3, 0 } })
        {
            for (var i = 0; i < 3; i++)
                _a[i] = new Vertex { Position = corners[indices[i]] };
            var a = _a;
            var b = _b;
            var count = 3;
            foreach (var plane in planes)
            {
                Add(_outside, Clip(a, count, _outside, plane, false));
                count = Clip(a, count, b, plane, true);
                (a, b) = (b, a);
                if (count < 3)
                    break;
            }
        }
        var texture = Texture2D.whiteTexture;
        var sprite = Sprite.Create(
            texture,
            new Rect(0, 0, texture.width, texture.height),
            new Vector2(0.5f, 0.5f),
            texture.width
        );
        try
        {
            sprite.name = "BPP_PortraitExteriorMask";
            var pointsArray = new Il2CppStructArray<Vector2>((long)vertices.Count);
            var indicesArray = new Il2CppStructArray<ushort>((long)triangles.Count);
            for (var i = 0; i < vertices.Count; i++)
                pointsArray[i] = vertices[i];
            for (var i = 0; i < triangles.Count; i++)
                indicesArray[i] = triangles[i];
            sprite.OverrideGeometry(pointsArray, indicesArray);
            return sprite;
        }
        catch
        {
            Object.Destroy(sprite);
            throw;
        }
    }

    private int Clip(Vertex[] input, int count, Vertex[] output, Plane plane, bool inside)
    {
        if (count == 0)
            return 0;
        _work += count;
        if (_work > 500_000)
            throw new InvalidOperationException("Portrait clipping work exceeds its limit.");
        var size = 0;
        var previous = input[count - 1];
        var pd = plane.Distance(previous) * (inside ? 1 : -1);
        for (var i = 0; i < count; i++)
        {
            var current = input[i];
            var cd = plane.Distance(current) * (inside ? 1 : -1);
            if ((pd >= 0) != (cd >= 0))
                output[size++] = Vertex.Lerp(previous, current, pd / (pd - cd));
            if (cd >= 0)
                output[size++] = current;
            previous = current;
            pd = cd;
        }
        return size;
    }

    private void Emit(Vertex[] polygon, int count, MeshGenerator.Settings settings)
    {
        if (count < 3)
            return;
        if (_positions.Count + count > MaxVertices)
            throw new InvalidOperationException("Portrait region geometry exceeds its limit.");
        var start = _positions.Count;
        for (var i = 0; i < count; i++)
        {
            var v = polygon[i];
            _positions.Add(Write(v.Position));
            _uvs.Add(Write(v.Uv));
            _colors.Add(WriteColor(v.Color));
            if (settings.tintBlack)
            {
                _uv2.Add(Write(v.Uv2));
                _uv3.Add(Write(v.Uv3));
            }
            if (settings.addNormals)
                _normals.Add(Write(v.Normal));
            if (settings.calculateTangents)
                _tangents.Add(Write(v.Tangent));
        }
        for (var i = 1; i < count - 1; i++)
        {
            _triangles[_submesh].Add(start);
            _triangles[_submesh].Add(start + i);
            _triangles[_submesh].Add(start + i + 1);
        }
    }

    private Material Masked(Material source)
    {
        var id = source.GetInstanceID();
        if (_materialsBySource.TryGetValue(id, out var material) && PortraitObject.Alive(material))
            return material;
        if (!source.HasProperty("_StencilComp"))
            throw new InvalidOperationException("The portrait material does not support masks.");
        material = new Material(source);
        material.SetFloat("_StencilComp", (float)CompareFunction.LessEqual);
        _materialsBySource[id] = material;
        return material;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (PortraitObject.Alive(_skeleton))
        {
            _skeleton.remove_UpdateComplete(_updateRoles);
            _skeleton.remove_GenerateMeshOverride(_render);
        }
        DestroyGeometry();
        foreach (var material in _materialsBySource.Values)
            PortraitObject.Destroy(material);
        _cache.Clear();
        _recent.Clear();
        _materialsBySource.Clear();
    }

    private void DestroyGeometry()
    {
        PortraitObject.Destroy(_object);
        PortraitObject.Destroy(_ringObject);
        PortraitObject.Destroy(_ring);
        PortraitObject.Destroy(_mesh);
        PortraitObject.Destroy(_source);
    }
}
