using BazaarPlusPlus.Android.GameInterop.HeroPortraits;
using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using Il2CppInterop.Runtime;
using Il2CppSpine.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.Game.HeroPortraits;

// Native swaps, bounds, inspection, and interaction still rely on the original sprite.
internal sealed class AndroidAnimatedHeroPortrait : IDisposable
{
    private readonly SpriteRenderer _portrait;
    private readonly Sprite _sprite;
    private readonly bool _originalPortraitEnabled;
    private readonly GameObject _root;
    private readonly SortingGroup _sortingGroup;
    private readonly Dictionary<int, Material> _ownedMaskMaterials = new();
    private SkeletonRenderer.SkeletonRendererDelegate? _trackMaskMaterials;
    internal string SkinName { get; private set; } = "";
    private SkeletonAnimation? _skeleton;
    private MeshRenderer? _renderer;
    private SpriteMask? _mask;
    private Sprite? _maskSprite;
    private AndroidPortraitLayeredRenderer? _layers;
    private bool _disposed;
    private bool _published;
    private bool _renderSuppressed = true;
    private readonly PortraitPublicationState _publication = new();
    private bool _directAppearance;
    private bool _ownsInitialSuppression;

    internal PortraitComposition Composition { get; }
    internal bool Layered => _layers != null;
    internal int RenderParts => _layers?.PartCount ?? 1;

    private AndroidAnimatedHeroPortrait(
        SpriteRenderer portrait,
        PortraitComposition composition,
        bool? originalPortraitEnabled,
        bool directAppearance
    )
    {
        Composition = composition;
        _portrait = portrait;
        _sprite = portrait.sprite;
        _originalPortraitEnabled = originalPortraitEnabled ?? portrait.enabled;
        _directAppearance = directAppearance;
        _root = new GameObject("BPP_AnimatedHeroPortrait");
        try
        {
            _root.transform.SetParent(portrait.transform, false);
            _root.SetActive(false);
            _root.layer = portrait.gameObject.layer;
            _sortingGroup = _root.AddComponent<SortingGroup>();
        }
        catch
        {
            PortraitObject.Destroy(_root);
            throw;
        }
    }

    internal static AndroidAnimatedHeroPortrait Create(
        SpriteRenderer portrait,
        AndroidHeroPortraitSkin skin,
        AndroidPortraitPreparation.Prepared prepared,
        bool? originalPortraitEnabled = null,
        Func<bool>? keepStaticHidden = null
    )
    {
        var view = new AndroidAnimatedHeroPortrait(
            portrait,
            prepared.Composition,
            originalPortraitEnabled,
            keepStaticHidden?.Invoke() == true
        );
        try
        {
            view.Build(
                skin,
                prepared.Source,
                prepared.Composition,
                prepared.Opening,
                prepared.Breakout
            );
            return view;
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }

    private void Build(
        AndroidHeroPortraitSkin skin,
        SkeletonAnimation source,
        PortraitComposition composition,
        Rect opening,
        PortraitBreakoutPlan plan
    )
    {
        SkinName = skin.Name;
        var character = Object.Instantiate(source.gameObject, _root.transform, false);
        character.layer = _portrait.gameObject.layer;
        character.SetActive(true);
        _skeleton = character.GetComponent<SkeletonAnimation>();
        foreach (var behaviour in character.GetComponents<Behaviour>())
            if (PortraitObject.Alive(behaviour) && !PortraitObject.Same(behaviour, _skeleton))
                behaviour.enabled = false;
        for (var i = 0; i < character.transform.childCount; i++)
            character.transform.GetChild(i).gameObject.SetActive(false);
        _skeleton.Initialize(false);
        _skeleton.enabled = true;
        _skeleton.updateWhenInvisible = UpdateMode.FullUpdate;
        _skeleton.separatorSlots.Clear();
        _skeleton.maskInteraction = SpriteMaskInteraction.None;
        _skeleton.maskMaterials = new SkeletonRenderer.SpriteMaskInteractionMaterials();
        _trackMaskMaterials =
            DelegateSupport.ConvertDelegate<SkeletonRenderer.SkeletonRendererDelegate>(
                (Action<SkeletonRenderer>)TrackMaskMaterials
            ) ?? throw new InvalidOperationException("Could not bind the portrait mask callback.");
        _skeleton.add_OnMeshAndMaterialsUpdated(_trackMaskMaterials);
        var idle =
            _skeleton.Skeleton.Data.FindAnimation(skin.IdleAnimation)
            ?? _skeleton.Skeleton.Data.FindAnimation("idle");
        if (idle == null && !string.IsNullOrEmpty(source.AnimationName))
            idle = _skeleton.Skeleton.Data.FindAnimation(source.AnimationName);
        if (idle == null)
            throw new InvalidOperationException("The skin has no display idle animation.");
        var track = _skeleton.AnimationState.SetAnimation(0, idle, true);
        track.TrackTime = composition.PoseTime;
        _skeleton.Update(0f);
        _skeleton.LateUpdate();
        _renderer = character.GetComponent<MeshRenderer>();
        _renderer.shadowCastingMode = ShadowCastingMode.Off;
        _renderer.receiveShadows = false;
        _renderer.enabled = true;
        var mesh = character.GetComponent<MeshFilter>().sharedMesh;
        if (!PortraitObject.Alive(mesh))
            throw new InvalidOperationException("The skin has no character mesh.");
        var target = _sprite.bounds;
        if (mesh.bounds.size.y <= 0f || target.size.y <= 0f)
            throw new InvalidOperationException("The skin has no usable character bounds.");
        // The fit is in reference-image-height units. Convert once into the Sprite's own
        // coordinates; its parent already carries the game's authored skin offsets/scale.
        var height = _sprite.rect.height / _sprite.pixelsPerUnit;
        var applied = plan.Apply(composition);
        var scale = applied.Scale * height;
        character.transform.localRotation = Quaternion.identity;
        character.transform.localScale = Vector3.one * scale;
        character.transform.localPosition = new Vector3(
            applied.X * height - _sprite.pivot.x / _sprite.pixelsPerUnit,
            applied.Y * height - _sprite.pivot.y / _sprite.pixelsPerUnit,
            0f
        );

        var maskObject = new GameObject("BPP_HeroPortraitMask");
        maskObject.layer = _portrait.gameObject.layer;
        maskObject.transform.SetParent(_root.transform, false);
        _maskSprite = AndroidPortraitFrameMask.Create(opening, out var maskBounds);
        maskObject.transform.localPosition = maskBounds.center;
        maskObject.transform.localScale = new Vector3(maskBounds.width, maskBounds.height, 1f);
        _mask = maskObject.AddComponent<SpriteMask>();
        _mask.alphaCutoff = 0.5f;
        _mask.sprite = _maskSprite;
        _mask.isCustomRangeActive = true;
        _skeleton.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
        _layers = AndroidPortraitLayeredRenderer.TryCreate(_skeleton, plan, applied);
        // Build the initial mesh while _renderer.enabled is true (_root is still inactive),
        // because SkeletonRenderer.LateUpdateMesh skips non-layered updates when disabled.
        _skeleton.LateUpdateMesh();
        _renderSuppressed = false;
        SuppressRendering(true);
    }

    internal void Sync()
    {
        if (
            _disposed
            || !PortraitObject.Alive(_portrait)
            || !PortraitObject.Same(_portrait.sprite, _sprite)
        )
        {
            SuppressRendering(true);
            _publication.Hide();
            RestoreSprite();
            if (PortraitObject.Alive(_root))
                _root.SetActive(false);
            return;
        }
        if (
            _layers?.Failed == true
            || !PortraitObject.Alive(_root)
            || !PortraitObject.Alive(_renderer)
            || !PortraitObject.Alive(_mask)
            || !PortraitObject.Alive(_skeleton)
            || _skeleton.Skeleton == null
        )
            throw new InvalidOperationException("The portrait renderer is unavailable.");
        var portraitHiddenByUs = _published || _ownsInitialSuppression;
        var portraitEnabled = portraitHiddenByUs ? _originalPortraitEnabled : _portrait.enabled;
        var visible =
            portraitEnabled && _portrait.gameObject.activeInHierarchy && _portrait.color.a > 0f;
        if (!visible)
        {
            SuppressRendering(true);
            _publication.Hide();
            if (_directAppearance)
                HoldStatic();
            else
                RestoreSprite();
            _root.SetActive(false);
            return;
        }
        // A local sorting group prevents one hero's mask from revealing the other's mesh.
        _sortingGroup.sortingLayerID = _portrait.sortingLayerID;
        _sortingGroup.sortingOrder = _portrait.sortingOrder;
        _renderer.sortingLayerID = 0;
        _renderer.sortingOrder = 0;
        _mask.frontSortingLayerID = _mask.backSortingLayerID = 0;
        _mask.frontSortingOrder = 1;
        _mask.backSortingOrder = -1;
        var color = _portrait.color;
        var skeleton = _skeleton.Skeleton;
        skeleton.R = color.r;
        skeleton.G = color.g;
        skeleton.B = color.b;
        skeleton.A = color.a;
        if (!_root.activeSelf)
        {
            SuppressRendering(true);
            if (_directAppearance)
                HoldStatic();
            else
                RestoreSprite();
            _publication.Stage(Time.frameCount);
            _root.SetActive(true);
            // Layered portraits keep generateMeshOverride wired so LateUpdateMesh runs while hidden.
            if (_layers != null)
                _skeleton.LateUpdateMesh();
            return;
        }
        if (!_publication.CanPublish(Time.frameCount))
            return;
        var wasSuppressed = _renderSuppressed;
        SuppressRendering(false);
        if (wasSuppressed && _layers == null)
            _skeleton.LateUpdateMesh();
        if (_portrait.enabled)
            _portrait.enabled = false;
        _published = true;
        _directAppearance = true;
    }

    internal void AdoptStaticSuppression() => _ownsInitialSuppression = true;

    private void HoldStatic()
    {
        if (!_published && !_ownsInitialSuppression)
            _portrait.enabled = false;
        _ownsInitialSuppression = true;
    }

    private void SuppressRendering(bool suppress)
    {
        if (_renderSuppressed == suppress)
            return;
        _renderSuppressed = suppress;
        if (PortraitObject.Alive(_renderer))
            _renderer.enabled = !suppress;
        _layers?.SuppressRendering(suppress);
    }

    private void RestoreSprite()
    {
        if ((_published || _ownsInitialSuppression) && PortraitObject.Alive(_portrait))
            _portrait.enabled = _originalPortraitEnabled;
        _published = false;
        _ownsInitialSuppression = false;
    }

    private void TrackMaskMaterials(SkeletonRenderer renderer)
    {
        if (_disposed || !PortraitObject.Alive(renderer))
            return;
        var materials = renderer.maskMaterials?.materialsInsideMask;
        if (materials == null)
            return;
        foreach (var material in materials)
            if (PortraitObject.Alive(material))
                _ownedMaskMaterials[material.GetInstanceID()] = material;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        RestoreSprite();
        _layers?.Dispose();
        if (PortraitObject.Alive(_skeleton) && _trackMaskMaterials != null)
            _skeleton.remove_OnMeshAndMaterialsUpdated(_trackMaskMaterials);
        foreach (var material in _ownedMaskMaterials.Values)
            PortraitObject.Destroy(material);
        _ownedMaskMaterials.Clear();
        if (PortraitObject.Alive(_root))
        {
            _root.SetActive(false);
            Object.Destroy(_root);
        }
        PortraitObject.Destroy(_maskSprite);
    }
}
