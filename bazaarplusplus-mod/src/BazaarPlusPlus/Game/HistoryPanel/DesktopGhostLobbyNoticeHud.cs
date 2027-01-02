#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Infrastructure.UiTokens;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.Patches;
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal sealed class DesktopGhostLobbyNoticeHud : MonoBehaviour
{
    private const float ReferenceHeight = GhostLobbyNoticeLayout.ReferenceHeight;
    private const float AnchorPollInterval = 0.5f;
    private const float GeometryRefreshInterval = 0.25f;

    // One layer below DesktopNetworkLatencyHud (149) so the latency popover stays above during yield fade.
    private const int CanvasSortingOrder = 148;

    private static DesktopGhostLobbyNoticeHud? _current;

    private readonly GameStateProbe _gameStateProbe = new();
    private GhostLobbyNoticeController? _controller;
    private GhostLobbyNoticeLauncher? _launcher;
    private Func<DesktopOverlayPanels?>? _overlayPanels;
    private IRunContext? _runContext;
    private Func<ISavedReplayRuntime?>? _savedReplays;
    private Func<bool>? _lobbyActive;

    private NativeGameTypography.OwnedTextPreparation? _uiTypography;
    private Sprite? _historyIcon;
    private TouchCloseIcon? _fallbackCloseIcon;

    private GameObject? _canvasObject;
    private Canvas? _canvas;
    private RectTransform? _capsuleRect;
    private CanvasGroup? _capsuleGroup;
    private RectTransform? _iconRect;
    private RectTransform? _titleRect;
    private TextMeshProUGUI? _titleText;
    private RectTransform? _timeRect;
    private TextMeshProUGUI? _timeText;
    private RectTransform? _actionRect;
    private Image? _actionImage;
    private TextMeshProUGUI? _actionLabel;
    private RectTransform? _closeRect;
    private Image? _closeGlyph;

    private Button? _anchor;
    private RectTransform? _anchorRect;
    private Canvas? _anchorCanvas;
    private bool _anchorInRun;
    private float _nextAnchorCheck;
    private float _nextGeometryCheck;
    private int _lastScene = -1;
    private string? _lastBadgeText;
    private string? _contentKey;
    private string? _renderKey;
    private GhostLobbyNoticeLayoutResult _layout;
    private int _screenshotSuppressionCount;
    private bool _shown;

    internal void Initialize(
        GhostBattleSyncService syncService,
        GhostLobbyNoticeStore store,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Func<DesktopOverlayPanels?> overlayPanels,
        Func<bool> openGhostSection,
        Action<string> onBattleImported
    )
    {
        DisposeRuntime();
        _runContext = runContext ?? throw new ArgumentNullException(nameof(runContext));
        _savedReplays = savedReplays ?? throw new ArgumentNullException(nameof(savedReplays));
        _lobbyActive = lobbyActive ?? throw new ArgumentNullException(nameof(lobbyActive));
        _overlayPanels = overlayPanels ?? throw new ArgumentNullException(nameof(overlayPanels));

        _controller = new GhostLobbyNoticeController(
            syncService.PollInboxAsync,
            store,
            BppClientCacheBridge.TryGetProfileAccountId,
            onPersistenceFailure: reason =>
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.HistoryPanel,
                        "history_panel.ghost_lobby_notice.state_save_failed",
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
            ReadLaunchReadiness,
            openGhostSection,
            sessionGenerationProvider: () => _controller?.SessionGeneration ?? 0,
            onBattleImported: onBattleImported,
            beforeReplay: () => _overlayPanels?.Invoke()?.CloseOpenPanel(),
            onReplayFallback: (_, outcome, error) =>
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.HistoryPanel,
                        "history_panel.ghost_lobby_notice.replay_fallback"
                    ),
                    ("outcome", outcome),
                    ("error", DesktopGhostPushDriver.SanitizeLogToken(error))
                )
        );
        _current = this;
    }

    internal void NotifyHistoryOpened()
    {
        _controller?.NotifyHistoryOpened();
        SyncMenuBadge();
    }

    internal static IDisposable? BeginScreenshotSuppression() =>
        _current?.BeginInstanceScreenshotSuppression();

    private IDisposable BeginInstanceScreenshotSuppression()
    {
        _screenshotSuppressionCount++;
        SetVisible(false);
        return new ScreenshotSuppressionLease(this);
    }

    private void EndInstanceScreenshotSuppression()
    {
        if (_screenshotSuppressionCount > 0)
            _screenshotSuppressionCount--;
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus)
            _controller?.NotifyAppResumed();
    }

    private void OnDestroy()
    {
        if (_current == this)
            _current = null;
        DisposeRuntime();
        DestroyUi();
    }

    private void DisposeRuntime()
    {
        _controller?.Dispose();
        _controller = null;
        _launcher?.Dispose();
        _launcher = null;
        if (BppPatchHost.TryGetFeatures(out var features))
            features!.HistoryMenu.SetUnreadBadge(string.Empty);
        _lastBadgeText = null;
    }

    private void LateUpdate()
    {
        if (_controller == null || TouchPlatform.IsMobile)
            return;

        var scene = TouchNativeHud.Scene;
        if (scene != _lastScene)
        {
            _lastScene = scene;
            _anchor = null;
            _anchorRect = null;
            _anchorCanvas = null;
            _anchorInRun = false;
            _nextAnchorCheck = 0f;
            _nextGeometryCheck = 0f;
            _contentKey = null;
            _renderKey = null;
        }

        var inLobby = IsSafeInLobby();
        var nowUnscaled = Time.unscaledTime;
        var fullRunReplay = FullRunReplayGuard.IsActive;
        var replaySessionActive =
            _savedReplays?.Invoke()?.HasSavedReplaySession == true || _launcher?.IsBusy == true;

        if (
            inLobby
            && !fullRunReplay
            && (_anchor == null || !_anchor.gameObject.activeInHierarchy)
            && nowUnscaled >= _nextAnchorCheck
        )
        {
            _nextAnchorCheck = nowUnscaled + AnchorPollInterval;
            _anchor = TouchNativeHud.FindSettingsButton(out _anchorInRun);
            _anchorRect = _anchor?.GetComponent<RectTransform>();
            _anchorCanvas = _anchorRect?.GetComponentInParent<Canvas>()?.rootCanvas;
        }

        var anchorAvailable =
            !_anchorInRun
            && _anchor != null
            && _anchorRect != null
            && _anchorCanvas != null
            && _anchor.gameObject.activeInHierarchy;

        var native = ReadNativeHudFailClosed();
        var panelOpen = _overlayPanels?.Invoke()?.OpenPanelId != null;

        var surfaceClear = HudVisibility.GhostLobbyNotice(
            native,
            inLobby,
            panelOpen,
            anchorAvailable,
            hasVisibleNotice: true,
            screenshotSuppressed: _screenshotSuppressionCount > 0,
            fullRunReplayActive: fullRunReplay,
            replaySessionActive: replaySessionActive
        );

        // Prepare layout before ticking display timers so obstructed viewports or unready fonts never consume visibility time.
        var canRenderPill = false;
        if (surfaceClear && _controller.HasUnread && EnsureUi())
        {
            UpdateCloseGlyphSprite();
            var preSnapshot = _controller.CurrentSnapshot;
            if (preSnapshot.HasUnread)
            {
                var copy = GhostLobbyNoticeText.Format(
                    preSnapshot.UnreadCount,
                    preSnapshot.HasMore,
                    preSnapshot.NewestCreatedAtUtc,
                    DateTimeOffset.UtcNow,
                    L.CurrentLanguageCode,
                    L.CurrentMode
                );
                canRenderPill = PrepareLayout(copy, nowUnscaled);
            }
        }

        var hovered = _shown && _capsuleRect != null && IsPointerOverCapsule();
        var latencyPopoverOpen = DesktopNetworkLatencyHud.IsPopoverOpen;

        var snapshot = _controller.Tick(
            Time.unscaledDeltaTime,
            inLobby,
            surfaceClear,
            hovered,
            latencyPopoverOpen,
            canRenderPill
        );
        SyncMenuBadge();

        if (!surfaceClear || !canRenderPill || !snapshot.PillVisible)
        {
            SetVisible(false);
            return;
        }

        SetVisible(true);
        if (_capsuleGroup != null)
        {
            _capsuleGroup.alpha = snapshot.Alpha;
            _capsuleGroup.blocksRaycasts = snapshot.Interactable;
            _capsuleGroup.interactable = snapshot.Interactable;
        }
        if (_capsuleRect != null)
            _capsuleRect.anchoredPosition = new Vector2(
                _layout.Capsule.Left,
                -(_layout.Capsule.Top + snapshot.SlideOffsetY)
            );
    }

    private bool PrepareLayout(GhostLobbyNoticeCopy copy, float nowUnscaled)
    {
        var contentKey = $"{copy.SingleLinePlain}|{copy.ActionLabel}";
        var needGeometryCheck =
            _renderKey == null
            || nowUnscaled >= _nextGeometryCheck
            || !string.Equals(contentKey, _contentKey, StringComparison.Ordinal);
        if (!needGeometryCheck)
            return !_layout.Obstructed;

        _nextGeometryCheck = nowUnscaled + GeometryRefreshInterval;
        _contentKey = contentKey;
        return ApplyContentAndLayout(copy);
    }

    private bool ApplyContentAndLayout(GhostLobbyNoticeCopy copy)
    {
        if (
            _anchorRect == null
            || _anchorCanvas == null
            || _capsuleRect == null
            || _iconRect == null
            || _titleRect == null
            || _titleText == null
            || _timeRect == null
            || _timeText == null
            || _actionRect == null
            || _actionLabel == null
            || _closeRect == null
            || _closeGlyph == null
        )
            return false;

        var gear = TouchNativeHud.ScreenBounds(_anchorRect, _anchorCanvas, ReferenceHeight);
        var canvasWidth =
            Screen.height > 0 ? Screen.width * (ReferenceHeight / Screen.height) : 1920f;
        var key =
            $"{Screen.width}x{Screen.height}|{(int)MathF.Round(gear.Left)},{(int)MathF.Round(gear.Top)},{(int)MathF.Round(gear.Width)},{(int)MathF.Round(gear.Height)}|{copy.SingleLinePlain}|{copy.ActionLabel}";

        if (string.Equals(key, _renderKey, StringComparison.Ordinal))
            return !_layout.Obstructed;

        _renderKey = key;

        var accentHex = ColorUtility.ToHtmlStringRGB(InGameTheme.Accent);
        var mutedHex = ColorUtility.ToHtmlStringRGB(InGameTheme.InkMuted);
        var singleRich = copy.BuildSingleLineRich(
            accentHex,
            mutedHex,
            GhostLobbyNoticeLayout.DesktopTimeFontSize / GhostLobbyNoticeLayout.DesktopTitleFontSize
        );
        var doubleTitleRich = copy.BuildRichTitle(accentHex);

        _titleText.fontSize = GhostLobbyNoticeLayout.DesktopTitleFontSize;
        _timeText.fontSize = GhostLobbyNoticeLayout.DesktopTimeFontSize;
        _actionLabel.fontSize = GhostLobbyNoticeLayout.DesktopActionFontSize;

        var singleTextWidth = _titleText.GetPreferredValues(singleRich).x;
        var doubleTextWidth = Math.Max(
            _titleText.GetPreferredValues(doubleTitleRich).x,
            _timeText.GetPreferredValues(copy.RelativeTime).x
        );
        var actionLabelWidth = _actionLabel.GetPreferredValues(copy.ActionLabel).x;

        _layout = GhostLobbyNoticeLayout.ComputeDesktop(
            canvasWidth,
            ReferenceHeight,
            gear,
            singleTextWidth,
            doubleTextWidth,
            actionLabelWidth
        );
        if (_layout.Obstructed)
            return false;

        _capsuleRect.sizeDelta = new Vector2(_layout.Capsule.Width, _layout.Capsule.Height);
        PlaceChild(_iconRect, _layout.Icon);
        PlaceChild(_titleRect, _layout.Title);
        PlaceChild(_actionRect, _layout.ActionVisual);
        PlaceChild(_closeRect, _layout.CloseHit);
        _closeGlyph.rectTransform.sizeDelta = new Vector2(
            _layout.CloseGlyphSize,
            _layout.CloseGlyphSize
        );

        _actionLabel.text = copy.ActionLabel;
        if (_layout.Mode == GhostLobbyNoticeLayoutMode.SingleLine)
        {
            _titleText.text = singleRich;
            _timeText.gameObject.SetActive(false);
        }
        else
        {
            _titleText.text = doubleTitleRich;
            _timeText.text = copy.RelativeTime;
            PlaceChild(_timeRect, _layout.Time);
            _timeText.gameObject.SetActive(true);
        }

        return true;
    }

    private bool EnsureUi()
    {
        if (_canvasObject != null)
            return true;

        if (
            NativeGameTypography.PrepareOwnedText(out _uiTypography)
                != NativeGameTypography.Outcome.Ready
            || _uiTypography == null
        )
            return false;

        DesktopNativeSkin.RequestKitArt();
        _historyIcon ??= LoadHistoryIcon();
        _fallbackCloseIcon ??= new TouchCloseIcon();

        _canvasObject = new GameObject(
            "BPP_DesktopGhostLobbyNoticeCanvas",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster)
        );
        _canvasObject.transform.SetParent(transform, false);
        _canvas = _canvasObject.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = CanvasSortingOrder;
        _canvas.enabled = false;

        var scaler = _canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, ReferenceHeight);
        scaler.matchWidthOrHeight = 1f;

        _capsuleRect = CreateTopLeftRect("GhostNoticeCapsule", _canvasObject.transform);
        _capsuleGroup = _capsuleRect.gameObject.AddComponent<CanvasGroup>();
        _capsuleGroup.alpha = 0f;
        _capsuleGroup.blocksRaycasts = false;
        _capsuleGroup.interactable = false;

        AddKitLayer(_capsuleRect, "Ground", DesktopKitArt.Ground, InGameTheme.Dialog, Color.white);
        AddKitLayer(
            _capsuleRect,
            "Edge",
            DesktopKitArt.Edge,
            InGameTheme.RuleStrong,
            InGameTheme.RuleStrong
        );

        var bodyHitRect = CreateStretchRect("BodyHit", _capsuleRect);
        var bodyHitImage = bodyHitRect.gameObject.AddComponent<Image>();
        bodyHitImage.color = InGameTheme.WithAlpha(InGameTheme.Backdrop, 0.001f);
        bodyHitImage.raycastTarget = true;
        var bodyButton = bodyHitRect.gameObject.AddComponent<Button>();
        bodyButton.targetGraphic = bodyHitImage;
        bodyButton.transition = Selectable.Transition.None;
        bodyButton.navigation = new Navigation { mode = Navigation.Mode.None };
        bodyButton.onClick.AddListener(OnPrimaryActionClicked);

        _iconRect = CreateTopLeftRect("Icon", _capsuleRect);
        var iconImage = _iconRect.gameObject.AddComponent<Image>();
        iconImage.sprite = _historyIcon;
        iconImage.preserveAspect = true;
        iconImage.color = Color.white;
        iconImage.raycastTarget = false;

        _titleRect = CreateTopLeftRect("Title", _capsuleRect);
        _titleText = CreateText(
            _titleRect,
            _uiTypography,
            GhostLobbyNoticeLayout.DesktopTitleFontSize,
            InGameTheme.Ink,
            richText: true
        );

        _timeRect = CreateTopLeftRect("Time", _capsuleRect);
        _timeText = CreateText(
            _timeRect,
            _uiTypography,
            GhostLobbyNoticeLayout.DesktopTimeFontSize,
            InGameTheme.InkMuted,
            richText: false
        );
        _timeText.gameObject.SetActive(false);

        _actionRect = CreateTopLeftRect("ActionButton", _capsuleRect);
        _actionImage = _actionRect.gameObject.AddComponent<Image>();
        _actionImage.raycastTarget = true;
        var plateSprite = DesktopNativeSkin.KitArt(DesktopKitArt.Plate);
        if (plateSprite != null)
        {
            _actionImage.sprite = plateSprite;
            _actionImage.type = Image.Type.Sliced;
            _actionImage.pixelsPerUnitMultiplier = DesktopNativeSkin.KitPixelsPerUnit;
            _actionImage.color = Color.white;
        }
        else
        {
            _actionImage.color = InGameTheme.Button;
        }

        var actionButton = _actionRect.gameObject.AddComponent<Button>();
        actionButton.targetGraphic = _actionImage;
        actionButton.navigation = new Navigation { mode = Navigation.Mode.None };
        var hoverSprite = DesktopNativeSkin.KitArt(DesktopKitArt.PlateHover);
        var pressedSprite = DesktopNativeSkin.KitArt(DesktopKitArt.PlatePressed);
        if (plateSprite != null && hoverSprite != null)
        {
            actionButton.transition = Selectable.Transition.SpriteSwap;
            actionButton.spriteState = new SpriteState
            {
                highlightedSprite = hoverSprite,
                pressedSprite = pressedSprite ?? hoverSprite,
                selectedSprite = hoverSprite,
            };
        }
        else
        {
            actionButton.transition = Selectable.Transition.ColorTint;
            actionButton.colors = new ColorBlock
            {
                normalColor = Color.white,
                highlightedColor = InGameTheme.TintRestHover,
                pressedColor = InGameTheme.TintPressed,
                selectedColor = Color.white,
                disabledColor = InGameTheme.TintDisabled,
                colorMultiplier = 1f,
                fadeDuration = 0.08f,
            };
        }
        actionButton.onClick.AddListener(OnPrimaryActionClicked);

        var actionLabelRect = CreateStretchRect("Label", _actionRect);
        _actionLabel = CreateText(
            actionLabelRect,
            _uiTypography,
            GhostLobbyNoticeLayout.DesktopActionFontSize,
            InGameTheme.Ink,
            richText: false
        );
        _actionLabel.alignment = TextAlignmentOptions.Center;

        _closeRect = CreateTopLeftRect("CloseButton", _capsuleRect);
        var closeHitImage = _closeRect.gameObject.AddComponent<Image>();
        closeHitImage.color = InGameTheme.WithAlpha(InGameTheme.Backdrop, 0.001f);
        closeHitImage.raycastTarget = true;

        var glyphRect = new GameObject(
            "Glyph",
            typeof(RectTransform)
        ).GetComponent<RectTransform>();
        glyphRect.SetParent(_closeRect, false);
        glyphRect.anchorMin = new Vector2(0.5f, 0.5f);
        glyphRect.anchorMax = new Vector2(0.5f, 0.5f);
        glyphRect.pivot = new Vector2(0.5f, 0.5f);
        glyphRect.sizeDelta = new Vector2(
            GhostLobbyNoticeLayout.DesktopCloseGlyphSize,
            GhostLobbyNoticeLayout.DesktopCloseGlyphSize
        );
        _closeGlyph = glyphRect.gameObject.AddComponent<Image>();
        _closeGlyph.preserveAspect = true;
        _closeGlyph.color = InGameTheme.InkMuted;
        _closeGlyph.raycastTarget = false;
        UpdateCloseGlyphSprite();

        var closeButton = _closeRect.gameObject.AddComponent<Button>();
        closeButton.targetGraphic = _closeGlyph;
        closeButton.navigation = new Navigation { mode = Navigation.Mode.None };
        closeButton.transition = Selectable.Transition.ColorTint;
        closeButton.colors = new ColorBlock
        {
            normalColor = InGameTheme.InkMuted,
            highlightedColor = InGameTheme.Ink,
            pressedColor = InGameTheme.InkBright,
            selectedColor = InGameTheme.Ink,
            disabledColor = InGameTheme.TintDisabled,
            colorMultiplier = 1f,
            fadeDuration = 0.08f,
        };
        closeButton.onClick.AddListener(OnDismissClicked);

        return true;
    }

    private void UpdateCloseGlyphSprite()
    {
        if (_closeGlyph == null)
            return;
        DesktopNativeSkin.RequestKitArt();
        var nativeClose = DesktopNativeSkin.KitArt(DesktopKitArt.IconClose);
        var target = nativeClose ?? _fallbackCloseIcon?.Sprite;
        if (target != null && _closeGlyph.sprite != target)
            _closeGlyph.sprite = target;
    }

    private void OnPrimaryActionClicked()
    {
        if (_controller == null || _launcher == null)
            return;
        var action = _controller.PreparePrimaryAction(_launcher.CanAcceptActionFor);
        if (action.Kind == GhostLobbyNoticeActionKind.None)
            return;
        if (!_launcher.TryExecute(action))
            return;
        _controller.CommitPrimaryAction(action);
        SyncMenuBadge();
        SetVisible(false);
    }

    private void OnDismissClicked()
    {
        _controller?.DismissPill();
    }

    private void SyncMenuBadge()
    {
        var badge = _controller?.BadgeText ?? string.Empty;
        if (string.Equals(badge, _lastBadgeText, StringComparison.Ordinal))
            return;
        _lastBadgeText = badge;
        if (BppPatchHost.TryGetFeatures(out var features))
            features!.HistoryMenu.SetUnreadBadge(badge);
    }

    private bool IsSafeInLobby()
    {
        try
        {
            if (_lobbyActive?.Invoke() != true || global::SceneLoader.IsTransitioning)
                return false;
            return _runContext?.IsInGameRun != true && !IsLiveInGameRunOrSpectating();
        }
        catch
        {
            return false;
        }
    }

    internal static NativeHudState ReadNativeHudFailClosed()
    {
        var hasPopup = true;
        var inspecting = true;
        var endOfRun = true;
        var changingScene = true;
        var covered = true;
        try
        {
            hasPopup = TouchNativeHud.HasPopup;
        }
        catch { }
        try
        {
            inspecting = TouchNativeHud.IsInspectingCard;
        }
        catch { }
        try
        {
            endOfRun = AppState.CurrentState is { } state && state.IsEndOfRunState();
        }
        catch { }
        try
        {
            changingScene =
                global::SceneLoader.IsTransitioning
                || (
                    TheBazaar.Data.LoadingScreenController is TheBazaar.LoadingScreenController load
                    && load.isActiveAndEnabled
                    && load.FadeAlpha < 1f
                );
        }
        catch { }
        try
        {
            covered =
                global::SearchOpponentTransition.IsInTransition
                || TheBazaar.Data.NewDayTransitionController?.IsActive == true;
        }
        catch { }
        return new NativeHudState(hasPopup, inspecting, endOfRun, changingScene, covered);
    }

    private GhostLobbyNoticeLaunchReadiness ReadLaunchReadiness()
    {
        var inGameRun = _runContext?.IsInGameRun == true || IsLiveInGameRunOrSpectating();
        var lobbyScene = false;
        try
        {
            lobbyScene = _lobbyActive?.Invoke() == true && !global::SceneLoader.IsTransitioning;
        }
        catch { }

        var savedReplayActive = _savedReplays?.Invoke()?.HasSavedReplaySession == true;
        var native = ReadNativeHudFailClosed();
        var hasNativeObstruction =
            _screenshotSuppressionCount > 0
            || native.HasPopup
            || native.IsInspectingCard
            || native.IsEndOfRun
            || native.IsChangingScene
            || native.IsCoveredByTransition;
        var hasOpenPanel = _overlayPanels?.Invoke()?.OpenPanelId != null;

        string? accountId = null;
        try
        {
            accountId = BppClientCacheBridge.TryGetProfileAccountId()?.Trim();
        }
        catch { }

        return new GhostLobbyNoticeLaunchReadiness(
            IsInGameRun: inGameRun,
            IsLobbyActive: lobbyScene,
            HasSavedReplaySession: savedReplayActive,
            IsFullRunReplayActive: FullRunReplayGuard.IsActive,
            AccountId: string.IsNullOrEmpty(accountId) ? null : accountId,
            HasOpenPanel: hasOpenPanel,
            HasNativeObstruction: hasNativeObstruction
        );
    }

    private bool IsLiveInGameRunOrSpectating()
    {
        try
        {
            return _gameStateProbe.ComputeIsInGameRun()
                || TournamentSpectateState.IsSpectatingOrFailClosed();
        }
        catch
        {
            return true;
        }
    }

    private bool IsPointerOverCapsule()
    {
        if (_capsuleRect == null)
            return false;

        Vector2 screenPos;
        if (Mouse.current is { } mouse)
            screenPos = mouse.position.ReadValue();
        else if (Pointer.current is { } pointer)
            screenPos = pointer.position.ReadValue();
        else
            return false;

        return RectTransformUtility.RectangleContainsScreenPoint(_capsuleRect, screenPos, null);
    }

    private void SetVisible(bool visible)
    {
        if (!visible && _capsuleGroup != null)
        {
            _capsuleGroup.alpha = 0f;
            _capsuleGroup.blocksRaycasts = false;
            _capsuleGroup.interactable = false;
        }
        if (_shown == visible)
            return;
        _shown = visible;
        if (_canvas != null)
            _canvas.enabled = visible;
    }

    private static Sprite? LoadHistoryIcon()
    {
        using var stream = typeof(DesktopGhostLobbyNoticeHud).Assembly.GetManifestResourceStream(
            "BazaarPlusPlus.Resources.HistoryPanel.history-menu.png"
        );
        return stream != null
            ? DesktopNativeSkin.DecodeSprite(stream, mesh: SpriteMeshType.Tight)
            : null;
    }

    private static void AddKitLayer(
        RectTransform parent,
        string name,
        DesktopKitArt art,
        Color fallbackColor,
        Color spriteTint
    )
    {
        var rect = CreateStretchRect(name, parent);
        var image = rect.gameObject.AddComponent<Image>();
        image.raycastTarget = false;
        var sprite = DesktopNativeSkin.KitArt(art);
        if (sprite != null)
        {
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = DesktopNativeSkin.KitPixelsPerUnit;
            image.color = spriteTint;
        }
        else
        {
            image.color =
                art == DesktopKitArt.Edge
                    ? InGameTheme.WithAlpha(fallbackColor, 0f)
                    : fallbackColor;
        }
    }

    private static TextMeshProUGUI CreateText(
        RectTransform rect,
        NativeGameTypography.OwnedTextPreparation typography,
        float fontSize,
        Color color,
        bool richText
    )
    {
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        typography.Apply(text);
        text.fontStyle = FontStyles.Normal;
        text.fontSize = fontSize;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Overflow;
        text.richText = richText;
        text.raycastTarget = false;
        text.color = color;
        return text;
    }

    private static RectTransform CreateTopLeftRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        return rect;
    }

    private static RectTransform CreateStretchRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return rect;
    }

    private static void PlaceChild(RectTransform rect, TouchRect area)
    {
        rect.anchoredPosition = new Vector2(area.Left, -area.Top);
        rect.sizeDelta = new Vector2(area.Width, area.Height);
    }

    private void DestroyUi()
    {
        if (_canvasObject != null)
            Object.Destroy(_canvasObject);
        _canvasObject = null;
        _canvas = null;
        _capsuleRect = null;
        _capsuleGroup = null;
        _iconRect = null;
        _titleRect = null;
        _titleText = null;
        _timeRect = null;
        _timeText = null;
        _actionRect = null;
        _actionImage = null;
        _actionLabel = null;
        _closeRect = null;
        _closeGlyph = null;
        _uiTypography = null;
        if (_historyIcon != null)
        {
            Object.Destroy(_historyIcon.texture);
            Object.Destroy(_historyIcon);
            _historyIcon = null;
        }
        _fallbackCloseIcon?.Dispose();
        _fallbackCloseIcon = null;
        _contentKey = null;
        _renderKey = null;
        _shown = false;
    }

    private sealed class ScreenshotSuppressionLease(DesktopGhostLobbyNoticeHud owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            owner.EndInstanceScreenshotSuppression();
        }
    }
}
