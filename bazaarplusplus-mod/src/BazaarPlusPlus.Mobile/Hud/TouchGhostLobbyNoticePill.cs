#nullable enable
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class TouchGhostLobbyNoticeSource : IDisposable
{
    private readonly GhostLobbyNoticeController _controller;
    private readonly GhostLobbyNoticeLauncher _launcher;
    private readonly Func<bool> _isSafeInLobby;
    private readonly Func<bool> _isReplaySessionActive;
    private readonly Func<NativeHudState> _readNativeHudFailClosed;
    private readonly Func<bool>? _isScreenshotSuppressed;
    private readonly Action<string>? _onBadgeChanged;
    private string? _lastBadge;
    private bool _disposed;

    public TouchGhostLobbyNoticeSource(
        GhostBattleSyncService syncService,
        GhostLobbyNoticeStore store,
        Func<string?> accountIdProvider,
        Func<ISavedReplayRuntime?> savedReplays,
        string replayDirectoryPath,
        Func<GhostLobbyNoticeLaunchReadiness> readinessProbe,
        Func<bool> isSafeInLobby,
        Func<bool> isReplaySessionActive,
        Func<NativeHudState> readNativeHudFailClosed,
        Func<bool> openGhostSection,
        Func<bool>? isScreenshotSuppressed = null,
        Action<string>? onBattleImported = null,
        Action? beforeReplay = null,
        Action<string>? onBadgeChanged = null
    )
    {
        _isSafeInLobby = isSafeInLobby ?? throw new ArgumentNullException(nameof(isSafeInLobby));
        _isReplaySessionActive =
            isReplaySessionActive ?? throw new ArgumentNullException(nameof(isReplaySessionActive));
        _readNativeHudFailClosed =
            readNativeHudFailClosed
            ?? throw new ArgumentNullException(nameof(readNativeHudFailClosed));
        _isScreenshotSuppressed = isScreenshotSuppressed;
        _onBadgeChanged = onBadgeChanged;

        _controller = new GhostLobbyNoticeController(
            syncService.PollInboxAsync,
            store,
            accountIdProvider,
            onPersistenceFailure: reason =>
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Touch,
                        "touch.ghost_lobby_notice.state_save_failed",
                        storm: ["reason_code"]
                    ),
                    ("reason_code", reason)
                ),
            onSessionInvalidated: () => _launcher?.InvalidatePending()
        );
        _launcher = new GhostLobbyNoticeLauncher(
            syncService,
            savedReplays,
            replayDirectoryPath,
            readinessProbe,
            openGhostSection,
            sessionGenerationProvider: () => _controller.SessionGeneration,
            onBattleImported: onBattleImported,
            beforeReplay: beforeReplay,
            onReplayFallback: (_, outcome, error) =>
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Touch,
                        "touch.ghost_lobby_notice.replay_fallback"
                    ),
                    ("outcome", outcome),
                    ("error", string.IsNullOrWhiteSpace(error) ? "unknown" : error!)
                )
        );
    }

    public string BadgeText => _disposed ? string.Empty : _controller.BadgeText;

    public bool HasUnread => !_disposed && _controller.HasUnread;

    public GhostLobbyNoticeSnapshot CurrentSnapshot =>
        _disposed ? default : _controller.CurrentSnapshot;

    public bool IsBusy => !_disposed && _launcher.IsBusy;

    public bool IsSafeInLobby()
    {
        if (_disposed)
            return false;
        try
        {
            return _isSafeInLobby();
        }
        catch
        {
            return false;
        }
    }

    public bool IsReplaySessionActive()
    {
        if (_disposed)
            return false;
        try
        {
            return _isReplaySessionActive() || _launcher.IsBusy;
        }
        catch
        {
            return true;
        }
    }

    public NativeHudState ReadNativeHudFailClosed()
    {
        try
        {
            return _readNativeHudFailClosed();
        }
        catch
        {
            return new NativeHudState(true, true, true, true, true);
        }
    }

    public bool IsScreenshotSuppressed()
    {
        if (_isScreenshotSuppressed == null)
            return false;
        try
        {
            return _isScreenshotSuppressed();
        }
        catch
        {
            return true;
        }
    }

    public GhostLobbyNoticeSnapshot Tick(
        float deltaTime,
        bool inLobby,
        bool surfaceClear,
        bool latencyPopoverOpen,
        bool canRenderPill
    )
    {
        if (_disposed)
            return default;

        using var scope = MobilePlatform.Port.EnterMainThread();
        var snapshot = _controller.Tick(
            deltaTime,
            inLobby,
            surfaceClear,
            hovered: false,
            latencyPopoverOpen,
            canRenderPill
        );
        SyncBadge();
        return snapshot;
    }

    public void NotifyHistoryOpened()
    {
        if (_disposed)
            return;
        _controller.NotifyHistoryOpened();
        SyncBadge();
    }

    public void NotifyAppResumed()
    {
        if (!_disposed)
            _controller.NotifyAppResumed();
    }

    public void DismissPill()
    {
        if (!_disposed)
            _controller.DismissPill();
    }

    public bool TryActivatePrimaryAction()
    {
        if (_disposed)
            return false;
        using var scope = MobilePlatform.Port.EnterMainThread();
        var action = _controller.PreparePrimaryAction(_launcher.CanAcceptActionFor);
        if (action.Kind == GhostLobbyNoticeActionKind.None)
            return false;
        if (!_launcher.TryExecute(action))
            return false;
        _controller.CommitPrimaryAction(action);
        SyncBadge();
        return true;
    }

    private void SyncBadge()
    {
        var badge = _controller.BadgeText;
        if (string.Equals(badge, _lastBadge, StringComparison.Ordinal))
            return;
        _lastBadge = badge;
        _onBadgeChanged?.Invoke(badge);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _controller.Dispose();
        _launcher.Dispose();
        if (!string.IsNullOrEmpty(_lastBadge))
        {
            _lastBadge = string.Empty;
            _onBadgeChanged?.Invoke(string.Empty);
        }
    }
}

internal sealed class TouchGhostLobbyNoticePill : IDisposable
{
    // One layer below TouchNetworkLatencyBadge (149) so the latency popover stays above during yield fade.
    private const int CanvasSortingOrder = 148;

    private readonly TouchGhostLobbyNoticeSource _source;
    private readonly Func<string, (TouchRect Gear, bool InRun, int ShortcutCount)?> _readAnchor;
    private readonly Func<TouchHudIcons> _readIcons;
    private readonly Func<bool> _isLatencyPopoverOpen;

    private TouchCloseIcon? _closeIcon;
    private GameObject? _root;
    private RectTransform? _capsuleRect;
    private CanvasGroup? _capsuleGroup;
    private Image? _groundImage;
    private Image? _edgeImage;
    private RectTransform? _iconRect;
    private RectTransform? _titleRect;
    private TextMeshProUGUI? _titleText;
    private RectTransform? _timeRect;
    private TextMeshProUGUI? _timeText;
    private RectTransform? _actionVisualRect;
    private Image? _actionVisualImage;
    private RectTransform? _actionHitRect;
    private TextMeshProUGUI? _actionLabel;
    private RectTransform? _closeHitRect;
    private RectTransform? _closeGlyphRect;

    private string? _layoutKey;
    private GhostLobbyNoticeLayoutResult _layout;
    private bool _shown;

    public TouchGhostLobbyNoticePill(
        TouchGhostLobbyNoticeSource source,
        Func<string, (TouchRect Gear, bool InRun, int ShortcutCount)?> readAnchor,
        Func<TouchHudIcons> readIcons,
        Func<bool> isLatencyPopoverOpen
    )
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _readAnchor = readAnchor ?? throw new ArgumentNullException(nameof(readAnchor));
        _readIcons = readIcons ?? throw new ArgumentNullException(nameof(readIcons));
        _isLatencyPopoverOpen =
            isLatencyPopoverOpen ?? throw new ArgumentNullException(nameof(isLatencyPopoverOpen));
    }

    public void Tick(bool panelOpen, TouchScreenSnapshot? sharedScreen = null)
    {
        var snapshotScreen = sharedScreen ?? TouchScreen.ReadSnapshot();
        var screenKey = snapshotScreen.Key;
        var metrics = snapshotScreen.Metrics;

        var inLobby = _source.IsSafeInLobby();
        var fullRunReplay = FullRunReplayGuard.IsActive;
        var replaySessionActive = _source.IsReplaySessionActive();
        var screenshotSuppressed = _source.IsScreenshotSuppressed();
        var anchor = !fullRunReplay ? _readAnchor(screenKey) : null;
        var anchorAvailable = anchor is { InRun: false };

        var surfaceClear = HudVisibility.GhostLobbyNotice(
            default,
            inLobby,
            panelOpen,
            anchorAvailable,
            hasVisibleNotice: true,
            screenshotSuppressed: screenshotSuppressed,
            fullRunReplayActive: fullRunReplay,
            replaySessionActive: replaySessionActive
        );
        if (surfaceClear)
        {
            surfaceClear = HudVisibility.GhostLobbyNotice(
                _source.ReadNativeHudFailClosed(),
                inLobby,
                panelOpen,
                anchorAvailable,
                hasVisibleNotice: true,
                screenshotSuppressed: screenshotSuppressed,
                fullRunReplayActive: fullRunReplay,
                replaySessionActive: replaySessionActive
            );
        }

        // Compute layout before ticking display timers so obstructed screens or unready fonts never mark seen.
        var canRenderPill = false;
        if (surfaceClear && _source.HasUnread && anchor is { InRun: false } active && EnsureUi())
        {
            var preState = _source.CurrentSnapshot;
            if (preState.HasUnread)
            {
                var copy = GhostLobbyNoticeText.Format(
                    preState.UnreadCount,
                    preState.HasMore,
                    preState.NewestCreatedAtUtc,
                    DateTimeOffset.UtcNow,
                    L.CurrentLanguageCode,
                    L.CurrentMode
                );
                var collectionShortcut = TouchHudLayout.ShortcutBelow(metrics, active.Gear, 0);
                canRenderPill = ApplyContentAndLayout(
                    screenKey,
                    metrics,
                    active.Gear,
                    collectionShortcut,
                    copy
                );
            }
        }

        var latencyPopoverOpen = _isLatencyPopoverOpen();
        var state = _source.Tick(
            Time.unscaledDeltaTime,
            inLobby,
            surfaceClear,
            latencyPopoverOpen,
            canRenderPill
        );

        if (!surfaceClear || !canRenderPill || !state.PillVisible)
        {
            Hide();
            return;
        }

        if (!_shown && MobilePlatform.Port.IsAlive(_root))
        {
            _root.SetActive(true);
            _shown = true;
        }

        if (MobilePlatform.Port.IsAlive(_capsuleGroup))
        {
            _capsuleGroup.alpha = state.Alpha;
            _capsuleGroup.blocksRaycasts = state.Interactable;
            _capsuleGroup.interactable = state.Interactable;
        }
        if (MobilePlatform.Port.IsAlive(_capsuleRect))
        {
            _capsuleRect.anchoredPosition = new Vector2(
                _layout.Capsule.Left,
                -(_layout.Capsule.Top + state.SlideOffsetY * _layout.Scale)
            );
        }
    }

    public void Hide()
    {
        if (MobilePlatform.Port.IsAlive(_capsuleGroup))
        {
            _capsuleGroup.alpha = 0f;
            _capsuleGroup.blocksRaycasts = false;
            _capsuleGroup.interactable = false;
        }
        if (_shown && MobilePlatform.Port.IsAlive(_root))
            _root.SetActive(false);
        _shown = false;
    }

    public void SceneChanged()
    {
        Hide();
        _layoutKey = null;
    }

    private bool EnsureUi()
    {
        if (MobilePlatform.Port.IsAlive(_root))
            return true;

        var font = MobilePlatform.Port.GameFont();
        if (font == null)
            return false;

        var icons = _readIcons();
        _closeIcon ??= new TouchCloseIcon();

        _root = UiKit.CreateOverlayCanvas("BPP.GhostLobbyNotice", CanvasSortingOrder);
        _capsuleRect = TouchScreen.Child("GhostNoticeCapsule", _root.transform, default);
        _capsuleGroup = _capsuleRect.gameObject.AddComponent<CanvasGroup>();
        _capsuleGroup.alpha = 0f;
        _capsuleGroup.blocksRaycasts = false;
        _capsuleGroup.interactable = false;

        _groundImage = AddSlicedLayer(_capsuleRect, "Ground", icons.PopoverGround, Color.white);
        _edgeImage = AddSlicedLayer(
            _capsuleRect,
            "Edge",
            icons.PopoverEdge,
            InGameTheme.RuleStrong
        );

        var bodyHitRect = UiKit.Rect(
            "BodyHit",
            _capsuleRect,
            Vector2.zero,
            Vector2.one,
            Vector2.zero,
            Vector2.zero
        );
        var bodyHit = UiKit.HitArea(bodyHitRect);
        var bodyButton = bodyHitRect.gameObject.AddComponent<Button>();
        bodyButton.targetGraphic = bodyHit;
        bodyButton.transition = Selectable.Transition.None;
        bodyButton.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(bodyButton, "ghost_lobby_notice_open", OnPrimaryTapped);

        _iconRect = TouchScreen.Child("Icon", _capsuleRect, default);
        var iconImage = UiKit.Fill(_iconRect, Color.white, blocksTouches: false);
        iconImage.sprite = icons.History;
        iconImage.preserveAspect = true;

        _titleRect = TouchScreen.Child("Title", _capsuleRect, default);
        _titleText = CreateLabel(_titleRect, font, InGameTheme.Ink, richText: true);

        _timeRect = TouchScreen.Child("Time", _capsuleRect, default);
        _timeText = CreateLabel(_timeRect, font, InGameTheme.InkMuted, richText: false);
        _timeText.gameObject.SetActive(false);

        _actionVisualRect = TouchScreen.Child("ActionVisual", _capsuleRect, default);
        _actionVisualImage = UiKit.Fill(_actionVisualRect, Color.white, blocksTouches: false);
        _actionVisualImage.sprite = icons.Plate;
        _actionVisualImage.type = Image.Type.Sliced;

        var actionLabelRect = UiKit.Rect(
            "Label",
            _actionVisualRect,
            Vector2.zero,
            Vector2.one,
            Vector2.zero,
            Vector2.zero
        );
        _actionLabel = CreateLabel(actionLabelRect, font, InGameTheme.Ink, richText: false);
        _actionLabel.alignment = TextAlignmentOptions.Center;

        _actionHitRect = TouchScreen.Child("ActionHit", _capsuleRect, default);
        var actionHit = UiKit.HitArea(_actionHitRect);
        var actionButton = _actionHitRect.gameObject.AddComponent<Button>();
        actionButton.targetGraphic = _actionVisualImage;
        actionButton.navigation = new Navigation { mode = Navigation.Mode.None };
        actionButton.transition = Selectable.Transition.SpriteSwap;
        actionButton.spriteState = new SpriteState { pressedSprite = icons.PlatePressed };
        _ = actionHit;
        UiActions.OnTap(actionButton, "ghost_lobby_notice_action", OnPrimaryTapped);

        _closeHitRect = TouchScreen.Child("CloseHit", _capsuleRect, default);
        var closeHit = UiKit.HitArea(_closeHitRect);
        _closeGlyphRect = UiKit.Fixed(
            "Glyph",
            _closeHitRect,
            new Vector2(0.5f, 0.5f),
            Vector2.zero,
            new Vector2(12f, 12f)
        );
        var closeGlyphImage = UiKit.Fill(
            _closeGlyphRect,
            InGameTheme.InkMuted,
            blocksTouches: false
        );
        closeGlyphImage.sprite = _closeIcon.Sprite;
        closeGlyphImage.preserveAspect = true;

        var closeButton = _closeHitRect.gameObject.AddComponent<Button>();
        closeButton.targetGraphic = closeHit;
        closeButton.transition = Selectable.Transition.None;
        closeButton.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(closeButton, "ghost_lobby_notice_dismiss", OnDismissTapped);

        _root.SetActive(false);
        _shown = false;
        _layoutKey = null;
        return true;
    }

    private bool ApplyContentAndLayout(
        string screenKey,
        TouchMetrics metrics,
        TouchRect gear,
        TouchRect collectionShortcut,
        GhostLobbyNoticeCopy copy
    )
    {
        if (
            !MobilePlatform.Port.IsAlive(_capsuleRect)
            || !MobilePlatform.Port.IsAlive(_iconRect)
            || !MobilePlatform.Port.IsAlive(_titleRect)
            || _titleText == null
            || !MobilePlatform.Port.IsAlive(_timeRect)
            || _timeText == null
            || !MobilePlatform.Port.IsAlive(_actionVisualRect)
            || !MobilePlatform.Port.IsAlive(_actionHitRect)
            || _actionLabel == null
            || !MobilePlatform.Port.IsAlive(_closeHitRect)
            || !MobilePlatform.Port.IsAlive(_closeGlyphRect)
        )
            return false;

        var key =
            $"{screenKey}|{(int)MathF.Round(gear.Left)},{(int)MathF.Round(gear.Top)},{(int)MathF.Round(gear.Width)},{(int)MathF.Round(gear.Height)}|{(int)MathF.Round(collectionShortcut.Left)},{(int)MathF.Round(collectionShortcut.Top)},{(int)MathF.Round(collectionShortcut.Width)},{(int)MathF.Round(collectionShortcut.Height)}|{copy.SingleLinePlain}|{copy.ActionLabel}";
        if (string.Equals(key, _layoutKey, StringComparison.Ordinal))
            return !_layout.Obstructed;

        _layoutKey = key;

        var scale = GhostLobbyNoticeLayout.MobileScale(metrics);
        var titleFontSize = Math.Max(
            metrics.BodyText,
            GhostLobbyNoticeLayout.DesktopTitleFontSize * scale
        );
        var timeFontSize = Math.Max(
            metrics.BodyText,
            GhostLobbyNoticeLayout.DesktopTimeFontSize * scale
        );
        var actionFontSize = Math.Max(
            metrics.BodyText,
            GhostLobbyNoticeLayout.DesktopActionFontSize * scale
        );

        var accentHex = ColorUtility.ToHtmlStringRGB(InGameTheme.Accent);
        var mutedHex = ColorUtility.ToHtmlStringRGB(InGameTheme.InkMuted);
        var singleRich = copy.BuildSingleLineRich(
            accentHex,
            mutedHex,
            timeFontSize / Math.Max(1f, titleFontSize)
        );
        var doubleTitleRich = copy.BuildRichTitle(accentHex);

        _titleText.fontSize = titleFontSize;
        _timeText.fontSize = timeFontSize;
        _actionLabel.fontSize = actionFontSize;

        var singleTextWidth = _titleText.GetPreferredValues(singleRich).x;
        var doubleTextWidth = Math.Max(
            _titleText.GetPreferredValues(doubleTitleRich).x,
            _timeText.GetPreferredValues(copy.RelativeTime).x
        );
        var actionLabelWidth = _actionLabel.GetPreferredValues(copy.ActionLabel).x;

        _layout = GhostLobbyNoticeLayout.ComputeMobile(
            metrics,
            gear,
            collectionShortcut,
            singleTextWidth,
            doubleTextWidth,
            actionLabelWidth
        );
        if (_layout.Obstructed)
            return false;

        var kitPpu =
            TouchHudIcons.KitBorderPixels / Math.Max(1f, metrics.Dp(TouchHudIcons.KitCornerDp));
        if (_groundImage != null)
            _groundImage.pixelsPerUnitMultiplier = kitPpu;
        if (_edgeImage != null)
            _edgeImage.pixelsPerUnitMultiplier = kitPpu;
        if (_actionVisualImage != null)
            _actionVisualImage.pixelsPerUnitMultiplier = kitPpu;

        TouchScreen.Place(_capsuleRect, _layout.Capsule);
        TouchScreen.Place(_iconRect, _layout.Icon);
        TouchScreen.Place(_titleRect, _layout.Title);
        TouchScreen.Place(_actionVisualRect, _layout.ActionVisual);
        TouchScreen.Place(_actionHitRect, _layout.ActionHit);
        TouchScreen.Place(_closeHitRect, _layout.CloseHit);
        _closeGlyphRect.sizeDelta = new Vector2(_layout.CloseGlyphSize, _layout.CloseGlyphSize);

        _actionLabel.text = copy.ActionLabel;
        MobilePlatform.Port.CoverText(_actionLabel);

        if (_layout.Mode == GhostLobbyNoticeLayoutMode.SingleLine)
        {
            _titleText.text = singleRich;
            MobilePlatform.Port.CoverText(_titleText);
            _timeText.gameObject.SetActive(false);
        }
        else
        {
            _titleText.text = doubleTitleRich;
            MobilePlatform.Port.CoverText(_titleText);
            _timeText.text = copy.RelativeTime;
            MobilePlatform.Port.CoverText(_timeText);
            TouchScreen.Place(_timeRect, _layout.Time);
            _timeText.gameObject.SetActive(true);
        }

        return true;
    }

    private void OnPrimaryTapped()
    {
        if (_source.TryActivatePrimaryAction())
            Hide();
    }

    private void OnDismissTapped()
    {
        _source.DismissPill();
    }

    private static Image AddSlicedLayer(
        RectTransform parent,
        string name,
        Sprite sprite,
        Color tint
    )
    {
        var rect = UiKit.Rect(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var image = UiKit.Fill(rect, tint, blocksTouches: false);
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        return image;
    }

    private static TextMeshProUGUI CreateLabel(
        RectTransform rect,
        TMP_FontAsset font,
        Color color,
        bool richText
    )
    {
        var label = UiKit.Text(
            rect,
            font,
            string.Empty,
            GhostLobbyNoticeLayout.DesktopTitleFontSize,
            TextAlignmentOptions.MidlineLeft,
            color
        );
        label.fontStyle = FontStyles.Normal;
        label.richText = richText;
        MobilePlatform.Port.SetWordWrapping(label, false);
        label.overflowMode = TextOverflowModes.Overflow;
        return label;
    }

    public void Dispose()
    {
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _capsuleRect = null;
        _capsuleGroup = null;
        _groundImage = null;
        _edgeImage = null;
        _iconRect = null;
        _titleRect = null;
        _titleText = null;
        _timeRect = null;
        _timeText = null;
        _actionVisualRect = null;
        _actionVisualImage = null;
        _actionHitRect = null;
        _actionLabel = null;
        _closeHitRect = null;
        _closeGlyphRect = null;
        _closeIcon?.Dispose();
        _closeIcon = null;
        _layoutKey = null;
        _shown = false;
    }
}
