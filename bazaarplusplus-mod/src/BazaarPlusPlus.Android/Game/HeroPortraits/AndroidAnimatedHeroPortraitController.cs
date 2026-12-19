using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.GameInterop.HeroPortraits;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppTheBazaar.AppFramework;
using Il2CppTheBazaar.Assets.Scripts.ScriptableObjectsScripts;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game.HeroPortraits;

internal sealed class AndroidAnimatedHeroPortraitController(
    BppSettings config,
    string cacheDirectory
) : IDisposable
{
    private readonly Dictionary<int, Slot> _slots = new();
    private readonly List<int> _removed = new();
    private readonly AndroidPortraitPreparation _preparation = new(cacheDirectory);
    private readonly PortraitPlaybackPolicy _policy = new(
        AndroidMotion.AnimationsEnabled,
        static () =>
            BppLog.InfoEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.hero_portrait.motion_suppressed"
                ),
                ("reason_code", "remove_animations")
            )
    );
    private readonly CancellationTokenSource _disposedCts = new();
    private float _nextRefresh;
    private long _setupGeneration;
    private int _created,
        _degraded,
        _packed;
    private bool _disposed;

    internal AndroidHeroPortraitCatalog Catalog { get; } = new();
    internal CancellationToken DisposedToken => _disposedCts.Token;
    private bool Enabled =>
        !_disposed
        && _policy.Allows(config.EnableAnimatedHeroPortraitsConfig.Value, Time.unscaledTime);

    internal BppLogField[] Summary() =>
        [
            ("hero_portraits_active", _slots.Values.Count(slot => slot.Active)),
            ("hero_portraits_created", _created),
            ("hero_portraits_degraded", _degraded),
            ("hero_portraits_packed", _packed),
        ];

    internal void Tick()
    {
        if (_disposed)
            return;
        var enabled = Enabled;
        if (!enabled)
            ClearSlots();
        _removed.Clear();
        foreach (var pair in _slots)
        {
            var slot = pair.Value;
            if (!slot.Current)
                _removed.Add(pair.Key);
            else
                slot.CheckPreparationTimeout();
        }
        foreach (var key in _removed)
            if (_slots.Remove(key, out var slot))
                slot.Dispose();
        if (Time.unscaledTime < _nextRefresh)
            return;
        _nextRefresh = Time.unscaledTime + 0.25f;
        Catalog.Prune();
        _preparation.Prune();
        if (!enabled)
            return;
        using var scope = AndroidMainThread.Host.Enter();
        foreach (var encounter in Catalog.Encounters)
        {
            var portrait = AndroidHeroPortraitCatalog.Renderer(encounter);
            if (
                !PortraitObject.Alive(portrait)
                || !portrait.gameObject.activeInHierarchy
                || !portrait.enabled
            )
                continue;
            var id = portrait.GetInstanceID();
            if (_slots.ContainsKey(id))
                continue;
            var sprite = portrait.sprite;
            if (
                !Catalog.TryResolve(sprite, out var skin)
                || !Services.TryGet<AssetLoader>(out var loader)
                || loader == null
                || loader.WasCollected
            )
                continue;
            var slot = new Slot(this, portrait, sprite);
            _slots.Add(id, slot);
            _ = slot.LoadAsync(loader, skin);
        }
    }

    internal void LateTick()
    {
        foreach (var slot in _slots.Values)
            slot.Sync();
    }

    private void ClearSlots()
    {
        foreach (var slot in _slots.Values)
            slot.Dispose();
        _slots.Clear();
    }

    internal void OnSceneLoaded()
    {
        if (_disposed)
            return;
        // Release scene-scoped Spine instances, but only prune the catalog and caches:
        // additive loads (such as GameplayLoading) must not drop live portraits or in-flight setup.
        ClearSlots();
        Catalog.Prune();
        _preparation.Prune();
        _nextRefresh = 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _disposedCts.Cancel();
        _disposedCts.Dispose();
        ClearSlots();
        Catalog.Clear();
        _preparation.Clear();
        _nextRefresh = 0;
    }

    internal long BeforeSetup(EncounterController encounter, EncounterAssetDataSO data)
    {
        var portrait = AndroidHeroPortraitCatalog.Renderer(encounter);
        if (!PortraitObject.Alive(portrait))
            return 0;
        var id = portrait.GetInstanceID();
        if (_slots.Remove(id, out var previous))
            previous.Dispose();
        if (!Enabled || !PortraitObject.Alive(data))
            return 0;
        var sprite = data.portraitTextureReference;
        if (
            !Catalog.TryResolve(sprite, out var skin)
            || !PortraitObject.Alive(sprite)
            || !PortraitObject.Alive(sprite.texture)
            || sprite.packed
            || !_preparation.HasPreparedCandidate(sprite, skin)
            || !Services.TryGet<AssetLoader>(out var loader)
            || loader == null
            || loader.WasCollected
        )
            return 0;
        var state = new PortraitCachedSetupState(++_setupGeneration);
        var slot = new Slot(this, portrait, sprite, state, encounter, data);
        _slots.Add(id, slot);
        _ = slot.LoadAsync(loader, skin);
        return state.Generation;
    }

    internal void PortraitApplied(SpriteRenderer portrait)
    {
        if (
            PortraitObject.Alive(portrait)
            && _slots.TryGetValue(portrait.GetInstanceID(), out var slot)
        )
            slot.CommitNative();
    }

    internal void SetupFinished(EncounterController encounter, long generation)
    {
        var portrait = AndroidHeroPortraitCatalog.Renderer(encounter);
        if (!PortraitObject.Alive(portrait))
            return;
        var id = portrait.GetInstanceID();
        if (
            _slots.TryGetValue(id, out var slot)
            && slot.Generation == generation
            && slot.AwaitingNative
        )
        {
            _slots.Remove(id);
            slot.Dispose();
        }
    }

    private sealed class Slot : IDisposable
    {
        private readonly SpriteRenderer _portrait;
        private readonly int _id;
        private readonly Sprite _sprite;
        private readonly AndroidAnimatedHeroPortraitController _owner;
        private readonly PortraitCachedSetupState? _cachedSetup;
        private readonly EncounterController? _encounter;
        private readonly EncounterAssetDataSO? _expectedData;
        private readonly TaskCompletionSource? _nativeReady;
        private readonly bool _originalPortraitEnabled;
        private readonly float _preparationStarted;
        private AndroidAnimatedHeroPortrait? _view;
        private bool _disposed;
        private bool _loadCompleted;
        private readonly CancellationTokenSource _cancellation = new();

        internal long Generation => _cachedSetup?.Generation ?? 0;
        internal bool AwaitingNative => _cachedSetup?.AwaitingNative ?? false;
        internal bool Active => _view != null;
        internal bool Current =>
            !_disposed
            && PortraitObject.Alive(_portrait)
            && PortraitObject.Alive(_sprite)
            && (
                _cachedSetup == null
                || (
                    PortraitObject.Alive(_encounter)
                    && PortraitObject.Same(_encounter.CurrentEncounterDataObject, _expectedData)
                )
            )
            && (AwaitingNative || PortraitObject.Same(_portrait.sprite, _sprite))
            && _owner._slots.GetValueOrDefault(_id) == this;

        internal Slot(
            AndroidAnimatedHeroPortraitController owner,
            SpriteRenderer portrait,
            Sprite sprite,
            PortraitCachedSetupState? cachedSetup = null,
            EncounterController? encounter = null,
            EncounterAssetDataSO? expectedData = null
        )
        {
            _owner = owner;
            _portrait = portrait;
            _id = portrait.GetInstanceID();
            _sprite = sprite;
            _cachedSetup = cachedSetup;
            _encounter = encounter;
            _expectedData = expectedData;
            // Android IL2CPP strips Renderer.forceRenderingOff; EncounterController toggles
            // portrait visibility via GameObject.SetActive, so enabled can safely suppress it.
            _originalPortraitEnabled = portrait.enabled;
            _preparationStarted = Time.unscaledTime;
            if (cachedSetup != null)
            {
                _nativeReady = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                portrait.enabled = false;
            }
        }

        internal void CommitNative()
        {
            if (
                _cachedSetup != null
                && Current
                && PortraitObject.Same(_portrait.sprite, _sprite)
                && _cachedSetup.Commit(Generation)
            )
                _nativeReady!.TrySetResult();
        }

        internal void CheckPreparationTimeout()
        {
            if (
                _cachedSetup?.HoldsStatic == true
                && Time.unscaledTime - _preparationStarted >= 1.5f
            )
                ReleaseStatic();
        }

        private void ReleaseStatic()
        {
            if (_cachedSetup?.ReleaseStatic() == true && PortraitObject.Alive(_portrait))
                _portrait.enabled = _originalPortraitEnabled;
        }

        internal async Task LoadAsync(AssetLoader loader, AndroidHeroPortraitSkin skin)
        {
            try
            {
                if (!AndroidPortraitTexture.CanCapture(_sprite))
                {
                    if (_sprite.packed)
                        _owner._packed++;
                    return;
                }
                var token = _cancellation.Token;
                var prefab = await Il2CppTasks.AwaitAsync(
                    loader.LoadAssetAsyncByReference<GameObject>(
                        skin.CharacterPrefab!,
                        new Il2CppSystem.Nullable<AssetScope>(loader.CurrentScope)
                    ),
                    "animated hero prefab",
                    cancellationToken: token
                );
                if (_nativeReady != null)
                    await _nativeReady.Task;
                if (!Current || !PortraitObject.Alive(prefab))
                    return;
                var prepared = await _owner._preparation.PrepareAsync(
                    _portrait,
                    skin,
                    prefab,
                    token,
                    ReleaseStatic
                );
                if (prepared == null || !Current || !_owner.Enabled)
                    return;
                var view = AndroidAnimatedHeroPortrait.Create(
                    _portrait,
                    skin,
                    prepared,
                    _cachedSetup == null ? null : _originalPortraitEnabled,
                    () => _cachedSetup?.HoldsStatic == true
                );
                if (!Current)
                {
                    view.Dispose();
                    return;
                }
                if (_cachedSetup?.ReleaseStatic() == true)
                    view.AdoptStaticSuppression();
                _view = view;
                _owner._created++;
                BppLog.DebugEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.hero_portrait.composition"
                    ),
                    () =>
                        [
                            ("skin", skin.Name),
                            ("inliers", view.Composition.Inliers),
                            ("layered", view.Layered),
                            ("render_parts", view.RenderParts),
                        ]
                );
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_disposed)
                    Failed(skin.Name, ex);
            }
            finally
            {
                // Keep a failed slot until the sprite changes to avoid retrying every discovery.
                if (_view == null && !_disposed)
                {
                    _owner._degraded++;
                    ReleaseStatic();
                }
                _loadCompleted = true;
                if (_disposed)
                    _cancellation.Dispose();
            }
        }

        private static void Failed(string skin, Exception ex) =>
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.hero_portrait.unavailable",
                    storm: ["skin", "reason_code"]
                ),
                ex,
                ("skin", skin),
                ("reason_code", ex.GetType().Name)
            );

        internal void Sync()
        {
            if (_view == null)
                return;
            try
            {
                _view.Sync();
            }
            catch (Exception ex)
            {
                Failed(_view.SkinName, ex);
                _owner._degraded++;
                _view.Dispose();
                _view = null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _cancellation.Cancel();
            _nativeReady?.TrySetCanceled();
            if (_loadCompleted)
                _cancellation.Dispose();
            ReleaseStatic();
            _view?.Dispose();
            _view = null;
        }
    }
}
