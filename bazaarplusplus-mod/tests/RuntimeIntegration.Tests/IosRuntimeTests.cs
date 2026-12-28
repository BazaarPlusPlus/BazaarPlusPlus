using System.Reflection;
using System.Runtime.Loader;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class IosRuntimeTests
{
    [Fact]
    public void Ios_disables_only_log_and_warning_stack_traces()
    {
        var calls = new Dictionary<UnityEngine.LogType, UnityEngine.StackTraceLogType>();
        IosEntry.ConfigureStackTraces(calls.Add);
        Assert.Equal(2, calls.Count);
        Assert.Equal(UnityEngine.StackTraceLogType.None, calls[UnityEngine.LogType.Log]);
        Assert.Equal(UnityEngine.StackTraceLogType.None, calls[UnityEngine.LogType.Warning]);
    }

    [Fact]
    public void Bundled_MonoMod_initializes_before_correcting_only_unknown_device_architectures()
    {
        var path = typeof(IosRuntimeTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "BppIosMonoMod")
            .Value!;
        var context = new AssemblyLoadContext("ios-monomod", isCollectible: true);
        try
        {
            context.Resolving += (loader, name) =>
            {
                var dependency = Path.Combine(Path.GetDirectoryName(path)!, name.Name + ".dll");
                return File.Exists(dependency) ? loader.LoadFromAssemblyPath(dependency) : null;
            };
            var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(path));
            var detection = assembly.GetType("MonoMod.Utils.PlatformDetection", true)!;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var arch = detection.GetField("arch", flags)!;
            var os = detection.GetField("os", flags)!;
            InterpreterMethodPatcher.EnsureMonoModPlatformDetected(assembly);
            Assert.Equal(1, detection.GetField("platInitState", flags)!.GetValue(null));

            arch.SetValue(null, Enum.Parse(arch.FieldType, "Unknown"));
            os.SetValue(null, Enum.Parse(os.FieldType, "IOS"));
            InterpreterMethodPatcher.EnsureMonoModPlatformDetected(assembly);
            Assert.Equal("Arm64", arch.GetValue(null)!.ToString());
            Assert.Equal("OSX", os.GetValue(null)!.ToString());

            arch.SetValue(null, Enum.Parse(arch.FieldType, "x86"));
            os.SetValue(null, Enum.Parse(os.FieldType, "Linux"));
            InterpreterMethodPatcher.EnsureMonoModPlatformDetected(assembly);
            Assert.Equal("x86", arch.GetValue(null)!.ToString());
            Assert.Equal("Linux", os.GetValue(null)!.ToString());
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void Patch_warning_keeps_the_first_type_and_exception_and_continues_after_failure()
    {
        var sink = new WarningSink();
        BppLog.Install(sink);
        DesktopHostRuntime.ApplyPatchClasses(
            [typeof(string), typeof(int), typeof(bool)],
            type =>
            {
                if (type == typeof(string))
                    throw new NotImplementedException("device architecture");
                if (type == typeof(bool))
                    throw new InvalidOperationException("later failure");
            }
        );
        BppLog.Flush();
        var warning = Assert.Single(sink.Warnings);
        Assert.Contains("event=plugin.patches.degraded", warning);
        Assert.Contains("failed_patch_count=2", warning);
        Assert.Contains("first_failed_patch=System.String", warning);
        Assert.Contains("NotImplementedException", warning);
        Assert.Contains("device architecture", warning);
        Assert.DoesNotContain("later failure", warning);
    }

    [Fact]
    public void Login_and_division_changes_refresh_standing_without_peak_or_hero_rankings()
    {
        var progress = new Progress { Division = 3 };
        var standing = new { Rank = "Gold", Progress = progress };
        var login = new BppClientCacheBridge.RankingCache(null, null, standing);
        Assert.True(login.ChangedFrom(default));
        Assert.False(
            new BppClientCacheBridge.RankingCache(null, null, standing).ChangedFrom(login)
        );
        progress.Division = 2;
        var promoted = new BppClientCacheBridge.RankingCache(null, null, standing);
        Assert.True(promoted.ChangedFrom(login));
        Assert.True(
            new BppClientCacheBridge.RankingCache(
                null,
                null,
                new { Rank = "Diamond", Progress = progress }
            ).ChangedFrom(promoted)
        );
        Assert.True(
            new BppClientCacheBridge.RankingCache(null, new object(), standing).ChangedFrom(
                promoted
            )
        );
    }

    [Fact]
    public void Rank_selection_tracks_random_and_run_transitions_even_with_the_same_hero()
    {
        var selection = new MainMenuRankPlaqueController.HeroSelection();
        Assert.True(selection.Changed(EHero.Common, false, false));
        Assert.False(selection.Changed(EHero.Common, false, false));
        Assert.True(selection.Changed(EHero.Common, true, false));
        Assert.True(selection.Changed(EHero.Common, false, false));
        Assert.True(selection.Changed(EHero.Common, false, true));
        Assert.True(selection.Changed(EHero.Hero8, false, true));
        Assert.False(selection.Changed(EHero.Hero8, false, true));
    }

    [Fact]
    public void Plaque_taps_toggle_only_an_available_unobstructed_roster()
    {
        var open = MainMenuRankPlaqueController.OpenAfterTap(false, false, 2);
        Assert.True(open);
        Assert.False(MainMenuRankPlaqueController.OpenAfterTap(open, false, 2));
        Assert.False(MainMenuRankPlaqueController.OpenAfterTap(false, true, 2));
        Assert.False(MainMenuRankPlaqueController.OpenAfterTap(false, false, 0));
    }

    [Fact]
    public void Collection_warmup_yields_during_combat_and_slow_frames_but_progresses_at_30fps()
    {
        Assert.True(CollectionTouchLifecycle.CanWarm(false, 1f / 30));
        Assert.False(CollectionTouchLifecycle.CanWarm(true, 1f / 60));
        Assert.False(CollectionTouchLifecycle.CanWarm(false, 1f / 20));
        Assert.False(CollectionTouchLifecycle.CanWarm(false, 1f / 30, isIos: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_touch_waits_for_subtitles_to_be_enabled_and_warms_once(bool mobile)
    {
        var platform = typeof(TouchPlatform).GetField(
            "_isMobile",
            BindingFlags.NonPublic | BindingFlags.Static
        )!;
        var previous = platform.GetValue(null);
        var catalog = new VoiceCatalog();
        var module = new VoiceSubtitlesModule(catalog);
        try
        {
            platform.SetValue(null, mobile);
            module.Start();
            if (mobile)
            {
                module.WarmOnTouch(false);
                Assert.Equal(0, catalog.Count);
                module.WarmOnTouch(true);
                module.WarmOnTouch(false);
                module.WarmOnTouch(true);
            }
            await catalog.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, catalog.Count);
        }
        finally
        {
            platform.SetValue(null, previous);
            module.Stop();
        }
    }

    private sealed class Progress
    {
        public int Division { get; set; }
    }

    private sealed class WarningSink : IBppLogSink
    {
        public List<string> Warnings { get; } = [];

        public void Write(BppLogSeverity severity, string message)
        {
            if (severity == BppLogSeverity.Warning)
                Warnings.Add(message);
        }
    }

    private sealed class VoiceCatalog : IRemoteEmbeddedCatalog<VoiceLine[]>
    {
        public int Count;
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask WarmAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            Started.TrySetResult();
            return default;
        }

        public bool TryGet(out CatalogSnapshot<VoiceLine[]> snapshot) =>
            throw new NotSupportedException();

        public ValueTask<CatalogRefreshResult<VoiceLine[]>> RefreshAsync(
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public void Dispose() { }
    }
}
