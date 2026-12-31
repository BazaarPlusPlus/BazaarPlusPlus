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
    internal const int FallbackSortingOrder = 145;
    private readonly FullRunReplayTransport transport = new(session, exit);
    private readonly FullRunLoading loading = new();
    private readonly NativePlayerBoardBounds _board = new();
    private readonly DesktopFullRunReplayStudyInput studyInput = new();
    private StudyDragPill? dragPill;
    private float? boardTopY;
    private DesktopFullRunExitButton? exitButton;
    private DesktopHudCanvas layering = new();
    private DesktopBronzePlaques plaques = new();
    private FullRunReplayCard card = null!;
    private readonly ReplayKeyRepeat left = new(),
        right = new();
    internal static bool OverlayOwnsEscape =>
        CombatReplayRuntime.Instance?.GetComponent<DesktopOverlayPanels>()?.OwnsEscapeThisFrame
        == true;

    private GameObject? _root;
    private Canvas? _canvas;
    private DesktopKit? _kit;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;

    private bool IsPointerOverReplayHud(Vector2 point)
    {
        var uiCamera =
            _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay
                ? null
                : _canvas.worldCamera;
        return RectTransformUtility.RectangleContainsScreenPoint(
                card.ActiveSurface,
                point,
                uiCamera
            )
            || exitButton?.Contains(point, uiCamera) == true;
    }

    public void Tick()
    {
        var snapshot = session.Snapshot;
        if (snapshot.Phase == Starting)
        {
            CancelInput();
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
            CancelInput();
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
        _shown = snapshot;
        exitButton!.Tick();
        RefreshCard(snapshot);
        if (
            !transport.Study.AwaitingGuess
            || transport.Drawer.IsExpanded
            || OverlayOwnsEscape
            || TouchNativeHud.HasPopup
        )
            CancelInput();
        else
        {
            var outcome = studyInput.UpdateMouse(IsPointerOverReplayHud, boardTopY, _chinese);
            dragPill!.Sync(outcome.Drag);
            if (outcome.Guess is { } guess)
            {
                transport.Study.SubmitGuess(guess, DesktopFullRunReplayHost.TryResolveCardName);
                RefreshCard(snapshot);
            }
        }
        if (studyInput.IsDragging)
            return;
        HandleKeys(snapshot);
        if (!TouchNativeHud.HasPopup)
            transport.Tick(Time.unscaledDeltaTime);
    }

    private void CancelInput()
    {
        studyInput.Cancel();
        dragPill?.Hide();
    }

    private void RefreshCard(FullRunReplayHudSnapshot snapshot)
    {
        var hint = transport.Study.TargetHint(
            _chinese,
            DesktopFullRunReplayHighlightAdapter.IsVisible
        );
        updateNativeHighlight(hint);
        card.Tick(snapshot, hint);
        PlaceCard();
    }

    private static void Cover(TextMeshProUGUI label) =>
        NativeGameTypography.EnsureNativeTextCoverage(label, label.text);

    private void HandleKeys(FullRunReplayHudSnapshot snapshot)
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
            else if (snapshot.CanStepNext)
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
                snapshot.CanStepPrev
            )
        )
            transport.Previous();
        else if (
            right.Press(
                keys.rightArrowKey.wasPressedThisFrame,
                keys.rightArrowKey.isPressed,
                Time.unscaledTime,
                snapshot.CanStepNext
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

        BuildCard(snapshot, kit);
        exitButton = new(_root, _canvas, transport.Exit);
        exitButton.Build(kit);
        dragPill = new(
            _canvas,
            box =>
            {
                var label = kit.Text(
                    box,
                    "",
                    KitTextRole.Body,
                    alignment: TextAlignmentOptions.Center
                );
                label.textWrappingMode = TextWrappingModes.NoWrap;
                return label;
            },
            Cover
        );
    }

    private void PlaceCard()
    {
        if (_root == null || _canvas == null)
            return;
        var canvas = _canvas;
        var root = (RectTransform)_root.transform;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var hasBoard = _board.TryRead(out var board, out var viewport);
        boardTopY = hasBoard ? board.Top : null;
        var dock = FullRunDock.Place(
            viewport.xMin,
            viewport.yMin,
            viewport.width,
            viewport.height,
            card.Height,
            transport.Collapsed,
            hasBoard ? board : null
        );
        var surface = card.ActiveSurface;
        if (dock.Scale <= 0)
        {
            surface.localScale = Vector3.zero;
            return;
        }
        if (
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                root,
                new Vector2(dock.Left, dock.Bottom),
                camera,
                out var point
            )
        )
            return;
        surface.sizeDelta = new(dock.Width / dock.Scale, dock.Height / dock.Scale);
        surface.localScale = Vector3.one * (dock.Scale / canvas.scaleFactor);
        surface.anchoredPosition = point - root.rect.min;
        if (!transport.Collapsed)
            card.Fit(surface.sizeDelta.x, surface.sizeDelta.y);
    }

    private void BuildCard(FullRunReplayHudSnapshot snapshot, DesktopKit kit)
    {
        RectTransform Surface(string name)
        {
            var rect = DesktopKit.Rect(_root!.transform, name);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            plaques.Add(rect, kit);
            return rect;
        }
        FullRunReplayCard.Control Button(
            RectTransform parent,
            string text,
            Action tap,
            bool primary
        )
        {
            var button = kit.Button(
                parent,
                _chinese ? L.ResolveChinese(text) : text,
                primary ? KitButtonKind.Primary : KitButtonKind.Secondary,
                KitSize.Sm,
                tap
            );
            DesktopKit.Fill((RectTransform)button.transform);
            button.GetComponent<HorizontalLayoutGroup>().enabled = false;
            var label = button.GetComponentInChildren<TextMeshProUGUI>(true);
            DesktopKit.Fill(label.rectTransform);
            StyleHudText(label, .14f);
            Cover(label);
            return new(parent, button, label, on => button.On = on);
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
        card = new(
            Surface("ReplayCard"),
            Surface("EdgeTab"),
            transport,
            snapshot,
            _chinese,
            1,
            false,
            Button,
            Label,
            DesktopScrub.Bind,
            Cover,
            DesktopFullRunReplayHost.TryResolveCardName
        );
        card.Shape(DesktopNativeSkin.KitArt(DesktopKitArt.Shape));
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
        updateNativeHighlight(null);
        CancelInput();
        dragPill = null;
        if (_root != null)
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _canvas = null;
        _kit = null;
        card = null!;
        _shown = null;
        loading.Dispose();
        transport.Reset();
        exitButton = null;
        plaques = new();
        layering = new();
    }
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
