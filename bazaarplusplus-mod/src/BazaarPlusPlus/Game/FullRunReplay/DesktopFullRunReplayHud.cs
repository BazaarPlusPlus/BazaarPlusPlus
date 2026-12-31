#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure.DesktopKit;
using BazaarPlusPlus.Infrastructure.UiTokens;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.FullRunReplay;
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
) : IFullRunReplayHud
{
    internal const float PlaqueWidth = FullRunDock.ReplayWidth;
    internal const float PlaqueHeight = FullRunDock.ReplayHeight;
    private RectTransform _plaque = null!;
    private RectTransform _upper = null!;
    private FullRunProgressBar _progress = null!;
    internal const int FallbackSortingOrder = 145;
    private readonly FullRunReplayTransport transport = new(session, exit);
    private readonly FullRunLoading loading = new();
    private DesktopFullRunExitButton? exitButton;
    private DesktopHudCanvas layering = new();
    private DesktopBronzePlaques plaques = new();
    private FullRunUpperRow upperRow = null!;
    private readonly TouchVaultBounds vault = new();
    private readonly ReplayKeyRepeat left = new(),
        right = new();
    internal static bool OverlayOwnsEscape =>
        CombatReplayRuntime.Instance?.GetComponent<DesktopOverlayPanels>()?.OwnsEscapeThisFrame
        == true;
    private bool expanded;
    private GameObject? _root;
    private Canvas? _canvas;
    private DesktopKit? _kit;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;
    private KitButton _dayToggle = null!;

    private TextMeshProUGUI _count = null!;
    private KitButton _prev = null!;
    private KitButton _next = null!;

    private bool IsPointerOverReplayHud(Vector2 point)
    {
        var uiCamera =
            _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay
                ? null
                : _canvas.worldCamera;
        return RectTransformUtility.RectangleContainsScreenPoint(_plaque, point, uiCamera)
            || RectTransformUtility.RectangleContainsScreenPoint(_upper, point, uiCamera)
            || exitButton?.Contains(point, uiCamera) == true;
    }

    public void Tick()
    {
        var snapshot = session.Snapshot;
        if (snapshot.Phase == Starting)
        {
            if (
                NativeGameTypography.PrepareOwnedText(out var prepared)
                == NativeGameTypography.Outcome.Ready
            )
                loading.Show(snapshot, prepared!.Font, Cover);
            return;
        }
        loading.Dispose();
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
        plaques.Refresh();
        layering.Sync(_root!, _canvas!, FallbackSortingOrder);
        if (!ReferenceEquals(_shown, snapshot))
            transport.UpdateDrawer(snapshot);
        PlaceBottomDock();
        exitButton!.Tick();
        if (!ReferenceEquals(_shown, snapshot) || expanded != transport.Drawer.IsExpanded)
        {
            Bind(snapshot);
            _shown = snapshot;
            expanded = transport.Drawer.IsExpanded;
        }
        if (
            transport.Study.AwaitingGuess
            && !expanded
            && !OverlayOwnsEscape
            && DesktopFullRunReplayStudyInput.Click(IsPointerOverReplayHud) is { } guess
        )
            transport.Study.SubmitGuess(guess, DesktopFullRunReplayHost.TryResolveCardName);
        var hint = transport.Study.TargetHint(
            _chinese,
            DesktopFullRunReplayHighlightAdapter.IsVisible
        );
        updateNativeHighlight(hint);
        upperRow.Tick(snapshot, hint);
        _progress.Set(
            ReplayTrack.Position(transport.ScrubIndex ?? snapshot.CurrentIndex, snapshot.TotalSteps)
        );
        _progress.Tick();
        HandleKeys();
        if (!TouchNativeHud.HasPopup)
            transport.Tick(Time.unscaledDeltaTime);
    }

    private static void Cover(TextMeshProUGUI label) =>
        NativeGameTypography.EnsureNativeTextCoverage(label, label.text);

    private void HandleKeys()
    {
        if (Keyboard.current is not { } keys)
            return;
        var blocked =
            TouchNativeHud.HasPopup || TouchNativeHud.Popups?.HandledInputThisFrame == true;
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
            switch (
                FullRunReplayTransport.Back(OverlayOwnsEscape, blocked, transport.Drawer.IsExpanded)
            )
            {
                case ReplayBackAction.Collapse:
                    transport.Drawer.Collapse();
                    break;
                case ReplayBackAction.Exit:
                    transport.Exit();
                    break;
            }
            return;
        }
        if (blocked)
            return;
        if (keys.spaceKey.wasPressedThisFrame)
        {
            if (transport.Auto.Playing)
                transport.Auto.Pause();
            else if (_next.interactable)
                transport.Next();
            return;
        }
        if (keys.leftArrowKey.wasPressedThisFrame || keys.rightArrowKey.wasPressedThisFrame)
            transport.Auto.Pause();
        if (
            left.Press(
                keys.leftArrowKey.wasPressedThisFrame,
                keys.leftArrowKey.isPressed,
                Time.unscaledTime,
                _prev.interactable
            )
        )
            transport.Previous();
        else if (
            right.Press(
                keys.rightArrowKey.wasPressedThisFrame,
                keys.rightArrowKey.isPressed,
                Time.unscaledTime,
                _next.interactable
            )
        )
            transport.Next();
    }

    private void Build(FullRunReplayHudSnapshot snapshot, DesktopKit kit)
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        transport.Drawer.Collapse();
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
        exitButton = new(_root, _canvas, transport.Exit);
        exitButton.Build(kit);
        CombatStatusBar.CombatStatusBar.BoundsChanged += PlaceBottomDock;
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
        var dock = FullRunDock.Place(
            measured?.Bar,
            viewport.center.x,
            viewport.yMin,
            viewport.xMax,
            reference,
            vault.TryRead(Screen.height, out var bank) && bank.Left > viewport.center.x
                ? bank.Left
                : null
        );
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
        var upper = dock.Upper(transport.Drawer.IsExpanded);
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
        plaques.Add(plaque, kit);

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
        ConfigureCompactButton(_dayToggle, width: 100f, height: 34f, fontSize: 15f, padX: 8);

        AddVerticalDivider(row);

        var track = DesktopKit.Rect(row, "Progress");
        DesktopKit.Size(track, 140f, 9f).flexibleWidth = 1f;
        _progress = new FullRunProgressBar(
            track,
            1f,
            session.Snapshot,
            transport,
            DesktopScrub.Bind
        );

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
            _chinese ? "◀ 上一步" : "◀ Prev",
            KitButtonKind.Secondary,
            KitSize.Sm,
            transport.Previous
        );
        _prev.name = "Previous";
        ConfigureCompactButton(_prev, width: 84f, height: 34f, fontSize: 15f, padX: 4);

        _next = kit.Button(
            row,
            _chinese ? "下一步 ▶" : "Next ▶",
            KitButtonKind.Primary,
            KitSize.Sm,
            transport.Next
        );
        _next.name = "Next";
        ConfigureCompactButton(_next, width: 88f, height: 34f, fontSize: 15f, padX: 8);
    }

    private void BuildUpperRow(FullRunReplayHudSnapshot snapshot, DesktopKit kit)
    {
        _upper = DesktopKit.Rect(_root!.transform, "UpperRow");
        _upper.anchorMin = _upper.anchorMax = Vector2.zero;
        _upper.pivot = new Vector2(.5f, 0);
        _upper.sizeDelta = new Vector2(PlaqueWidth, FullRunDock.ActionHeight);
        plaques.Add(_upper, kit);

        var action = DesktopKit.Fill(DesktopKit.Rect(_upper, "Action"));
        var drawer = DesktopKit.Fill(DesktopKit.Rect(_upper, "DayDrawer"));
        FullRunUpperRow.Control Button(RectTransform parent, string text, Action tap)
        {
            var button = kit.Button(parent, text, KitButtonKind.Secondary, KitSize.Sm, tap);
            DesktopKit.Fill((RectTransform)button.transform);
            ConfigureCompactButton(button, -1, -1, 13, 1);
            return new(
                button,
                button.GetComponentInChildren<TextMeshProUGUI>(true),
                on => button.On = on
            );
        }
        TextMeshProUGUI Label(RectTransform parent)
        {
            var label = kit.Text(
                parent,
                "",
                KitTextRole.Meta,
                InGameTheme.Ink,
                TextAlignmentOptions.Center
            );
            DesktopKit.Fill(label.rectTransform);
            label.fontSize = 15;
            label.richText = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.overflowMode = TextOverflowModes.Ellipsis;
            StyleHudText(label, .14f);
            return label;
        }
        upperRow = new(
            action,
            drawer,
            transport,
            snapshot,
            _chinese,
            1,
            false,
            Button,
            Label,
            Cover,
            DesktopFullRunReplayHost.TryResolveCardName
        );
        upperRow.Shape(DesktopNativeSkin.KitArt(DesktopKitArt.Shape));
        drawer.gameObject.AddComponent<ReplayWheel>().Scroll = upperRow.Wheel;
    }

    private void ToggleDayDrawer() => transport.Drawer.Toggle(session.Snapshot.DaySegments.Count);

    private void UpdateDayToggleLabel(FullRunReplayStep step)
    {
        var text = FullRunReplayHudText.FormatDayToggle(
            step,
            session.Snapshot.DaySegments.Count > 0,
            transport.Drawer.IsExpanded
        );
        _dayToggle.Label = text;
        if (_dayToggle.GetComponentInChildren<TextMeshProUGUI>(true) is { } label)
            NativeGameTypography.EnsureNativeTextCoverage(label, text);
    }

    private void Bind(FullRunReplayHudSnapshot s)
    {
        UpdateDayToggleLabel(s.CurrentStep!);
        _count.text = $"{s.StepNumber}/{Math.Max(0, s.TotalSteps)}";

        var nextLabel = Localize(FullRunReplayHudText.FormatNextButton(s, _chinese));
        _next.Label = nextLabel;
        if (_next.GetComponentInChildren<TextMeshProUGUI>(true) is { } nextText)
            NativeGameTypography.EnsureNativeTextCoverage(nextText, nextLabel);

        _prev.interactable = s.CanStepPrev;
        _next.interactable = s.CanStepNext || s.Phase.IsPlayingCombat();
        _dayToggle.interactable = session.Snapshot.DaySegments.Count > 0 && s.CanNavigate;
    }

    private string Localize(string text) => _chinese ? L.ResolveChinese(text) : text;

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

    internal static void AddDropShadow(GameObject target)
    {
        var shadow = target.AddComponent<Shadow>();
        shadow.effectColor = InGameTheme.WithAlpha(InGameTheme.Outline, 0.72f);
        shadow.effectDistance = new Vector2(1f, -1f);
    }

    public void Dispose()
    {
        CombatStatusBar.CombatStatusBar.BoundsChanged -= PlaceBottomDock;
        updateNativeHighlight(null);
        if (_root != null)
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _canvas = null;
        _kit = null;
        upperRow = null!;
        _shown = null;
        loading.Dispose();
        transport.Reset();
        exitButton = null;
        plaques = new();
        layering = new();
    }
}

internal sealed class ReplayWheel : MonoBehaviour, IScrollHandler
{
    internal Action<float>? Scroll;

    public void OnScroll(PointerEventData data) => Scroll?.Invoke(data.scrollDelta.y);
}

internal sealed class DesktopScrub
    : MonoBehaviour,
        IPointerDownHandler,
        IDragHandler,
        IPointerUpHandler
{
    private Action<float, bool> scrub = null!;

    internal static void Bind(RectTransform track, Action<float, bool> callback) =>
        track.gameObject.AddComponent<DesktopScrub>().scrub = callback;

    public void OnPointerDown(PointerEventData data) => Read(data, false);

    public void OnDrag(PointerEventData data) => Read(data, false);

    public void OnPointerUp(PointerEventData data) => Read(data, true);

    internal static bool AcceptsPointer(int pointerId, PointerEventData.InputButton button) =>
        pointerId >= 0 || button == PointerEventData.InputButton.Left;

    private void Read(PointerEventData data, bool release)
    {
        var track = (RectTransform)transform;
        if (
            AcceptsPointer(data.pointerId, data.button)
            && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                track,
                data.position,
                data.pressEventCamera,
                out var point
            )
        )
            scrub(Mathf.InverseLerp(track.rect.xMin, track.rect.xMax, point.x), release);
    }
}
