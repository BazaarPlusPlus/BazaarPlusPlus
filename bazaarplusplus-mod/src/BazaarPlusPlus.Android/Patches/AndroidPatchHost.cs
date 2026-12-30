using System.Collections.Concurrent;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.GameInterop.CardRental;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using Il2CppBazaarGameShared.Infra.Messages;

namespace BazaarPlusPlus.Android.Patches;

internal static class AndroidPatchHost
{
    private const int LoggedProbeErrors = 5;

    // Key by IL2CPP class pointer to avoid resolving type names on every message.
    private static readonly ConcurrentDictionary<IntPtr, long> MessageCounts = new();
    private static readonly ConcurrentDictionary<IntPtr, string> MessageTypeNames = new();
    private static long _versionLabelHits;
    private static long _combatSimHits;
    private static long _tooltipHits;
    private static long _tooltipHiddenHits;
    private static long _tooltipRenderHits;
    private static long _runInitializedHits;
    private static int _probeErrors;

    public static AndroidInteractionFeatures? Features { get; private set; }

    public static void Publish(AndroidInteractionFeatures features) => Features = features;

    public static void Retire()
    {
        Features = null;
        AndroidSoundtrackPatchGate.Disable();
    }

    public static AndroidPatchMode Mode { get; private set; } = AndroidPatchMode.Disabled;

    public static string PluginVersion { get; private set; } = string.Empty;

    public static AndroidComposition? Composition { get; private set; }

    public static AndroidOverlayPanels? OverlayPanels { get; set; }

    internal static long CurrentHapticDomainSequence() =>
        Game.Haptics.AndroidHapticsObserver.CurrentDomainSequence();

    internal static void NotifyHapticUiButtonClicked() =>
        Game.Haptics.AndroidHapticsObserver.NotifyUiButtonClicked();

    internal static void NotifyHapticCardFocused() =>
        Game.Haptics.AndroidHapticsObserver.NotifyCardFocused();

    internal static void NotifyHapticQuickConfirmArmed() =>
        Game.Haptics.AndroidHapticsObserver.NotifyQuickConfirmArmed();

    internal static void NotifyHapticQuickConfirmEnded() =>
        Game.Haptics.AndroidHapticsObserver.NotifyQuickConfirmEnded();

    internal static void NotifyHapticCardLanded(
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    ) => Game.Haptics.AndroidHapticsObserver.NotifyCardLanded(cardSize, cardTier, cardInstanceId);

    internal static void NotifyHapticCardDealt(
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    ) => Game.Haptics.AndroidHapticsObserver.NotifyCardDealt(cardSize, cardTier, cardInstanceId);

    internal static void NotifyHapticSkillRevealCard(
        int index,
        int cardTier = 0,
        string? cardInstanceId = null
    ) => Game.Haptics.AndroidHapticsObserver.NotifySkillRevealCard(index, cardTier, cardInstanceId);

    internal static void NotifyHapticRewardAppeared() =>
        Game.Haptics.AndroidHapticsObserver.NotifyRewardAppeared();

    internal static void NotifyHapticPortraitAppeared() =>
        Game.Haptics.AndroidHapticsObserver.NotifyPortraitAppeared();

    internal static void NotifyHapticEncounterClickSlam(
        long slamDelayMs,
        Func<bool>? isValid = null
    ) => Game.Haptics.AndroidHapticsObserver.NotifyEncounterClickSlam(slamDelayMs, isValid);

    internal static void NotifyHapticSkillPurchaseFly(
        int skillTier,
        Func<bool>? isValid = null,
        bool isFusion = false,
        string? skillTemplateId = null
    ) =>
        Game.Haptics.AndroidHapticsObserver.NotifySkillPurchaseFly(
            skillTier,
            isValid,
            isFusion,
            skillTemplateId
        );

    internal static void NotifyHapticSkillUpgraded(
        string? skillTemplateId = null,
        bool suppressedByBoardAnim = false
    ) =>
        Game.Haptics.AndroidHapticsObserver.NotifySkillUpgraded(
            skillTemplateId,
            suppressedByBoardAnim
        );

    internal static void NotifyHapticCardCarpetPurchaseFly(
        int cardSize,
        Func<bool>? isValid = null
    ) => Game.Haptics.AndroidHapticsObserver.NotifyCardCarpetPurchaseFly(cardSize, isValid);

    internal static void NotifyHapticCardStashPurchaseFly(Func<bool>? isValid = null) =>
        Game.Haptics.AndroidHapticsObserver.NotifyCardStashPurchaseFly(isValid);

    internal static void NotifyHapticCardStashFlash() =>
        Game.Haptics.AndroidHapticsObserver.NotifyCardStashFlash();

    internal static void NotifyHapticFusionBurst() =>
        Game.Haptics.AndroidHapticsObserver.NotifyFusionBurst();

    internal static void NotifyHapticHeavyBoardSlam(int cardSize) =>
        Game.Haptics.AndroidHapticsObserver.NotifyHeavyBoardSlam(cardSize);

    internal static void NotifyHapticCardUpgraded() =>
        Game.Haptics.AndroidHapticsObserver.NotifyCardUpgraded();

    internal static void NotifyHapticCardEnchanted() =>
        Game.Haptics.AndroidHapticsObserver.NotifyCardEnchanted();

    internal static void NotifyHapticCombatHitStun(
        float travelTimeSec,
        float pctHpLost,
        bool isLethal
    ) =>
        Game.Haptics.AndroidHapticsObserver.NotifyCombatHitStun(travelTimeSec, pctHpLost, isLethal);

    internal static void NotifyHapticLevelUpStarted(Func<bool>? isValid = null) =>
        Game.Haptics.AndroidHapticsObserver.NotifyLevelUpStarted(isValid);

    public static void Install(
        HarmonyLib.Harmony harmony,
        AndroidPatchMode mode,
        string version,
        AndroidComposition? composition
    )
    {
        Mode = mode;
        PluginVersion = version;
        Composition = composition;
        AndroidSoundtrackPatchGate.Disable();
        if (mode == AndroidPatchMode.Disabled)
            return;

        var soundtrackPatchesInstalled = 0;
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(AndroidPatchHost).Assembly))
        {
            try
            {
                var targets = harmony.CreateClassProcessor(type).Patch();
                if (targets is { Count: > 0 })
                {
                    if (
                        type == typeof(AndroidSoundtrackLoadPatch)
                        || type == typeof(AndroidSoundtrackPlayTrackPatch)
                        || type == typeof(AndroidSoundtrackUnloadPatch)
                        || type == typeof(AndroidSoundMenuAudioPatch)
                    )
                        soundtrackPatchesInstalled++;
                    BppLog.InfoEvent(
                        new BppLogEvent(BppLogFeatureScope.Android, "android.patch.installed"),
                        ("patch_type", type.FullName),
                        ("targets", string.Join(",", targets.Select(Describe)))
                    );
                }
            }
            catch (Exception exception)
            {
                BppLog.ErrorEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.patch.failed"),
                    exception,
                    ("patch_type", type.FullName)
                );
            }
        }
        AndroidSoundtrackPatchGate.SetInstalled(
            mode == AndroidPatchMode.Enabled && soundtrackPatchesInstalled == 4
        );
        if (mode == AndroidPatchMode.Enabled)
            InstallTooltipDock();
        InstallCombatSpeedDetour();
        if (composition != null)
            InstallMessageStreamDetour();
    }

    private static void InstallTooltipDock()
    {
        try
        {
            TooltipDockDetours.Install();
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.patch.installed"),
                ("patch_type", typeof(TooltipDockDetours).FullName),
                ("targets", string.Join(",", TooltipDockDetours.InstalledTargets()))
            );
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.patch.failed"),
                exception,
                ("patch_type", typeof(TooltipDockDetours).FullName)
            );
        }
    }

    private static void InstallMessageStreamDetour()
    {
        try
        {
            var bodies = RunMessageStreamCommandDetour.Install();
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.patch.installed"),
                ("patch_type", typeof(RunMessageStreamCommandDetour).FullName),
                ("targets", "Il2CppNetworking.HttpGameClient.SendCommand"),
                ("native_bodies", bodies)
            );
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.patch.failed"),
                exception,
                ("patch_type", typeof(RunMessageStreamCommandDetour).FullName)
            );
        }
    }

    private static void InstallCombatSpeedDetour()
    {
        try
        {
            CombatPlaybackSpeedDetour.Install();
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.patch.installed"),
                ("patch_type", typeof(CombatPlaybackSpeedDetour).FullName),
                ("targets", "Il2CppTheBazaar.CombatSimHandler.SetSpeed")
            );
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.patch.failed"),
                exception,
                ("patch_type", typeof(CombatPlaybackSpeedDetour).FullName)
            );
        }
    }

    public static long CountVersionLabel() => Interlocked.Increment(ref _versionLabelHits);

    public static long CountCombatSim() => Interlocked.Increment(ref _combatSimHits);

    public static long CountTooltip() => Interlocked.Increment(ref _tooltipHits);

    public static long CountTooltipHidden() => Interlocked.Increment(ref _tooltipHiddenHits);

    public static long CountTooltipRender() => Interlocked.Increment(ref _tooltipRenderHits);

    public static long CountRunInitialized() => Interlocked.Increment(ref _runInitializedHits);

    public static string NameMessageType(IntPtr nativeClass, INetMessage message) =>
        MessageTypeNames.GetOrAdd(
            nativeClass,
            static (_, first) => first.Cast<Il2CppSystem.Object>().GetIl2CppType().FullName,
            message
        );

    public static long CountMessage(IntPtr nativeClass) =>
        MessageCounts.AddOrUpdate(nativeClass, 1, static (_, previous) => previous + 1);

    private static string MessageSummary()
    {
        var byName = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (nativeClass, count) in MessageCounts)
        {
            var name = MessageTypeNames[nativeClass];
            byName[name] = byName.GetValueOrDefault(name) + count;
        }
        return string.Join(",", byName.Select(pair => $"{pair.Key}:{pair.Value}"));
    }

    public static void ReportProbeError(string probe, Exception exception)
    {
        if (Interlocked.Increment(ref _probeErrors) <= LoggedProbeErrors)
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.hook.failed"),
                exception,
                ("probe", probe)
            );
    }

    public static BppLogField[] Summary() =>
        [
            ("mode", Mode),
            ("version_label_hits", Interlocked.Read(ref _versionLabelHits)),
            ("combat_sim_hits", Interlocked.Read(ref _combatSimHits)),
            .. CombatPlaybackSpeedDetour.Summary(),
            .. TooltipDockDetours.Summary(),
            ("tooltip_hits", Interlocked.Read(ref _tooltipHits)),
            ("tooltip_render_hits", Interlocked.Read(ref _tooltipRenderHits)),
            ("tooltip_hidden_hits", Interlocked.Read(ref _tooltipHiddenHits)),
            ("upgrade_preview_entered", AndroidUpgradePreview.Entered),
            ("upgrade_preview_exited", AndroidUpgradePreview.Exited),
            ("upgrade_values_leased", AndroidUpgradePreviewValues.Leased),
            ("upgrade_values_returned", AndroidUpgradePreviewValues.Returned),
            ("upgrade_values_projected", AndroidUpgradePreviewValues.Projected),
            ("enchant_preview_rendered", Features?.EnchantPreview.Rendered ?? 0),
            ("enchant_preview_inline", Features?.EnchantPreview.Inline ?? 0),
            ("pedestal_reads", AndroidChoicePedestals.Reads),
            ("pedestal_read_failures", AndroidChoicePedestals.Failures),
            .. AndroidCardRental.Summary(),
            ("run_initialized_hits", Interlocked.Read(ref _runInitializedHits)),
            .. Composition?.RunLifecycleSource.Summary() ?? [],
            ("pvp_battles_recorded", Composition?.BattleCapture.Recorded ?? 0),
            ("replays_saved", Composition?.BattleCapture.ReplaysSaved ?? 0),
            ("replay_guard_messages", AndroidReplayGuard.IntakeMessages),
            ("replay_guard_capture_skips", AndroidReplayGuard.CaptureSkips),
            .. AndroidReplayPatchCounters.Summary(),
            .. AndroidRunMessageStream.Summary(),
            ("messages", MessageSummary()),
        ];

    private static string Describe(System.Reflection.MethodInfo method) =>
        $"{method.DeclaringType?.FullName}.{method.Name}";
}
