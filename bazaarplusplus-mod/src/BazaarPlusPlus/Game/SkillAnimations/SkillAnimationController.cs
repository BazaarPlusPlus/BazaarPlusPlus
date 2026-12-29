#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.GameInterop.HeroPortraits;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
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

    internal void Initialize(BppSettings settings) => _settings = settings;

    internal void Track(Behaviour owner, Behaviour? tierSource, Material? material = null)
    {
        if (!owner)
            return;
        if (_slots.TryGetValue(owner, out var existing))
            existing.Restore();
        _slots[owner] = new Slot(owner, tierSource, material);
        _nextRefresh = 0;
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (_slots.Count == 0 && _active.Count == 0)
            return;
        if (now >= _nextRefresh)
        {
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
                if (!enabled || !pair.Key.isActiveAndEnabled || !slot.Eligible)
                {
                    slot.Restore();
                    continue;
                }
                // Pooled detail views assign their texture after Bind completes.
                var source = slot.Source;
                if (!source)
                    continue;
                if (!_active.TryGetValue(source, out var playback))
                {
                    playback = new Playback(source);
                    _active.Add(source, playback);
                }
                playback.Used = true;
                slot.Show(playback);
            }
            foreach (var owner in _dead)
                _slots.Remove(owner);
            _dead.Clear();
            foreach (var pair in _active)
                if (!pair.Value.Used)
                {
                    pair.Value.Dispose();
                    _unused.Add(pair.Key);
                }
            foreach (var key in _unused)
                _active.Remove(key);
            _unused.Clear();
        }
        foreach (var playback in _active.Values)
            playback.Tick(now);
    }

    private void OnDestroy()
    {
        foreach (var slot in _slots.Values)
            slot.Restore();
        foreach (var playback in _active.Values)
            playback.Dispose();
        _slots.Clear();
        _active.Clear();
    }

    private sealed class Slot(Behaviour owner, Behaviour? tierSource, Material? material)
    {
        // Frames and detail entries are pooled. Check the current tier before
        // sharing playback, even when two tiers use the same source texture.
        internal bool Eligible =>
            tierSource
            && SkillAnimationTier.Allows(
                tierSource switch
                {
                    SkillController skill => skill._currentTier,
                    SkillProxyRenderer proxy => proxy.Tier,
                    _ => null,
                }
            );

        private Playback? _shown;
        internal bool Alive => owner && (owner is RawImage || material);
        private Texture Current
        {
            get => owner is RawImage image ? image.texture : material!.GetTexture("_BaseMap");
            set
            {
                if (owner is RawImage image)
                    image.texture = value;
                else
                    material!.SetTexture("_BaseMap", value);
            }
        }
        internal Texture Source
        {
            get
            {
                var current = Current;
                if (_shown != null && current == _shown.Output)
                    return _shown.Source;
                _shown = null;
                return current;
            }
        }

        internal void Show(Playback playback)
        {
            if (playback.Failed)
                Restore();
            else if (playback.Output && _shown != playback)
            {
                Current = playback.Output!;
                _shown = playback;
            }
        }

        internal void Restore()
        {
            if (_shown != null && Alive && Current == _shown.Output)
                Current = _shown.Source;
            _shown = null;
        }
    }

    private sealed class Playback : IDisposable
    {
        internal readonly Texture Source;
        internal Texture2D? Output;
        internal bool Used;
        internal bool Failed { get; private set; }
        private SkillMotion? _motion;
        private bool _disposed;
        private bool _busy;
        private float _next;
        private readonly string _name;

        internal Playback(Texture source)
        {
            Source = source;
            _name = source.name;
            _ = PrepareAsync();
        }

        private async Task PrepareAsync()
        {
            try
            {
                int width = Source.width,
                    height = Source.height;
                var image = await NativePortraitTexture.CaptureAsync(
                    Source,
                    new Rect(0, 0, width, height),
                    Math.Max(width, height)
                );
                if (_disposed || image.Width != width || image.Height != height)
                    return;
                var motion = await Task.Run(() =>
                    Library.Value.Load(_name, image.Rgba, width, height)
                );
                if (!_disposed)
                    _motion = motion;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        internal void Tick(float now)
        {
            if (_motion == null || _busy || now < _next)
                return;
            _next = now + 1f / 20;
            _busy = true;
            _ = DrawAsync(_motion, now);
        }

        private async Task DrawAsync(SkillMotion motion, float time)
        {
            try
            {
                await Task.Run(() => motion.Render(time));
                if (_disposed)
                    return;
                Output ??= new Texture2D(
                    motion.Width,
                    motion.Height,
                    TextureFormat.RGBA32,
                    false,
                    false
                )
                {
                    name = "BPP_" + _name,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                Output.LoadRawTextureData(motion.Frame);
                Output.Apply(false, false);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            finally
            {
                _busy = false;
            }
        }

        private void Fail(Exception ex)
        {
            _motion = null;
            Failed = true;
            if (!_disposed)
                BppLog.DebugEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Plugin,
                        "plugin.skill_animation.unavailable",
                        storm: ["skill"]
                    ),
                    ex,
                    () => [("skill", _name)]
                );
        }

        public void Dispose()
        {
            _disposed = true;
            if (Output)
                UnityEngine.Object.Destroy(Output);
        }
    }
}

internal static class SkillAnimationTier
{
    internal static bool Allows(ETier? tier) =>
        tier is ETier.Gold or ETier.Diamond or ETier.Legendary;
}
