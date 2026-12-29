#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Game.SkillAnimations;

internal sealed class SkillAnimationController : MonoBehaviour
{
    private static readonly Lazy<SkillMotionLibrary> Library = new(() => new SkillMotionLibrary());
    private readonly Dictionary<Behaviour, Slot> _slots = new();
    private readonly Dictionary<Texture, Playback> _active = new();
    private readonly List<Behaviour> _dead = new();
    private readonly List<Texture> _unused = new();
    private BppSettings? _settings;
    private float _nextRefresh;
    private readonly PremiumSkillMaterial _factory = new();

    internal void Initialize(BppSettings settings) => _settings = settings;

    internal void Track(
        Behaviour owner,
        Material? material = null,
        MeshRenderer? renderer = null,
        int index = -1
    )
    {
        if (!owner)
            return;
        if (_slots.TryGetValue(owner, out var existing))
            existing.Restore();
        _slots[owner] = new Slot(owner, material, renderer, index);
        _nextRefresh = 0;
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (_slots.Count == 0 && _active.Count == 0)
            return;
        if (now < _nextRefresh)
            return;
        bool enabled = _settings?.EnableAnimatedSkillsConfig?.Value == true;
        _nextRefresh = now + 0.15f;
        foreach (var playback in _active.Values)
            playback.Used = false;
        foreach (var pair in _slots)
        {
            var slot = pair.Value;
            if (!slot.Alive)
            {
                slot.Restore();
                _dead.Add(pair.Key);
                continue;
            }
            if (!enabled || !pair.Key.isActiveAndEnabled || slot.Culled)
            {
                slot.Restore();
                continue;
            }
            // Pooled detail views assign their texture after Bind completes.
            var source = slot.Source;
            if (!source)
            {
                slot.Restore();
                continue;
            }
            bool detail = pair.Key is RawImage;
            var shader = _factory.Resolve(now, detail);
            if (!shader)
            {
                slot.Restore();
                continue;
            }
            if (!_active.TryGetValue(source, out var playback))
            {
                playback = new Playback(source, shader!, detail, _factory);
                _active.Add(source, playback);
            }
            if (playback.IsLost)
            {
                slot.Restore();
                continue;
            }
            playback.Used = true;
            playback.LastUsed = now;
            slot.Show(playback, shader!);
        }
        foreach (var owner in _dead)
            _slots.Remove(owner);
        _dead.Clear();
        foreach (var pair in _active)
            // Avoid rebuilding textures while scrolling past a mask boundary.
            if (
                !pair.Value.Used
                && (!enabled || now - pair.Value.LastUsed >= 1f || pair.Value.IsLost)
            )
            {
                pair.Value.Dispose();
                _unused.Add(pair.Key);
            }
        foreach (var key in _unused)
            _active.Remove(key);
        if (_active.Count == 0 && _unused.Count > 0)
            _factory.ClearSharedTextures();
        _unused.Clear();
    }

    private void OnDestroy()
    {
        foreach (var slot in _slots.Values)
            slot.Restore();
        foreach (var playback in _active.Values)
            playback.Dispose();
        _slots.Clear();
        _active.Clear();
        _factory.Dispose();
    }

    private sealed class Slot(
        Behaviour owner,
        Material? material,
        MeshRenderer? renderer,
        int index
    )
    {
        private Playback? _shown;
        private Material? _original;
        internal bool Alive => owner && (owner is RawImage || (material && renderer));
        internal bool Culled => owner is RawImage image && image.canvasRenderer.cull;
        internal Texture Source
        {
            get
            {
                if (owner is not RawImage image)
                    return material!.GetTexture("_BaseMap");
                if (_shown != null && image.texture == _shown.Art)
                    return _shown.Source;
                return image.texture;
            }
        }

        internal void Show(Playback playback, Shader shader)
        {
            if (_shown == playback)
            {
                if (
                    owner is RawImage current
                    && current.texture == playback.Source
                    && current.material == playback.Detail
                    && current.texture != playback.Art
                )
                    current.texture = playback.Art;
                return;
            }
            Restore();
            var animated = playback.GetMaterial(shader, owner is RawImage);
            if (!animated)
                return;
            if (owner is RawImage image)
            {
                _original = image.material == image.defaultMaterial ? null : image.material;
                // RawImage forwards its texture to CanvasRenderer, overriding
                // the material's MainTex. Bind the same alpha-packed art to both.
                image.texture = playback.Art;
                image.material = animated;
            }
            else if (!Swap(material!, animated!))
                return;
            _shown = playback;
        }

        // The game owns the Lit material and keeps assigning its _BaseMap on
        // rebind. Never mutate it or replace a frame installed by another owner.
        private bool Swap(Material expected, Material replacement)
        {
            var materials = renderer!.sharedMaterials;
            if ((uint)index >= (uint)materials.Length || materials[index] != expected)
                return false;
            materials[index] = replacement;
            renderer.sharedMaterials = materials;
            return true;
        }

        internal void Restore()
        {
            if (_shown != null && Alive)
            {
                if (owner is RawImage image)
                {
                    if (image.material == _shown.Detail)
                        image.material = _original;
                    _original = null;
                    if (image.texture == _shown.Art)
                        image.texture = _shown.Source;
                }
                else if (_shown.Material)
                    Swap(_shown.Material!, material!);
            }
            _shown = null;
        }
    }

    private sealed class Playback : IDisposable
    {
        internal readonly Texture Source;
        internal Material? Material,
            Detail;
        internal Texture? Art;
        internal bool Used;
        internal float LastUsed;
        internal bool IsLost =>
            (Art is RenderTexture target && !target.IsCreated())
            || (_prepared && !Material && !Detail)
            || _owned.Any(texture => !texture);

        private bool _prepared;
        private bool _cloneFailed;
        private readonly List<Texture> _owned = new();
        private bool _disposed;
        private readonly string _name;

        internal Playback(Texture source, Shader shader, bool detail, PremiumSkillMaterial factory)
        {
            Source = source;
            _name = source.name;
            _ = PrepareAsync(shader, detail, factory);
        }

        private async Task PrepareAsync(Shader shader, bool detail, PremiumSkillMaterial factory)
        {
            try
            {
                var motion = await Task.Run(() => Library.Value.Load(_name));
                if (_disposed || !Source)
                    return;
                Art = Source;
                if (motion.Distortion is { Strength: > 0 })
                {
                    var packed = await factory.Composer.ComposeAsync(Source, motion);
                    if (_disposed)
                    {
                        PremiumSkillMaterial.DestroyTexture(packed);
                        return;
                    }
                    Art = packed;
                    _owned.Add(packed);
                }
                var instance = new Material(shader)
                {
                    name = "BPP_" + _name,
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                };
                try
                {
                    factory.Configure(instance, Library.Value, motion, Art, _owned);
                    if (detail)
                        Detail = instance;
                    else
                        Material = instance;
                    _prepared = true;
                }
                catch
                {
                    UnityEngine.Object.Destroy(instance);
                    throw;
                }
            }
            catch (Exception ex)
            {
                LogFailure(ex);
            }
        }

        // Like CardPreviewItem, clone the configured material and change only
        // the shader. Both variants reference the very same map textures.
        internal Material? GetMaterial(Shader shader, bool detail)
        {
            ref var result = ref (detail ? ref Detail : ref Material);
            var other = detail ? Material : Detail;
            if (!result && other && !_cloneFailed)
            {
                try
                {
                    result = new Material(other)
                    {
                        shader = shader,
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                    };
                    PremiumSkillMaterial.EnableAnimation(result);
                }
                catch (Exception ex)
                {
                    _cloneFailed = true;
                    LogFailure(ex);
                }
            }
            return result;
        }

        private void LogFailure(Exception ex)
        {
            if (!_disposed)
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Plugin,
                        "plugin.skill_animation.unavailable",
                        storm: ["skill"]
                    ),
                    ("skill", _name),
                    ("error", ex.Message)
                );
        }

        public void Dispose()
        {
            _disposed = true;
            if (Detail)
                UnityEngine.Object.Destroy(Detail);
            if (Material)
                UnityEngine.Object.Destroy(Material);
            foreach (var texture in _owned)
                PremiumSkillMaterial.DestroyTexture(texture);
        }
    }
}
