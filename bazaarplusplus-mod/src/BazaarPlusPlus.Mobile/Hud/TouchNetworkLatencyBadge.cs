using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class TouchNetworkLatencyBadge : IDisposable
{
    private readonly Func<bool> _enabled;
    private readonly NetworkLatencyPingScheduler _scheduler;
    private readonly Func<string, TouchShortcutAnchor?> _readAnchor;
    private readonly Func<TouchHudIcons> _readIcons;

    private GameObject? _root;
    private RectTransform? _hitRect;
    private RectTransform? _visualRect;
    private RectTransform? _popoverRoot;
    private NetworkLatencyPopoverWidget? _view;

    private TouchLatencyBadgeLayoutKey? _layoutKey;
    private TouchLatencyLayout _layout;
    private TouchRect _gear;
    private TouchShortcutBounds _placedShortcuts;
    private TouchRect? _avoid;
    private TouchMetrics _metrics;
    private bool _shown;
    private bool _popoverOpen;
    private bool _popoverFits = true;
    private float _popoverAutoHideAt;

    private float? _cachedCurrencyLeft;
    private string? _cachedCurrencyScreen;
    private float _currencyRetryAt;

    public TouchNetworkLatencyBadge(
        Func<bool> enabled,
        Func<string, TouchShortcutAnchor?> readAnchor,
        Func<TouchHudIcons> readIcons
    )
    {
        _enabled = enabled ?? throw new ArgumentNullException(nameof(enabled));
        _readAnchor = readAnchor ?? throw new ArgumentNullException(nameof(readAnchor));
        _readIcons = readIcons ?? throw new ArgumentNullException(nameof(readIcons));
        _scheduler = new NetworkLatencyPingScheduler(
            NetworkLatencyPolicy.MobilePingInterval,
            UnityWebRequestPingHandle.Start
        );
    }

    public bool IsPopoverOpen => _shown && _popoverOpen;

    public void Tick(
        bool panelOpen,
        TouchRect? avoid = null,
        TouchWallClockAnchor? sharedWallClock = null,
        TouchScreenSnapshot? sharedScreen = null
    )
    {
        var enabled = _enabled();
        if (!enabled)
        {
            Hide();
            return;
        }

        var fullRunReplay = FullRunReplayGuard.IsActive;
        var screen = sharedScreen?.Key ?? TouchScreen.Key();
        var anchor = !fullRunReplay ? _readAnchor(screen) : null;
        var anchorAvailable = anchor != null;

        var visible = HudVisibility.TouchNetworkLatency(
            default,
            panelOpen,
            enabled,
            anchorAvailable,
            fullRunReplay
        );
        if (visible)
        {
            visible = HudVisibility.TouchNetworkLatency(
                MobilePlatform.Port.ReadNativeHud(),
                panelOpen,
                enabled,
                anchorAvailable,
                fullRunReplay
            );
        }

        if (!visible || anchor is not { } active)
        {
            Hide();
            return;
        }

        float? currencyLeft = null;
        TouchWallClockAnchor? wallClock = null;
        if (!active.InRun)
        {
            currencyLeft = ReadCurrencyLeft(screen);
        }
        else
        {
            _cachedCurrencyLeft = null;
            wallClock = sharedWallClock;
        }

        var key = TouchLatencyBadgeLayoutKey.Create(
            screen,
            active.Gear,
            active.InRun,
            active.ShortcutCount,
            active.LayoutRevision,
            currencyLeft,
            wallClock,
            avoid
        );
        var needsBuild = TouchHudLayout.NeedsLatencyBadgeRebuild(
            _layoutKey,
            key,
            _layout.Obstructed,
            MobilePlatform.Port.IsAlive(_root)
        );
        if (needsBuild)
        {
            var font = MobilePlatform.Port.GameFont();
            if (font == null)
                return;
            Build(font, key, active, currencyLeft, wallClock, avoid, sharedScreen);
        }

        if (_layout.Obstructed)
        {
            Hide();
            return;
        }

        if (!_shown)
        {
            _root!.SetActive(true);
            _shown = true;
        }

        var nowUnscaled = Time.unscaledTime;
        if (_popoverOpen)
        {
            if (PressedOutside())
                SetPopoverOpen(false);
            else if (_popoverAutoHideAt > 0f && nowUnscaled >= _popoverAutoHideAt)
                SetPopoverOpen(false);
        }

        _scheduler.Tick(
            nowUnscaled,
            active: true,
            focused: Application.isFocused,
            reachability: UnityWebRequestPingHandle.ReadNetworkReachability()
        );

        _view?.UpdateDisplay(_scheduler);
    }

    public void NotifySuspended() => _scheduler.NotifySuspended();

    public void Hide()
    {
        _scheduler.NotifySuspended();
        if (_popoverOpen)
            SetPopoverOpen(false);
        if (_shown && MobilePlatform.Port.IsAlive(_root))
            _root.SetActive(false);
        _shown = false;
    }

    public void SceneChanged()
    {
        _scheduler.NotifySuspended();
        _cachedCurrencyLeft = null;
        _cachedCurrencyScreen = null;
        _currencyRetryAt = 0f;
        SetPopoverOpen(false);
    }

    private float? ReadCurrencyLeft(string screen)
    {
        if (
            string.Equals(_cachedCurrencyScreen, screen, StringComparison.Ordinal)
            && Time.unscaledTime < _currencyRetryAt
        )
            return _cachedCurrencyLeft;

        _cachedCurrencyScreen = screen;
        _currencyRetryAt = Time.unscaledTime + 0.5f;
        _cachedCurrencyLeft = MobilePlatform.Port.TryReadMainMenuCurrencyLeft(
            UiKit.ReferenceResolution.y,
            out var left
        )
            ? left
            : null;
        return _cachedCurrencyLeft;
    }

    private void Build(
        TMP_FontAsset font,
        TouchLatencyBadgeLayoutKey key,
        TouchShortcutAnchor anchor,
        float? currencyLeft,
        TouchWallClockAnchor? wallClock,
        TouchRect? avoid,
        TouchScreenSnapshot? sharedScreen
    )
    {
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);

        _layoutKey = key;
        _gear = anchor.Gear;
        _placedShortcuts = anchor.PlacedShortcuts;
        _avoid = avoid;
        _popoverFits = true;
        _metrics = sharedScreen?.Metrics ?? TouchScreen.Read();
        _layout = TouchHudLayout.NetworkLatency(
            _metrics,
            anchor.Gear,
            anchor.InRun,
            anchor.PlacedShortcuts,
            currencyLeft,
            avoid,
            wallClock
        );
        if (_layout.Obstructed)
            return;

        var icons = _readIcons();

        _root = UiKit.CreateOverlayCanvas("BPP.NetworkLatency", 149);

        var iconRect = new TouchRect(
            _layout.Visual.Right - _layout.IconSize,
            _layout.Visual.CenterY - _layout.IconSize * 0.5f,
            _layout.IconSize,
            _layout.IconSize
        );
        _visualRect = TouchScreen.Child("SignalBadge", _root.transform, iconRect);
        _hitRect = TouchScreen.Child("LatencyHitArea", _root.transform, _layout.Hit);
        var hitArea = UiKit.HitArea(_hitRect);
        var button = _hitRect.gameObject.AddComponent<Button>();
        button.targetGraphic = hitArea;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(button, "network_latency_inspect", OnBadgeTapped);

        BuildPopover(font, icons);
        _root.SetActive(false);
        _shown = false;
        _scheduler.InvalidateDisplay();
    }

    private void BuildPopover(TMP_FontAsset font, TouchHudIcons icons)
    {
        _popoverRoot = TouchScreen.Child("LatencyPopover", _root!.transform, _layout.Popover);
        var kitPpu =
            TouchHudIcons.KitBorderPixels / Math.Max(1f, _metrics.Dp(TouchHudIcons.KitCornerDp));
        AddSlicedLayer(_popoverRoot, "Ground", icons.PopoverGround, Color.white, kitPpu);
        AddSlicedLayer(_popoverRoot, "Edge", icons.PopoverEdge, Color.white, kitPpu);

        _view = new NetworkLatencyPopoverWidget(
            _visualRect!,
            _popoverRoot,
            icons.Signals,
            _metrics.UnitsPerDp,
            _metrics.Sp(TouchChrome.ButtonSp),
            _metrics.Sp(TouchChrome.BodySp),
            _metrics.Sp(TouchChrome.BodySp),
            _metrics.Sp(TouchChrome.ButtonSp),
            (rect, size, color, wrap) => CreatePopoverText(rect, font, size, color, wrap),
            MobilePlatform.Port.SetWordWrapping,
            ResolvePopover,
            text => MobilePlatform.Port.CoverText(text)
        );
        _popoverRoot.gameObject.SetActive(_popoverOpen && _popoverFits);
    }

    private static void AddSlicedLayer(
        RectTransform parent,
        string name,
        Sprite sprite,
        Color tint,
        float pixelsPerUnitMultiplier
    )
    {
        var rect = UiKit.Rect(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var image = UiKit.Fill(rect, tint, blocksTouches: false);
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = pixelsPerUnitMultiplier;
    }

    private static TextMeshProUGUI CreatePopoverText(
        RectTransform rect,
        TMP_FontAsset font,
        float fontSize,
        Color color,
        bool wrap = false
    )
    {
        var label = UiKit.Text(rect, font, "", fontSize, TextAlignmentOptions.MidlineLeft, color);
        label.fontStyle = FontStyles.Normal;
        label.richText = false;
        MobilePlatform.Port.SetWordWrapping(label, wrap);
        label.overflowMode = wrap ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
        return label;
    }

    private void OnBadgeTapped()
    {
        var next = !_popoverOpen;
        SetPopoverOpen(next);
        if (next)
        {
            _popoverAutoHideAt =
                Time.unscaledTime
                + (float)NetworkLatencyPolicy.MobilePopoverAutoHideDelay.TotalSeconds;
            _scheduler.InvalidateDisplay();
        }
    }

    private void SetPopoverOpen(bool open)
    {
        _popoverOpen = open;
        var shouldShow = open && _popoverFits;
        if (
            MobilePlatform.Port.IsAlive(_popoverRoot)
            && _popoverRoot.gameObject.activeSelf != shouldShow
        )
            _popoverRoot.gameObject.SetActive(shouldShow);
    }

    private bool PressedOutside()
    {
        var pointer = UnityEngine.InputSystem.Pointer.current;
        if (pointer == null || !pointer.press.wasPressedThisFrame)
            return false;
        if (!MobilePlatform.Port.IsAlive(_hitRect))
            return true;
        var point = pointer.position.ReadValue();
        if (RectTransformUtility.RectangleContainsScreenPoint(_hitRect, point, null))
            return false;
        if (
            _popoverOpen
            && MobilePlatform.Port.IsAlive(_popoverRoot)
            && RectTransformUtility.RectangleContainsScreenPoint(_popoverRoot, point, null)
        )
            return false;
        return true;
    }

    private (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) ResolvePopover(
        NetworkLatencyPopoverWidget.Measure measure
    )
    {
        _popoverFits = TouchHudLayout.TryResolveLatencyPopover(
            _metrics,
            _gear,
            _placedShortcuts,
            _layout.Visual,
            _layout.Hit,
            _layout.Visual.Right,
            _avoid,
            measure,
            static (callback, width) => callback(width),
            out var plan,
            out var geo,
            out var placedPopover
        );
        if (_popoverFits)
            TouchScreen.Place(_popoverRoot!, placedPopover);
        var show = _popoverOpen && _popoverFits;
        if (_popoverRoot!.gameObject.activeSelf != show)
            _popoverRoot.gameObject.SetActive(show);
        return (plan, geo);
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _hitRect = null;
        _visualRect = null;
        _view = null;
        _popoverRoot = null;
        _layoutKey = null;
        _layout = default;
        _placedShortcuts = TouchShortcutBounds.Empty;
        _avoid = null;
        _shown = false;
        _popoverOpen = false;
    }
}
