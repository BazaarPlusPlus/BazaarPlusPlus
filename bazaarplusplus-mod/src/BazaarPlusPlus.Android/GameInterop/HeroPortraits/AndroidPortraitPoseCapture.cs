using System.Globalization;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSpine;
using Il2CppSpine.Unity;
using UnityEngine;

namespace BazaarPlusPlus.Android.GameInterop.HeroPortraits;

internal static class AndroidPortraitPoseCapture
{
    internal static Skeleton CreateSkeleton(SkeletonData data, SkeletonAnimation source)
    {
        var skeleton = new Skeleton(data)
        {
            ScaleX = source.initialFlipX ? -1f : 1f,
            ScaleY = source.initialFlipY ? -1f : 1f,
        };
        if (!string.IsNullOrEmpty(source.initialSkinName))
        {
            var skin = data.FindSkin(source.initialSkinName);
            if (skin != null)
                skeleton.SetSkin(skin);
        }
        return skeleton;
    }

    internal static List<AtlasPage> Pages(SkeletonAnimation source)
    {
        var result = new List<AtlasPage>();
        var seen = new HashSet<IntPtr>();
        foreach (var asset in source.skeletonDataAsset.atlasAssets)
        {
            var pages = asset.GetAtlas().Pages;
            for (var i = 0; i < pages.Count; i++)
            {
                var page = pages[i];
                if (seen.Add(page.Pointer))
                    result.Add(page);
            }
        }
        return result;
    }

    internal static async Task<PortraitCapturedImages> CaptureImagesAsync(
        Sprite sprite,
        SkeletonAnimation source,
        CancellationToken cancellation
    )
    {
        if (!AndroidPortraitTexture.CanCapture(sprite))
            throw new NotSupportedException("Cannot read the portrait image.");
        var pages = Pages(source);
        if (pages.Count is 0 or > 4)
            throw new NotSupportedException("Unsupported portrait atlas page count.");
        var reference = await AndroidPortraitTexture.CaptureAsync(
            sprite.texture,
            sprite.rect,
            256,
            cancellation
        );
        cancellation.ThrowIfCancellationRequested();
        var images = new PortraitImage[pages.Count];
        for (var i = 0; i < pages.Count; i++)
        {
            var material = pages[i].rendererObject?.TryCast<Material>();
            if (!PortraitObject.Alive(material) || !PortraitObject.Alive(material.mainTexture))
                throw new InvalidOperationException("The portrait has no atlas texture.");
            var texture = material.mainTexture;
            images[i] = await AndroidPortraitTexture.CaptureAsync(
                texture,
                new Rect(0, 0, texture.width, texture.height),
                512,
                cancellation
            );
            cancellation.ThrowIfCancellationRequested();
        }
        return new PortraitCapturedImages(reference, images);
    }

    internal static async Task<PortraitPose[]> CaptureAsync(
        SkeletonAnimation source,
        Il2CppSpine.Animation animation,
        float[] times,
        CancellationToken cancellation,
        bool breakout
    )
    {
        var skeleton = CreateSkeleton(source.skeletonDataAsset.GetSkeletonData(false), source);
        var pages = Pages(source);
        var poses = new PortraitPose[times.Length];
        var total = 0;
        var bindings = new Dictionary<(IntPtr, int), PortraitRigBinding>();
        for (var i = 0; i < times.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!PortraitObject.Alive(source))
                throw new OperationCanceledException();
            skeleton.SetToSetupPose();
            var state = new Il2CppSpine.AnimationState(new AnimationStateData(skeleton.Data));
            state.SetAnimation(0, animation, false).TrackTime = times[i];
            state.Apply(skeleton);
            skeleton.UpdateWorldTransform(Skeleton.Physics.None);
            poses[i] = new PortraitPose(
                times[i],
                CaptureTriangles(skeleton, pages, breakout, source.useClipping, bindings),
                DrawOrder: breakout ? CaptureDrawOrder(skeleton) : null
            );
            total += poses[i].Triangles.Length;
            if (breakout && (poses[i].Triangles.Length > 10_000 || total > 250_000))
                return [new PortraitPose(0, [], false)];
            if (i + 1 < times.Length)
                await AndroidMainThread.Host.FramesAsync(1, cancellation);
        }
        return poses;
    }

    internal static PortraitTriangle[] CaptureTriangles(
        Skeleton skeleton,
        List<AtlasPage> pages,
        bool breakout,
        bool useClipping = true,
        Dictionary<(IntPtr, int), PortraitRigBinding>? bindings = null
    )
    {
        var clipper = breakout && useClipping ? new SkeletonClipping() : null;
        var triangles = new List<PortraitTriangle>();
        var quad = new Il2CppStructArray<int>(6L)
        {
            [1] = 1,
            [2] = 2,
            [3] = 2,
            [4] = 3,
        };
        var order = skeleton.DrawOrder;
        var slots = order.Items;
        for (var slotIndex = 0; slotIndex < order.Count; slotIndex++)
        {
            var slot = slots[slotIndex];
            var current = slot.Attachment;
            var clipping = clipper == null ? null : current?.TryCast<ClippingAttachment>();
            if (slot.Bone.Active && clipping != null && clipper != null)
            {
                // Like MeshGenerator, the start slot does not end its own clipping range.
                clipper.ClipStart(slot, clipping);
                continue;
            }
            try
            {
                if (!slot.Bone.Active || slot.A <= 0 || (!breakout && slot.A < 0.5f))
                    continue;
                Il2CppStructArray<float> vertices,
                    uv;
                Il2CppStructArray<int> indices;
                TextureRegion region;
                float alpha,
                    r,
                    g,
                    b;
                var attachment = current?.TryCast<RegionAttachment>();
                var mesh = current?.TryCast<MeshAttachment>();
                if (attachment != null)
                {
                    alpha = attachment.A;
                    r = attachment.R;
                    g = attachment.G;
                    b = attachment.B;
                    vertices = new Il2CppStructArray<float>(8L);
                    attachment.ComputeWorldVertices(slot, vertices, 0);
                    uv = attachment.UVs;
                    region = attachment.Region;
                    indices = quad;
                }
                else if (mesh != null)
                {
                    alpha = mesh.A;
                    r = mesh.R;
                    g = mesh.G;
                    b = mesh.B;
                    vertices = new Il2CppStructArray<float>((long)mesh.WorldVerticesLength);
                    mesh.ComputeWorldVertices(slot, 0, vertices.Length, vertices, 0, 2);
                    uv = mesh.UVs;
                    region = mesh.Region;
                    indices = mesh.Triangles;
                }
                else
                    continue;
                var atlasRegion = region?.TryCast<AtlasRegion>();
                if (alpha <= 0 || (!breakout && alpha < 0.5f) || atlasRegion == null)
                    continue;
                var pagePointer = atlasRegion.page.Pointer;
                var page = pages.FindIndex(p => p.Pointer == pagePointer);
                if (page < 0)
                    continue;
                var opacity = slot.A * alpha;
                var eligible =
                    slot.Data.BlendMode == Il2CppSpine.BlendMode.Normal
                    && attachment?.Sequence == null
                    && mesh?.Sequence == null
                    && opacity >= 0.98f
                    && Math.Abs(slot.R * r - 1) < 0.01f
                    && Math.Abs(slot.G * g - 1) < 0.01f
                    && Math.Abs(slot.B * b - 1) < 0.01f;
                var part = PartKey(slot.Data.Index, slot.Attachment.Name);
                PortraitRigBinding? rig = null;
                if (breakout)
                {
                    var key = (slot.Attachment.Pointer, slot.Data.Index);
                    if (bindings == null || !bindings.TryGetValue(key, out rig))
                    {
                        rig = Bind(slot, skeleton.Data);
                        bindings?.Add(key, rig);
                    }
                }
                Il2CppArrayBase<float> positions = vertices,
                    coordinates = uv;
                Il2CppArrayBase<int> faces = indices;
                var indexCount = indices.Length;
                if (clipper?.IsClipping == true)
                {
                    clipper.ClipTriangles(vertices, indices, indexCount, uv);
                    positions = clipper.ClippedVertices.Items;
                    coordinates = clipper.ClippedUVs.Items;
                    faces = clipper.ClippedTriangles.Items;
                    indexCount = clipper.ClippedTriangles.Count;
                }
                for (var i = 0; i < indexCount; i += 3)
                {
                    var a = faces[i] * 2;
                    var bi = faces[i + 1] * 2;
                    var c = faces[i + 2] * 2;
                    triangles.Add(
                        new PortraitTriangle(
                            page,
                            new PortraitPoint(positions[a], positions[a + 1]),
                            new PortraitPoint(positions[bi], positions[bi + 1]),
                            new PortraitPoint(positions[c], positions[c + 1]),
                            new PortraitPoint(coordinates[a], coordinates[a + 1]),
                            new PortraitPoint(coordinates[bi], coordinates[bi + 1]),
                            new PortraitPoint(coordinates[c], coordinates[c + 1]),
                            part,
                            opacity,
                            eligible,
                            rig
                        )
                    );
                }
            }
            finally
            {
                // End slots still terminate a clip when inactive, transparent or untextured.
                clipper?.ClipEnd(slot);
            }
        }
        clipper?.ClipEnd();
        return triangles.ToArray();
    }

    internal static bool Drawable(Slot slot)
    {
        if (!slot.Bone.Active || slot.A <= 0)
            return false;
        var attachment = slot.Attachment;
        return attachment?.TryCast<RegionAttachment>()?.A > 0
            || attachment?.TryCast<MeshAttachment>()?.A > 0;
    }

    private static string[] CaptureDrawOrder(Skeleton skeleton)
    {
        var result = new List<string>();
        var order = skeleton.DrawOrder;
        var slots = order.Items;
        for (var i = 0; i < order.Count; i++)
        {
            var slot = slots[i];
            if (Drawable(slot))
                result.Add(PartKey(slot.Data.Index, slot.Attachment.Name));
        }
        return result.ToArray();
    }

    private static PortraitRigBinding Bind(Slot slot, SkeletonData data)
    {
        var weights = new Dictionary<int, float>();
        var mesh = slot.Attachment?.TryCast<VertexAttachment>();
        var bones = mesh?.Bones;
        if (bones != null)
        {
            var vertices = mesh!.Vertices;
            var vertex = 0;
            for (var i = 0; i < bones.Length; )
            {
                var count = bones[i++];
                for (var j = 0; j < count; j++)
                {
                    var bone = bones[i++];
                    var weight = vertices[vertex + 2];
                    vertex += 3;
                    weights.TryGetValue(bone, out var previous);
                    weights[bone] = previous + weight;
                }
            }
        }
        else
            weights[slot.Bone.Data.Index] = 1;
        var influences = new List<PortraitBoneInfluence>();
        foreach (var influence in weights)
        {
            var ancestors = new List<int>();
            for (var bone = data.Bones.Items[influence.Key]; bone != null; bone = bone.Parent)
                ancestors.Add(bone.Index);
            influences.Add(new PortraitBoneInfluence(influence.Value, ancestors.ToArray()));
        }
        return new PortraitRigBinding(influences.ToArray());
    }

    internal static string PartKey(int slot, string attachment) =>
        slot.ToString(CultureInfo.InvariantCulture) + ":" + attachment;
}
