#nullable enable

using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using TheBazaar;
using TheBazaar.UI.Components;
using TheBazaar.UI.EncounterPicker;
using UnityEngine;

namespace BazaarPlusPlus.Game.CombatReplay.PlaybackUi;

internal static class HealthBarBinder
{
    private const string EncounterPickerMapName = "EncounterPicker_Map(Clone)";

    // Resources.FindObjectsOfTypeAll includes prefab assets, where SetActive would mutate the asset.
    internal static void HideEncounterPickerOverlays()
    {
        HideSceneObjectsOfType<EncounterPickerMapController>();
        HideSceneObjectsOfType<InjectedEncounterPickerMapController>();
    }

    internal static void ShowHeroPortrait(EncounterController portrait)
    {
        // SetPortraitFrame swaps merchant and battle anchors after the skin has loaded.
        var board = Singleton<BoardManager>.Instance;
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
            TheBazaar.Extensions.AnimatorExtensions.SetParamSafe(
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
        var opponent = ResolveBoardUiControllers().OpponentController;
        if (
            frame == null
            || opponent == null
            || (GetBoardUiHealthBar(opponent) as HealthBarController) is not { } health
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

    internal static void EnsureOpponentPortraitVisible()
    {
        var replayPortrait = PlaybackUiState.ActiveOpponentPortrait;
        if (replayPortrait != null)
        {
            if (Data.CurrentEncounterController != null)
                Data.CurrentEncounterController.ShowCard(show: false);

            ShowHeroPortrait(replayPortrait);
            return;
        }

        var encounterController = Data.CurrentEncounterController;
        if (encounterController?.gameObject == null)
            return;

        encounterController.gameObject.SetActive(true);
        encounterController.ShowCard(show: true);
    }

    internal static async Task PrepareHealthBarsAsync(IReplayPlaybackOutcomeSink outcome)
    {
        var bindings = await RefreshHealthBarBindingsAsync(outcome);
        ShowPlayerHealthBar(bindings.PlayerController, outcome);
        Data.PlayerExperienceBar?.ToggleExperienceBarAndText(isVisible: false);
        Events.TryShowEmptyOpponentHealthBar.Trigger();
    }

    internal static void RefillOpponentHealthBar()
    {
        Events.TryRefillOpponentHealthBar.Trigger();
    }

    private static async Task<ReplayBoardUiBindings> RefreshHealthBarBindingsAsync(
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var bindings = ResolveBoardUiControllers();
        if (bindings.PlayerController == null || bindings.OpponentController == null)
            outcome.ReportDegradation(
                ReplayPlaybackReasonCode.PresentationWarmupFailed,
                new InvalidOperationException(
                    $"Replay BoardUIController missing (player={bindings.PlayerController == null}, opponent={bindings.OpponentController == null})."
                )
            );

        if (bindings.PlayerController != null)
            BindBoardUiController(
                bindings.PlayerController,
                registerPlayerHealthBar: true,
                outcome: outcome
            );

        if (bindings.OpponentController != null)
            BindBoardUiController(
                bindings.OpponentController,
                registerPlayerHealthBar: false,
                outcome: outcome
            );

        await Task.Delay(150);
        return bindings;
    }

    private static IEnumerable<BoardUIController> GetSceneBoardUiControllers()
    {
        return UnityEngine
            .Object.FindObjectsByType<BoardUIController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.InstanceID
            )
            .Where(controller => controller != null && controller.gameObject.scene.rootCount > 0);
    }

    internal static ReplayBoardUiBindings ResolveBoardUiControllers()
    {
        var controllers = GetSceneBoardUiControllers().ToList();
        return new ReplayBoardUiBindings(
            SelectBoardUiController(controllers, ECombatantId.Player, AnchorSide.Player),
            SelectBoardUiController(controllers, ECombatantId.Opponent, AnchorSide.Opponent)
        );
    }

    private static BoardUIController? SelectBoardUiController(
        IEnumerable<BoardUIController> controllers,
        ECombatantId combatantId,
        AnchorSide anchorSide
    )
    {
        var anchor = Singleton<BoardManager>.Instance?.GetAnchor(anchorSide, AnchorType.Portrait);
        return controllers
            .Where(controller => controller.combatantId == combatantId)
            .OrderByDescending(controller => controller.gameObject.activeInHierarchy)
            .ThenByDescending(controller => controller.isActiveAndEnabled)
            .ThenByDescending(HasActiveHealthBar)
            .ThenBy(controller => GetControllerAnchorDistance(controller, anchor))
            .FirstOrDefault();
    }

    private static bool HasActiveHealthBar(BoardUIController controller)
    {
        var healthBar = GetBoardUiHealthBar(controller) as Component;
        return healthBar?.gameObject.activeInHierarchy == true;
    }

    private static float GetControllerAnchorDistance(
        BoardUIController controller,
        Transform? anchor
    )
    {
        if (anchor == null)
            return float.MaxValue;

        return Vector3.SqrMagnitude(controller.transform.position - anchor.position);
    }

    private static void BindBoardUiController(
        BoardUIController controller,
        bool registerPlayerHealthBar,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var player =
            controller.combatantId == ECombatantId.Player ? Data.Run?.Player : Data.Run?.Opponent;
        if (player == null)
            return;

        PlayerAttributeRepairer.EnsurePlayerAttributes(player, controller.combatantId, outcome);

        if (PlaybackUiState.InitializedBoardUiControllers.Add(controller.GetInstanceID()))
            InvokeBoardUiMethod(controller, "Init", player);

        if (controller.combatantId == ECombatantId.Player)
            PlayerAttributeRepairer.UnregisterPlayerPortraitPlacedHandler(controller, outcome);

        InvokeBoardUiMethod(controller, "SetBattlePlayer", player);
        ApplyBoardUiDividerConfig(controller);
        PlayerAttributeRepairer.InitializeBoardUiHealthBar(controller, player, outcome);

        if (registerPlayerHealthBar && controller.combatantId == ECombatantId.Player)
            Data.RegisterPlayerHealthBar(controller);
    }

    private static void ShowPlayerHealthBar(
        BoardUIController? playerController,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        if (playerController != null)
        {
            if (Data.Run?.Player != null)
                PlayerAttributeRepairer.EnsurePlayerAttributes(
                    Data.Run.Player,
                    ECombatantId.Player,
                    outcome
                );

            InvokeBoardUiMethod(playerController, "SetBattlePlayer", Data.Run?.Player);
            PlayerAttributeRepairer.InitializeBoardUiHealthBar(
                playerController,
                Data.Run?.Player,
                outcome
            );
            playerController.ShowEmptyPlayerHealthBar();
            RevealBoardUiHealthBar(playerController, showStatusNumbers: true);
            PlayerAttributeRepairer.RecalculateHealthBarDividers(
                playerController,
                Data.Run?.Player
            );
            return;
        }

        Data.PlayerHealthBar?.ShowEmptyPlayerHealthBar();
    }

    private static void ApplyBoardUiDividerConfig(BoardUIController controller)
    {
        var healthBarDividerConfigField = controller
            .GetType()
            .GetField(
                "healthBarDividerConfigSO",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            );
        var dividerConfig =
            healthBarDividerConfigField?.GetValue(controller) as HealthBarDividerConfigSO;
        if (dividerConfig == null)
            return;

        var healthBar = GetBoardUiHealthBar(controller);
        if (healthBar == null)
            return;

        InvokeOptionalMethod(healthBar, "SetDividerConfig", dividerConfig);
    }

    private static void RevealBoardUiHealthBar(BoardUIController controller, bool showStatusNumbers)
    {
        var healthBar = GetBoardUiHealthBar(controller);
        if (healthBar == null)
            return;

        InvokeOptionalMethod(healthBar, "ToggleBarParent", true);
        InvokeOptionalMethod(healthBar, "ToggleStatusNumbers", showStatusNumbers);
        InvokeOptionalMethod(healthBar, "RefillHealthBar", 1f);
    }

    internal static object? GetBoardUiHealthBar(BoardUIController controller)
    {
        return controller
            .GetType()
            .GetField(
                "HealthBar",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )
            ?.GetValue(controller);
    }

    private static void InvokeOptionalMethod(object target, string methodName, object argument)
    {
        var method = target
            .GetType()
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(candidate =>
            {
                if (!string.Equals(candidate.Name, methodName, StringComparison.Ordinal))
                    return false;

                var parameters = candidate.GetParameters();
                return parameters.Length == 1
                    && parameters[0].ParameterType.IsInstanceOfType(argument);
            });

        method?.Invoke(target, [argument]);
    }

    private static void InvokeBoardUiMethod(
        BoardUIController controller,
        string methodName,
        object? argument = null
    )
    {
        var methods = controller
            .GetType()
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => string.Equals(method.Name, methodName, StringComparison.Ordinal));

        MethodInfo? targetMethod = null;
        foreach (var method in methods)
        {
            var parameters = method.GetParameters();
            if (argument == null)
            {
                if (parameters.Length == 0)
                {
                    targetMethod = method;
                    break;
                }

                continue;
            }

            if (parameters.Length == 1 && parameters[0].ParameterType.IsInstanceOfType(argument))
            {
                targetMethod = method;
                break;
            }
        }

        if (targetMethod == null)
            return;

        if (argument == null)
        {
            targetMethod.Invoke(controller, null);
            return;
        }

        targetMethod.Invoke(controller, [argument]);
    }

    private static void HideSceneObjectsOfType<T>()
        where T : Component
    {
        foreach (
            var component in UnityEngine.Object.FindObjectsByType<T>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            )
        )
        {
            if (component == null)
                continue;
            component.gameObject.SetActive(false);
            for (
                var ancestor = component.transform.parent;
                ancestor != null;
                ancestor = ancestor.parent
            )
            {
                if (string.Equals(ancestor.name, EncounterPickerMapName, StringComparison.Ordinal))
                {
                    ancestor.gameObject.SetActive(false);
                    break;
                }
            }
        }
    }
}

internal sealed class ReplayBoardUiBindings
{
    public ReplayBoardUiBindings(
        BoardUIController? playerController,
        BoardUIController? opponentController
    )
    {
        PlayerController = playerController;
        OpponentController = opponentController;
    }

    public BoardUIController? PlayerController { get; }

    public BoardUIController? OpponentController { get; }
}
