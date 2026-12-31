using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed record TouchCombatClockData(
    CombatStatusBarState State,
    Func<bool> Enabled,
    IRunContext RunContext,
    IGameStateProbe GameState,
    Action TogglePause,
    Func<bool> CoveredByPreview
);

internal sealed class TouchCombatClock : IDisposable
{
    private readonly TouchCombatClockData _data;
    private readonly Func<float?> _readBoardTop;
    private GameObject? _root;
    private TextMeshProUGUI? _time;
    private Image? _pauseIcon;
    private TouchPlaybackIcons? _icons;
    private TextMeshProUGUI? _speedText;
    private Button? _pause;
    private NativeSkin? _skin;

    // Debounce moving vault geometry while visible. On reappearance, position the plaque immediately.
    private const int VaultReadFrames = 5;
    private const int VaultStableReads = 2;
    private int _shownFrames;
    private int _missedFrames;
    private TouchRect _vault;
    private string? _layoutKey;
    private string? _keyScreen;
    private (int, int, int, int)? _keyVault;
    private float? _boardTop;
    private int? _keyBoardTop;
    private TouchRelayoutDebounce? _relayout;

    private const int BuildAheadCheckFrames = 30;

    private int _hiddenFrames;

    private string? _aheadKey;

    private bool _skinScanned;

    private bool _builtWithoutArt;

    private TouchRect _panel;
    private TouchRect _footprint;
    public TouchRect? VisiblePanel => _shown ? _panel : null;
    public TouchRect? VisibleFootprint => _shown ? _footprint : null;

    private bool _shown;
    private string? _shownTime;
    private bool? _shownPaused;
    private float _shownSpeed = float.NaN;
    private bool? _shownCanToggle;
    private Color? _shownTimeColor;

    private float _visualBlend;

    public TouchCombatClock(TouchCombatClockData data, Func<float?> boardTop)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _readBoardTop = boardTop ?? throw new ArgumentNullException(nameof(boardTop));
    }

    public void Tick(bool panelOpen)
    {
        var state = _data.State;
        var enabled = _data.Enabled();
        // A hidden pause button must not leave a fight paused.
        state.OnVisibilitySettingChanged(enabled);
        _visualBlend = CombatStatusBarState.AdvanceVisualBlend(
            _visualBlend,
            state.IsCombatPlaybackActive,
            Time.unscaledDeltaTime
        );
        var shown = CombatStatusBarState.ShouldRenderForState(
            enabled,
            _data.RunContext,
            _data.GameState
        );
        var visible = HudVisibility.TouchCombatClock(default, panelOpen, shown);
        if (visible)
            visible = HudVisibility.TouchCombatClock(
                MobilePlatform.Port.ReadNativeHud(),
                panelOpen,
                shown
            );
        if (!visible || (!state.IsCombatPlaybackActive && _data.CoveredByPreview()))
        {
            Hide();
            if (shown)
                BuildAhead();
            return;
        }
        var appearing = !_shown;
        // With no vault last read, as in the main menu beside a run to resume, check again only
        // every so often.
        var read =
            _layoutKey == null
                ? _missedFrames++ % BuildAheadCheckFrames == 0
                : appearing || _shownFrames++ % VaultReadFrames == 0;
        var leavingFallback =
            !FullRunReplayGuard.IsActive
            && _layoutKey?.StartsWith("replay|", StringComparison.Ordinal) == true;
        var key = read || leavingFallback ? LayoutKey() : _layoutKey;
        if (key == null)
        {
            Hide();
            return;
        }
        if (
            _root == null
            || leavingFallback
            || _builtWithoutArt
            || (appearing && !string.Equals(key, _relayout?.LaidOut, StringComparison.Ordinal))
            || (read && _relayout != null && _relayout.Observe(key, settingUp: false))
        )
        {
            var font = MobilePlatform.Port.GameFont();
            if (font == null)
                return;
            if (_root == null && ScannedThisFrame())
                return;
            Build(font, key, ahead: false);
        }
        if (!_shown)
            _root!.SetActive(true);
        _shown = true;
        var time = state.GetDisplayedTimeText();
        if (!string.Equals(time, _shownTime, StringComparison.Ordinal))
        {
            _shownTime = time;
            _time!.text = CombatStatusBarState.WithTabularDigits(time);
        }
        var timeColor = Color.Lerp(InGameTheme.InkSoft, UiKit.TextColor, _visualBlend);
        if (timeColor != _shownTimeColor)
        {
            _shownTimeColor = timeColor;
            _time!.color = timeColor;
        }
        var paused = state.IsCombatPaused;
        if (paused != _shownPaused)
        {
            _shownPaused = paused;
            _pauseIcon!.sprite = paused ? _icons!.Play : _icons!.Pause;
        }
        var speed = state.CombatSpeedMultiplier;
        if (speed != _shownSpeed)
        {
            _shownSpeed = speed;
            _speedText!.text =
                speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";
        }
        var canToggle = state.CanToggleCombatPause();
        if (canToggle != _shownCanToggle)
        {
            _shownCanToggle = canToggle;
            _pause!.interactable = canToggle;
        }
    }

    public void Hide()
    {
        if (_shown)
            _root?.SetActive(false);
        _shown = false;
    }

    // Prebuild while occluded so the frame revealing the clock does not pay for construction.
    private void BuildAhead()
    {
        if (_root != null)
            return;
        // One step a hidden frame, so no frame pays for all of them: the vault read on a check,
        // then the native skin's scan, then the build.
        if (_aheadKey == null)
        {
            if (_hiddenFrames++ % BuildAheadCheckFrames != 0)
                return;
            if (MobilePlatform.Port.GameFont() == null)
                return;
            _aheadKey = LayoutKey();
            return;
        }
        if (ScannedThisFrame())
            return;
        var font = MobilePlatform.Port.GameFont();
        var key = _aheadKey;
        _aheadKey = null;
        if (font == null)
            return;
        Build(font, key, ahead: true);
        _root!.SetActive(false);
    }

    private bool ScannedThisFrame()
    {
        if (_skinScanned || (_skin != null && !_skin.NeedsRefresh))
            return false;
        _skin = new NativeSkin();
        _skinScanned = true;
        return true;
    }

    private string? LayoutKey()
    {
        var port = MobilePlatform.Port;
        if (
            !port.TryReadVault(UiKit.ReferenceResolution.y, out var vault)
            || !TouchHudLayout.FitsBesideVault(TouchScreen.Read(), vault)
        )
            return _layoutKey = FullRunReplayGuard.IsActive ? "replay|" + TouchScreen.Key() : null;
        var screen = TouchScreen.Key();
        var rounded = (
            (int)MathF.Round(vault.Left),
            (int)MathF.Round(vault.Top),
            (int)MathF.Round(vault.Width),
            (int)MathF.Round(vault.Height)
        );
        _vault = vault;
        _boardTop = _readBoardTop() * UiKit.ReferenceResolution.y / Screen.height;
        var boardTop = _boardTop is { } top ? (int?)MathF.Round(top) : null;
        if (
            _layoutKey != null
            && !_layoutKey.StartsWith("replay|", StringComparison.Ordinal)
            && ReferenceEquals(screen, _keyScreen)
            && rounded == _keyVault
            && boardTop == _keyBoardTop
        )
            return _layoutKey;
        _keyScreen = screen;
        _keyVault = rounded;
        _keyBoardTop = boardTop;
        return _layoutKey = $"{screen}|vault {rounded}|board top {boardTop}";
    }

    private void Build(TMP_FontAsset font, string key, bool ahead)
    {
        DestroyCanvas();
        if (_relayout == null)
            _relayout = new TouchRelayoutDebounce(key, VaultStableReads);
        else
            _relayout.LaidOutAt(key);
        // The glyphs are owned sprites that outlive the canvas; only Dispose destroys them.
        var icons = _icons ??= new TouchPlaybackIcons();
        var chrome = TouchChrome.For(TouchScreen.Read());
        // Beneath the native card drawer (Tooltip_Mobile_P, order 150) so its slide-out covers
        // the clock as it reappears; above the board HUD (order 0).
        _root = UiKit.CreateOverlayCanvas("BPP.CombatStatus", 149);
        var layout = key.StartsWith("replay|", StringComparison.Ordinal)
            ? TouchHudLayout.FullRunClock(chrome.Metrics)
            : TouchHudLayout.Playback(chrome.Metrics, _vault, _boardTop);
        _panel = layout.Panel;
        _footprint = Union(Union(layout.Panel, layout.Speed), layout.Pause);
        var plaque = TouchScreen.Child("ClockPlaque", _root.transform, layout.Panel);
        var background = UiKit.Fill(plaque, UiKit.ButtonColor, false);
        if (!_skinScanned && (_skin == null || _skin.NeedsRefresh))
            _skin = new NativeSkin();
        _skinScanned = false;
        _skin!.Select(background, false);
        _builtWithoutArt = ahead && background.sprite == null;
        var rule = chrome.Metrics.Dp(.5f);
        var inset = chrome.Padding;
        Divider(
            layout.Row
                ? new TouchRect(
                    layout.Controls.Left,
                    layout.Controls.Top + inset,
                    rule,
                    layout.Controls.Height - 2 * inset
                )
                : new TouchRect(
                    layout.Controls.Left + inset,
                    layout.Controls.Top,
                    layout.Controls.Width - 2 * inset,
                    rule
                )
        );
        Divider(
            new TouchRect(
                layout.Controls.CenterX,
                layout.Controls.Top + inset,
                rule,
                layout.Controls.Height - 2 * inset
            )
        );
        _time = UiKit.Text(
            TouchScreen.Child("Time", _root.transform, layout.Time),
            font,
            "",
            chrome.ClockTimeFont,
            TextAlignmentOptions.Center,
            UiKit.TextColor
        );
        Outline(_time);
        var half = layout.Controls with { Width = layout.Controls.Width / 2 };
        _speedText = UiKit.Text(
            TouchScreen.Child("Multiplier", _root.transform, half),
            font,
            "",
            chrome.ClockSpeedFont,
            TextAlignmentOptions.Center,
            UiKit.TextColor
        );
        Outline(_speedText);
        var glyph = UiKit.Fixed(
            "PauseIcon",
            TouchScreen.Child("PauseCell", _root.transform, half with { Left = half.Right }),
            new(.5f, .5f),
            Vector2.zero,
            new(chrome.Metrics.Dp(16), chrome.Metrics.Dp(16))
        );
        _pauseIcon = UiKit.Fill(glyph, Color.white, false);
        _pauseIcon.sprite = icons.Pause;
        _pauseIcon.preserveAspect = true;
        var shadow = glyph.gameObject.AddComponent<Shadow>();
        shadow.effectColor = InGameTheme.WithAlpha(InGameTheme.Outline, 0.85f);
        shadow.effectDistance = new Vector2(chrome.Metrics.Dp(1), -chrome.Metrics.Dp(1));
        Control(
            TouchScreen.Child("Speed", _root.transform, layout.Speed),
            _speedText,
            "combat_speed",
            () => _data.State.CycleCombatSpeed()
        );
        _pause = Control(
            TouchScreen.Child("Pause", _root.transform, layout.Pause),
            _pauseIcon,
            "combat_pause",
            _data.TogglePause
        );
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.combat_status.layout"),
            ("ahead", ahead),
            ("vault", _vault),
            ("board_top", _boardTop),
            ("panel", layout.Panel),
            ("pause", layout.Pause),
            ("speed", layout.Speed)
        );
    }

    private static void Outline(TextMeshProUGUI label)
    {
        label.outlineColor = InGameTheme.Outline;
        label.outlineWidth = 0.1f;
    }

    private void Divider(TouchRect area) =>
        UiKit.Fill(
            TouchScreen.Child("Divider", _root!.transform, area),
            InGameTheme.WithAlpha(InGameTheme.RuleStrong, .65f),
            false
        );

    private static Button Control(RectTransform rect, Graphic visual, string control, Action action)
    {
        UiKit.HitArea(rect);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = visual;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(button, control, action);
        return button;
    }

    private static TouchRect Union(TouchRect a, TouchRect b)
    {
        var left = MathF.Min(a.Left, b.Left);
        var top = MathF.Min(a.Top, b.Top);
        var right = MathF.Max(a.Right, b.Right);
        var bottom = MathF.Max(a.Bottom, b.Bottom);
        return new TouchRect(left, top, MathF.Max(0f, right - left), MathF.Max(0f, bottom - top));
    }

    public void Dispose()
    {
        DestroyCanvas();
        _icons?.Dispose();
        _icons = null;
        _hiddenFrames = 0;
        _missedFrames = 0;
        _shownFrames = 0;
        _layoutKey = null;
        _keyScreen = null;
        _keyVault = null;
        _boardTop = null;
        _keyBoardTop = null;
        _relayout = null;
    }

    private void DestroyCanvas()
    {
        if (_root != null)
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _aheadKey = null;
        _skinScanned = false;
        _builtWithoutArt = false;
        _shown = false;
        _shownTime = null;
        _shownPaused = null;
        _shownSpeed = float.NaN;
        _shownCanToggle = null;
        _shownTimeColor = null;
    }
}
