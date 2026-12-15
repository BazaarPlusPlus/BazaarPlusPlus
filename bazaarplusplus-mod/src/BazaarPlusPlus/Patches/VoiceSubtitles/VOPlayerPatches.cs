#nullable enable

using System.Reflection;
using System.Reflection.Emit;
using BazaarPlusPlus.GameInterop.VoiceSubtitles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using FMOD;
using FMOD.Studio;
using FMODUnity;
using HarmonyLib;

namespace BazaarPlusPlus.Patches.VoiceSubtitles;

[HarmonyPatch(typeof(SoundManager), "OnSystemsInitialized")]
internal static class SoundManagerInitializedPatch
{
    [HarmonyPostfix]
    private static void Postfix(SoundManager __instance)
    {
        try
        {
            VoiceLineVoObserverBridge.Install(__instance.VOPlayer);
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(
                    BppLogFeatureScope.VoiceSubtitles,
                    "voice_subtitles.observer.failed"
                ),
                exception,
                ("reason_code", VoicePatchLogReasonCode.ObserverInstallFailed)
            );
        }
    }
}

[HarmonyPatch]
internal static class VOPlayerPlayVOPatch
{
    private const int StoppedCallbackMask = 0x20;
    private const int ExpectedPatchCount = 1;

    [HarmonyTargetMethod]
    internal static MethodBase? TargetMethod() => ResolveTargetMethod(typeof(VOPlayer));

    internal static MethodBase? ResolveTargetMethod(Type voPlayerType) =>
        AccessTools.Method(
            voPlayerType,
            "PlayVOInternal",
            [
                typeof(bool),
                typeof(CardAudio.AudioHookType),
                typeof((string, string)[]),
                typeof(bool),
            ]
        )
        ?? AccessTools.Method(voPlayerType, "PlayVOInternal")
        ?? AccessTools.Method(
            voPlayerType,
            nameof(VOPlayer.PlayVO),
            [typeof(bool), typeof(CardAudio.AudioHookType), typeof((string, string)[])]
        )
        ?? AccessTools.Method(voPlayerType, nameof(VOPlayer.PlayVO));

    [HarmonyPrefix]
    internal static void Prefix(out VoiceLineVoObserverBridge.PlayVoCallScope __state) =>
        __state = VoiceLineVoObserverBridge.EnterPlayVoCall();

    [HarmonyFinalizer]
    internal static void Finalizer(VoiceLineVoObserverBridge.PlayVoCallScope __state) =>
        VoiceLineVoObserverBridge.ExitPlayVoCall(__state);

    internal static RESULT RegisterCallbackAndBeginAttempt(
        ref EventInstance instance,
        EVENT_CALLBACK callback,
        EVENT_CALLBACK_TYPE callbackMask,
        VOPlayer player,
        bool isHero,
        CardAudio.AudioHookType audioHookType
    )
    {
        try
        {
            VoiceLineVoObserverBridge.BeginPlayVoAttempt(
                player,
                isHero,
                audioHookType,
                instance.handle
            );
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(
                    BppLogFeatureScope.VoiceSubtitles,
                    "voice_subtitles.observer.failed"
                ),
                exception,
                ("reason_code", VoicePatchLogReasonCode.ObserverInstallFailed)
            );
        }

        return instance.setCallback(callback, callbackMask);
    }

    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions
    )
    {
        var codes = instructions.ToList();
        var setCallback = AccessTools.Method(
            typeof(EventInstance),
            nameof(EventInstance.setCallback),
            new[] { typeof(EVENT_CALLBACK), typeof(EVENT_CALLBACK_TYPE) }
        );
        var registerHelper = AccessTools.Method(
            typeof(VOPlayerPlayVOPatch),
            nameof(RegisterCallbackAndBeginAttempt),
            [
                typeof(EventInstance).MakeByRefType(),
                typeof(EVENT_CALLBACK),
                typeof(EVENT_CALLBACK_TYPE),
                typeof(VOPlayer),
                typeof(bool),
                typeof(CardAudio.AudioHookType),
            ]
        );
        if (setCallback == null || registerHelper == null)
        {
            ReportPatchDegraded(VoicePatchLogReasonCode.CallbackApiUnavailable, actualCount: 0);
            return codes;
        }

        var callbackMask = (int)(EVENT_CALLBACK_TYPE.STOPPED | EVENT_CALLBACK_TYPE.SOUND_PLAYED);
        var result = new List<CodeInstruction>(codes.Count + 3);
        var patched = 0;

        for (var i = 0; i < codes.Count; i++)
        {
            if (
                i + 1 < codes.Count
                && codes[i + 1].Calls(setCallback)
                && codes[i].LoadsConstant(StoppedCallbackMask)
            )
            {
                var maskInstruction = new CodeInstruction(OpCodes.Ldc_I4, callbackMask);
                maskInstruction.labels.AddRange(codes[i].labels);
                maskInstruction.blocks.AddRange(codes[i].blocks);
                result.Add(maskInstruction);

                var loadPlayer = new CodeInstruction(OpCodes.Ldarg_0);
                loadPlayer.labels.AddRange(codes[i + 1].labels);
                var callHelper = new CodeInstruction(OpCodes.Call, registerHelper);
                foreach (var block in codes[i + 1].blocks)
                {
                    if (block.blockType == ExceptionBlockType.EndExceptionBlock)
                        callHelper.blocks.Add(block);
                    else
                        loadPlayer.blocks.Add(block);
                }

                result.Add(loadPlayer);
                result.Add(new CodeInstruction(OpCodes.Ldarg_1));
                result.Add(new CodeInstruction(OpCodes.Ldarg_2));
                result.Add(callHelper);

                patched++;
                i++;
                continue;
            }

            result.Add(codes[i]);
        }

        if (patched == ExpectedPatchCount)
        {
#if DEBUG
            BppLog.DebugEvent(
                new BppLogEvent(
                    BppLogFeatureScope.VoiceSubtitles,
                    "voice_subtitles.callback_patch.ready"
                ),
                () => [("actual_count", patched), ("expected_count", ExpectedPatchCount)]
            );
#endif
            return result;
        }

        ReportPatchDegraded(VoicePatchLogReasonCode.PatchCountMismatch, patched);
        return codes;
    }

    private static void ReportPatchDegraded(VoicePatchLogReasonCode reasonCode, int actualCount)
    {
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.VoiceSubtitles,
                "voice_subtitles.callback_patch.degraded"
            ),
            ("reason_code", reasonCode),
            ("actual_count", actualCount),
            ("expected_count", ExpectedPatchCount)
        );
    }
}

[HarmonyPatch(typeof(VOPlayer), nameof(VOPlayer.PlayTutorialVO))]
internal static class VOPlayerPlayTutorialVOPatch
{
    [HarmonyPrefix]
    private static void Prefix(VOPlayer __instance, EventReference eventRef)
    {
        if (!VoiceLineVoObserverBridge.IsSubtitleObservationEnabled())
            return;

        VoiceLineVoObserverBridge.BeginVoiceAttempt(
            VoiceLineVoObserverBridge.CreateVoiceAttempt(
                __instance,
                "PlayTutorialVO",
                "Hero",
                "Tutorial",
                eventRef
            )
        );
    }

    [HarmonyPostfix]
    private static void Postfix()
    {
        VoiceLineVoObserverBridge.ClearVoiceAttempt(
            VoiceObserverLogReasonCode.PlayTutorialVoCompleted
        );
    }
}

[HarmonyPatch(typeof(VOPlayer), "OnVOStopInternal")]
internal static class VOPlayerOnVOStopInternalPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        VOPlayer __instance,
        EVENT_CALLBACK_TYPE type,
        EventInstance instance,
        IntPtr parameters
    )
    {
        if (type != EVENT_CALLBACK_TYPE.SOUND_PLAYED)
            return;

        var eventInstance = instance;
        VoiceLineVoObserverBridge.OnVoSoundPlayed(__instance, eventInstance.handle, parameters);
    }

    [HarmonyPostfix]
    private static void Postfix(
        VOPlayer __instance,
        EVENT_CALLBACK_TYPE type,
        EventInstance instance
    )
    {
        if (type != EVENT_CALLBACK_TYPE.STOPPED)
            return;

        var eventInstance = instance;
        VoiceLineVoObserverBridge.OnVoPlaybackStopped(__instance, eventInstance.handle);
    }
}
