#nullable enable

using System.Reflection;
using System.Reflection.Emit;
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
    public void Loaded_VOPlayer_target_matches_channel_shape_and_binds_prefix_parameters()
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

        var parameters = target.GetParameters();
        Assert.True(parameters.Length >= 3);
        Assert.Equal("isHero", parameters[0].Name);
        Assert.Equal(typeof(bool), parameters[0].ParameterType);
        Assert.Equal("audioHookType", parameters[1].Name);
        Assert.Equal(audioHookType, parameters[1].ParameterType);
    }

    [Fact]
    public void Transpiler_rewrites_single_stopped_callback_mask_on_loaded_VOPlayer()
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
        Assert.NotNull(setCallback);

        using var capture = new LogCapture();
        var patched = VOPlayerPlayVOPatch.Transpiler(original).ToArray();

        Assert.Empty(capture.Events("voice_subtitles.callback_patch.degraded"));
        Assert.Equal(original.Count, patched.Length);

        var changed = 0;
        for (var i = 0; i < original.Count; i++)
        {
            Assert.Equal(original[i].labels, patched[i].labels);
            Assert.Equal(original[i].blocks, patched[i].blocks);

            if (
                i + 1 < original.Count
                && original[i + 1].Calls(setCallback!)
                && original[i].LoadsConstant(StoppedCallbackMask)
            )
            {
                Assert.Equal(OpCodes.Ldc_I4, patched[i].opcode);
                Assert.Equal(expectedMask, patched[i].operand);
                changed++;
            }
            else
            {
                Assert.Equal(original[i].opcode, patched[i].opcode);
                Assert.Equal(original[i].operand, patched[i].operand);
            }
        }

        Assert.Equal(1, changed);
    }

    [Fact]
    public void Transpiler_reports_degraded_when_stopped_callback_mask_is_missing()
    {
        using var capture = new LogCapture();

        var patched = VOPlayerPlayVOPatch.Transpiler([new CodeInstruction(OpCodes.Ret)]).ToArray();

        Assert.Single(patched);
        var degraded = Assert.Single(capture.Events("voice_subtitles.callback_patch.degraded"));
        Assert.Equal(LogLevel.Warning, degraded.Level);
        Assert.Contains("reason_code=patch_count_mismatch", degraded.Data?.ToString());
        Assert.Contains("actual_count=0", degraded.Data?.ToString());
    }

    [Fact]
    public void Patch_hooks_declare_consistent_harmony_attributes_and_state_contract()
    {
        var patchType = typeof(VOPlayerPlayVOPatch);
        var target = VOPlayerPlayVOPatch.TargetMethod();
        Assert.NotNull(target);
        Assert.NotNull(patchType.GetCustomAttribute<HarmonyPatch>());

        var targetMethodAttr = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyTargetMethod>() != null);
        Assert.Equal(nameof(VOPlayerPlayVOPatch.TargetMethod), targetMethodAttr.Name);

        var prefix = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyPrefix>() != null);
        var finalizer = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyFinalizer>() != null);
        var transpiler = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyTranspiler>() != null);
        Assert.Equal(nameof(VOPlayerPlayVOPatch.Transpiler), transpiler.Name);

        var targetParams = target!.GetParameters().ToDictionary(p => p.Name!, p => p.ParameterType);
        foreach (var param in prefix.GetParameters())
        {
            if (param.Name == "__instance")
            {
                Assert.Equal(target.DeclaringType, param.ParameterType);
            }
            else if (param.Name == "__state")
            {
                Assert.True(param.IsOut);
                Assert.Equal(typeof(int).MakeByRefType(), param.ParameterType);
            }
            else
            {
                Assert.True(targetParams.TryGetValue(param.Name!, out var targetParamType));
                Assert.Equal(targetParamType, param.ParameterType);
            }
        }

        var finalizerState = Assert.Single(finalizer.GetParameters());
        Assert.Equal("__state", finalizerState.Name);
        Assert.Equal(typeof(int), finalizerState.ParameterType);
    }

    [Fact]
    public void Pending_vo_bank_load_detection_tracks_inflight_and_completed_banks()
    {
        var cardAudio = new FakeCardAudio("VO_Merchant");
        var soundManager = new FakeSoundManager();
        var bankProp = typeof(FakeCardAudio).GetProperty(
            nameof(FakeCardAudio.VOBankName),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        var tryGetMethod = typeof(FakeSoundManager).GetMethod(
            nameof(FakeSoundManager.TryGetPendingVOBankLoad),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [typeof(string), typeof(Task<bool>).MakeByRefType()],
            modifiers: null
        );
        Assert.NotNull(bankProp);
        Assert.NotNull(tryGetMethod);

        Assert.False(
            VoiceLineVoObserverBridge.HasPendingVoBankLoad(soundManager, cardAudio, null, null)
        );
        Assert.False(
            VoiceLineVoObserverBridge.HasPendingVoBankLoad(
                soundManager,
                cardAudio,
                bankProp,
                tryGetMethod
            )
        );

        var tcs = new TaskCompletionSource<bool>();
        soundManager.Pending["VO_Merchant"] = tcs.Task;
        Assert.True(
            VoiceLineVoObserverBridge.HasPendingVoBankLoad(
                soundManager,
                cardAudio,
                bankProp,
                tryGetMethod
            )
        );

        soundManager.Pending.Remove("VO_Merchant");
        tcs.SetResult(true);
        Assert.False(
            VoiceLineVoObserverBridge.HasPendingVoBankLoad(
                soundManager,
                cardAudio,
                bankProp,
                tryGetMethod
            )
        );
    }

    [Fact]
    public void Attempt_lifecycle_clears_pending_state_without_leaking_or_clobbering_nested_attempts()
    {
        VoiceLineVoObserverBridge.Reset();
        try
        {
            var runtime = Assembly.Load("TheBazaarRuntime");
            var audioHookType = runtime.GetType("CardAudio+AudioHookType", throwOnError: true)!;
            var onEnter = Enum.ToObject(audioHookType, 0);
            var prefix = typeof(VOPlayerPlayVOPatch).GetMethod(
                "Prefix",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            )!;

            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ => VoiceSubtitleLookupResult.Empty,
                    () => false,
                    _ => { }
                )
            );
            object?[] disabledArgs = [null, true, onEnter, 0];
            prefix.Invoke(null, disabledArgs);
            var disabledState = Assert.IsType<int>(disabledArgs[3]);
            Assert.Equal(0, disabledState);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
            VOPlayerPlayVOPatch.Finalizer(disabledState);

            VoiceLineVoObserverBridge.Configure(
                new VoiceSubtitleObserverCallbacks(
                    _ => VoiceSubtitleLookupResult.Empty,
                    () => true,
                    _ => { }
                )
            );

            var first = CreateAttemptContext(attemptId: 101, "Merchant", "OnEnter");
            var second = CreateAttemptContext(attemptId: 102, "Hero", "OnBuy");

            VoiceLineVoObserverBridge.BeginVoiceAttempt(first);
            Assert.Equal(101, VoiceLineVoObserverBridge.PendingContext.AttemptId);

            // Clearing with an unmatched attempt ID must not clobber a newer pending attempt.
            VoiceLineVoObserverBridge.BeginVoiceAttempt(second);
            VoiceLineVoObserverBridge.ClearVoiceAttempt(
                101,
                VoiceObserverLogReasonCode.PlayVoCompleted
            );
            Assert.Equal(102, VoiceLineVoObserverBridge.PendingContext.AttemptId);

            VOPlayerPlayVOPatch.Finalizer(102);
            Assert.False(VoiceLineVoObserverBridge.PendingContext.IsKnown);
        }
        finally
        {
            VoiceLineVoObserverBridge.Configure(VoiceSubtitleObserverCallbacks.Empty);
            VoiceLineVoObserverBridge.Reset();
        }
    }

    private static VoiceLineVoObserverBridge.VoiceAttemptContext CreateAttemptContext(
        int attemptId,
        string sourceLabel,
        string hookName
    )
    {
        return (VoiceLineVoObserverBridge.VoiceAttemptContext)
            Activator.CreateInstance(
                typeof(VoiceLineVoObserverBridge.VoiceAttemptContext),
                attemptId,
                null,
                "PlayVO",
                sourceLabel,
                hookName,
                null,
                null,
                0f,
                0L
            )!;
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

    private sealed class FakeCardAudio(string voBankName)
    {
        internal string VOBankName { get; } = voBankName;
    }

    private sealed class FakeSoundManager
    {
        internal Dictionary<string, Task<bool>> Pending { get; } = new();

        internal bool TryGetPendingVOBankLoad(string metadataName, out Task<bool>? load) =>
            Pending.TryGetValue(metadataName, out load);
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
