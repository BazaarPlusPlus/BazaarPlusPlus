#nullable enable

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BazaarPlusPlus.GameInterop.VoiceSubtitles;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Patches.VoiceSubtitles;
using BepInEx.Logging;
using HarmonyLib;
using Xunit;

namespace VoiceSubtitles.Tests;

public sealed class VOPlayerPlayVOPatchTests
{
    private const int StoppedCallbackMask = 0x20;

    static VOPlayerPlayVOPatchTests()
    {
        var managed = typeof(VOPlayerPlayVOPatchTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public void Target_resolution_prefers_PlayVOInternal_and_falls_back_to_PlayVO()
    {
        var stagingTarget = VOPlayerPlayVOPatch.ResolveTargetMethod(typeof(StagingVoPlayerShape));
        Assert.NotNull(stagingTarget);
        Assert.Equal("PlayVOInternal", stagingTarget!.Name);
        Assert.Equal(4, stagingTarget.GetParameters().Length);

        var onlineTarget = VOPlayerPlayVOPatch.ResolveTargetMethod(typeof(OnlineVoPlayerShape));
        Assert.NotNull(onlineTarget);
        Assert.Equal("PlayVO", onlineTarget!.Name);
        Assert.Equal(3, onlineTarget.GetParameters().Length);
    }

    [Fact]
    public void Loaded_VOPlayer_target_matches_channel_shape_and_transpiler_argument_slots()
    {
        var target = VOPlayerPlayVOPatch.TargetMethod();
        Assert.NotNull(target);

        var runtime = Assembly.Load("TheBazaarRuntime");
        var voPlayerType = runtime.GetType("VOPlayer", throwOnError: true)!;
        var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
        var hasPlayVoInternal =
            voPlayerType.GetMethod(
                "PlayVOInternal",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            ) != null;
        Assert.Equal(hasPlayVoInternal ? "PlayVOInternal" : "PlayVO", target!.Name);
        Assert.False(target.IsStatic);

        var parameters = target.GetParameters();
        Assert.True(parameters.Length >= 3);
        Assert.Equal("isHero", parameters[0].Name);
        Assert.Equal(typeof(bool), parameters[0].ParameterType);
        Assert.Equal("audioHookType", parameters[1].Name);
        Assert.Equal(audioHookType, parameters[1].ParameterType);
    }

    [Fact]
    public void Transpiler_rewrites_single_stopped_callback_to_register_and_begin_attempt_on_loaded_VOPlayer()
    {
        var target = VOPlayerPlayVOPatch.TargetMethod();
        Assert.NotNull(target);

        var generator = new DynamicMethod(
            "ReadNativeVOPlayer",
            typeof(void),
            Type.EmptyTypes
        ).GetILGenerator();
        var original = PatchProcessor.GetOriginalInstructions(target!, generator);

        var fmod = Assembly.Load("FMODUnity");
        var eventInstanceType = fmod.GetType("FMOD.Studio.EventInstance", throwOnError: true)!;
        var callbackDelegateType = fmod.GetType("FMOD.Studio.EVENT_CALLBACK", throwOnError: true)!;
        var callbackTypeEnum = fmod.GetType("FMOD.Studio.EVENT_CALLBACK_TYPE", throwOnError: true)!;
        var expectedMask =
            Convert.ToInt32(Enum.Parse(callbackTypeEnum, "STOPPED"))
            | Convert.ToInt32(Enum.Parse(callbackTypeEnum, "SOUND_PLAYED"));
        var setCallback = AccessTools.Method(
            eventInstanceType,
            "setCallback",
            [callbackDelegateType, callbackTypeEnum]
        );
        var registerHelper = typeof(VOPlayerPlayVOPatch).GetMethod(
            nameof(VOPlayerPlayVOPatch.RegisterCallbackAndBeginAttempt),
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        );
        Assert.NotNull(setCallback);
        Assert.NotNull(registerHelper);

        using var capture = new LogCapture();
        var patched = VOPlayerPlayVOPatch.Transpiler(original).ToArray();

        Assert.Empty(capture.Events("voice_subtitles.callback_patch.degraded"));
        Assert.Equal(original.Count + 3, patched.Length);

        var changed = 0;
        var dst = 0;
        for (var src = 0; src < original.Count; src++)
        {
            if (
                src + 1 < original.Count
                && original[src + 1].Calls(setCallback!)
                && original[src].LoadsConstant(StoppedCallbackMask)
            )
            {
                Assert.Equal(OpCodes.Ldc_I4, patched[dst].opcode);
                Assert.Equal(expectedMask, patched[dst].operand);
                Assert.Equal(original[src].labels, patched[dst].labels);
                Assert.Equal(original[src].blocks, patched[dst].blocks);

                Assert.Equal(OpCodes.Ldarg_0, patched[dst + 1].opcode);
                Assert.Equal(original[src + 1].labels, patched[dst + 1].labels);
                Assert.Equal(OpCodes.Ldarg_1, patched[dst + 2].opcode);
                Assert.Equal(OpCodes.Ldarg_2, patched[dst + 3].opcode);
                Assert.Equal(OpCodes.Call, patched[dst + 4].opcode);
                Assert.Equal(registerHelper, patched[dst + 4].operand);

                changed++;
                src++;
                dst += 5;
                continue;
            }

            Assert.Equal(original[src].opcode, patched[dst].opcode);
            Assert.Equal(original[src].operand, patched[dst].operand);
            Assert.Equal(original[src].labels, patched[dst].labels);
            Assert.Equal(original[src].blocks, patched[dst].blocks);
            dst++;
        }

        Assert.Equal(1, changed);
        Assert.Equal(patched.Length, dst);
    }

    [Fact]
    public void Transpiler_reports_degraded_and_preserves_il_when_stopped_callback_mask_is_missing()
    {
        using var capture = new LogCapture();
        var input = new[] { new CodeInstruction(OpCodes.Ret) };

        var patched = VOPlayerPlayVOPatch.Transpiler(input).ToArray();

        Assert.Single(patched);
        Assert.Equal(OpCodes.Ret, patched[0].opcode);
        var degraded = Assert.Single(capture.Events("voice_subtitles.callback_patch.degraded"));
        Assert.Equal(LogLevel.Warning, degraded.Level);
        Assert.Contains("reason_code=patch_count_mismatch", degraded.Data?.ToString());
        Assert.Contains("actual_count=0", degraded.Data?.ToString());
    }

    [Fact]
    public void Patch_hooks_declare_consistent_harmony_attributes_and_parameter_contracts()
    {
        var playPatchType = typeof(VOPlayerPlayVOPatch);
        var target = VOPlayerPlayVOPatch.TargetMethod();
        Assert.NotNull(target);
        Assert.NotNull(playPatchType.GetCustomAttribute<HarmonyPatch>());

        var targetMethodAttr = playPatchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyTargetMethod>() != null);
        Assert.Equal(nameof(VOPlayerPlayVOPatch.TargetMethod), targetMethodAttr.Name);

        var prefix = playPatchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyPrefix>() != null);
        var finalizer = playPatchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyFinalizer>() != null);
        var transpiler = playPatchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyTranspiler>() != null);
        Assert.Equal(nameof(VOPlayerPlayVOPatch.Transpiler), transpiler.Name);

        var prefixState = Assert.Single(prefix.GetParameters());
        Assert.Equal("__state", prefixState.Name);
        Assert.True(prefixState.IsOut);
        Assert.Equal(
            typeof(VoiceLineVoObserverBridge.PlayVoCallScope).MakeByRefType(),
            prefixState.ParameterType
        );

        var finalizerState = Assert.Single(finalizer.GetParameters());
        Assert.Equal("__state", finalizerState.Name);
        Assert.Equal(
            typeof(VoiceLineVoObserverBridge.PlayVoCallScope),
            finalizerState.ParameterType
        );

        var stopPatchType = typeof(VOPlayerOnVOStopInternalPatch);
        var stopTarget = target!.DeclaringType!.GetMethod(
            "OnVOStopInternal",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        Assert.NotNull(stopTarget);
        var stopTargetParams = stopTarget!
            .GetParameters()
            .ToDictionary(p => p.Name!, p => p.ParameterType);

        foreach (
            var hook in stopPatchType
                .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m =>
                    m.GetCustomAttribute<HarmonyPrefix>() != null
                    || m.GetCustomAttribute<HarmonyPostfix>() != null
                )
        )
        {
            foreach (var param in hook.GetParameters())
            {
                if (param.Name == "__instance")
                {
                    Assert.Equal(stopTarget.DeclaringType, param.ParameterType);
                }
                else
                {
                    Assert.True(stopTargetParams.TryGetValue(param.Name!, out var expectedType));
                    Assert.Equal(expectedType, param.ParameterType);
                }
            }
        }
    }

    [Fact]
    public void Enabled_deferred_and_late_load_lifecycle_creates_single_attempt_and_promotes_active_context()
    {
        VoiceLineVoObserverBridge.Reset();
        try
        {
            var runtime = Assembly.Load("TheBazaarRuntime");
            var voPlayerType = runtime.GetType("VOPlayer", throwOnError: true)!;
            var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
            var onEnter = Enum.ToObject(audioHookType, 0);
            var player = RuntimeHelpers.GetUninitializedObject(voPlayerType);
            var installMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "Install",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var beginAttemptMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "BeginPlayVoAttempt",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var stopMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "OnVoPlaybackStopped",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var debugPrintField = voPlayerType.GetField(
                "VODebugPrint",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!;

            installMethod.Invoke(null, [player]);
            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ => VoiceSubtitleLookupResult.Empty,
                    () => true,
                    _ => { }
                )
            );

            // 1. Uncached / deferred bank load (including uncached LateCardAudioLoad):
            // PlayVOInternal schedules PlayVOWhenLoaded and returns before setCallback.
            VOPlayerPlayVOPatch.Prefix(out var deferredState);
            VOPlayerPlayVOPatch.Finalizer(deferredState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // 2. Deferred retry once the VO bank finishes loading:
            // reaches setCallback -> BeginPlayVoAttempt -> VODebugPrint -> Finalizer.
            var retryHandle = new IntPtr(0x1001);
            VOPlayerPlayVOPatch.Prefix(out var retryState);
            beginAttemptMethod.Invoke(null, [player, false, onEnter, retryHandle]);
            Assert.Equal(1, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            Assert.Equal("Merchant", VoiceLineVoObserverBridge.PendingContext.SourceLabel);
            Assert.Equal(retryHandle, VoiceLineVoObserverBridge.PendingContext.EventInstanceHandle);

            var debugPrint = Assert.IsType<Action<string>>(debugPrintField.GetValue(player));
            debugPrint("event:/VO/Merchant/OnEnter");
            Assert.Equal(1, VoiceLineVoObserverBridge.ActiveContext.AttemptId);
            Assert.Equal(retryHandle, VoiceLineVoObserverBridge.ActiveContext.EventInstanceHandle);

            VOPlayerPlayVOPatch.Finalizer(retryState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            Assert.Equal(1, VoiceLineVoObserverBridge.ActiveContext.AttemptId);

            stopMethod.Invoke(null, [player, retryHandle]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // 3. Cached late-load immediate playback (no deferral):
            // LateCardAudioLoad swaps ActiveCardAudio inside PlayVOInternal before setCallback,
            // so BeginPlayVoAttempt runs once at callback registration with the effective audio.
            var cachedHandle = new IntPtr(0x1002);
            VOPlayerPlayVOPatch.Prefix(out var cachedState);
            beginAttemptMethod.Invoke(null, [player, false, onEnter, cachedHandle]);
            Assert.Equal(2, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            debugPrint("event:/VO/Merchant/CachedLateLoad");
            VOPlayerPlayVOPatch.Finalizer(cachedState);

            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            Assert.Equal(2, VoiceLineVoObserverBridge.ActiveContext.AttemptId);
            Assert.Equal(cachedHandle, VoiceLineVoObserverBridge.ActiveContext.EventInstanceHandle);

            stopMethod.Invoke(null, [player, cachedHandle]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);
        }
        finally
        {
            VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
            VoiceLineVoObserverBridge.Reset();
        }
    }

    [Fact]
    public void Stale_fmod_stop_callback_does_not_clear_superseding_or_tutorial_active_context()
    {
        VoiceLineVoObserverBridge.Reset();
        try
        {
            var runtime = Assembly.Load("TheBazaarRuntime");
            var voPlayerType = runtime.GetType("VOPlayer", throwOnError: true)!;
            var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
            var onEnter = Enum.ToObject(audioHookType, 0);
            var player = RuntimeHelpers.GetUninitializedObject(voPlayerType);
            var installMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "Install",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var beginAttemptMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "BeginPlayVoAttempt",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var stopMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "OnVoPlaybackStopped",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var debugPrintField = voPlayerType.GetField(
                "VODebugPrint",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!;

            installMethod.Invoke(null, [player]);
            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ => VoiceSubtitleLookupResult.Empty,
                    () => true,
                    _ => { }
                )
            );
            var debugPrint = Assert.IsType<Action<string>>(debugPrintField.GetValue(player));

            var oldHandle = new IntPtr(0x2001);
            var newHandle = new IntPtr(0x2002);

            VOPlayerPlayVOPatch.Prefix(out var firstState);
            beginAttemptMethod.Invoke(null, [player, true, onEnter, oldHandle]);
            debugPrint("event:/VO/Hero/First");
            VOPlayerPlayVOPatch.Finalizer(firstState);
            Assert.Equal(1, VoiceLineVoObserverBridge.ActiveContext.AttemptId);

            VOPlayerPlayVOPatch.Prefix(out var secondState);
            beginAttemptMethod.Invoke(null, [player, true, onEnter, newHandle]);
            debugPrint("event:/VO/Hero/Second");
            VOPlayerPlayVOPatch.Finalizer(secondState);
            Assert.Equal(2, VoiceLineVoObserverBridge.ActiveContext.AttemptId);

            // A delayed STOPPED callback from the superseded instance must not clear the new active attempt.
            stopMethod.Invoke(null, [player, oldHandle]);
            Assert.Equal(2, VoiceLineVoObserverBridge.ActiveContext.AttemptId);
            Assert.Equal(newHandle, VoiceLineVoObserverBridge.ActiveContext.EventInstanceHandle);

            // Matching STOPPED callback clears the active attempt.
            stopMethod.Invoke(null, [player, newHandle]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // A stale DialogueVOEvent STOPPED callback must not clear an active tutorial VO attempt.
            var tutorialContext = (VoiceLineVoObserverBridge.VoiceAttemptContext)
                Activator.CreateInstance(
                    typeof(VoiceLineVoObserverBridge.VoiceAttemptContext),
                    99,
                    player,
                    "PlayTutorialVO",
                    "Hero",
                    "Tutorial",
                    null,
                    null,
                    0f,
                    0L,
                    IntPtr.Zero
                )!;
            VoiceLineVoObserverBridge.BeginVoiceAttempt(tutorialContext);
            debugPrint("event:/VO/Tutorial/Line1");
            VoiceLineVoObserverBridge.ClearVoiceAttempt(
                VoiceObserverLogReasonCode.PlayTutorialVoCompleted
            );
            Assert.Equal(99, VoiceLineVoObserverBridge.ActiveContext.AttemptId);

            stopMethod.Invoke(null, [player, newHandle]);
            Assert.Equal(99, VoiceLineVoObserverBridge.ActiveContext.AttemptId);
        }
        finally
        {
            VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
            VoiceLineVoObserverBridge.Reset();
        }
    }

    [Fact]
    public void Disabled_observation_and_exception_or_nested_exits_leave_no_leaked_state()
    {
        VoiceLineVoObserverBridge.Reset();
        try
        {
            var runtime = Assembly.Load("TheBazaarRuntime");
            var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
            var onEnter = Enum.ToObject(audioHookType, 0);
            var beginAttemptMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "BeginPlayVoAttempt",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;

            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ => VoiceSubtitleLookupResult.Empty,
                    () => false,
                    _ => { }
                )
            );
            VOPlayerPlayVOPatch.Prefix(out var disabledState);
            beginAttemptMethod.Invoke(null, [null, true, onEnter, new IntPtr(0x3001)]);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            VOPlayerPlayVOPatch.Finalizer(disabledState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);

            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ => VoiceSubtitleLookupResult.Empty,
                    () => true,
                    _ => { }
                )
            );

            // Exception or early abort after callback registration must still clear pending state in Finalizer.
            VOPlayerPlayVOPatch.Prefix(out var abortState);
            beginAttemptMethod.Invoke(null, [null, true, onEnter, new IntPtr(0x3002)]);
            Assert.Equal(1, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            VOPlayerPlayVOPatch.Finalizer(abortState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);

            // Nested PlayVO calls preserve isolated scope state both before and after outer registration.
            VOPlayerPlayVOPatch.Prefix(out var outerState);
            VOPlayerPlayVOPatch.Prefix(out var innerState);
            beginAttemptMethod.Invoke(null, [null, false, onEnter, new IntPtr(0x3003)]);
            Assert.Equal(2, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            VOPlayerPlayVOPatch.Finalizer(innerState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);

            beginAttemptMethod.Invoke(null, [null, true, onEnter, new IntPtr(0x3004)]);
            Assert.Equal(3, VoiceLineVoObserverBridge.PendingContext.AttemptId);

            // Nesting after outer registration must restore outer pending context when inner exits.
            VOPlayerPlayVOPatch.Prefix(out var nestedAfterOuterState);
            beginAttemptMethod.Invoke(null, [null, false, onEnter, new IntPtr(0x3005)]);
            Assert.Equal(4, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            VOPlayerPlayVOPatch.Finalizer(nestedAfterOuterState);
            Assert.Equal(3, VoiceLineVoObserverBridge.PendingContext.AttemptId);

            VOPlayerPlayVOPatch.Finalizer(outerState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
        }
        finally
        {
            VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
            VoiceLineVoObserverBridge.Reset();
        }
    }

    [Fact]
    public void Stale_sound_played_callback_cannot_claim_different_pending_or_tutorial_attempt()
    {
        VoiceLineVoObserverBridge.Reset();
        try
        {
            var runtime = Assembly.Load("TheBazaarRuntime");
            var voPlayerType = runtime.GetType("VOPlayer", throwOnError: true)!;
            var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
            var onEnter = Enum.ToObject(audioHookType, 0);
            var player = RuntimeHelpers.GetUninitializedObject(voPlayerType);
            var beginAttemptMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "BeginPlayVoAttempt",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var soundPlayedMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "OnVoSoundPlayed",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;

            var resolveCount = 0;
            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ =>
                    {
                        resolveCount++;
                        return VoiceSubtitleLookupResult.Empty;
                    },
                    () => true,
                    _ => { }
                )
            );

            var staleHandleA = new IntPtr(0x4001);
            var handleB = new IntPtr(0x4002);

            VOPlayerPlayVOPatch.Prefix(out var stateB);
            beginAttemptMethod.Invoke(null, [player, false, onEnter, handleB]);
            Assert.Equal(1, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // Stale SOUND_PLAYED(A) must not promote pending B or run a lookup with B's metadata.
            soundPlayedMethod.Invoke(null, [player, staleHandleA, IntPtr.Zero]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);
            Assert.Equal(1, VoiceLineVoObserverBridge.PendingContext.AttemptId);
            Assert.Equal(0, resolveCount);

            // Matching SOUND_PLAYED(B) promotes pending B and runs the lookup.
            soundPlayedMethod.Invoke(null, [player, handleB, IntPtr.Zero]);
            Assert.Equal(1, VoiceLineVoObserverBridge.ActiveContext.AttemptId);
            Assert.Equal(1, resolveCount);

            VOPlayerPlayVOPatch.Finalizer(stateB);
            VoiceLineVoObserverBridge.Reset();

            // A pending PlayTutorialVO attempt must not be claimed by a stale PlayVO SOUND_PLAYED.
            var tutorialPending = (VoiceLineVoObserverBridge.VoiceAttemptContext)
                Activator.CreateInstance(
                    typeof(VoiceLineVoObserverBridge.VoiceAttemptContext),
                    55,
                    player,
                    "PlayTutorialVO",
                    "Hero",
                    "Tutorial",
                    null,
                    null,
                    0f,
                    0L,
                    IntPtr.Zero
                )!;
            VoiceLineVoObserverBridge.BeginVoiceAttempt(tutorialPending);
            soundPlayedMethod.Invoke(null, [player, staleHandleA, IntPtr.Zero]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);
            Assert.Equal(1, resolveCount);
        }
        finally
        {
            VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
            VoiceLineVoObserverBridge.Reset();
        }
    }

    [Fact]
    public void Early_stop_before_debug_print_prevents_resurrection_in_active_context()
    {
        VoiceLineVoObserverBridge.Reset();
        try
        {
            var runtime = Assembly.Load("TheBazaarRuntime");
            var voPlayerType = runtime.GetType("VOPlayer", throwOnError: true)!;
            var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
            var onEnter = Enum.ToObject(audioHookType, 0);
            var player = RuntimeHelpers.GetUninitializedObject(voPlayerType);
            var installMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "Install",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var beginAttemptMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "BeginPlayVoAttempt",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var soundPlayedMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "OnVoSoundPlayed",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var stopMethod = typeof(VoiceLineVoObserverBridge).GetMethod(
                "OnVoPlaybackStopped",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;
            var debugPrintField = voPlayerType.GetField(
                "VODebugPrint",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!;

            installMethod.Invoke(null, [player]);
            var resolveCount = 0;
            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ =>
                    {
                        resolveCount++;
                        return VoiceSubtitleLookupResult.Empty;
                    },
                    () => true,
                    _ => { }
                )
            );
            var debugPrint = Assert.IsType<Action<string>>(debugPrintField.GetValue(player));

            using var capture = new LogCapture();

            // Sequence 1: Begin(B) -> SOUND_PLAYED(B) -> STOPPED(B) -> VODebugPrint -> Finalizer.
            var handleB = new IntPtr(0x5001);
            VOPlayerPlayVOPatch.Prefix(out var stateB);
            beginAttemptMethod.Invoke(null, [player, true, onEnter, handleB]);
            soundPlayedMethod.Invoke(null, [player, handleB, IntPtr.Zero]);
            Assert.Equal(1, VoiceLineVoObserverBridge.ActiveContext.AttemptId);
            Assert.Equal(1, resolveCount);

            stopMethod.Invoke(null, [player, handleB]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // Late VODebugPrint after STOPPED must not resurrect B as active or log missing context.
            debugPrint("event:/VO/Hero/EarlyStop1");
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // Late SOUND_PLAYED after STOPPED must not resurrect B either.
            soundPlayedMethod.Invoke(null, [player, handleB, IntPtr.Zero]);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);
            Assert.Equal(1, resolveCount);

            VOPlayerPlayVOPatch.Finalizer(stateB);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);

            // Sequence 2: Begin(C) -> STOPPED(C) -> VODebugPrint -> Finalizer (no SOUND_PLAYED).
            var handleC = new IntPtr(0x5002);
            VOPlayerPlayVOPatch.Prefix(out var stateC);
            beginAttemptMethod.Invoke(null, [player, false, onEnter, handleC]);
            stopMethod.Invoke(null, [player, handleC]);
            debugPrint("event:/VO/Merchant/EarlyStop2");
            VOPlayerPlayVOPatch.Finalizer(stateC);

            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            Assert.False(VoiceLineVoObserverBridge.ActiveContext.IsKnown);
            Assert.DoesNotContain(
                capture.Events("voice_subtitles.observer.degraded"),
                entry => entry.Data?.ToString()?.Contains("attempt_context_unavailable") == true
            );
        }
        finally
        {
            VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
            VoiceLineVoObserverBridge.Reset();
        }
    }

    private sealed class StagingVoPlayerShape
    {
        internal void PlayVO(
            bool isHero,
            int audioHookType,
            params (string parameterName, string parameterValue)[] parameters
        ) => PlayVOInternal(isHero, audioHookType, parameters, isDeferredRetry: false);

        private void PlayVOInternal(
            bool isHero,
            int audioHookType,
            (string parameterName, string parameterValue)[] parameters,
            bool isDeferredRetry
        ) { }
    }

    private sealed class OnlineVoPlayerShape
    {
        internal void PlayVO(
            bool isHero,
            int audioHookType,
            params (string parameterName, string parameterValue)[] parameters
        ) { }
    }

    private sealed class LogCapture : IDisposable
    {
        private readonly ManualLogSource _source = new("VOPlayerPlayVOPatchTests");
        private readonly List<LogEventArgs> _events = [];

        internal LogCapture()
        {
            _source.LogEvent += OnLogEvent;
            typeof(BppLog)
                .GetMethod(
                    "Install",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                )!
                .Invoke(null, [new BepInExLogSink(_source)]);
        }

        internal IReadOnlyList<LogEventArgs> Events(string eventId) =>
            _events
                .Where(entry =>
                    entry.Data?.ToString()?.Contains("event=" + eventId, StringComparison.Ordinal)
                    == true
                )
                .ToArray();

        public void Dispose()
        {
            BppLog.Flush();
            _source.LogEvent -= OnLogEvent;
            _source.Dispose();
        }

        private void OnLogEvent(object? sender, LogEventArgs args) => _events.Add(args);
    }
}
