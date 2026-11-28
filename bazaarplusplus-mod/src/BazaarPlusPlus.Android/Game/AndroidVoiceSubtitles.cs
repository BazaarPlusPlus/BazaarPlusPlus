using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.ReleaseManifest;
using BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.ModApi.Http;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidVoiceSubtitles(BppSettings settings, string dataRoot, IRunContext run)
    : IDisposable
{
    private readonly TouchVoiceSubtitle _view = new();
    private IRemoteEmbeddedCatalog<VoiceLine[]>? _voices;
    private float _nextVoiceRead;
    private static readonly HttpClient VoiceClient = BppHttpClientFactory.Create(
        BppPluginVersion.Current,
        ReleaseManifestEndpoints.AndroidPlatformKey,
        "VoiceSubtitlesRepository",
        TimeSpan.FromSeconds(10)
    );

    public void Tick(Transform parent)
    {
        if (!settings.EnableVoiceSubtitlesConfig.Value || !run.IsInGameRun)
        {
            _view.Hide();
            return;
        }
        var now = Time.unscaledTime;
        if (now < _nextVoiceRead)
            return;
        _nextVoiceRead = now + 0.08f;
        if (_voices == null)
        {
            var catalog = VoiceLinesCatalogFactory.Create(
                dataRoot,
                typeof(AndroidVoiceSubtitles).Assembly,
                VoiceClient
            );
            _voices = catalog;
            _ = Task.Run(async () => await catalog.WarmAsync());
        }
        if (settings.VoiceSubtitlesLanguageModeConfig.Value != SubtitleLanguageMode.EnglishOnly)
            AndroidGameFont.WarmChinese();
        _view.Show(
            parent,
            AndroidVoicePlayback.Read(),
            settings.VoiceSubtitlesLanguageModeConfig.Value
        );
    }

    public void Dispose()
    {
        _voices?.Dispose();
        VoiceLineCatalog.Reset();
    }
}
