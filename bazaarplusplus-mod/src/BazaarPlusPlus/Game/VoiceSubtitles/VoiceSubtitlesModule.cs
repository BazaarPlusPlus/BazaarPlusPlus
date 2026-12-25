#nullable enable
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.GameInterop.VoiceSubtitles;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;
using BazaarPlusPlus.ModApi.Http;

namespace BazaarPlusPlus.Game.VoiceSubtitles;

internal sealed class VoiceSubtitlesModule : IBppFeature
{
    private readonly IRemoteEmbeddedCatalog<VoiceLine[]> _catalog;

    private bool _warmStarted;

    private static readonly HttpClient Client = BppHttpClientFactory.Create(
        BppPluginVersion.Current,
        HostPlatformKey.Current,
        "VoiceSubtitlesRepository",
        TimeSpan.FromSeconds(10)
    );

    internal VoiceSubtitlesModule(string dataRootPath)
        : this(
            VoiceLinesCatalogFactory.Create(
                dataRootPath,
                typeof(VoiceSubtitlesModule).Assembly,
                Client
            )
        ) { }

    internal VoiceSubtitlesModule(IRemoteEmbeddedCatalog<VoiceLine[]> catalog)
    {
        _catalog = catalog;
    }

    public void Start()
    {
        VoiceLineCatalog.Reset();
        VoiceLineDisplay.Reset();
        VoiceLineVoObserverBridge.Configure(
            new VoiceSubtitleObserverCallbacks(ResolveLine, VoiceSubtitlesGate.IsEnabled, QueueShow)
        );
        if (!TouchPlatform.IsMobile)
            _ = _catalog.WarmAsync(CancellationToken.None).AsTask();
    }

    // Warm before the first cue needs a lookup. A cache miss can parse the embedded seed
    // synchronously, so keep that work off the touch HUD's thread.
    internal void WarmOnTouch(bool enabled)
    {
        if (_warmStarted || !enabled)
            return;
        _warmStarted = true;
        _ = Task.Run(async () => await _catalog.WarmAsync());
    }

    public void Stop()
    {
        VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
        _catalog.Dispose();
        VoiceLineDisplay.Reset();
        VoiceLineCatalog.Reset();
    }

    private static VoiceSubtitleLookupResult ResolveLine(VoiceSubtitleLookupRequest request)
    {
        var resolution = VoiceLineCatalog.ResolveDetailed(
            request.LookupText,
            request.SourceLabel,
            request.HookName
        );
        var line = resolution.Line;
        return new VoiceSubtitleLookupResult(
            new VoiceSubtitleLine(line.Stem, line.English, line.Chinese, line.DurationSeconds),
            hasLine: !string.IsNullOrEmpty(line.Stem),
            resolution.Strategy,
            resolution.MatchedToken,
            resolution.CatalogName,
            resolution.CandidateCount
        );
    }

    private static void QueueShow(VoiceSubtitlePlaybackCue cue)
    {
        var line = cue.Line;
        VoiceLineDisplay.QueueShow(
            new VoiceSubtitleCue(
                new VoiceLine(line.Stem, line.English, line.Chinese, line.DurationSeconds),
                cue.EventDurationSeconds,
                cue.AttemptId,
                cue.IsPlaybackStoppedOrStopping,
                cue.PlaybackStateText
            )
        );
    }
}
