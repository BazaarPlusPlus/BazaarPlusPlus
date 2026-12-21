using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppInterop.Runtime;
using Il2CppTheBazaar;

namespace BazaarPlusPlus.Android.Patches;

// Patch the recursive dispatch once so aggregate children reach capture on both engines.
#if BPP_ANDROID_BAZAAR_SDK
[HarmonyPatch(
    typeof(NetMessageProcessor),
    nameof(NetMessageProcessor.Receive),
    typeof(INetMessage),
    typeof(bool)
)]
#else
[HarmonyPatch(
    typeof(NetMessageProcessor),
    nameof(NetMessageProcessor.ReceiveOrQueue),
    typeof(INetMessage)
)]
#endif
internal static class NetMessageReceivePatch
{
    private const long LoggedHitsPerType = 3;

    [HarmonyPrefix]
#if BPP_ANDROID_BAZAAR_SDK
    private static void Prefix(INetMessage __0, bool __1)
    {
        // Tournament playback allows game simulation after a state sync.
        if (__1 || AndroidGameStateProbe.IsSpectating())
            return;
        Observe(__0);
    }
#else
    private static void Prefix(INetMessage __0) => Observe(__0);
#endif

    private static void Observe(INetMessage message)
    {
        try
        {
            if (message == null)
                return;
            var nativeClass = IL2CPP.il2cpp_object_get_class(message.Pointer);
            var nativeType = AndroidPatchHost.NameMessageType(nativeClass, message);
            var hits = AndroidPatchHost.CountMessage(nativeClass);
            if (hits <= LoggedHitsPerType)
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.net_message.hit"),
                    ("native_type", nativeType),
                    ("hits", hits),
                    ("combat_sim", message.TryCast<NetMessageCombatSim>() != null)
                );
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("net_message", exception);
        }

        var composition = AndroidPatchHost.Composition;
        if (message == null || composition == null)
            return;
        // A saved replay's messages never pass this seam, so what arrives during playback still
        // belongs to the live run's stream.
        try
        {
            AndroidRunMessageStream.OnReceived(composition.EventBus, message);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("message_stream", exception);
        }
        try
        {
            var replayActive = AndroidReplayGuard.IsActive;
            var decision = AndroidReplayGuard.Decide(replayActive);
            if (replayActive)
            {
                var seen = AndroidReplayGuard.CountIntakeMessage();
                if (seen <= LoggedHitsPerType)
                    BppLog.InfoEvent(
                        new BppLogEvent(
                            BppLogFeatureScope.Android,
                            "android.replay_guard.message_seen"
                        ),
                        (
                            "native_type",
                            message.Cast<Il2CppSystem.Object>().GetIl2CppType().FullName
                        ),
                        ("seen", seen)
                    );
            }
            var runInitialized = decision.PublishRunInitialized
                ? message.TryCast<NetMessageRunInitialized>()
                : null;
            if (runInitialized != null)
            {
                var hits = AndroidPatchHost.CountRunInitialized();
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.run_initialized.hit"),
                    ("hits", hits),
                    ("run_id", runInitialized.RunId, BppLogCorrelationPolicy.Short)
                );
                composition.EventBus.Publish(
                    new RunInitializedObserved
                    {
                        RunId = runInitialized.RunId,
                        BuildId = runInitialized.BuildId,
                    }
                );
            }

            if (decision.CaptureBattle)
                composition.BattleCapture.Accept(message);
            else
                AndroidReplayGuard.CountCaptureSkip();
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("record_chain", exception);
        }
    }
}
