#nullable enable
using BazaarPlusPlus.GameInterop.AssetLoading;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using TheBazaar.AppFramework;
using UnityEngine;
using UnityEngine.U2D;

namespace BazaarPlusPlus.GameInterop;

internal static class AtlasStampTracker
{
    private static readonly string[] Names =
    [
        "Empty",
        "Bronze",
        "Silver",
        "Gold",
        "Diamond",
        "Legendary",
    ];
    private static readonly Sprite?[] Icons = new Sprite?[Names.Length];
    private static object? _session;
    private static long _version;
    private static bool _inRun;
    private static float _nextCheck;
    private static float _nextArtAttempt;
    private static CancellationTokenSource? _lifetime;
    private static Task<SpriteAtlas?>? _atlas;
    internal static IReadOnlyDictionary<Guid, int>? Stamps { get; private set; }

    internal static void Tick(bool enabled)
    {
        if (!enabled)
        {
            if (_lifetime != null || _nextCheck != 0)
                Reset();
            return;
        }
        var now = Time.unscaledTime;
        if (now < _nextCheck)
            return;
        _nextCheck = now + 1f;
        try
        {
            var session = BppClientCacheBridge.GetAccountSession();
            if (
                session == null
                || BppClientCacheBridge.ReadMember(session, "SessionVersion") is not long version
            )
            {
                ClearSession();
                return;
            }
            if (!ReferenceEquals(_session, session) || version != _version)
            {
                ClearSession();
                _session = session;
                _version = version;
            }
            if (_lifetime != null)
                EnsureArt(now);
            var inRun = SceneLoader.ActiveScene == SceneID.GameScene;
            if (_lifetime != null && _inRun == inRun)
                return;
            if (NativeAtlas.TryOpen(session) is not { } native)
                return;
            EnsureArt(now);
            _inRun = inRun;
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = new CancellationTokenSource();
            _ = Refresh(native, version, _lifetime.Token);
        }
        catch (Exception error)
        {
            _nextCheck = now + 30f;
            LogFailure(error);
        }
    }

    private static void EnsureArt(float now)
    {
        if (now < _nextArtAttempt)
            return;
        _nextArtAttempt = now + 10f;
        if (
            (
                _atlas == null
                || _atlas.IsFaulted
                || _atlas.IsCanceled
                || (_atlas.IsCompleted && _atlas.Result == null)
            )
            && Services.TryGet<AssetLoader>(out var loader)
            && loader != null
        )
            _atlas = NativeGlobalAssetLoader.LoadByAddressAsync<SpriteAtlas>(
                loader,
                "Assets/TheBazaar/Art/UI/PlayerProfile/Atlas/Atlas_TAtlas.spriteatlas"
            );
    }

    private static async Task Refresh(NativeAtlas native, long version, CancellationToken token)
    {
        try
        {
            Stamps ??= native.Read();
            await native.Sync(version, token);
            if (token.IsCancellationRequested || !native.IsCurrent(version))
                return;
            Stamps = native.Read();
            if (Stamps == null)
                RetryLater();
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                RetryLater();
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                LogFailure(error);
                RetryLater();
            }
        }
    }

    private static void RetryLater()
    {
        _lifetime?.Dispose();
        _lifetime = null;
        _nextCheck = Time.unscaledTime + 30f;
    }

    private static void LogFailure(Exception error) =>
        BppLog.DebugEvent(
            new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.atlas_stamps.unavailable"),
            error,
            () => [("stage", "refresh")]
        );

    internal static Sprite? Icon(Guid id, out Sprite? earned)
    {
        earned = null;
        if (
            Stamps == null
            || !Stamps.TryGetValue(id, out var tier)
            || _atlas is not { Status: TaskStatus.RanToCompletion }
            || _atlas.Result == null
        )
            return null;
        if (tier > 0)
            earned = SpriteFor(tier);
        return SpriteFor(0);
    }

    private static Sprite? SpriteFor(int tier)
    {
        if (Icons[tier] == null)
            Icons[tier] = _atlas!.Result!.GetSprite("Atlas_Stamps_" + Names[tier] + "_TUI");
        return Icons[tier];
    }

    private static void ClearSession()
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _session = null;
        Stamps = null;
    }

    internal static void Reset()
    {
        ClearSession();
        _nextCheck = 0;
        _atlas = null;
        _nextArtAttempt = 0;
        for (int i = 0; i < Icons.Length; i++)
        {
            if (Icons[i] != null)
                UnityEngine.Object.Destroy(Icons[i]);
            Icons[i] = null;
        }
    }
}
