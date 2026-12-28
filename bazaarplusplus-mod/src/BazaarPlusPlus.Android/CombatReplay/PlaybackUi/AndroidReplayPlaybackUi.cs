using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;
using Il2CppTheBazaar.SequenceFramework.VisualSequences;
using Il2CppTheBazaar.UI.Components;
using Il2CppTheBazaar.UI.EncounterPicker;
using UnityEngine;
using GamePlayer = Il2CppBazaarGameClient.Domain.Models.Player;

namespace BazaarPlusPlus.Android.CombatReplay.PlaybackUi;

internal static class AndroidReplayPlaybackUi
{
    private const string EncounterPickerMapName = "EncounterPicker_Map(Clone)";

    private static readonly HashSet<int> InitializedBoardUi = new();

    public static EncounterController? ActiveOpponentPortrait { get; set; }

    public static void ClearBoardUi() => InitializedBoardUi.Clear();

    // Limit the search to scene objects so the replay cannot hide prefab assets.
    public static void HideEncounterPickerOverlays()
    {
        foreach (
            var picker in UnityEngine.Object.FindObjectsByType<EncounterPickerMapController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            )
        )
            HidePicker(picker);
        foreach (
            var picker in UnityEngine.Object.FindObjectsByType<InjectedEncounterPickerMapController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            )
        )
            HidePicker(picker);
    }

    private static void HidePicker(Component? picker)
    {
        if (picker == null)
            return;
        picker.gameObject.SetActive(false);
        for (var ancestor = picker.transform.parent; ancestor != null; ancestor = ancestor.parent)
        {
            if (string.Equals(ancestor.name, EncounterPickerMapName, StringComparison.Ordinal))
            {
                ancestor.gameObject.SetActive(false);
                return;
            }
        }
    }

    internal static void ShowHeroPortrait(EncounterController portrait)
    {
        // SetPortraitFrame swaps merchant and battle anchors after the skin has loaded.
        var board = BoardManager.Instance;
        var anchor =
            board != null ? board.GetAnchor(AnchorSide.Opponent, AnchorType.Portrait) : null;
        if (anchor != null && portrait.transform.parent != anchor)
        {
            portrait.transform.SetParent(anchor, false);
        }
        portrait.transform.SetLocalPositionAndRotation(portrait.socketOffset, Quaternion.identity);
        portrait.transform.localScale = Vector3.one;
        portrait.gameObject.SetActive(true);
        portrait.ShowCard(true);
        if (portrait.Animator != null)
            Il2CppTheBazaar.Extensions.AnimatorExtensions.SetParamSafe(
                portrait.Animator,
                AnimationParameterDefinitions.CardFaceUpParam,
                true
            );
        FitOpponentFrame(portrait);
    }

    private static void FitOpponentFrame(EncounterController portrait)
    {
        // LoadHeroPortraitAsync creates the player's tier frame. Its bottom trim can
        // extend below the opponent socket. Measure only frame meshes, never skin VFX.
        var camera = Camera.main;
        if (camera == null || portrait.backgroundRenderer == null)
            return;
        var frame = portrait.backgroundRenderer.transform.parent;
        var opponent = ResolveBoardUiControllers().Opponent;
        if (
            frame == null
            || opponent == null
            || opponent.HealthBar is not { } health
            || health == null
            || health.HealthBar == null
        )
            return;
        var bar = health.HealthBar.rectTransform;
        var canvas = bar.GetComponentInParent<Canvas>();
        if (canvas == null || !bar.gameObject.activeInHierarchy)
            return;
        var uiCamera =
            canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay
                ? null
                : canvas.rootCanvas.worldCamera ?? camera;
        // Opponent canvases may be mirrored, so use the upper projected edge.
        var rect = bar.rect;
        float Edge(float y) =>
            RectTransformUtility
                .WorldToScreenPoint(uiCamera, bar.TransformPoint(new Vector3(rect.center.x, y)))
                .y;
        var barTop = Mathf.Max(Edge(rect.yMin), Edge(rect.yMax));
        var bottom = float.PositiveInfinity;
        var top = float.NegativeInfinity;
        for (var i = 0; i < frame.childCount; i++)
        {
            var renderer = frame.GetChild(i).GetComponent<MeshRenderer>();
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;
            var bounds = renderer.bounds;
            for (var j = 0; j < 8; j++)
            {
                var corner =
                    bounds.center
                    + Vector3.Scale(
                        bounds.extents,
                        new Vector3(
                            (j & 1) == 0 ? -1 : 1,
                            (j & 2) == 0 ? -1 : 1,
                            (j & 4) == 0 ? -1 : 1
                        )
                    );
                var y = camera.WorldToScreenPoint(corner).y;
                bottom = Mathf.Min(bottom, y);
                top = Mathf.Max(top, y);
            }
        }
        var pivot = camera.WorldToScreenPoint(portrait.transform.position);
        var margin = camera.pixelHeight * .005f;
        var (scale, lift) = ReplayPortraitFit.AboveBar(
            pivot.y,
            bottom,
            top,
            barTop + margin,
            Mathf.Min(camera.pixelRect.yMax, Screen.safeArea.yMax) - margin
        );
        if (scale != 1)
            portrait.transform.localScale = Vector3.one * scale;
        if (lift != 0)
            portrait.transform.position = camera.ScreenToWorldPoint(pivot + Vector3.up * lift);
    }

    public static void EnsureOpponentPortraitVisible()
    {
        var portrait = ActiveOpponentPortrait;
        if (portrait is { WasCollected: false } && portrait != null)
        {
            Data.CurrentEncounterController?.ShowCard(false);
            ShowHeroPortrait(portrait);
            return;
        }
        var encounter = Data.CurrentEncounterController;
        if (encounter == null || encounter.gameObject == null)
            return;
        encounter.gameObject.SetActive(true);
        encounter.ShowCard(true);
    }

    public static async Task PrepareHealthBarsAsync(IReplayPlaybackOutcomeSink outcome)
    {
        var (player, opponent) = ResolveBoardUiControllers();
        if (player == null || opponent == null)
            outcome.ReportDegradation(
                ReplayPlaybackReasonCode.PresentationWarmupFailed,
                new InvalidOperationException(
                    $"Replay BoardUIController missing (player={player == null}, opponent={opponent == null})."
                )
            );
        if (player != null)
            Bind(player, registerPlayerHealthBar: true, outcome);
        if (opponent != null)
            Bind(opponent, registerPlayerHealthBar: false, outcome);
        await AndroidMainThread.Host.DelayAsync(TimeSpan.FromMilliseconds(150));
        ShowPlayerHealthBar(player, outcome);
        Data.PlayerExperienceBar?.ToggleExperienceBarAndText(false);
        Events.TryShowEmptyOpponentHealthBar.Trigger(null);
    }

    public static void RefillOpponentHealthBar() => Events.TryRefillOpponentHealthBar.Trigger(null);

    public static void EnsureSequencePlayerAttributes(
        CombatSequenceMessages sequence,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        EnsureAttributes(sequence.SpawnMessage?.Data?.Player?.Attributes, outcome);
        EnsureAttributes(sequence.SpawnMessage?.Data?.Opponent?.Attributes, outcome);
        EnsureAttributes(sequence.DespawnMessage?.Data?.Player?.Attributes, outcome);
        EnsureAttributes(sequence.DespawnMessage?.Data?.Opponent?.Attributes, outcome);
    }

    public static void EnsureRunPlayerAttributes(IReplayPlaybackOutcomeSink outcome)
    {
        EnsureAttributes(Data.Run?.Player?.Attributes, outcome);
        EnsureAttributes(Data.Run?.Opponent?.Attributes, outcome);
    }

    public static void RestoreRecordedPlayerAttributes(
        PvpBattleManifest manifest,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var attributes = Data.Run?.Player?.Attributes;
        if (manifest == null || attributes == null)
            return;
        try
        {
            Apply(attributes, EPlayerAttributeType.Level, manifest.Participants.PlayerLevel);
            Apply(attributes, EPlayerAttributeType.Prestige, manifest.Participants.PlayerPrestige);
            Apply(attributes, EPlayerAttributeType.Income, manifest.Participants.PlayerIncome);
            Apply(attributes, EPlayerAttributeType.Gold, manifest.Participants.PlayerGold);
            foreach (
                var prestige in UnityEngine.Object.FindObjectsByType<PrestigeBarController>(
                    FindObjectsSortMode.None
                )
            )
                prestige?.ImmediateUpdate();
            foreach (
                var bank in UnityEngine.Object.FindObjectsByType<BankToyController>(
                    FindObjectsSortMode.None
                )
            )
                bank?.RefreshFromRun(Data.Run);
        }
        catch (Exception exception)
        {
            outcome.ReportDegradation(
                ReplayPlaybackReasonCode.PlayerAttributesUnavailable,
                exception
            );
        }
    }

    public static void RefreshPresentation(
        PvpBattleManifest manifest,
        CombatSequenceMessages sequence,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        Step(outcome, "run_state", () => RestoreOpeningRunState(manifest, sequence));
        Step(
            outcome,
            "clock_selection",
            () =>
            {
                var run = Data.Run;
                if (run == null)
                    return;
                foreach (
                    var clock in UnityEngine.Object.FindObjectsByType<ClockViewController>(
                        FindObjectsInactive.Include,
                        FindObjectsSortMode.None
                    )
                )
                {
                    if (clock == null)
                        continue;
                    Step(
                        outcome,
                        "clock",
                        () =>
                        {
                            clock.Init();
                            clock.UpdateClockImmediate(run);
                        }
                    );
                }
            }
        );
        Step(
            outcome,
            "board_ui_selection",
            () =>
            {
                var run = Data.Run;
                if (run == null)
                    return;
                var (player, opponent) = ResolveBoardUiControllers();
                RefreshBoardUi(player, run.Player, outcome, "player");
                RefreshBoardUi(opponent, run.Opponent, outcome, "opponent");
            }
        );
    }

    public static (
        BoardUIController? Player,
        BoardUIController? Opponent
    ) ResolveBoardUiControllers()
    {
        var controllers = new List<BoardUIController>();
        foreach (
            var controller in UnityEngine.Object.FindObjectsByType<BoardUIController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.InstanceID
            )
        )
        {
            if (controller != null && controller.gameObject.scene.rootCount > 0)
                controllers.Add(controller);
        }
        return (
            Select(controllers, ECombatantId.Player, AnchorSide.Player),
            Select(controllers, ECombatantId.Opponent, AnchorSide.Opponent)
        );
    }

    private static BoardUIController? Select(
        IEnumerable<BoardUIController> controllers,
        ECombatantId combatant,
        AnchorSide side
    )
    {
        var anchor = BoardManager.Instance?.GetAnchor(side, AnchorType.Portrait);
        return controllers
            .Where(controller => controller.combatantId == combatant)
            .OrderByDescending(controller => controller.gameObject.activeInHierarchy)
            .ThenByDescending(controller => controller.isActiveAndEnabled)
            .ThenByDescending(controller =>
                controller.HealthBar != null && controller.HealthBar.gameObject.activeInHierarchy
            )
            .ThenBy(controller =>
                anchor == null
                    ? float.MaxValue
                    : Vector3.SqrMagnitude(controller.transform.position - anchor.position)
            )
            .FirstOrDefault();
    }

    private static void Bind(
        BoardUIController controller,
        bool registerPlayerHealthBar,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var player =
            controller.combatantId == ECombatantId.Player ? Data.Run?.Player : Data.Run?.Opponent;
        if (player == null)
            return;
        EnsureAttributes(player.Attributes, outcome);
        if (InitializedBoardUi.Add(controller.GetInstanceID()))
            controller.Init(player);
        controller.SetBattlePlayer(player);
        var healthBar = controller.HealthBar;
        if (healthBar != null && controller.healthBarDividerConfigSO != null)
            healthBar.SetDividerConfig(controller.healthBarDividerConfigSO);
        InitializeHealthBar(controller, player, outcome);
        if (registerPlayerHealthBar && controller.combatantId == ECombatantId.Player)
        {
            try
            {
                Data.RegisterPlayerHealthBar(controller.Cast<IPlayerHealthBar>());
            }
            catch (Exception exception)
            {
                outcome.ReportDegradation(
                    ReplayPlaybackReasonCode.PlayerAttributesUnavailable,
                    exception
                );
            }
        }
    }

    private static void ShowPlayerHealthBar(
        BoardUIController? controller,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var player = Data.Run?.Player;
        if (controller == null)
        {
            Data.PlayerHealthBar?.ShowEmptyPlayerHealthBar();
            return;
        }
        if (player != null)
            EnsureAttributes(player.Attributes, outcome);
        controller.SetBattlePlayer(player);
        InitializeHealthBar(controller, player, outcome);
        controller.ShowEmptyPlayerHealthBar();
        var healthBar = controller.HealthBar;
        if (healthBar == null)
            return;
        healthBar.ToggleBarParent(true);
        healthBar.ToggleStatusNumbers(true);
        healthBar.RefillHealthBar(1f);
        ApplyHealthMax(healthBar, player);
    }

    private static void InitializeHealthBar(
        BoardUIController controller,
        GamePlayer? player,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var healthBar = controller.HealthBar;
        if (healthBar == null || player == null)
            return;
        try
        {
            healthBar.Init(player);
            ApplyHealthMax(healthBar, player);
        }
        catch (Exception exception)
        {
            outcome.ReportDegradation(
                ReplayPlaybackReasonCode.PlayerAttributesUnavailable,
                exception
            );
        }
    }

    private static void ApplyHealthMax(HealthBarController healthBar, GamePlayer? player)
    {
        var attributes = player?.Attributes;
        if (
            attributes == null
            || !attributes.TryGetValue(EPlayerAttributeType.HealthMax, out var max)
        )
            return;
        var value = (uint)Math.Max(0, max);
        healthBar.UpdateMaxHealth(value, value, false, isFullHealthGain: false);
    }

    private static void RefreshBoardUi(
        BoardUIController? controller,
        GamePlayer? player,
        IReplayPlaybackOutcomeSink outcome,
        string combatant
    )
    {
        if (controller == null || player == null)
            return;
        Step(outcome, $"board_ui_{combatant}", () => controller.UpdateAllUI(player));
        foreach (var plate in controller.GetComponentsInChildren<LevelPlateController>(true))
        {
            if (plate != null)
                Step(outcome, $"level_plate_{combatant}", () => plate.Init(player));
        }
    }

    private static void RestoreOpeningRunState(
        PvpBattleManifest manifest,
        CombatSequenceMessages sequence
    )
    {
        var run = Data.Run;
        if (run == null)
            return;
        var opening = sequence.SpawnMessage?.Data?.Run;
        run.Day = ReplaySavedStateRules.ResolvePositiveUInt(opening?.Day ?? 0, manifest.Day);
        run.Hour = ReplaySavedStateRules.ResolvePositiveUInt(opening?.Hour ?? 0, manifest.Hour);
        RestoreOpeningLevel(sequence.SpawnMessage?.Data?.Player?.Attributes, run.Player);
        RestoreOpeningLevel(sequence.SpawnMessage?.Data?.Opponent?.Attributes, run.Opponent);
        Data.AssignHoursInADay();
    }

    private static void RestoreOpeningLevel(
        Il2CppSystem.Collections.Generic.Dictionary<EPlayerAttributeType, int>? opening,
        GamePlayer? live
    )
    {
        var attributes = live?.Attributes;
        if (opening == null || attributes == null)
            return;
        int? openingLevel = opening.TryGetValue(EPlayerAttributeType.Level, out var level)
            ? level
            : null;
        attributes.TryGetValue(EPlayerAttributeType.Level, out var current);
        attributes[EPlayerAttributeType.Level] = ReplaySavedStateRules.ResolveOpeningLevel(
            openingLevel,
            current
        );
    }

    private static void EnsureAttributes(
        Il2CppSystem.Collections.Generic.Dictionary<EPlayerAttributeType, int>? attributes,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        if (attributes == null)
            return;
        try
        {
            foreach (var type in Enum.GetValues<EPlayerAttributeType>())
            {
                if (!attributes.ContainsKey(type))
                    attributes[type] = type == EPlayerAttributeType.Level ? 1 : 0;
            }
            if (attributes.TryGetValue(EPlayerAttributeType.HealthMax, out var max) && max > 0)
                return;
            if (attributes.TryGetValue(EPlayerAttributeType.Health, out var health) && health > 0)
                attributes[EPlayerAttributeType.HealthMax] = health;
        }
        catch (Exception exception)
        {
            outcome.ReportDegradation(
                ReplayPlaybackReasonCode.PlayerAttributesUnavailable,
                exception
            );
        }
    }

    private static void Apply(
        Il2CppSystem.Collections.Generic.Dictionary<EPlayerAttributeType, int> attributes,
        EPlayerAttributeType type,
        int? value
    )
    {
        if (value.HasValue)
            attributes[type] = value.Value;
    }

    private static void Step(IReplayPlaybackOutcomeSink outcome, string stage, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            outcome.ReportDegradation(
                ReplayPlaybackReasonCode.PresentationWarmupFailed,
                new InvalidOperationException($"replay_presentation_restore:{stage}", exception)
            );
        }
    }
}
