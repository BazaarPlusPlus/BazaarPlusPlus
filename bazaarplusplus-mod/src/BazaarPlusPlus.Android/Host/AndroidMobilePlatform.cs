using System.Diagnostics.CodeAnalysis;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.GameInterop.CardRental;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.CardRental;
using BazaarPlusPlus.Core.Cards.LiveCards;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Mobile;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Host;

internal sealed class AndroidMobilePlatform(Func<AndroidOverlayPanels?> overlayPanels)
    : IMobilePlatformPort
{
    private readonly AndroidVaultBounds _vault = new();
    private readonly AndroidPlayerBoardBounds _board = new();

    public IDisposable EnterMainThread() => AndroidMainThread.Host.Enter();

    public bool IsAlive([NotNullWhen(true)] UnityEngine.Object? value) =>
        value is { WasCollected: false } && value != null;

    public T Cast<T>(UnityEngine.Object value)
        where T : UnityEngine.Object => value.Cast<T>();

    public void SetWordWrapping(TMP_Text label, bool wrap) => label.enableWordWrapping = wrap;

    public void BindScrub(RectTransform track, Action<float, bool> scrub)
    {
        var trigger = track.gameObject.AddComponent<EventTrigger>();
        void Listen(EventTriggerType type)
        {
            var entry = new EventTrigger.Entry { eventID = type };
            void Handle(BaseEventData data)
            {
                var pointer = data.Cast<PointerEventData>();
                if (
                    pointer.button == PointerEventData.InputButton.Left
                    && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        track,
                        pointer.position,
                        pointer.pressEventCamera,
                        out var point
                    )
                )
                {
                    var fraction = Mathf.InverseLerp(track.rect.xMin, track.rect.xMax, point.x);
                    RunUiAction(
                        "full_run.scrub",
                        () => scrub(fraction, type == EventTriggerType.PointerUp)
                    );
                }
            }
            entry.callback.AddListener((UnityAction<BaseEventData>)(Action<BaseEventData>)Handle);
            trigger.triggers.Add(entry);
        }
        Listen(EventTriggerType.PointerDown);
        Listen(EventTriggerType.Drag);
        Listen(EventTriggerType.PointerUp);
    }

    public void OnClick(Button button, Action onTap) =>
        button.onClick.AddListener((UnityAction)onTap);

    public void OnValueChanged(Toggle toggle, Action<bool> onChanged) =>
        toggle.onValueChanged.AddListener((UnityAction<bool>)onChanged);

    public void OnTextChanged(TMP_InputField field, Action<string> onChanged) =>
        field.onValueChanged.AddListener((UnityAction<string>)onChanged);

    public NativeSkinArt ReadNativeSkinArt()
    {
        var art = new AndroidNativeArt();
        return new NativeSkinArt(art.Button, art.Selected, art.Frame, art.TagFrame);
    }

    public bool IsMainThread => AndroidMainThread.Host.IsCurrentThread;

    public void PostToMainThread(Action action) => AndroidMainThread.Host.Post(_ => action(), null);

    public void RunUiAction(string control, Action handler) =>
        AndroidUiActions.Run(control, handler);

    public TMP_FontAsset? GameFont() => AndroidGameFont.Font;

    public TMP_FontAsset? HeadingFont() => AndroidGameFont.Font;

    public void CoverText(TMP_Text label) => AndroidGameFont.Cover(label);

    public string HeroName(CardHero hero) => AndroidHeroNames.Display(hero);

    public string? CardTitle(Guid templateId) => AndroidCardTemplateText.Title(templateId);

    public string? CardDescription(CardRentalSubject subject) =>
        AndroidCardTemplateText.Description(subject);

    public CardRentalCore<GameCardPreview, RectTransform> CardRental => AndroidCardRental.Core;

    public LiveCardWalk? WalkLiveCards() => AndroidLiveCardSnapshotReader.Walk();

    public IOverlayPanelHandle RegisterOverlayPanel(OverlayPanelRegistration registration) =>
        (
            overlayPanels()
            ?? throw new InvalidOperationException(
                "A Mobile UI panel registered before the Overlay Panel Host existed."
            )
        ).Register(registration);

    public bool AnimationsEnabled() => AndroidMotion.AnimationsEnabled();

    public string? GameText(string key)
    {
        try
        {
            return new Il2CppTheBazaar.Utilities.LocalizableText(key).GetLocalizedText();
        }
        catch (Exception)
        {
            // The localization service may come up later.
            return null;
        }
    }

    public string? TooltipTag(string tag)
    {
        try
        {
            return Il2CppTheBazaar.Data.TooltipTypography?.ColorTag(tag);
        }
        catch (Exception)
        {
            // Typography can be absent during a scene or locale change.
            return null;
        }
    }

    public string EncounterName(Guid templateId, string fallback) =>
        AndroidEncounterNames.Display(templateId, fallback);

    public Task<Sprite?> HeroPortrait(CardHero hero) => AndroidPortraits.Hero(hero);

    public Task<Sprite?> EncounterPortrait(Guid templateId) =>
        AndroidPortraits.Encounter(templateId);

    public MobileCardPreview CardPreview(CardRentalSubject subject) =>
        AndroidCardTemplateText.Preview(subject);

    public Func<CardRentalSubject, CardEnchantment, string?> EnchantmentEffects(Guid templateId)
    {
        var template = AndroidCardTemplateText.Template(templateId);
        return (subject, enchantment) =>
            AndroidCardTemplateText.EnchantmentEffect(template, subject, enchantment);
    }

    public Task<Sprite?>? RankBadge(string? rank) => AndroidRankArt.Rank(rank);

    public Task<Sprite?>? RunTrophy(RunOutcomeTier tier) => AndroidRankArt.Trophy(tier);

    public INativeSkillOverlay NativeSkillOverlay(int sortingOrder) =>
        new AndroidNativeSkillOverlay(sortingOrder);

    public string? OpenPanelId => overlayPanels()?.OpenPanelId;

    public Button? FindSettingsButton(out bool inRun) =>
        AndroidNativeHud.FindSettingsButton(out inRun);

    public TouchRect ScreenBounds(RectTransform rect, Canvas rootCanvas, float referenceHeight) =>
        AndroidNativeHud.ScreenBounds(rect, rootCanvas, referenceHeight);

    public NativeRoundArt ReadRoundArt(Button gear, RectTransform rect, Canvas rootCanvas)
    {
        var art = AndroidNativeArt.RoundArtFor(gear, rect, rootCanvas);
        return new NativeRoundArt(
            art.Layers.Select(layer => new NativeArtLayer(layer.Sprite, layer.Color, layer.Bounds))
                .ToArray(),
            art.Icon
        );
    }

    private readonly FrameSnapshot<NativeHudState> _hud = new();
    private readonly FrameSnapshot<TouchPlayState> _play = new();

    public NativeHudState ReadNativeHud() =>
        _hud.Read(Time.frameCount, AndroidNativeHud.Scene, OpenPanelId, CaptureHud);

    private static NativeHudState CaptureHud() =>
        new(
            AndroidNativeHud.HasPopup,
            // The card detail column counts as "inspecting" and hides the shortcut icons and the
            // combat clock. Once BPP has mirrored that column to the left, those icons sit on their
            // own overlay above it, so opening the panel must not take 图鉴/构筑/计时 away.
            AndroidNativeHud.IsInspectingCard && !Patches.TooltipPositionPatch.AnyDockedLeft(),
            Il2CppTheBazaar.AppState.CurrentState is { } state
                && Il2CppTheBazaar.DataExtensions.IsEndOfRunState(state),
            AndroidNativeHud.IsChangingScene,
            AndroidNativeHud.IsCoveredByTransition
        );

    public TouchPlayState PlayState() =>
        _play.Read(Time.frameCount, AndroidNativeHud.Scene, OpenPanelId, CapturePlay);

    private static TouchPlayState CapturePlay() =>
        new(
            Il2CppTheBazaar.Data.IsInCombat,
            BazaarPlusPlus.Game.FullRunReplay.FullRunReplayGuard.IsActive
                || Il2CppTheBazaar.AppState.CurrentState?.TryCast<Il2CppTheBazaar.ReplayState>()
                    != null,
            Il2Cpp.BoardManager.Instance?.IsRecapViewOpen == true
        );

    public bool TryReadPlayerBoard(float referenceHeight, out TouchRect board) =>
        _board.TryRead(referenceHeight, out board);

    public bool TryReadVault(float referenceHeight, out TouchRect vault) =>
        _vault.TryRead(referenceHeight, out vault);

    public bool TryReadMainMenuCurrencyLeft(float referenceHeight, out float left)
    {
        left = 0f;
        return false;
    }

    public bool TryReadInRunWallClock(float referenceHeight, out TouchWallClockAnchor clock) =>
        AndroidNativeHud.TryReadInRunWallClock(referenceHeight, out clock);

    public float BackbufferScaleRatio => Game.AndroidBackbufferScale.CurrentScaleRatio;
}

internal sealed class FrameSnapshot<T>
    where T : unmanaged
{
    private (int Frame, int Scene, string? Panel)? _key;
    private T _value;

    public T Read(int frame, int scene, string? panel, Func<T> capture)
    {
        var key = (frame, scene, panel);
        if (_key != key)
        {
            _value = capture();
            _key = key;
        }
        return _value;
    }
}
