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
    private VoiceLine _line;
    private float _nextVoiceRead;
    private static readonly HttpClient VoiceClient = BppHttpClientFactory.Create(
        BppPluginVersion.Current,
        ReleaseManifestEndpoints.AndroidPlatformKey,
        "VoiceSubtitlesRepository",
        TimeSpan.FromSeconds(10)
    );

    public void Tick(Transform parent, TouchHud hud)
    {
        if (!settings.EnableVoiceSubtitlesConfig.Value || !run.IsInGameRun)
        {
            _line = default;
            _nextVoiceRead = 0;
            _view.Hide();
            return;
        }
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
        var language = settings.VoiceSubtitlesLanguageModeConfig.Value;
        if (language != SubtitleLanguageMode.EnglishOnly)
            AndroidGameFont.WarmChinese();

        // Poll FMOD at the original cadence, but apply layout and settings changes every frame.
        var now = Time.unscaledTime;
        if (now >= _nextVoiceRead)
        {
            _nextVoiceRead = now + 0.08f;
            _line = AndroidVoicePlayback.Read();
        }
        _view.Show(
            parent,
            _line,
            language,
            settings.VoiceSubtitlesPositionConfig.Value,
            settings.VoiceSubtitlesEnglishFontScaleConfig.Value,
            settings.VoiceSubtitlesChineseFontScaleConfig.Value,
            hud
        );
    }

    public void Dispose()
    {
        _voices?.Dispose();
        VoiceLineCatalog.Reset();
    }
}
