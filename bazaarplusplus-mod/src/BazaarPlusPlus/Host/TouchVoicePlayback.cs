using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Host;

// Reuse the Mono host's FMOD observations and queue. Layout runs after the HUD has placed its clock.
internal sealed class TouchVoicePlayback(IBppServices services) : IDisposable
{
    private readonly TouchVoiceSubtitle _view = new();
    private GameObject? _canvas;
    private VoiceSubtitleCue? _current;
    private float _hideAt;

    public void Tick(TouchHud hud)
    {
        if (!_current.HasValue && !VoiceLineDisplay.HasQueuedShows)
            return;
        var config = services.Config;
        if (!config.EnableVoiceSubtitlesConfig.Value || !services.RunContext.IsInGameRun)
        {
            VoiceLineDisplay.ClearQueue();
            _current = null;
            _view.Hide();
            return;
        }
        if (VoiceLineDisplay.HasQueuedShows)
            VoiceLineDisplay.ProcessQueuedShows(true, Show);
        if (_current is not { } cue)
            return;
        if (Time.unscaledTime >= _hideAt || VoiceLineDisplay.ShouldDiscardQueuedCue(cue))
        {
            _current = null;
            _view.Hide();
            return;
        }

        _canvas ??= UiKit.CreateOverlayCanvas("BPP.VoiceSubtitles", UiKit.SortingOrder);
        _view.Show(
            _canvas.transform,
            cue.Line,
            config.VoiceSubtitlesLanguageModeConfig.Value,
            config.VoiceSubtitlesPositionConfig.Value,
            config.VoiceSubtitlesEnglishFontScaleConfig.Value,
            config.VoiceSubtitlesChineseFontScaleConfig.Value,
            hud
        );
    }

    private void Show(VoiceSubtitleCue cue)
    {
        _current = cue;
        _hideAt = Time.unscaledTime + cue.FallbackDuration;
    }

    public void Dispose()
    {
        if (_canvas != null)
            UnityEngine.Object.Destroy(_canvas);
    }
}
