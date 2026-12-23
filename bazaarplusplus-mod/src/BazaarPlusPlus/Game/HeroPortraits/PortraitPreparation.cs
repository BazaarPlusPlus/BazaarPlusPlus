#nullable enable
using BazaarPlusPlus.GameInterop.HeroPortraits;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using SkinEdit;
using Spine.Unity;
using UnityEngine;

namespace BazaarPlusPlus.Game.HeroPortraits;

internal sealed class PortraitPreparation
{
    internal sealed record Prepared(
        SkeletonAnimation Source,
        PortraitComposition Composition,
        Rect Opening,
        PortraitSlotPlan Breakout,
        string Animation
    );

    private static PortraitPreset? Lookup(NativeHeroPortraitSkin skin) =>
        skin.NativeAnimated
            ? null
            : PortraitPresets.Find(skin.CharacterPrefab?.AssetGUID, skin.PortraitKey);

    internal bool HasPreparedCandidate(NativeHeroPortraitSkin skin) => Lookup(skin) != null;

    internal Prepared? Prepare(
        SpriteRenderer portrait,
        NativeHeroPortraitSkin skin,
        GameObject prefab,
        CancellationToken cancellation
    )
    {
        var preset = Lookup(skin);
        if (preset == null)
            return null;
        var sprite = portrait.sprite;
        CheckCurrent(portrait, sprite, prefab, cancellation);
        var source = FindSource(prefab);
        var data = source.skeletonDataAsset.GetSkeletonData(false);
        if (
            (!string.IsNullOrEmpty(source.initialSkinName) && source.initialSkinName != "default")
            || source.initialFlipX
            || source.initialFlipY
            || data == null
            || data.Slots.Count != preset.Slots
            || data.FindAnimation(preset.Animation) == null
            || preset.ReferencedSlots.Any(name => data.FindSlot(name) == null)
        )
            return null;
        var opening = NativePortraitFrameMask.ReadOpening(portrait);
        var inset = opening.width * PortraitFrameGeometry.SideInset;
        opening = Rect.MinMaxRect(
            opening.xMin + inset,
            opening.yMin + opening.height * PortraitFrameGeometry.BottomInset,
            opening.xMax - inset,
            opening.yMax
        );
        var frame = NativePortraitFrameMask.Normalize(opening, sprite);
        return new Prepared(
            source,
            preset.Composition,
            opening,
            preset.Plan(frame),
            preset.Animation
        );
    }

    private static void CheckCurrent(
        SpriteRenderer portrait,
        Sprite sprite,
        GameObject prefab,
        CancellationToken cancellation
    )
    {
        cancellation.ThrowIfCancellationRequested();
        if (portrait == null || portrait.sprite != sprite || prefab == null)
            throw new OperationCanceledException();
    }

    private static SkeletonAnimation FindSource(GameObject prefab)
    {
        var placement = prefab.transform.Find(ESkinPlacement.CollectionsScreen.ToString());
        if (placement == null && prefab.GetComponent<SkinEditComponent>() != null)
            throw new InvalidOperationException("The skin has no CollectionsScreen placement.");
        var source = (placement ?? prefab.transform).GetComponentInChildren<SkeletonAnimation>(
            true
        );
        if (source == null)
            throw new InvalidOperationException("The skin has no character SkeletonAnimation.");
        return source;
    }
}
