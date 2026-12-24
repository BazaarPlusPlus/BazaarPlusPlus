#pragma warning disable CS0436
#nullable enable
using System.Globalization;
using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.GameInterop.Ranks;
using BazaarPlusPlus.Infrastructure.DesktopKit;
using BazaarPlusPlus.Infrastructure.UiTokens;
using HarmonyLib;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.UI.MainMenu;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.LegendaryPosition;

// Option A2 compact native brass-bordered dual-emblem plaque + Desktop hover roster card.
internal sealed class MainMenuRankPlaqueController : MonoBehaviour
{
    private const float PlaqueHeight = 72f;
    private const float PlaqueFontSize = 36f;
    private const float PlaqueIconSize = 46f;
    private const float DividerHeight = 40f;
    private const float DividerWidth = 2f;

    // Coordinates inside PlayerBanner_P (3840x2160 MainCanvas):
    // Sits directly under the player username (2ero_7925, left-aligned at x = 256, bottom ~ -244),
    // clearing RankBanner/position on the left, HeroSelectButton (-398.6), and lifted LoadoutButton (-363.2).
    private static readonly Vector2 PlaquePosition = new(256f, -254f);

    private const float PopoverWidth = 500f;
    private const float PopoverOffsetY = -10f;
    private const float PopoverFontSize = 30f;
    private const float PopoverHeaderFontSize = 26f;
    private const float PopoverEmblemSize = 36f;
    private const float PopoverRowHeight = 56f;
    private const int PopoverSortingOrder = 50;

    private static readonly FieldInfo? HeroBannerField = AccessTools.Field(
        typeof(MainMenuBaseView),
        "_heroBanner"
    );

    private static MainMenuRankPlaqueController? _active;

    private readonly NativeRankBadgeProvider _rankBadges = new();
    private readonly NativeHeroEmblemProvider _heroEmblems = new();

    private BppSettings? _config;
    private IDisposable? _rankSubscription;
    private bool _heroEventSubscribed;
    private bool _dirty = true;
    private int _skinGeneration = -1;
    private string _lastLanguage = string.Empty;
    private bool _lastClassicActive;

    private HeroBannerController? _attachedBanner;
    private RectTransform? _plaqueRoot;
    private Image? _plaquePlate;
    private Image? _plaqueEdge;
    private Image? _rankIcon;
    private TextMeshProUGUI? _overallText;
    private GameObject? _divider;
    private Image? _heroIcon;
    private TextMeshProUGUI? _heroText;

    private RectTransform? _popoverRoot;
    private Image? _popoverPlate;
    private Image? _popoverEdge;
    private TextMeshProUGUI? _popoverHeaderTitle;
    private TextMeshProUGUI? _popoverHeaderValue;
    private RectTransform? _popoverRowsRoot;
    private bool _hovered;

    private DualEmblemPlaqueModel? _lastModel;

    internal static void RequestRefresh()
    {
        if (_active != null)
            _active._dirty = true;
    }

    internal void Initialize(BppSettings config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _active = this;
        _dirty = true;
        TrySubscribeEvents();
    }

    private void OnDestroy()
    {
        if (_active == this)
            _active = null;
        UnsubscribeEvents();
        DestroyPlaque();
    }

    private void TrySubscribeEvents()
    {
        if (!_heroEventSubscribed)
        {
            try
            {
                Events.HeroChanged.AddListener(OnHeroChanged, this);
                _heroEventSubscribed = true;
            }
            catch { }
        }
        _rankSubscription ??= TrySubscribeRankRefreshed();
    }

    private IDisposable? TrySubscribeRankRefreshed()
    {
        try
        {
            return BppClientCacheBridge.SubscribeRankRefreshed(OnRankRefreshed);
        }
        catch
        {
            return null;
        }
    }

    private void UnsubscribeEvents()
    {
        if (_heroEventSubscribed)
        {
            try
            {
                Events.HeroChanged.RemoveListener(OnHeroChanged);
            }
            catch { }
            _heroEventSubscribed = false;
        }
        _rankSubscription?.Dispose();
        _rankSubscription = null;
    }

    private void OnHeroChanged(EHero _)
    {
        _dirty = true;
        LegendaryPositionUiRefresh.TryRefreshVisibleHeroBanners();
    }

    private void OnRankRefreshed()
    {
        _dirty = true;
        LegendaryPositionUiRefresh.TryRefreshVisibleDisplays();
    }

    private void LateUpdate()
    {
        if (_config == null)
            return;

        TrySubscribeEvents();

        var mode = _config.LegendaryPositionDisplayModeConfig.Value;
        if (
            mode != LegendaryPositionDisplayMode.DualEmblemBar
            || SceneLoader.ActiveScene != SceneID.HeroSelectScene
        )
        {
            DestroyPlaque();
            return;
        }

        var banner = FindMainMenuHeroBanner();
        if (banner == null || !banner.isActiveAndEnabled)
        {
            DestroyPlaque();
            return;
        }

        DesktopNativeSkin.RequestKitArt();
        var artUpdated = _rankBadges.Tick() | _heroEmblems.Tick();
        if (_skinGeneration != DesktopNativeSkin.Generation)
        {
            _skinGeneration = DesktopNativeSkin.Generation;
            artUpdated = true;
        }

        var classicActive = IsClassicHeroSelectionActive();
        var language = PlayerPreferences.Data.LanguageCode ?? string.Empty;
        if (classicActive != _lastClassicActive || language != _lastLanguage)
        {
            _lastClassicActive = classicActive;
            _lastLanguage = language;
            _dirty = true;
        }

        if (_attachedBanner != banner || _plaqueRoot == null)
        {
            DestroyPlaque();
            if (!TryBuildPlaque(banner))
                return;
            _dirty = true;
        }

        if (!_dirty && !artUpdated)
            return;

        _dirty = false;
        RefreshPlaque(classicActive);
    }

    private static HeroBannerController? FindMainMenuHeroBanner()
    {
        var view = Object.FindFirstObjectByType<MainMenuBaseView>();
        if (view == null || !view.isActiveAndEnabled)
            return null;
        return HeroBannerField?.GetValue(view) as HeroBannerController;
    }

    private static bool IsClassicHeroSelectionActive()
    {
        var classic = GameObject.Find("BPP_ClassicHeroSelection");
        return classic != null && classic.activeInHierarchy;
    }

    private bool TryBuildPlaque(HeroBannerController banner)
    {
        if (
            NativeGameTypography.PrepareOwnedText(out var font)
                != NativeGameTypography.Outcome.Ready
            || font == null
        )
            return false;

        _attachedBanner = banner;
        var root = DesktopKit.Rect(banner.transform, "BPP_DualEmblemRankPlaque");
        // PlayerBanner_P has a HorizontalLayoutGroup; ignoreLayout keeps the plaque anchored below it.
        root.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
        root.pivot = new Vector2(0f, 1f);
        root.anchoredPosition = PlaquePosition;
        root.sizeDelta = new Vector2(0f, PlaqueHeight);
        _plaqueRoot = root;

        _plaquePlate = AddBackdropLayer(root, "Plate", DesktopKitArt.Plate, InGameTheme.Dialog);
        _plaquePlate.raycastTarget = true;
        _plaqueEdge = AddBackdropLayer(root, "Edge", DesktopKitArt.Edge, InGameTheme.RuleStrong);
        _plaqueEdge.raycastTarget = false;

        var hover = root.gameObject.AddComponent<PointerHoverRelay>();
        hover.Changed += OnHoverChanged;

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
        _overallText = CreateLabel(
            root,
            font,
            "OverallText",
            PlaqueFontSize,
            InGameTheme.AccentBright,
            FontStyles.Bold
        );

        var dividerRect = DesktopKit.Rect(root, "Divider");
        DesktopKit.Size(dividerRect, DividerWidth, DividerHeight);
        var dividerImg = dividerRect.gameObject.AddComponent<Image>();
        dividerImg.color = InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.55f);
        dividerImg.raycastTarget = false;
        _divider = dividerRect.gameObject;

        _heroIcon = CreateIcon(root, "HeroEmblem", PlaqueIconSize);
        _heroText = CreateLabel(
            root,
            font,
            "HeroText",
            PlaqueFontSize,
            InGameTheme.Ink,
            FontStyles.Bold
        );
        _heroText.richText = true;

        BuildPopover(root, font);
        ApplySkin();
        return true;
    }

    private void BuildPopover(RectTransform plaque, NativeGameTypography.OwnedTextPreparation font)
    {
        var popover = DesktopKit.Rect(plaque, "BPP_HeroRatingsPopover");
        popover.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        popover.anchorMin = popover.anchorMax = new Vector2(0f, 0f);
        popover.pivot = new Vector2(0f, 1f);
        popover.anchoredPosition = new Vector2(0f, PopoverOffsetY);
        popover.sizeDelta = new Vector2(PopoverWidth, 0f);
        _popoverRoot = popover;

        // PlayerBanner_P precedes InGameOptions in sibling order; override sorting so the popover
        // floats cleanly above CHANGE HERO and EQUIP COLLECTIBLES.
        var popoverCanvas = popover.gameObject.AddComponent<Canvas>();
        popoverCanvas.overrideSorting = true;
        popoverCanvas.sortingOrder = PopoverSortingOrder;

        var group = popover.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        _popoverPlate = AddBackdropLayer(
            popover,
            "Ground",
            DesktopKitArt.Ground,
            InGameTheme.Dialog
        );
        _popoverEdge = AddBackdropLayer(
            popover,
            "Edge",
            DesktopKitArt.Edge,
            InGameTheme.RuleStrong
        );

        var column = popover.gameObject.AddComponent<VerticalLayoutGroup>();
        column.padding = new RectOffset(20, 20, 16, 16);
        column.spacing = 8f;
        column.childControlWidth = true;
        column.childControlHeight = true;
        column.childForceExpandWidth = true;
        column.childForceExpandHeight = false;

        var fitter = popover.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var header = DesktopKit.Rect(popover, "Header");
        var headerRow = header.gameObject.AddComponent<HorizontalLayoutGroup>();
        headerRow.spacing = 12f;
        headerRow.childAlignment = TextAnchor.MiddleLeft;
        headerRow.childControlWidth = true;
        headerRow.childControlHeight = true;
        headerRow.childForceExpandWidth = false;
        headerRow.childForceExpandHeight = false;
        DesktopKit.Size(header, -1f, 34f);

        _popoverHeaderTitle = CreateLabel(
            header,
            font,
            "HeaderTitle",
            PopoverHeaderFontSize,
            InGameTheme.InkMuted,
            FontStyles.Bold
        );
        _popoverHeaderTitle.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        _popoverHeaderValue = CreateLabel(
            header,
            font,
            "HeaderValue",
            PopoverHeaderFontSize,
            InGameTheme.AccentBright,
            FontStyles.Bold,
            TextAlignmentOptions.MidlineRight
        );

        var hairline = DesktopKit.Rect(popover, "Hairline");
        DesktopKit.Size(hairline, -1f, 2f);
        var hairlineImg = hairline.gameObject.AddComponent<Image>();
        hairlineImg.color = InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.45f);
        hairlineImg.raycastTarget = false;

        var rows = DesktopKit.Rect(popover, "Rows");
        var rowsCol = rows.gameObject.AddComponent<VerticalLayoutGroup>();
        rowsCol.spacing = 4f;
        rowsCol.childControlWidth = true;
        rowsCol.childControlHeight = true;
        rowsCol.childForceExpandWidth = true;
        rowsCol.childForceExpandHeight = false;
        _popoverRowsRoot = rows;

        popover.gameObject.SetActive(false);
    }

    private void RefreshPlaque(bool classicActive)
    {
        _ = classicActive;
        if (_plaqueRoot == null)
            return;

        ApplySkin();
        _plaqueRoot.anchoredPosition = PlaquePosition;

        var data = DesktopRankDisplayService.ReadMainMenuRankData();
        if (data == null)
        {
            _plaqueRoot.gameObject.SetActive(false);
            return;
        }

        var model = RankDisplayFormatter.BuildDualEmblemPlaque(data);
        _lastModel = model;
        _plaqueRoot.gameObject.SetActive(true);

        var rankSprite = _rankBadges.Get(model.Rank);
        if (_rankIcon != null)
        {
            _rankIcon.sprite = rankSprite;
            _rankIcon.gameObject.SetActive(rankSprite != null);
        }

        if (_overallText != null)
        {
            _overallText.text = model.OverallText;
            _overallText.color = model.IsLegendary ? InGameTheme.AccentBright : InGameTheme.Ink;
        }

        var heroSprite = model.HasHeroEmblem ? _heroEmblems.Get(model.HeroId) : null;
        if (_heroIcon != null)
        {
            _heroIcon.sprite = heroSprite;
            _heroIcon.gameObject.SetActive(model.HasHeroEmblem && heroSprite != null);
        }

        if (_heroText != null)
        {
            _heroText.text = model.HeroText;
            _heroText.color =
                model.HeroText == RankDisplayFormatter.EmptyValue
                    ? InGameTheme.InkMuted
                    : InGameTheme.Ink;
        }

        if (_divider != null)
            _divider.SetActive(true);

        foreach (var row in model.RosterRows)
            _heroEmblems.Request(row.HeroId);

        RefreshPopover(model);
        LayoutRebuilder.ForceRebuildLayoutImmediate(_plaqueRoot);
    }

    private void RefreshPopover(DualEmblemPlaqueModel model)
    {
        if (_popoverRoot == null || _popoverRowsRoot == null)
            return;

        var visible = _hovered && model.RosterRows.Count > 0;
        _popoverRoot.gameObject.SetActive(visible);
        if (!visible)
            return;

        if (
            NativeGameTypography.PrepareOwnedText(out var font)
                != NativeGameTypography.Outcome.Ready
            || font == null
        )
            return;

        if (_popoverHeaderTitle != null)
            _popoverHeaderTitle.text = RankDisplayText.Overall();
        if (_popoverHeaderValue != null)
            _popoverHeaderValue.text = model.OverallText;

        for (var i = _popoverRowsRoot.childCount - 1; i >= 0; i--)
            Destroy(_popoverRowsRoot.GetChild(i).gameObject);

        Services.TryGet<HeroManager>(out var heroManager);

        foreach (var row in model.RosterRows)
        {
            var item = DesktopKit.Rect(_popoverRowsRoot, row.HeroId);
            DesktopKit.Size(item, -1f, PopoverRowHeight);

            if (row.IsSelected)
            {
                var bg = DesktopKit
                    .Fill(DesktopKit.Rect(item, "SelectedBg"))
                    .gameObject.AddComponent<Image>();
                bg.color = InGameTheme.WithAlpha(InGameTheme.Accent, 0.16f);
                bg.raycastTarget = false;
                bg.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            }

            var rowLayout = item.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(14, 14, 2, 2);
            rowLayout.spacing = 16f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;

            var emblem = CreateIcon(item, "Emblem", PopoverEmblemSize);
            var sprite = _heroEmblems.Get(row.HeroId);
            emblem.sprite = sprite;
            emblem.gameObject.SetActive(sprite != null);

            var displayName = ResolveHeroName(heroManager, row.HeroId);
            var nameLabel = CreateLabel(
                item,
                font,
                "Name",
                PopoverFontSize,
                row.IsSelected ? InGameTheme.AccentBright : InGameTheme.Ink,
                row.IsSelected ? FontStyles.Bold : FontStyles.Normal
            );
            var nameLayout = nameLabel.gameObject.AddComponent<LayoutElement>();
            nameLayout.minWidth = 210f;
            nameLayout.flexibleWidth = 1f;
            nameLabel.text = displayName;

            var scoreText = row.Position is > 0
                ? $"#{row.Position.Value.ToString(CultureInfo.InvariantCulture)} · {row.Score.ToString(CultureInfo.InvariantCulture)}"
                : row.Score.ToString(CultureInfo.InvariantCulture);
            var rightLabel = CreateLabel(
                item,
                font,
                "Score",
                PopoverFontSize,
                row.IsSelected ? InGameTheme.AccentBright : InGameTheme.Ink,
                FontStyles.Bold,
                TextAlignmentOptions.MidlineRight
            );
            rightLabel.text = scoreText;
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(_popoverRoot);
    }

    private static string ResolveHeroName(HeroManager? heroManager, string heroId)
    {
        if (heroManager != null && NativeHeroEmblemProvider.TryParseHero(heroId, out var hero))
        {
            var localized = heroManager.GetHeroName(hero);
            if (!string.IsNullOrWhiteSpace(localized))
                return localized;
        }
        return heroId;
    }

    private void OnHoverChanged(bool hovered)
    {
        if (_hovered == hovered)
            return;
        _hovered = hovered;
        if (_lastModel != null)
            RefreshPopover(_lastModel);
    }

    private void ApplySkin()
    {
        PaintLayer(_plaquePlate, DesktopKitArt.Plate, InGameTheme.Dialog, Color.white);
        PaintLayer(_plaqueEdge, DesktopKitArt.Edge, InGameTheme.RuleStrong, Color.white);
        PaintLayer(_popoverPlate, DesktopKitArt.Ground, InGameTheme.Dialog, Color.white);
        PaintLayer(_popoverEdge, DesktopKitArt.Edge, InGameTheme.RuleStrong, Color.white);
    }

    private static void PaintLayer(
        Image? image,
        DesktopKitArt art,
        Color fallbackColor,
        Color spriteTint
    )
    {
        if (image == null)
            return;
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
            image.sprite = null;
            image.type = Image.Type.Simple;
            image.color =
                art == DesktopKitArt.Edge
                    ? InGameTheme.WithAlpha(fallbackColor, 0f)
                    : fallbackColor;
        }
    }

    private static Image AddBackdropLayer(
        RectTransform parent,
        string name,
        DesktopKitArt art,
        Color fallbackColor
    )
    {
        var rect = DesktopKit.Fill(DesktopKit.Rect(parent, name));
        rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var image = rect.gameObject.AddComponent<Image>();
        image.raycastTarget = false;
        PaintLayer(image, art, fallbackColor, Color.white);
        return image;
    }

    private static Image CreateIcon(Transform parent, string name, float size)
    {
        var rect = DesktopKit.Rect(parent, name);
        DesktopKit.Size(rect, size, size);
        var image = rect.gameObject.AddComponent<Image>();
        image.preserveAspect = true;
        image.raycastTarget = false;
        return image;
    }

    private static TextMeshProUGUI CreateLabel(
        Transform parent,
        NativeGameTypography.OwnedTextPreparation font,
        string name,
        float fontSize,
        Color color,
        FontStyles style,
        TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft
    )
    {
        var label = DesktopKit.Rect(parent, name).gameObject.AddComponent<TextMeshProUGUI>();
        font.Apply(label);
        label.fontSize = fontSize;
        label.color = color;
        label.fontStyle = style;
        label.alignment = alignment;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Overflow;
        label.raycastTarget = false;
        return label;
    }

    private void DestroyPlaque()
    {
        _hovered = false;
        _lastModel = null;
        if (_plaqueRoot != null)
        {
            Destroy(_plaqueRoot.gameObject);
            _plaqueRoot = null;
        }
        _attachedBanner = null;
        _plaquePlate = null;
        _plaqueEdge = null;
        _rankIcon = null;
        _overallText = null;
        _divider = null;
        _heroIcon = null;
        _heroText = null;
        _popoverRoot = null;
        _popoverPlate = null;
        _popoverEdge = null;
        _popoverHeaderTitle = null;
        _popoverHeaderValue = null;
        _popoverRowsRoot = null;
    }

    private sealed class PointerHoverRelay
        : MonoBehaviour,
            IPointerEnterHandler,
            IPointerExitHandler
    {
        internal event Action<bool>? Changed;

        public void OnPointerEnter(PointerEventData eventData) => Changed?.Invoke(true);

        public void OnPointerExit(PointerEventData eventData) => Changed?.Invoke(false);
    }
}
