#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure.DesktopKit;
using BazaarPlusPlus.Infrastructure.UiTokens;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.FullRunReplay;
using TheBazaar;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayHud(
    FullRunReplaySession session,
    Func<Task> exit,
    Func<FullRunReplayTargetHint?, bool> updateNativeHighlight
) : IDisposable
{
    internal const float PlaqueWidth = FullRunDock.ReplayWidth;
    internal const float PlaqueHeight = FullRunDock.ReplayHeight;
    private RectTransform _plaque = null!;
    private RectTransform _upper = null!;
    private FullRunProgressBar _progress = null!;
    internal const int FallbackSortingOrder = 145;
    private const float FallbackExitSize = 44f;
    private const float FallbackExitOffset = 16f;
    private const float AnchorRetryInterval = 0.25f;

    private readonly List<DayCell> _days = new();
    private readonly List<BronzePlaque> _plaques = new();
    private readonly FullRunReplayDrawerState _drawerState = new();
    private readonly Vector3[] _cornerScratch = new Vector3[4];

    private GameObject? _root;
    private Canvas? _canvas;
    private DesktopKit? _kit;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;
    private int _skinGeneration = -1;

    private SearchOpponentTransition? _nativeCanvasOwner;
    private Canvas? _nativeCanvas;

    private KitButton _dayToggle = null!;
    private TextMeshProUGUI _preview = null!;
    private TextMeshProUGUI _count = null!;
    private KitButton _prev = null!;
    private KitButton _next = null!;
    private RectTransform _drawer = null!;
    private ScrollRect _drawerScroll = null!;
    private RectTransform _badge = null!;
    private TextMeshProUGUI _actionLabel = null!;
    private KitPlate _actionBackground = null!;
    private FullRunReplayStepKind? _actionKind;

    private RectTransform? _exitRect;
    private Button? _exitButton;
    private KitPlate? _exitFallbackPlate;
    private RectTransform? _exitRingContainer;
    private RectTransform? _exitIconRect;
    private Button? _exitAnchor;
    private RectTransform? _exitAnchorRect;
    private Canvas? _exitAnchorCanvas;
    private float _nextAnchorCheck;
    private bool _exitUsingNativeRing;
    private DesktopExitPlacementKey? _lastExitPlacementKey;

    internal void Tick()
    {
        var snapshot = session.Snapshot;
        if (snapshot.CurrentStep == null || snapshot.Phase is Idle or Exiting)
        {
            updateNativeHighlight(null);
            return;
        }
        DesktopNativeSkin.Request();
        DesktopNativeSkin.Poll();
        if (_root == null)
        {
            if (
                NativeGameTypography.PrepareOwnedText(out var font)
                != NativeGameTypography.Outcome.Ready
            )
                return;
            _kit = new DesktopKit(font!);
            Build(snapshot, _kit);
        }
        _kit!.Tick();
        RefreshNativePlaquesIfReady();
        SyncCanvasLayering();
        PlaceBottomDock();
        SyncExitButtonAnchor();
        if (!ReferenceEquals(_shown, snapshot))
        {
            Bind(snapshot);
            _shown = snapshot;
        }
        _progress.Tick();
        Highlight(
            snapshot.TargetHint(
                _chinese,
                hint =>
                    DesktopFullRunReplayHighlightAdapter.TryGetTargetWorldPosition(hint).HasValue
            )
        );
        HandleKeys();
    }

    private void HandleKeys()
    {
        if (Keyboard.current is not { } keys)
            return;
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (
            selected != null
            && (
                selected.GetComponentInParent<TMP_InputField>()?.isFocused == true
                || selected.GetComponentInParent<InputField>()?.isFocused == true
            )
        )
            return;
        if (keys.escapeKey.wasPressedThisFrame)
        {
            if (
                CombatReplayRuntime
                    .Instance?.GetComponent<DesktopOverlayPanels>()
                    ?.OwnsEscapeThisFrame != true
            )
                _ = exit();
        }
        else if (_prev.interactable && keys.leftArrowKey.wasPressedThisFrame)
            _ = ObserveAsync(session.StepPreviousAsync());
        else if (
            _next.interactable
            && (keys.spaceKey.wasPressedThisFrame || keys.rightArrowKey.wasPressedThisFrame)
        )
            _ = ObserveAsync(session.StepNextAsync());
    }

    private void Build(FullRunReplayHudSnapshot snapshot, DesktopKit kit)
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        _drawerState.Collapse();
        _root = new GameObject(
            "BPP.FullRunReplay",
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster)
        );
        UnityEngine.Object.DontDestroyOnLoad(_root);
        _canvas = _root.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = FallbackSortingOrder;
        var scaler = _root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        BuildBottomPlaque(kit);
        BuildUpperRow(snapshot, kit);
        BuildTopRightExitButton(kit);
        BuildTargetBadge(kit);
        CombatStatusBar.CombatStatusBar.BoundsChanged += PlaceBottomDock;

        _skinGeneration = -1;
        RefreshNativePlaquesIfReady();
        SyncCanvasLayering();
        SyncExitButtonAnchor();
    }

    private void PlaceBottomDock()
    {
        if (_root == null || _canvas == null)
            return;
        var canvas = _canvas;
        var root = (RectTransform)_root.transform;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var measured = CombatStatusBar.CombatStatusBar.VisibleBounds;
        var viewport = measured?.Viewport ?? Screen.safeArea;
        if (measured == null && camera != null)
        {
            viewport.min = Vector2.Max(viewport.min, camera.pixelRect.min);
            viewport.max = Vector2.Min(viewport.max, camera.pixelRect.max);
        }
        var reference = Mathf.Min(viewport.width / 1920f, viewport.height / 1080f);
        // Reserve the default clock footprint if the user disabled the timer.
        var clock =
            measured?.Bar
            ?? new CombatStatusBar.CombatStatusBarBounds(
                viewport.center.x,
                viewport.yMin,
                220 * reference,
                PlaqueHeight * reference
            );
        var dock = FullRunDock.Place(clock, viewport.xMax, reference);
        if (dock.Scale <= 0)
        {
            _plaque.localScale = _upper.localScale = Vector3.zero;
            return;
        }
        if (
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                root,
                new Vector2(dock.Left + dock.Width / 2, dock.Bottom),
                camera,
                out var point
            )
        )
            return;
        var scale = dock.Scale / canvas.scaleFactor;
        var width = dock.Width / dock.Scale;
        _plaque.sizeDelta = new Vector2(width, dock.Height / dock.Scale);
        var upper = dock.Upper(_drawerState.IsExpanded);
        _upper.sizeDelta = new Vector2(width, upper.Height / dock.Scale);
        _plaque.localScale = _upper.localScale = Vector3.one * scale;
        _plaque.anchoredPosition = point - root.rect.min;
        _upper.anchoredPosition =
            _plaque.anchoredPosition
            + Vector2.up * ((upper.Bottom - dock.Bottom) / canvas.scaleFactor);
    }

    private void BuildBottomPlaque(DesktopKit kit)
    {
        var plaque = DesktopKit.Rect(_root!.transform, "Plaque");
        _plaque = plaque;
        plaque.anchorMin = plaque.anchorMax = Vector2.zero;
        plaque.pivot = new Vector2(0.5f, 0f);
        plaque.sizeDelta = new Vector2(PlaqueWidth, PlaqueHeight);
        AddBronzePlaque(plaque, kit);

        var row = DesktopKit.Fill(DesktopKit.Rect(plaque, "Row"));
        var group = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        group.padding = new RectOffset(8, 8, 4, 4);
        group.spacing = 6f;
        group.childAlignment = TextAnchor.MiddleCenter;
        group.childControlWidth = true;
        group.childControlHeight = true;
        group.childForceExpandWidth = false;
        group.childForceExpandHeight = false;

        _dayToggle = kit.Button(row, "D1 · 0h ▲", KitButtonKind.Chip, KitSize.Sm, ToggleDayDrawer);
        _dayToggle.name = "DayToggle";
        _dayToggle.InkOverride = InGameTheme.AccentBright;
        ConfigureCompactButton(_dayToggle, width: 118f, height: 34f, fontSize: 15f, padX: 8);

        AddVerticalDivider(row);

        var track = DesktopKit.Rect(row, "Progress");
        DesktopKit.Size(track, 140f, 9f).flexibleWidth = 1f;
        _progress = new FullRunProgressBar(track, 1f);

        _count = kit.Text(
            row,
            "",
            KitTextRole.Caption,
            InGameTheme.InkMuted,
            TextAlignmentOptions.MidlineRight
        );
        _count.name = "Count";
        _count.richText = false;
        _count.fontSize = 14f;
        StyleHudText(_count, 0.12f);
        DesktopKit.Size(_count, 54f, 34f);

        AddVerticalDivider(row);

        _prev = kit.Button(
            row,
            "◀",
            KitButtonKind.Secondary,
            KitSize.Sm,
            () => _ = ObserveAsync(session.StepPreviousAsync())
        );
        _prev.name = "Previous";
        ConfigureCompactButton(_prev, width: 48f, height: 34f, fontSize: 15f, padX: 4);

        _next = kit.Button(
            row,
            _chinese ? L.ResolveChinese("▶ 下一步") : "▶ Next",
            KitButtonKind.Primary,
            KitSize.Sm,
            () => _ = ObserveAsync(session.StepNextAsync())
        );
        _next.name = "Next";
        ConfigureCompactButton(_next, width: 108f, height: 34f, fontSize: 15f, padX: 8);
    }

    private void BuildUpperRow(FullRunReplayHudSnapshot snapshot, DesktopKit kit)
    {
        _upper = DesktopKit.Rect(_root!.transform, "UpperRow");
        _upper.anchorMin = _upper.anchorMax = Vector2.zero;
        _upper.pivot = new Vector2(.5f, 0);
        _upper.sizeDelta = new Vector2(PlaqueWidth, FullRunDock.ActionHeight);
        AddBronzePlaque(_upper, kit);

        _preview = kit.Text(
            _upper,
            "",
            KitTextRole.Meta,
            InGameTheme.Ink,
            TextAlignmentOptions.Midline
        );
        _preview.name = "Action";
        _preview.richText = false;
        _preview.fontSize = 15f;
        _preview.textWrappingMode = TextWrappingModes.NoWrap;
        _preview.overflowMode = TextOverflowModes.Ellipsis;
        _preview.maxVisibleLines = 1;
        StyleHudText(_preview, .14f);
        var text = DesktopKit.Fill(_preview.rectTransform);
        text.offsetMin = new Vector2(12, 0);
        text.offsetMax = new Vector2(-12, 0);

        _drawer = DesktopKit.Fill(DesktopKit.Rect(_upper, "DayDrawer"));
        var viewport = DesktopKit.Fill(DesktopKit.Rect(_drawer, "Viewport"));
        viewport.offsetMin = new Vector2(6f, 4f);
        viewport.offsetMax = new Vector2(-6f, -4f);
        viewport.gameObject.AddComponent<RectMask2D>();

        var content = DesktopKit.Rect(viewport, "Days");
        content.anchorMin = new Vector2(0f, 0f);
        content.anchorMax = new Vector2(0f, 1f);
        content.pivot = new Vector2(0f, 0.5f);
        content.anchoredPosition = Vector2.zero;
        var layout = content.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 4f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        _drawerScroll = _drawer.gameObject.AddComponent<ScrollRect>();
        _drawerScroll.viewport = viewport;
        _drawerScroll.content = content;
        _drawerScroll.horizontal = true;
        _drawerScroll.vertical = false;
        _drawerScroll.movementType = ScrollRect.MovementType.Clamped;
        _drawerScroll.scrollSensitivity = 36f;

        var count = snapshot.DaySegments.Count;
        var innerWidth = PlaqueWidth - 12f;
        var cellWidth = count > 0 ? Mathf.Max(52f, (innerWidth - (count - 1) * 4f) / count) : 52f;
        foreach (var segment in snapshot.DaySegments)
        {
            var day = segment.Day;
            var button = kit.Button(
                content,
                "D" + day,
                KitButtonKind.Secondary,
                KitSize.Sm,
                () =>
                {
                    _drawerState.OnDaySelected();
                    ApplyDrawerVisibility();
                    _ = ObserveAsync(session.JumpToDayAsync(day));
                }
            );
            button.name = "Day" + day;
            ConfigureCompactButton(button, width: cellWidth, height: 30f, fontSize: 13f, padX: 4);

            Image? markImage = null;
            TextMeshProUGUI? dotFallback = null;
            DesktopKitArt? markArt = null;
            if (segment.PvpResult?.ToLowerInvariant() is "win" or "loss")
            {
                var won = string.Equals(
                    segment.PvpResult,
                    "win",
                    StringComparison.OrdinalIgnoreCase
                );
                markArt = won ? DesktopKitArt.MarkWon : DesktopKitArt.MarkLost;
                var markBox = DesktopKit.Rect(button.transform, "Result");
                DesktopKit.Size(markBox, 14f, 14f);
                markImage = markBox.gameObject.AddComponent<Image>();
                markImage.preserveAspect = true;
                markImage.raycastTarget = false;
                dotFallback = kit.Text(
                    markBox,
                    "●",
                    KitTextRole.Caption,
                    won ? InGameTheme.Success : InGameTheme.Failure,
                    TextAlignmentOptions.Center
                );
                DesktopKit.Fill(dotFallback.rectTransform);
                dotFallback.fontSize = 11f;
                dotFallback.richText = false;
                ApplyDayMark(markImage, dotFallback, markArt.Value);
            }
            _days.Add(new DayCell(day, button, markImage, dotFallback, markArt));
        }

        // Collapsed by default for maximum board breathing room.
        _drawer.gameObject.SetActive(false);
    }

    private void BuildTopRightExitButton(DesktopKit kit)
    {
        _exitRect = DesktopKit.Rect(_root!.transform, "ExitButton");
        PlaceExitFallback();

        var hit = _exitRect.gameObject.AddComponent<Image>();
        hit.color = Color.clear;
        hit.raycastTarget = true;

        _exitFallbackPlate = kit.Plate(
            _exitRect,
            new KitLook(
                DesktopKitArt.Plate,
                Color.white,
                InGameTheme.Button,
                DesktopKitArt.Edge,
                Color.white
            ),
            "FallbackPlate"
        );
        _exitFallbackPlate.Image.raycastTarget = false;

        _exitRingContainer = DesktopKit.Fill(DesktopKit.Rect(_exitRect, "NativeRing"));
        _exitRingContainer.gameObject.SetActive(false);

        _exitIconRect = kit.Icon(_exitRect, KitIcon.Close, 18f, InGameTheme.InkBright);
        _exitIconRect.anchorMin =
            _exitIconRect.anchorMax =
            _exitIconRect.pivot =
                new Vector2(0.5f, 0.5f);
        _exitIconRect.anchoredPosition = Vector2.zero;
        _exitIconRect.sizeDelta = new Vector2(18f, 18f);
        AddDropShadow(_exitIconRect.gameObject);

        _exitButton = _exitRect.gameObject.AddComponent<Button>();
        _exitButton.targetGraphic = _exitFallbackPlate.Image;
        _exitButton.navigation = new Navigation { mode = Navigation.Mode.None };
        ApplyExitButtonTint(_exitButton);
        _exitButton.onClick.AddListener(() => _ = ObserveAsync(exit()));
    }

    private void BuildTargetBadge(DesktopKit kit)
    {
        _badge = DesktopKit.Rect(_root!.transform, "Target");
        _badge.anchorMin = _badge.anchorMax = _badge.pivot = new Vector2(0.5f, 0.5f);
        _badge.sizeDelta = new Vector2(90f, 28f);
        _actionBackground = kit.Plate(_badge, KitLook.None);
        _actionLabel = kit.Text(
            _badge,
            "",
            KitTextRole.Meta,
            InGameTheme.Outline,
            TextAlignmentOptions.Center
        );
        DesktopKit.Fill(_actionLabel.rectTransform);
        _actionLabel.fontSize = 15f;
        _actionLabel.richText = false;
        _actionLabel.raycastTarget = false;
        _actionKind = null;
        _badge.gameObject.SetActive(false);
    }

    private void AddBronzePlaque(RectTransform target, DesktopKit kit)
    {
        var fallback = kit.Surface(target, KitSurface.Floating);
        var backing = CreatePlaqueImage(target, "NativeBacking", new Vector2(2f, 2f));
        var frame = CreatePlaqueImage(target, "NativeFrame", Vector2.zero);
        _plaques.Add(new BronzePlaque(fallback.Image, backing, frame));
    }

    private static Image CreatePlaqueImage(RectTransform parent, string name, Vector2 inset)
    {
        var rect = DesktopKit.Fill(DesktopKit.Rect(parent, name));
        rect.offsetMin = inset;
        rect.offsetMax = -inset;
        rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var image = rect.gameObject.AddComponent<Image>();
        image.type = Image.Type.Sliced;
        image.raycastTarget = false;
        image.enabled = false;
        return image;
    }

    private void RefreshNativePlaquesIfReady()
    {
        var hasNative =
            DesktopNativeSkin.Has(DesktopSkinPart.BrownCenter)
            && DesktopNativeSkin.Has(DesktopSkinPart.Frame);
        if (_skinGeneration == DesktopNativeSkin.Generation)
            return;
        _skinGeneration = DesktopNativeSkin.Generation;

        if (hasNative)
        {
            var brown = DesktopNativeSkin.Get(DesktopSkinPart.BrownCenter)!;
            var frame = DesktopNativeSkin.Get(DesktopSkinPart.Frame)!;
            var brownBevel = brown.rect.height / 38f * 100f / brown.pixelsPerUnit;
            var frameBevel = frame.rect.height / 38f * 100f / frame.pixelsPerUnit;
            foreach (var plaque in _plaques)
            {
                if (plaque.Backing == null || plaque.Frame == null)
                    continue;
                plaque.Backing.sprite = brown;
                plaque.Backing.color = Color.white;
                plaque.Backing.pixelsPerUnitMultiplier = brownBevel;
                plaque.Backing.enabled = true;
                plaque.Frame.sprite = frame;
                plaque.Frame.color = Color.white;
                plaque.Frame.pixelsPerUnitMultiplier = frameBevel;
                plaque.Frame.enabled = true;
                if (plaque.Fallback != null)
                    plaque.Fallback.enabled = false;
            }
        }
        else
        {
            foreach (var plaque in _plaques)
            {
                if (plaque.Backing != null)
                    plaque.Backing.enabled = false;
                if (plaque.Frame != null)
                    plaque.Frame.enabled = false;
                if (plaque.Fallback != null)
                    plaque.Fallback.enabled = true;
            }
        }

        foreach (var day in _days)
        {
            if (day.MarkImage != null && day.MarkArt is { } art)
                ApplyDayMark(day.MarkImage, day.DotFallback, art);
        }
    }

    private static void ApplyDayMark(
        Image markImage,
        TextMeshProUGUI? dotFallback,
        DesktopKitArt art
    )
    {
        var sprite = DesktopNativeSkin.KitArt(art);
        markImage.sprite = sprite;
        markImage.enabled = sprite != null;
        if (dotFallback != null)
            dotFallback.gameObject.SetActive(sprite == null);
    }

    private void SyncCanvasLayering()
    {
        if (_root == null || _canvas == null)
            return;

        var transition = Singleton<SearchOpponentTransition>.Instance;
        if (transition != _nativeCanvasOwner || _nativeCanvas == null)
        {
            _nativeCanvasOwner = transition;
            _nativeCanvas = transition != null ? transition.GetComponent<Canvas>() : null;
        }
        var nativeCanvas = _nativeCanvas;
        if (
            nativeCanvas != null
            && nativeCanvas.renderMode == RenderMode.ScreenSpaceCamera
            && nativeCanvas.worldCamera is { } camera
            && camera != null
            && camera.isActiveAndEnabled
            && float.IsFinite(nativeCanvas.planeDistance)
            && nativeCanvas.planeDistance > camera.nearClipPlane
            && nativeCanvas.planeDistance < camera.farClipPlane
        )
        {
            var changed = false;
            if (_canvas.renderMode != RenderMode.ScreenSpaceCamera)
            {
                _canvas.renderMode = RenderMode.ScreenSpaceCamera;
                changed = true;
            }
            if (_canvas.worldCamera != camera)
            {
                _canvas.worldCamera = camera;
                changed = true;
            }
            if (!Mathf.Approximately(_canvas.planeDistance, nativeCanvas.planeDistance))
            {
                _canvas.planeDistance = nativeCanvas.planeDistance;
                changed = true;
            }
            if (_canvas.sortingLayerID != nativeCanvas.sortingLayerID)
            {
                _canvas.sortingLayerID = nativeCanvas.sortingLayerID;
                changed = true;
            }
            // AboveBoard transition covers start at order 0 (new day) and 14 (PvP).
            if (_canvas.sortingOrder != -1)
                _canvas.sortingOrder = -1;
            var layer = ObjectLayers.aboveBoardLayer;
            if (_root.layer != layer)
            {
                _root.layer = layer;
                Helpers.UpdateLayerRecursive(_root, layer);
            }
            if (changed)
            {
                ((RectTransform)_root.transform).ForceUpdateRectTransforms();
                _lastExitPlacementKey = null;
            }
            return;
        }

        var overlayChanged = false;
        if (_canvas.renderMode != RenderMode.ScreenSpaceOverlay)
        {
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayChanged = true;
        }
        if (_canvas.worldCamera != null)
        {
            _canvas.worldCamera = null;
            overlayChanged = true;
        }
        if (_canvas.sortingOrder != FallbackSortingOrder)
            _canvas.sortingOrder = FallbackSortingOrder;
        if (overlayChanged)
        {
            ((RectTransform)_root.transform).ForceUpdateRectTransforms();
            _lastExitPlacementKey = null;
        }
    }

    private void SyncExitButtonAnchor()
    {
        if (_exitRect == null || _canvas == null || _root == null)
            return;

        if (
            (_exitAnchor == null || !_exitAnchor.gameObject.activeInHierarchy)
            && Time.unscaledTime >= _nextAnchorCheck
        )
        {
            _nextAnchorCheck = Time.unscaledTime + AnchorRetryInterval;
            _exitAnchor = TouchNativeHud.FindSettingsButton(out _);
            _exitAnchorRect = _exitAnchor?.GetComponent<RectTransform>();
            _exitAnchorCanvas = _exitAnchorRect?.GetComponentInParent<Canvas>()?.rootCanvas;
            _lastExitPlacementKey = null;
        }

        if (
            _exitAnchor == null
            || _exitAnchorRect == null
            || _exitAnchorCanvas == null
            || !_exitAnchor.gameObject.activeInHierarchy
        )
        {
            if (_exitUsingNativeRing)
                SwitchExitToFallback();
            return;
        }

        var gearScreen = ReadScreenRect(_exitAnchorRect, _exitAnchorCanvas);
        if (gearScreen.width <= 1f || gearScreen.height <= 1f)
        {
            if (_exitUsingNativeRing)
                SwitchExitToFallback();
            return;
        }

        var rootRect = (RectTransform)_root.transform;
        var scale = _canvas.scaleFactor;
        var rootSize = rootRect.rect.size;
        if (!float.IsFinite(scale) || scale <= 0.001f || rootSize.x <= 1f || rootSize.y <= 1f)
            return;

        var uiCamera =
            _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
        var leftEdge = FindLeftmostTopBarEdge(_exitAnchor, _exitAnchorCanvas, gearScreen);
        var key = DesktopExitPlacementKey.Create(
            Screen.width,
            Screen.height,
            (int)_canvas.renderMode,
            uiCamera != null ? uiCamera.GetInstanceID() : 0,
            scale,
            rootSize.x,
            rootSize.y,
            leftEdge,
            gearScreen.center.y,
            gearScreen.width,
            gearScreen.height
        );
        if (_exitUsingNativeRing && _lastExitPlacementKey == key)
            return;

        var gapPixels = Mathf.Max(6f, gearScreen.width * 0.14f);
        var targetCenter = new Vector2(
            leftEdge - gapPixels - gearScreen.width * 0.5f,
            gearScreen.center.y
        );
        if (
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                rootRect,
                targetCenter,
                uiCamera,
                out var localCenter
            )
        )
        {
            if (_exitUsingNativeRing)
                SwitchExitToFallback();
            return;
        }

        var canvasSize = new Vector2(gearScreen.width / scale, gearScreen.height / scale);
        if (!_exitUsingNativeRing)
        {
            ApplyNativeRingArt(_exitAnchor, _exitAnchorRect, _exitAnchorCanvas);
            if (!_exitUsingNativeRing)
                return;
        }

        _exitRect.anchorMin = _exitRect.anchorMax = _exitRect.pivot = new Vector2(0.5f, 0.5f);
        _exitRect.sizeDelta = canvasSize;
        _exitRect.anchoredPosition = new Vector2(
            Mathf.Clamp(
                localCenter.x,
                rootRect.rect.xMin + canvasSize.x * 0.5f,
                rootRect.rect.xMax - canvasSize.x * 0.5f
            ),
            Mathf.Clamp(
                localCenter.y,
                rootRect.rect.yMin + canvasSize.y * 0.5f,
                rootRect.rect.yMax - canvasSize.y * 0.5f
            )
        );
        if (_exitIconRect != null)
        {
            var iconSide = Mathf.Clamp(Mathf.Min(canvasSize.x, canvasSize.y) * 0.44f, 14f, 24f);
            _exitIconRect.sizeDelta = new Vector2(iconSide, iconSide);
        }
        _lastExitPlacementKey = key;
    }

    private void ApplyNativeRingArt(Button gear, RectTransform gearRect, Canvas gearCanvas)
    {
        if (_exitRingContainer == null || _exitButton == null)
            return;

        for (var i = _exitRingContainer.childCount - 1; i >= 0; i--)
            UnityEngine.Object.Destroy(_exitRingContainer.GetChild(i).gameObject);

        var art = TouchNativeArt.RoundArtFor(gear, gearRect, gearCanvas);
        if (art.Layers.Count == 0)
        {
            SwitchExitToFallback();
            return;
        }

        Image? primaryGraphic = null;
        foreach (var layer in art.Layers)
        {
            var part = DesktopKit.Rect(_exitRingContainer, "RingLayer");
            // Normalized anchors ensure native ring layers stretch cleanly whenever the
            // Exit button resizes across CanvasScaler passes or window resizes.
            part.anchorMin = new Vector2(layer.Bounds.Left, 1f - layer.Bounds.Bottom);
            part.anchorMax = new Vector2(layer.Bounds.Right, 1f - layer.Bounds.Top);
            part.offsetMin = Vector2.zero;
            part.offsetMax = Vector2.zero;
            var image = part.gameObject.AddComponent<Image>();
            image.sprite = layer.Sprite;
            image.color = layer.Color;
            image.raycastTarget = false;
            primaryGraphic ??= image;
        }

        if (_root != null && _canvas?.renderMode == RenderMode.ScreenSpaceCamera)
            Helpers.UpdateLayerRecursive(_exitRingContainer.gameObject, _root.layer);

        _exitRingContainer.gameObject.SetActive(true);
        if (_exitFallbackPlate != null)
            _exitFallbackPlate.Image.gameObject.SetActive(false);
        _exitIconRect?.SetAsLastSibling();
        _exitButton.targetGraphic = primaryGraphic ?? _exitButton.targetGraphic;
        _exitUsingNativeRing = true;
    }

    private void SwitchExitToFallback()
    {
        _exitUsingNativeRing = false;
        _lastExitPlacementKey = null;
        if (_exitRingContainer != null)
            _exitRingContainer.gameObject.SetActive(false);
        if (_exitFallbackPlate != null)
        {
            _exitFallbackPlate.Image.gameObject.SetActive(true);
            if (_exitButton != null)
                _exitButton.targetGraphic = _exitFallbackPlate.Image;
        }
        PlaceExitFallback();
        if (_exitIconRect != null)
            _exitIconRect.sizeDelta = new Vector2(18f, 18f);
    }

    private void PlaceExitFallback()
    {
        if (_exitRect == null)
            return;
        _exitRect.anchorMin = _exitRect.anchorMax = _exitRect.pivot = new Vector2(1f, 1f);
        _exitRect.sizeDelta = new Vector2(FallbackExitSize, FallbackExitSize);
        _exitRect.anchoredPosition = new Vector2(-FallbackExitOffset, -FallbackExitOffset);
    }

    // Check active sibling buttons in the settings bar (such as BppPanelDockButtonsController's
    // Ten-Win Builds or Collection buttons) so Exit sits cleanly to their left without overlap.
    private float FindLeftmostTopBarEdge(Button gear, Canvas gearCanvas, Rect gearScreen)
    {
        var minX = gearScreen.xMin;
        var parent = gear.transform.parent;
        if (parent == null)
            return minX;
        var maxReach = gearScreen.width * 4f;
        for (var i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            if (child == gear.transform || !child.gameObject.activeInHierarchy)
                continue;
            if (child.GetComponent<Button>() == null || child is not RectTransform rect)
                continue;
            var sibling = ReadScreenRect(rect, gearCanvas);
            if (sibling.width <= 1f || sibling.height <= 1f)
                continue;
            var sameRow = sibling.yMin < gearScreen.yMax && gearScreen.yMin < sibling.yMax;
            if (sameRow && sibling.xMin < minX && gearScreen.xMin - sibling.xMin <= maxReach)
                minX = sibling.xMin;
        }
        return minX;
    }

    private Rect ReadScreenRect(RectTransform rect, Canvas rootCanvas)
    {
        var camera =
            rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
        rect.GetWorldCorners(_cornerScratch);
        var minX = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var minY = float.PositiveInfinity;
        var maxY = float.NegativeInfinity;
        for (var i = 0; i < _cornerScratch.Length; i++)
        {
            var screen = RectTransformUtility.WorldToScreenPoint(camera, _cornerScratch[i]);
            if (screen.x < minX)
                minX = screen.x;
            if (screen.x > maxX)
                maxX = screen.x;
            if (screen.y < minY)
                minY = screen.y;
            if (screen.y > maxY)
                maxY = screen.y;
        }
        return float.IsFinite(minX) && float.IsFinite(maxX)
            ? Rect.MinMaxRect(minX, minY, maxX, maxY)
            : Rect.zero;
    }

    private void ToggleDayDrawer()
    {
        _drawerState.Toggle(_days.Count);
        ApplyDrawerVisibility();
        if (_shown?.CurrentStep is { } step)
            UpdateDayToggleLabel(step);
    }

    private void ApplyDrawerVisibility()
    {
        _preview.gameObject.SetActive(_drawerState.ShowAction);
        _drawer.gameObject.SetActive(_drawerState.IsExpanded);
        PlaceBottomDock();
    }

    private void UpdateDayToggleLabel(FullRunReplayStep step)
    {
        var text = FullRunReplayHudText.FormatDayToggle(
            step,
            _days.Count > 0,
            _drawerState.IsExpanded
        );
        _dayToggle.Label = text;
        if (_dayToggle.GetComponentInChildren<TextMeshProUGUI>(true) is { } label)
            NativeGameTypography.EnsureNativeTextCoverage(label, text);
    }

    private void Bind(FullRunReplayHudSnapshot s)
    {
        _drawerState.OnPhaseChanged(s.Phase);
        ApplyDrawerVisibility();

        var step = s.CurrentStep!;
        UpdateDayToggleLabel(step);

        _preview.text = Localize(
            FullRunReplayHudText.FormatPreview(
                s,
                _chinese,
                DesktopFullRunReplayHost.TryResolveCardName
            )
        );
        NativeGameTypography.EnsureNativeTextCoverage(_preview, _preview.text);
        _progress.Set(s.StepProgress);
        _count.text = $"{s.StepNumber}/{Math.Max(0, s.TotalSteps)}";

        var nextLabel = Localize(FullRunReplayHudText.FormatNextButton(s, _chinese));
        _next.Label = nextLabel;
        if (_next.GetComponentInChildren<TextMeshProUGUI>(true) is { } nextText)
            NativeGameTypography.EnsureNativeTextCoverage(nextText, nextLabel);

        _prev.interactable = s.CanStepPrev;
        _next.interactable = s.CanStepNext || s.Phase.IsPlayingCombat();
        _dayToggle.interactable = _days.Count > 0 && s.Phase is Ready or Faulted;

        for (var i = 0; i < _days.Count; i++)
        {
            var cell = _days[i];
            var current = cell.Day == step.Day;
            cell.Button.interactable = s.Phase is Ready or Faulted;
            cell.Button.On = current;
            if (current && _shown?.CurrentStep?.Day != cell.Day && _days.Count > 1)
                _drawerScroll.horizontalNormalizedPosition = (float)i / (_days.Count - 1);
        }
    }

    private string Localize(string text) => _chinese ? L.ResolveChinese(text) : text;

    private void Highlight(FullRunReplayTargetHint? hint)
    {
        updateNativeHighlight(hint);
        if (hint is not { } action)
        {
            _badge.gameObject.SetActive(false);
            return;
        }
        if (_actionKind != action.Kind)
        {
            _actionKind = action.Kind;
            _actionLabel.text = Localize(action.Label);
            var tint = action.Kind switch
            {
                FullRunReplayStepKind.SelectItem => InGameTheme.Success,
                FullRunReplayStepKind.SellCard => InGameTheme.Failure,
                FullRunReplayStepKind.MoveItem => InGameTheme.Pending,
                FullRunReplayStepKind.CommitToPedestal => InGameTheme.HeroJules,
                FullRunReplayStepKind.Reroll => InGameTheme.AccentBright,
                _ => InGameTheme.TierGold,
            };
            _actionBackground.Show(KitLook.Wash(tint));
            NativeGameTypography.EnsureNativeTextCoverage(_actionLabel, _actionLabel.text);
            _badge.sizeDelta = new Vector2(_chinese ? 54f : 94f, _badge.sizeDelta.y);
        }
        if (
            DesktopFullRunReplayHighlightAdapter.TryGetTargetWorldPosition(action) is { } world
            && Camera.main is { } camera
            && camera != null
            && _root != null
            && _canvas != null
        )
        {
            var point = camera.WorldToScreenPoint(world);
            var root = (RectTransform)_root.transform;
            var uiCamera =
                _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            if (
                point.z > 0
                && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    root,
                    point,
                    uiCamera,
                    out var local
                )
                && root.rect.Contains(local)
            )
            {
                _badge.anchoredPosition = new(
                    Mathf.Clamp(local.x, root.rect.xMin + 64f, root.rect.xMax - 64f),
                    Mathf.Min(
                        root.rect.yMax - 18f,
                        local.y + (action.Kind == FullRunReplayStepKind.Reroll ? 36f : 72f)
                    )
                );
                _badge.gameObject.SetActive(true);
                return;
            }
        }
        _badge.gameObject.SetActive(false);
    }

    private static void ConfigureCompactButton(
        KitButton button,
        float width,
        float height,
        float fontSize,
        int padX
    )
    {
        DesktopKit.Size(button, width, height);
        if (button.GetComponent<HorizontalLayoutGroup>() is { } group)
        {
            group.padding = new RectOffset(padX, padX, 0, 0);
            group.spacing = 4f;
        }
        if (button.GetComponentInChildren<TextMeshProUGUI>(true) is { } label)
        {
            label.fontSize = fontSize;
            label.richText = false;
            StyleHudText(label, 0.14f);
            NativeGameTypography.EnsureNativeTextCoverage(label, label.text);
        }
    }

    private static void AddVerticalDivider(Transform parent)
    {
        var rect = DesktopKit.Rect(parent, "Divider");
        DesktopKit.Size(rect, 1f, 24f);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.36f);
        image.raycastTarget = false;
    }

    private static void StyleHudText(TextMeshProUGUI label, float outlineWidth)
    {
        label.outlineColor = InGameTheme.Outline;
        label.outlineWidth = outlineWidth;
        AddDropShadow(label.gameObject);
    }

    private static void AddDropShadow(GameObject target)
    {
        var shadow = target.AddComponent<Shadow>();
        shadow.effectColor = InGameTheme.WithAlpha(InGameTheme.Outline, 0.72f);
        shadow.effectDistance = new Vector2(1f, -1f);
    }

    private static void ApplyExitButtonTint(Button button)
    {
        var spec = BppDockButtonVisuals.ResolveColors();
        button.transition = Selectable.Transition.ColorTint;
        button.colors = new ColorBlock
        {
            normalColor = spec.Normal,
            highlightedColor = spec.Highlighted,
            pressedColor = spec.Pressed,
            selectedColor = spec.Selected,
            disabledColor = spec.Disabled,
            colorMultiplier = 1f,
            fadeDuration = spec.FadeDuration,
        };
    }

    private static async Task ObserveAsync(Task action)
    {
        try
        {
            await action;
        }
        catch (Exception)
        {
            // The session publishes navigation failures in its Faulted snapshot.
        }
    }

    public void Dispose()
    {
        CombatStatusBar.CombatStatusBar.BoundsChanged -= PlaceBottomDock;
        updateNativeHighlight(null);
        _drawerState.Collapse();
        if (_root != null)
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _canvas = null;
        _kit = null;
        _shown = null;
        _nativeCanvasOwner = null;
        _nativeCanvas = null;
        _exitRect = null;
        _exitButton = null;
        _exitFallbackPlate = null;
        _exitRingContainer = null;
        _exitIconRect = null;
        _exitAnchor = null;
        _exitAnchorRect = null;
        _exitAnchorCanvas = null;
        _exitUsingNativeRing = false;
        _lastExitPlacementKey = null;
        _skinGeneration = -1;
        _days.Clear();
        _plaques.Clear();
    }

    private readonly record struct DayCell(
        int Day,
        KitButton Button,
        Image? MarkImage,
        TextMeshProUGUI? DotFallback,
        DesktopKitArt? MarkArt
    );

    private readonly record struct BronzePlaque(Image? Fallback, Image? Backing, Image? Frame);
}
