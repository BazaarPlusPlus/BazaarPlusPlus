using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Mobile.Ui;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.TempoNet.Enums;
using Il2CppTheBazaar;
using Il2CppTheBazaar.UI.EndOfRun;
using Il2CppTheBazaar.UI.MainMenu;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidRankDisplay : IDisposable
{
    private const float PlaqueHeight = 72f;
    private const float PlaqueFontSize = 36f;
    private const float PlaqueIconSize = 46f;
    private const float DividerHeight = 40f;
    private const float DividerWidth = 2f;

    // Coordinates inside PlayerBanner_P (3840x2160 MainCanvas), directly under the player username.
    private static readonly Vector2 PlaquePosition = new(256f, -254f);

    private readonly BppSettings _config;
    private readonly RankSubscriptionRetry _subscriptionRetry = new();
    private IDisposable? _rankSubscription;
    private bool _dirty = true;
    private EHero _lastHero = EHero.Common;
    private bool _lastRandom;
    private bool _lastHasActiveRun;

    private readonly SceneProbe _viewProbe = new(1f, 1f);
    private MainMenuBaseView? _menuView;
    private HeroBannerController? _attachedBanner;
    private RectTransform? _plaqueRoot;
    private Image? _plaqueBackground;
    private Image? _rankIcon;
    private TextMeshProUGUI? _overallText;
    private Image? _heroIcon;
    private TextMeshProUGUI? _heroText;
    private Task<Sprite?>? _pendingRankArt;
    private string? _pendingRankKey;
    private Task<Sprite?>? _pendingHeroArt;
    private string? _pendingHeroKey;
    private bool _disposed;

    public AndroidRankDisplay(BppSettings config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        TrySubscribeRankRefresh();
    }

    public LegendaryPositionDisplayMode Mode => _config.LegendaryPositionDisplayModeConfig.Value;

    public void RequestRefresh()
    {
        _dirty = true;
        TryRefreshVisibleDisplays();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _rankSubscription?.Dispose();
        _rankSubscription = null;
        DestroyPlaque();
    }

    public void Tick()
    {
        if (_disposed)
            return;

        if (_rankSubscription == null)
            TrySubscribeRankRefresh();

        var mode = Mode;
        if (!AndroidLobbyScene.IsActive())
        {
            _menuView = null;
            _viewProbe.Reset();
            DestroyPlaque();
            return;
        }

        var hasActiveRun = Data.HasActiveRun;
        var hero = ResolveMainMenuHero(out var isRandom);
        if (hero != _lastHero || isRandom != _lastRandom || hasActiveRun != _lastHasActiveRun)
        {
            _lastHero = hero;
            _lastRandom = isRandom;
            _lastHasActiveRun = hasActiveRun;
            _dirty = true;
            if (
                mode
                is LegendaryPositionDisplayMode.DualEmblemBar
                    or LegendaryPositionDisplayMode.HeroPositionWithRating
            )
                TryRefreshVisibleHeroBanners();
        }

        if (mode != LegendaryPositionDisplayMode.DualEmblemBar)
        {
            DestroyPlaque();
            return;
        }

        var banner = FindMainMenuHeroBanner();
        if (banner == null || banner.WasCollected || !banner.isActiveAndEnabled)
        {
            DestroyPlaque();
            return;
        }

        var artReady = PollArt();

        if (
            _attachedBanner == null
            || _attachedBanner.WasCollected
            || _attachedBanner.Pointer != banner.Pointer
            || _plaqueRoot == null
            || _plaqueRoot.WasCollected
        )
        {
            DestroyPlaque();
            if (!TryBuildPlaque(banner))
                return;
            _dirty = true;
        }

        if (!_dirty && !artReady)
            return;

        _dirty = false;
        RefreshPlaque();
    }

    public void ApplyHeroBannerLeaderboardPosition(HeroBannerController banner)
    {
        if (banner == null || banner.WasCollected || AndroidNameOverride.IsOpponent(banner))
            return;

        var label = banner._leaderboardPositionLabel;
        if (label == null || label.WasCollected)
            return;

        var mode = Mode;
        var data = ReadMainMenuRankData();
        var formatted = RankDisplayFormatter.FormatBannerLabel(
            mode,
            data,
            label.text,
            data?.OverallPosition,
            fallbackDivision: 0,
            isLegendary: true
        );
        label.text = formatted;
        label.gameObject.SetActive(RankDisplayFormatter.ShouldShowRankLabel(mode, formatted));
    }

    public void ApplyHeroBannerDivision(HeroBannerController banner, int division)
    {
        if (banner == null || banner.WasCollected || AndroidNameOverride.IsOpponent(banner))
            return;

        var label = banner._rankDivisionLabel;
        if (label == null || label.WasCollected)
            return;

        var mode = Mode;
        var data = ReadMainMenuRankData();
        var formatted = RankDisplayFormatter.FormatBannerLabel(
            mode,
            data,
            label.text,
            fallbackPosition: null,
            fallbackDivision: division,
            isLegendary: false
        );
        label.text = formatted;
        label.gameObject.SetActive(RankDisplayFormatter.ShouldShowRankLabel(mode, formatted));
    }

    public void ApplyEndOfRunLeaderboardPosition(EndOfRunRankController controller, int position)
    {
        if (controller == null || controller.WasCollected)
            return;

        var mode = Mode;
        var data = ReadEndOfRunRankData();
        var formatted = RankDisplayFormatter.FormatEndOfRunLabel(
            mode,
            data,
            currentText: null,
            fallbackPosition: position,
            fallbackDivision: 0,
            isLegendary: true
        );
        SetLabel(controller.bigDisplay, formatted);
        SetLabel(controller.currentDisplay, formatted);
        SetLabel(controller.nextDisplay, formatted);
        SetLabel(controller.bigDisplaySwap, formatted);
    }

    public void ApplyEndOfRunDivision(EndOfRunRankController controller, int division)
    {
        if (controller == null || controller.WasCollected)
            return;

        var mode = Mode;
        var data = ReadEndOfRunRankData();
        var formatted = RankDisplayFormatter.FormatEndOfRunLabel(
            mode,
            data,
            currentText: null,
            fallbackPosition: null,
            fallbackDivision: division,
            isLegendary: false
        );
        SetLabel(controller.bigDisplay, formatted);
        SetLabel(controller.currentDisplay, formatted);
    }

    public void ApplyEndOfRunRankUpCompleted(EndOfRunRankController controller)
    {
        if (controller == null || controller.WasCollected)
            return;

        if (controller.postRunRank == ERank.Legendary)
            ApplyEndOfRunLeaderboardPosition(controller, controller.postRunLeaderboardPosition);
        else
            ApplyEndOfRunDivision(controller, controller.postRunRankDivision);
    }

    public void TryRefreshVisibleDisplays()
    {
        TryRefreshVisibleHeroBanners();
        TryRefreshVisibleEndOfRunRanks();
    }

    private void TryRefreshVisibleHeroBanners()
    {
        var data = ReadMainMenuRankData();
        var hasRank =
            data?.Rank != null
            && Enum.TryParse<ERank>(data.Rank, true, out var parsedRank)
            && Enum.IsDefined(typeof(ERank), parsedRank);
        var rank = hasRank ? Enum.Parse<ERank>(data!.Rank!, true) : ERank.Bronze;
        var division = data?.Division ?? 0;
        var position = AndroidGameIds.Optional(data?.OverallPosition);

        using var pass = new BannerRefreshPass();
        foreach (
            var banner in Object.FindObjectsByType<HeroBannerController>(FindObjectsSortMode.None)
        )
        {
            if (
                banner == null
                || banner.WasCollected
                || !banner.isActiveAndEnabled
                || AndroidNameOverride.IsOpponent(banner)
            )
                continue;

            if (hasRank)
                banner.UpdateRank(rank, division, position);
            else
                banner.SetLeaderboardPosition(position);
        }
    }

    private void TryRefreshVisibleEndOfRunRanks()
    {
        foreach (
            var controller in Object.FindObjectsByType<EndOfRunRankController>(
                FindObjectsSortMode.None
            )
        )
        {
            if (controller == null || controller.WasCollected || !controller.isActiveAndEnabled)
                continue;

            if (
                controller.currentRank == ERank.Legendary
                || controller.postRunRank == ERank.Legendary
            )
            {
                var pos =
                    controller.currentRank == ERank.Legendary
                        ? controller.currentLeaderboardPosition
                        : controller.postRunLeaderboardPosition;
                ApplyEndOfRunLeaderboardPosition(controller, pos);
            }
            else
            {
                var div =
                    controller.postRunRankDivision > 0
                        ? controller.postRunRankDivision
                        : controller.currentRankDivision;
                if (div > 0)
                    ApplyEndOfRunDivision(controller, div);
            }
        }
    }

    private void TrySubscribeRankRefresh()
    {
        if (!_subscriptionRetry.TryStart(Time.unscaledTime))
            return;
        try
        {
            _rankSubscription = AndroidClientCache.SubscribeRankRefreshed(() =>
            {
                _dirty = true;
                TryRefreshVisibleDisplays();
            });
        }
        catch { }
    }

    private HeroBannerController? FindMainMenuHeroBanner()
    {
        var view = _menuView;
        if (view is null || view.WasCollected || view == null || !view.isActiveAndEnabled)
        {
            if (!_viewProbe.TryStart((int)AndroidLobbyScene.Lobby, Time.unscaledTime))
                return null;
            _menuView = view = Object.FindFirstObjectByType<MainMenuBaseView>();
        }
        return view != null && view.isActiveAndEnabled ? view._heroBanner : null;
    }

    private bool TryBuildPlaque(HeroBannerController banner)
    {
        var font = AndroidGameFont.Font;
        if (font == null || font.WasCollected)
            return false;

        _attachedBanner = banner;
        var root = NewRect(banner.transform, "BPP_DualEmblemRankPlaque");
        // PlayerBanner_P has a HorizontalLayoutGroup; ignoreLayout keeps the plaque anchored below it.
        root.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
        root.pivot = new Vector2(0f, 1f);
        root.anchoredPosition = PlaquePosition;
        root.sizeDelta = new Vector2(0f, PlaqueHeight);
        _plaqueRoot = root;

        var bgRect = FillRect(NewRect(root, "Backdrop"));
        bgRect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var bg = bgRect.gameObject.AddComponent<Image>();
        bg.raycastTarget = false;
        var nativeArt = new AndroidNativeArt();
        if (nativeArt.Frame != null)
        {
            bg.sprite = nativeArt.Frame;
            bg.type = Image.Type.Sliced;
            bg.color = InGameTheme.ArtFrameTint;
        }
        else
        {
            bg.color = InGameTheme.WithAlpha(InGameTheme.Dialog, 0.92f);
        }
        _plaqueBackground = bg;

        var group = root.gameObject.AddComponent<HorizontalLayoutGroup>();
        group.padding = new RectOffset(22, 24, 10, 10);
        group.spacing = 14f;
        group.childAlignment = TextAnchor.MiddleLeft;
        group.childControlWidth = true;
        group.childControlHeight = true;
        group.childForceExpandWidth = false;
        group.childForceExpandHeight = false;

        var fitter = root.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        _rankIcon = CreateIcon(root, "RankBadge", PlaqueIconSize);
        _overallText = CreateLabel(root, font, "OverallText", InGameTheme.AccentBright);

        var dividerRect = NewRect(root, "Divider");
        SetSize(dividerRect, DividerWidth, DividerHeight);
        var divider = dividerRect.gameObject.AddComponent<Image>();
        divider.color = InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.55f);
        divider.raycastTarget = false;

        _heroIcon = CreateIcon(root, "HeroEmblem", PlaqueIconSize);
        _heroText = CreateLabel(root, font, "HeroText", InGameTheme.Ink);
        _heroText.richText = true;

        return true;
    }

    private void RefreshPlaque()
    {
        if (_plaqueRoot == null || _plaqueRoot.WasCollected)
            return;

        var data = ReadMainMenuRankData();
        if (data == null)
        {
            _plaqueRoot.gameObject.SetActive(false);
            return;
        }

        var model = RankDisplayFormatter.BuildDualEmblemPlaque(data);
        _plaqueRoot.gameObject.SetActive(true);

        if (_overallText != null && !_overallText.WasCollected)
        {
            _overallText.text = model.OverallText;
            _overallText.color = model.IsLegendary ? InGameTheme.AccentBright : InGameTheme.Ink;
        }

        if (_heroText != null && !_heroText.WasCollected)
        {
            _heroText.text = model.HeroText;
            _heroText.color =
                model.HeroText == RankDisplayFormatter.EmptyValue
                    ? InGameTheme.InkMuted
                    : InGameTheme.Ink;
        }

        // A cold badge load awaits the asset before calling back into IL2CPP for its sprite.
        using (AndroidMainThread.Host.Enter())
        {
            RequestRankArt(model.Rank);
            RequestHeroArt(model.HasHeroEmblem ? model.HeroId : null);
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(_plaqueRoot);
    }

    private void RequestRankArt(string? rank)
    {
        if (_rankIcon == null || _rankIcon.WasCollected)
            return;
        if (string.IsNullOrWhiteSpace(rank))
        {
            _rankIcon.gameObject.SetActive(false);
            return;
        }
        if (
            string.Equals(_pendingRankKey, rank, StringComparison.OrdinalIgnoreCase)
            && _pendingRankArt != null
        )
            return;

        _pendingRankKey = rank;
        _pendingRankArt = AndroidRankArt.Rank(rank);
        if (
            _pendingRankArt is { IsCompletedSuccessfully: true, Result: { } sprite }
            && !sprite.WasCollected
        )
        {
            _rankIcon.sprite = sprite;
            _rankIcon.gameObject.SetActive(true);
            _pendingRankArt = null;
        }
        else if (_rankIcon.sprite == null || _rankIcon.sprite.WasCollected)
        {
            _rankIcon.gameObject.SetActive(false);
        }
    }

    private void RequestHeroArt(string? heroId)
    {
        if (_heroIcon == null || _heroIcon.WasCollected)
            return;
        if (string.IsNullOrWhiteSpace(heroId))
        {
            _pendingHeroKey = null;
            _pendingHeroArt = null;
            _heroIcon.gameObject.SetActive(false);
            return;
        }
        if (
            string.Equals(_pendingHeroKey, heroId, StringComparison.OrdinalIgnoreCase)
            && _pendingHeroArt != null
        )
            return;

        _pendingHeroKey = heroId;
        _pendingHeroArt = AndroidRankArt.HeroEmblem(heroId);
        if (
            _pendingHeroArt is { IsCompletedSuccessfully: true, Result: { } sprite }
            && !sprite.WasCollected
        )
        {
            _heroIcon.sprite = sprite;
            _heroIcon.gameObject.SetActive(true);
            _pendingHeroArt = null;
        }
        else if (_heroIcon.sprite == null || _heroIcon.sprite.WasCollected)
        {
            _heroIcon.gameObject.SetActive(false);
        }
    }

    private bool PollArt()
    {
        var changed = false;
        if (_pendingRankArt is { IsCompleted: true } rankTask)
        {
            _pendingRankArt = null;
            if (
                rankTask.Status == TaskStatus.RanToCompletion
                && rankTask.Result is { } sprite
                && !sprite.WasCollected
                && _rankIcon != null
                && !_rankIcon.WasCollected
            )
            {
                _rankIcon.sprite = sprite;
                _rankIcon.gameObject.SetActive(true);
                changed = true;
            }
        }
        if (_pendingHeroArt is { IsCompleted: true } heroTask)
        {
            _pendingHeroArt = null;
            if (
                heroTask.Status == TaskStatus.RanToCompletion
                && heroTask.Result is { } sprite
                && !sprite.WasCollected
                && _heroIcon != null
                && !_heroIcon.WasCollected
            )
            {
                _heroIcon.sprite = sprite;
                _heroIcon.gameObject.SetActive(true);
                changed = true;
            }
        }
        return changed;
    }

    private void DestroyPlaque()
    {
        _pendingRankArt = null;
        _pendingRankKey = null;
        _pendingHeroArt = null;
        _pendingHeroKey = null;
        if (_plaqueRoot != null && !_plaqueRoot.WasCollected)
            Object.Destroy(_plaqueRoot.gameObject);
        _plaqueRoot = null;
        _attachedBanner = null;
        _plaqueBackground = null;
        _rankIcon = null;
        _overallText = null;
        _heroIcon = null;
        _heroText = null;
    }

    private static RankDisplayData? ReadMainMenuRankData()
    {
        var hero = ResolveMainMenuHero(out var isRandom);
        var heroId = hero == EHero.Common ? null : AndroidGameIds.Hero(hero);
        return AndroidClientCache.TryGetRankDisplayData(heroId, isRandom, out var data)
            ? data
            : null;
    }

    private static RankDisplayData? ReadEndOfRunRankData()
    {
        var hero = RankDisplayFormatter.ResolveHero(
            Data.Run?.Player?.Hero,
            EHero.Common,
            static () => Data.SelectedHero
        );
        var heroId = hero == EHero.Common ? null : AndroidGameIds.Hero(hero);
        return AndroidClientCache.TryGetRankDisplayData(heroId, isRandomHero: false, out var data)
            ? data
            : null;
    }

    private static EHero ResolveMainMenuHero(out bool isRandom)
    {
        isRandom = !Data.HasActiveRun && PlayerPreferences.Data?.RandomHeroEnabled == true;
        return RankDisplayFormatter.ResolveHero(
            Data.HasActiveRun ? Data.Run?.Player?.Hero : null,
            EHero.Common,
            static () => Data.SelectedHero
        );
    }

    private static void SetLabel(EndOfRunRankController.RankDisplay? display, string text)
    {
        if (display == null || display.WasCollected)
            return;
        var label = display.rankLabel;
        if (label == null || label.WasCollected)
            return;
        label.text = text;
    }

    private static RectTransform NewRect(Transform parent, string name)
    {
        var go = new GameObject(name);
        var rect = go.AddComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    private static RectTransform FillRect(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return rect;
    }

    private static void SetSize(RectTransform rect, float width, float height)
    {
        var element = rect.gameObject.AddComponent<LayoutElement>();
        element.minWidth = element.preferredWidth = width;
        element.minHeight = element.preferredHeight = height;
        element.flexibleWidth = 0f;
        element.flexibleHeight = 0f;
    }

    private static Image CreateIcon(Transform parent, string name, float size)
    {
        var rect = NewRect(parent, name);
        SetSize(rect, size, size);
        var image = rect.gameObject.AddComponent<Image>();
        image.preserveAspect = true;
        image.raycastTarget = false;
        return image;
    }

    private static TextMeshProUGUI CreateLabel(
        Transform parent,
        TMP_FontAsset font,
        string name,
        Color color
    )
    {
        var label = NewRect(parent, name).gameObject.AddComponent<TextMeshProUGUI>();
        label.font = font;
        AndroidGameFont.Cover(label);
        label.fontSize = PlaqueFontSize;
        label.fontStyle = FontStyles.Bold;
        label.color = color;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Overflow;
        label.raycastTarget = false;
        return label;
    }
}
