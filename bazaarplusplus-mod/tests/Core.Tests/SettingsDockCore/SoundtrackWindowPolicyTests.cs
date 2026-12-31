using BazaarPlusPlus.Core.Audio;
using Xunit;
using static BazaarPlusPlus.Core.Audio.SoundtrackWindowPolicy;

namespace SettingsDockCore.Tests;

public sealed class SoundtrackWindowPolicyTests
{
    [Fact]
    public void Ios_fmod_bank_policy_protects_core_banks_and_maintains_two_track_sliding_window()
    {
        // 1. Built-in & manager-configured core/master/common/menu/SFX/UI banks are always protected
        Assert.True(FmodBankPolicy.IsProtectedBank(null));
        Assert.True(FmodBankPolicy.IsProtectedBank(""));
        Assert.True(FmodBankPolicy.IsProtectedBank("   "));
        Assert.True(FmodBankPolicy.IsProtectedBank("Master"));
        Assert.True(FmodBankPolicy.IsProtectedBank("Master.strings"));
        Assert.True(FmodBankPolicy.IsProtectedBank("Master.assets"));
        Assert.True(FmodBankPolicy.IsProtectedBank("Common"));
        Assert.True(FmodBankPolicy.IsProtectedBank("Common.assets"));
        Assert.True(FmodBankPolicy.IsProtectedBank("Menu"));
        Assert.True(FmodBankPolicy.IsProtectedBank("Menu.assets"));
        Assert.True(FmodBankPolicy.IsProtectedBank("SFX"));
        Assert.True(FmodBankPolicy.IsProtectedBank("UI"));
        Assert.True(
            FmodBankPolicy.IsProtectedBank("CustomCoreBank", ["CustomCoreBank", "OtherCore"])
        );
        Assert.False(FmodBankPolicy.IsProtectedBank("Music_Vanessa_01_AtTheHelm"));
        Assert.False(FmodBankPolicy.IsProtectedBank("Music_Vanessa_01_AtTheHelm.assets"));

        // 2. Multi-track album sliding window: Track 0 -> Track 1 -> wrap-around Track 3 -> Track 0
        BankPair[] album =
        [
            new("Music_Van_01", "Music_Van_01.assets"),
            new("Music_Van_02", "Music_Van_02.assets"),
            new("Music_Van_03", "Music_Van_03.assets"),
            new("Music_Van_04", "Music_Van_04.assets"),
        ];

        LoadedBankSnapshot[] coreAndNonMusic =
        [
            new("Master.strings", BankCategory.Master),
            new("Master", BankCategory.Master),
            new("Master.assets", BankCategory.Master),
            new("Common", BankCategory.Sfx),
            new("Common.assets", BankCategory.Sfx),
            new("BoardIce", BankCategory.Sfx),
            new("BoardIce.assets", BankCategory.Sfx),
            new("VO_Heroes_Vanessa.assets", BankCategory.Vo),
        ];

        // On Track 0 with only Track 0 loaded: keep {0, 1}, unload nothing, preload Track 1
        LoadedBankSnapshot[] plan0Loaded =
        [
            .. coreAndNonMusic,
            new("Music_Van_01", BankCategory.Music),
            new("Music_Van_01.assets", BankCategory.Music),
        ];
        var plan0 = PlanMusicWindow(album, 0, plan0Loaded);
        Assert.Equal(1, plan0.NextTrackIndex);
        Assert.Empty(plan0.InactiveTrackPairsToUnload);
        Assert.Empty(plan0.OrphanedMusicBanksToUnload);
        Assert.Equal(album[1], BuildPreloadCandidateOrder(album, 0, plan0Loaded)[0].Pair);

        // Transition to Track 1 (Tracks 0 & 1 loaded + an orphan from a previous board):
        // keeps {1, 2}, unloads Track 0 pair + old board orphan, preloads Track 2, preserves all core/SFX/VO
        LoadedBankSnapshot[] plan1Loaded =
        [
            .. coreAndNonMusic,
            new("Music_Van_01", BankCategory.Music),
            new("Music_Van_01.assets", BankCategory.Music),
            new("Music_Van_02", BankCategory.Music),
            new("Music_Van_02.assets", BankCategory.Music),
            new("Music_OldBoard_01.assets", BankCategory.Music),
        ];
        var plan1 = PlanMusicWindow(album, 1, plan1Loaded);
        Assert.Equal(2, plan1.NextTrackIndex);
        Assert.Equal([album[0]], plan1.InactiveTrackPairsToUnload);
        Assert.Equal(["Music_OldBoard_01.assets"], plan1.OrphanedMusicBanksToUnload);
        Assert.Equal(album[2], BuildPreloadCandidateOrder(album, 1, plan1Loaded)[0].Pair);

        // Wrap-around on last track (Track 3): next track is Track 0, Track 2 is unloaded
        LoadedBankSnapshot[] planWrapLoaded =
        [
            .. coreAndNonMusic,
            new("Music_Van_03", BankCategory.Music),
            new("Music_Van_03.assets", BankCategory.Music),
            new("Music_Van_04", BankCategory.Music),
            new("Music_Van_04.assets", BankCategory.Music),
        ];
        var planWrap = PlanMusicWindow(album, 3, planWrapLoaded);
        Assert.Equal(0, planWrap.NextTrackIndex);
        Assert.Equal([album[2]], planWrap.InactiveTrackPairsToUnload);
        Assert.Equal(album[0], BuildPreloadCandidateOrder(album, 3, planWrapLoaded)[0].Pair);

        // 3. Single-track and two-track soundtracks never unload active or next track
        LoadedBankSnapshot[] singlePlanLoaded =
        [
            .. coreAndNonMusic,
            new("Music_Van_01", BankCategory.Music),
            new("Music_Van_01.assets", BankCategory.Music),
        ];
        var singlePlan = PlanMusicWindow([album[0]], 0, singlePlanLoaded);
        Assert.Null(singlePlan.NextTrackIndex);
        Assert.Empty(BuildPreloadCandidateOrder([album[0]], 0, singlePlanLoaded));
        Assert.Empty(singlePlan.InactiveTrackPairsToUnload);

        LoadedBankSnapshot[] twoTrackPlanLoaded =
        [
            .. coreAndNonMusic,
            new("Music_Van_01", BankCategory.Music),
            new("Music_Van_01.assets", BankCategory.Music),
            new("Music_Van_02", BankCategory.Music),
            new("Music_Van_02.assets", BankCategory.Music),
        ];
        var twoTrackPlan = PlanMusicWindow([album[0], album[1]], 1, twoTrackPlanLoaded);
        Assert.Equal(0, twoTrackPlan.NextTrackIndex);
        Assert.Empty(BuildPreloadCandidateOrder([album[0], album[1]], 1, twoTrackPlanLoaded));
        Assert.Empty(twoTrackPlan.InactiveTrackPairsToUnload);

        // 4. Edge cases:
        //    - Duplicate consecutive banks (real 1.0.13639 Music_Soundtrack_Ice_SO repeats Music_Ice_05_Desolation)
        //    - Synthetic trailing-whitespace bank name (defensive coverage for SoundManager's trailing-space warning path;
        //      shipped Mak asset-bank string is 36 bytes without trailing space)
        BankPair[] iceTracks =
        [
            new("Music_Ice_04_Auroras", "Music_Ice_04_Auroras.assets"),
            new("Music_Ice_05_Desolation", "Music_Ice_05_Desolation.assets"),
            new("Music_Ice_05_Desolation", "Music_Ice_05_Desolation.assets"),
            new("Music_Synthetic_Trailing", "Music_Synthetic_Trailing.assets "),
        ];
        LoadedBankSnapshot[] dupPlanLoaded =
        [
            new("Music_Ice_04_Auroras", BankCategory.Music),
            new("Music_Ice_04_Auroras.assets", BankCategory.Music),
            new("Music_Ice_05_Desolation", BankCategory.Music),
            new("Music_Ice_05_Desolation.assets", BankCategory.Music),
        ];
        var dupPlan = PlanMusicWindow(iceTracks, 1, dupPlanLoaded);
        Assert.Equal([iceTracks[0]], dupPlan.InactiveTrackPairsToUnload);
        Assert.Empty(BuildPreloadCandidateOrder(iceTracks, 1, dupPlanLoaded)); // track 2 shares loaded bank with track 1
        Assert.DoesNotContain("Music_Ice_05_Desolation", dupPlan.OrphanedMusicBanksToUnload);

        LoadedBankSnapshot[] trailingSpacePlanLoaded =
        [
            new("Music_Ice_05_Desolation", BankCategory.Music),
            new("Music_Ice_05_Desolation.assets", BankCategory.Music),
        ];
        var trailingSpacePlan = PlanMusicWindow(iceTracks, 2, trailingSpacePlanLoaded);
        Assert.Equal(3, trailingSpacePlan.NextTrackIndex);
        Assert.Equal(
            iceTracks[3],
            BuildPreloadCandidateOrder(iceTracks, 2, trailingSpacePlanLoaded)[0].Pair
        );

        // 5. Full music sweep (on UnloadSoundTrack / return to Main Menu) unloads ONLY non-protected Music banks
        var swept = SelectMusicBanksForFullSweep([
            .. coreAndNonMusic,
            new("Master", BankCategory.Music),
            new("Menu.assets", BankCategory.Music),
            new("Music_Van_01", BankCategory.Music),
            new("Music_Van_01.assets", BankCategory.Music),
            new("Music_Van_02.assets", BankCategory.Music),
        ]);
        Assert.Equal(["Music_Van_01", "Music_Van_01.assets", "Music_Van_02.assets"], swept);

        // 6. Null / empty / out-of-range inputs are safe and never throw
        var nullPlan = PlanMusicWindow(null, -1, null);
        Assert.Empty(nullPlan.InactiveTrackPairsToUnload);
        Assert.Empty(nullPlan.OrphanedMusicBanksToUnload);
        Assert.Null(nullPlan.NextTrackIndex);
        Assert.Empty(SelectMusicBanksForFullSweep(null));
    }

    [Fact]
    public void Window_sweep_excludes_pending_protected_and_fallback_banks_and_counts_each_half_once()
    {
        BankPair[] tracks =
        [
            new("active", "active.assets"),
            new("next", "next.assets"),
            new("fallback", "fallback.assets"),
            new("old", "old.assets"),
            new("old", "old.assets"),
        ];
        LoadedBankSnapshot[] banks =
        [
            new("active", BankCategory.Music),
            new("next.assets", BankCategory.Music),
            new("fallback", BankCategory.Music),
            new("fallback.assets", BankCategory.Music),
            new("old", BankCategory.Music),
            new("old.assets", BankCategory.Music),
            new("pending.assets", BankCategory.Music),
            new("protected", BankCategory.Music),
            new("orphan", BankCategory.Music),
        ];

        var plan = PlanMusicWindow(tracks, 0, banks, ["protected"], ["pending.assets"], tracks[2]);
        Assert.Equal([tracks[3]], plan.InactiveTrackPairsToUnload);
        Assert.Equal(["orphan"], plan.OrphanedMusicBanksToUnload);

        var invalid = PlanMusicWindow(tracks, -1, banks, ["protected"], ["pending.assets"]);
        Assert.Empty(invalid.InactiveTrackPairsToUnload);
        Assert.Equal(
            ["active", "next.assets", "fallback", "fallback.assets", "old", "old.assets", "orphan"],
            invalid.OrphanedMusicBanksToUnload
        );
    }

    [Fact]
    public async Task Ios_fmod_pending_music_pair_excludes_in_flight_from_sweeps_and_reconciles_halves_independently()
    {
        var ownership = new MusicBankOwnershipState();
        var loaded = new Dictionary<string, BankCategory>(StringComparer.Ordinal)
        {
            ["Master"] = BankCategory.Master,
            ["Common"] = BankCategory.Sfx,
            ["Music_Old_01"] = BankCategory.Music,
            ["Music_Old_01.assets"] = BankCategory.Music,
        };
        var pairB = new BankPair("Music_B_01", "Music_B_01.assets");

        List<LoadedBankSnapshot> Snapshot() =>
            loaded.Select(kvp => new LoadedBankSnapshot(kvp.Key, kvp.Value)).ToList();

        void Reconcile(BankPair pair)
        {
            var toUnload = SelectHalfBanksToUnloadOnReconcile(
                pair,
                Snapshot(),
                pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
            );
            foreach (var name in toUnload)
                loaded.Remove(name);
        }

        // Scenario A: Cancellation between B.assets registration and B metadata completion.
        var session1 = ownership.BeginSoundtrackSession();
        var assetRegistered = new TaskCompletionSource<bool>();
        var allowMetadataComplete = new TaskCompletionSource<bool>();
        var played = 0;

        var load1 = RunSoundtrackLoadAsync(
            ownership,
            session1,
            CancellationToken.None,
            new PlaylistAudio(pairB)
            {
                Playlist = () => Task.FromResult<string?>("Soundtrack_B"),
                Load = async pair =>
                {
                    loaded[pair.AssetBank] = BankCategory.Music;
                    assetRegistered.SetResult(true);
                    await allowMetadataComplete.Task;
                    loaded[pair.MetadataBank] = BankCategory.Music;
                    return true;
                },
                Reconcile = Reconcile,
                Play = () => played++,
            }
        );

        await assetRegistered.Task;

        // UnloadSoundTrack runs mid-flight: invalidates session and sweeps residual music banks.
        // B.assets MUST NOT be swept mid-flight while B is pending; Music_Old_01 IS swept.
        ownership.InvalidateSoundtrackSession();
        var sweptMidFlight = SelectMusicBanksForFullSweep(
            Snapshot(),
            pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
        );
        Assert.Equal(["Music_Old_01", "Music_Old_01.assets"], sweptMidFlight);
        foreach (var name in sweptMidFlight)
            loaded.Remove(name);
        Assert.True(loaded.ContainsKey(pairB.AssetBank));

        // Now B metadata finishes -> stale completion reconciles BOTH halves independently -> zero leak!
        allowMetadataComplete.SetResult(true);
        Assert.False(await load1);
        Assert.Equal(0, played);
        Assert.False(loaded.ContainsKey(pairB.MetadataBank));
        Assert.False(loaded.ContainsKey(pairB.AssetBank));
        Assert.True(loaded.ContainsKey("Master"));
        Assert.True(loaded.ContainsKey("Common"));

        // Verify single-half reconcile even if only metadata half is present in Banks (e.g. external partial state)
        loaded[pairB.MetadataBank] = BankCategory.Music;
        var singleHalf = SelectHalfBanksToUnloadOnReconcile(
            pairB,
            Snapshot(),
            activeKeepBanks: null,
            pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
        );
        Assert.Equal([pairB.MetadataBank], singleHalf);
        loaded.Remove(pairB.MetadataBank);

        // Scenario B: Immediate same-bank reload during an in-flight load.
        // Load 1 starts for pairB -> invalidated -> Load 2 starts for the SAME pairB while Load 1 is in-flight.
        var session2 = ownership.BeginSoundtrackSession();
        var load2Gate = new TaskCompletionSource<bool>();
        var load2Started = new TaskCompletionSource<bool>();
        var load3Gate = new TaskCompletionSource<bool>();

        var firstInFlight = RunSoundtrackLoadAsync(
            ownership,
            session2,
            CancellationToken.None,
            new PlaylistAudio(pairB)
            {
                Playlist = () => Task.FromResult<string?>("Soundtrack_B_Old"),
                Load = async pair =>
                {
                    loaded[pair.AssetBank] = BankCategory.Music;
                    load2Started.SetResult(true);
                    await load2Gate.Task;
                    loaded[pair.MetadataBank] = BankCategory.Music;
                    return true;
                },
                Reconcile = Reconcile,
                Play = () => played++,
            }
        );

        await load2Started.Task;

        // Replacement soundtrack immediately starts for the SAME pairB before firstInFlight finishes.
        var session3 = ownership.BeginSoundtrackSession();
        var replacementLoad = RunSoundtrackLoadAsync(
            ownership,
            session3,
            CancellationToken.None,
            new PlaylistAudio(pairB)
            {
                Playlist = () => Task.FromResult<string?>("Soundtrack_B_New"),
                Load = async pair =>
                {
                    await load3Gate.Task;
                    loaded[pair.AssetBank] = BankCategory.Music;
                    loaded[pair.MetadataBank] = BankCategory.Music;
                    return true;
                },
                Reconcile = Reconcile,
                Play = () => played++,
            }
        );

        // First load completes while replacementLoad still holds pending ref for pairB -> MUST NOT unload!
        load2Gate.SetResult(true);
        Assert.False(await firstInFlight);
        Assert.True(loaded.ContainsKey(pairB.MetadataBank));
        Assert.True(loaded.ContainsKey(pairB.AssetBank));

        // Replacement load finishes -> plays cleanly with both halves intact!
        load3Gate.SetResult(true);
        Assert.True(await replacementLoad);
        Assert.Equal(1, played);
        Assert.True(loaded.ContainsKey(pairB.MetadataBank));
        Assert.True(loaded.ContainsKey(pairB.AssetBank));
    }

    [Fact]
    public async Task Ios_tutorial_vo_coordinator_coalesces_overlapping_loads_and_preserves_reclaimed_pair()
    {
        var coordinator = new TutorialVoCoordinator(ex => Assert.Fail(ex.ToString()));
        var tutorialPair = new BankPair("Tutorial", "Tutorial.assets");
        var isLoaded = false;
        var loadStarts = 0;
        var unloads = 0;
        var loadGate = new TaskCompletionSource<bool>();

        // 1. Overlapping LoadTutorialVO calls (PreloadCoreTutorial + PreloadSecondaryTutorial):
        //    must coalesce to a single load and NEVER unload while still claimed.
        var first = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            async _ =>
            {
                loadStarts++;
                var ok = await loadGate.Task;
                isLoaded = ok;
                return ok;
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        var second = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            _ =>
            {
                loadStarts++;
                return Task.FromResult(true);
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );

        Assert.Equal(1, loadStarts);
        Assert.Same(first, second);

        // 2. Unload -> reclaim same pair while the in-flight load is still running:
        //    must NOT unload mid-flight and completion must keep the reclaimed pair loaded!
        coordinator.Unload(
            tutorialPair,
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(0, unloads);

        var third = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            _ =>
            {
                loadStarts++;
                return Task.FromResult(true);
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(1, loadStarts);
        Assert.Same(first, third);

        loadGate.SetResult(true);
        Assert.True(await first);
        Assert.True(await third);
        Assert.True(isLoaded);
        Assert.Equal(0, unloads);

        // 3. Unload after completion reconciles immediately; unload while in-flight without reclaim
        //    unloads upon completion.
        coordinator.Unload(
            tutorialPair,
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(1, unloads);
        Assert.False(isLoaded);

        var secondGate = new TaskCompletionSource<bool>();
        var cancelledLoad = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            async _ =>
            {
                var ok = await secondGate.Task;
                isLoaded = ok;
                return ok;
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        coordinator.Unload(
            tutorialPair,
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(1, unloads); // deferred until in-flight load settles

        secondGate.SetResult(true);
        Assert.False(await cancelledLoad);
        Assert.Equal(2, unloads);
        Assert.False(isLoaded);
    }

    [Fact]
    public async Task Ios_fmod_next_track_preload_falls_forward_bounded_to_one_playlist_traversal()
    {
        BankPair[] album =
        [
            new("Music_T0", "Music_T0.assets"),
            new("Music_T1", "Music_T1.assets"),
            new("Music_T2", "Music_T2.assets"),
            new("Music_T3", "Music_T3.assets"),
        ];
        LoadedBankSnapshot[] loaded =
        [
            new("Music_T0", BankCategory.Music),
            new("Music_T0.assets", BankCategory.Music),
        ];

        var candidates = BuildPreloadCandidateOrder(album, 0, loaded);
        Assert.Equal(3, candidates.Count);
        Assert.Equal([1, 2, 3], candidates.Select(c => c.TrackIndex).ToArray());

        // Track 1 fails -> falls forward to Track 2 -> succeeds and records preloaded pair
        var ownership = new MusicBankOwnershipState();
        var (session, windowGen) = ownership.BeginMusicWindow();
        var attempts = new List<string>();
        var reconciled = new List<string>();

        var chosen = await PreloadNextTrackWithFallbackAsync(
            ownership,
            session,
            windowGen,
            candidates,
            new PreloadAudio
            {
                Load = pair =>
                {
                    attempts.Add(pair.MetadataBank);
                    return Task.FromResult(pair.MetadataBank == "Music_T2");
                },
                Reconcile = pair => reconciled.Add(pair.MetadataBank),
            }
        );

        Assert.NotNull(chosen);
        Assert.Equal(2, chosen!.Value.TrackIndex);
        Assert.Equal(["Music_T1", "Music_T2"], attempts);
        Assert.Equal(["Music_T1"], reconciled);
        Assert.Equal(album[2], ownership.GetPreloadedTrackPair());

        // All candidates fail -> stops after exactly one bounded traversal (never infinite loops)
        var ownership2 = new MusicBankOwnershipState();
        var (session2, windowGen2) = ownership2.BeginMusicWindow();
        var allFailAttempts = new List<string>();
        var noneChosen = await PreloadNextTrackWithFallbackAsync(
            ownership2,
            session2,
            windowGen2,
            candidates,
            new PreloadAudio
            {
                Load = pair =>
                {
                    allFailAttempts.Add(pair.MetadataBank);
                    return Task.FromResult(false);
                },
            }
        );
        Assert.Null(noneChosen);
        Assert.Equal(["Music_T1", "Music_T2", "Music_T3"], allFailAttempts);
    }

    [Fact]
    public async Task Ios_sound_bank_loader_without_lease_never_unloads_another_active_loaders_bank()
    {
        var tracker = new SoundBankLoaderTracker(ex => Assert.Fail(ex.ToString()));
        var pair = new BankPair("PropSfx", "PropSfx.assets");
        var activeLoader = new object();
        var neverStartedLoader = new object();
        var unloaded = new List<BankPair>();

        await tracker.StartAsync(
            activeLoader,
            pair,
            _ => Task.FromResult(true),
            p => unloaded.Add(p)
        );

        // Loader destroyed between Awake and Start (no lease): must return immediately without unloading.
        tracker.Stop(neverStartedLoader, p => unloaded.Add(p));
        Assert.Empty(unloaded);

        // Destroying the active lease holder unloads the bank exactly once.
        tracker.Stop(activeLoader, p => unloaded.Add(p));
        Assert.Equal([pair], unloaded);
    }

    [Fact]
    public async Task Ios_menu_entry_during_pending_playlist_load_cancels_and_never_starts_gameplay_music()
    {
        var ownership = new MusicBankOwnershipState();
        var session = ownership.BeginSoundtrackSession();
        using var cts = new CancellationTokenSource();
        var playlistGate = new TaskCompletionSource<string?>();
        var playlistReleased = 0;
        var playlistActivated = 0;
        var initialBankLoads = 0;
        var tracksPlayed = 0;

        var pendingSoundtrack = RunSoundtrackLoadAsync(
            ownership,
            session,
            cts.Token,
            new PlaylistAudio(new BankPair("Music_T0", "Music_T0.assets"))
            {
                Playlist = () =>
                {
                    ownership.RegisterPlaylistHandle(session);
                    return playlistGate.Task;
                },
                Release = () => playlistReleased++,
                Activate = () => playlistActivated++,
                Load = _ =>
                {
                    initialBankLoads++;
                    return Task.FromResult(true);
                },
                Play = () => tracksPlayed++,
            }
        );

        // Player returns to Main Menu while Addressables.LoadAssetAsync<SoundtrackSO> is still pending:
        // StartMenuAudio invalidates session, cancels _soundtrackLoadCts, and claims/releases the handle once.
        ownership.InvalidateSoundtrackSession();
        cts.Cancel();
        if (ownership.TryClaimAnyPlaylistHandleRelease())
            playlistReleased++;

        // Addressables load later completes with a valid SoundtrackSO result:
        // stale continuation must NOT double-release or start gameplay music.
        playlistGate.SetResult("Soundtrack_Vanessa");

        Assert.False(await pendingSoundtrack);
        Assert.Equal(1, playlistReleased);
        Assert.Equal(0, playlistActivated);
        Assert.Equal(0, initialBankLoads);
        Assert.Equal(0, tracksPlayed);
    }

    [Fact]
    public async Task Ios_stale_playlist_continuation_never_double_releases_or_releases_replacement_same_handle()
    {
        // Models Addressables returning the same shared operation identity/version when the same
        // SoundtrackSO is reloaded immediately after UnloadSoundTrack().
        const string sharedOperationId = "op:Music_Soundtrack_Vanessa_SO:v1";
        var ownership = new MusicBankOwnershipState();
        string? managerPlaylistHandle = null;
        var totalAcquisitions = 0;
        var totalReleases = 0;
        var liveHandleRefCount = 0;

        void AcquireSharedHandle(int sessionId)
        {
            managerPlaylistHandle = sharedOperationId;
            totalAcquisitions++;
            liveHandleRefCount++;
            ownership.RegisterPlaylistHandle(sessionId);
        }

        void ManagerReleasePlaylistHandle()
        {
            if (managerPlaylistHandle == null)
                return;
            managerPlaylistHandle = null;
            totalReleases++;
            liveHandleRefCount--;
        }

        // Session 1 starts loading Vanessa playlist and blocks on Addressables task.
        var session1 = ownership.BeginSoundtrackSession();
        using var cts1 = new CancellationTokenSource();
        var session1Gate = new TaskCompletionSource<string?>();
        var session1Played = 0;

        var load1 = RunSoundtrackLoadAsync(
            ownership,
            session1,
            cts1.Token,
            new PlaylistAudio(new BankPair("Music_V0", "Music_V0.assets"))
            {
                Playlist = () =>
                {
                    AcquireSharedHandle(session1);
                    return session1Gate.Task;
                },
                Release = ManagerReleasePlaylistHandle,
                Play = () => session1Played++,
            }
        );

        Assert.Equal(1, totalAcquisitions);
        Assert.Equal(1, liveHandleRefCount);

        // UnloadSoundTrack() runs: releases Session 1's handle synchronously, then Postfix marks
        // the handle relinquished and invalidates Session 1.
        cts1.Cancel();
        ManagerReleasePlaylistHandle();
        ownership.MarkPlaylistHandleRelinquished();
        ownership.InvalidateSoundtrackSession();
        Assert.Equal(1, totalReleases);
        Assert.Equal(0, liveHandleRefCount);

        // Immediate reload of the SAME playlist (Session 2) acquires the SAME shared operation id!
        var session2 = ownership.BeginSoundtrackSession();
        using var cts2 = new CancellationTokenSource();
        var session2Gate = new TaskCompletionSource<string?>();
        var session2Played = 0;

        var load2 = RunSoundtrackLoadAsync(
            ownership,
            session2,
            cts2.Token,
            new PlaylistAudio(new BankPair("Music_V0", "Music_V0.assets"))
            {
                Playlist = () =>
                {
                    AcquireSharedHandle(session2);
                    return session2Gate.Task;
                },
                Release = ManagerReleasePlaylistHandle,
                Play = () => session2Played++,
            }
        );

        Assert.Equal(2, totalAcquisitions);
        Assert.Equal(1, liveHandleRefCount);
        Assert.Equal(sharedOperationId, managerPlaylistHandle);

        // Session 1's stale continuation now settles (cancelled/result):
        // even though managerPlaylistHandle still equals sharedOperationId, Session 1 MUST NOT
        // release Session 2's handle or double-release its own already-relinquished handle.
        session1Gate.SetCanceled();
        Assert.False(await load1);
        Assert.Equal(0, session1Played);
        Assert.Equal(1, totalReleases);
        Assert.Equal(1, liveHandleRefCount);
        Assert.Equal(sharedOperationId, managerPlaylistHandle);

        // Session 2 completes and plays normally.
        session2Gate.SetResult("Soundtrack_Vanessa");
        Assert.True(await load2);
        Assert.Equal(1, session2Played);
        Assert.Equal(1, liveHandleRefCount);

        // Final UnloadSoundTrack releases Session 2's handle once: exact 1:1 release per acquisition.
        ManagerReleasePlaylistHandle();
        ownership.MarkPlaylistHandleRelinquished();
        ownership.InvalidateSoundtrackSession();
        Assert.Equal(totalAcquisitions, totalReleases);
        Assert.Equal(0, liveHandleRefCount);
    }

    private sealed class PlaylistAudio(BankPair initialPair) : ISoundtrackPlaylistAdapter<string>
    {
        public required Func<Task<string?>> Playlist { get; init; }
        public Func<BankPair, Task<bool>> Load { get; init; } = _ => Task.FromResult(true);
        public Action<BankPair> Reconcile { get; init; } = _ => { };
        public Action Release { get; init; } = () => { };
        public Action Activate { get; init; } = () => { };
        public required Action Play { get; init; }

        public Task<string?> LoadPlaylistAsync(int session, CancellationToken cancellationToken) =>
            Playlist();

        public void ReleasePlaylistHandle() => Release();

        public BankPair? GetInitialTrackPair(string playlist) => initialPair;

        public void ActivatePlaylist(string playlist) => Activate();

        public Task<bool> LoadBankPairAsync(BankPair pair) => Load(pair);

        public void ReconcileMusicPair(BankPair pair) => Reconcile(pair);

        public void PlayInitialTrack(string playlist, BankPair pair, long elapsedMs) => Play();
    }

    private sealed class PreloadAudio : ISoundtrackPreloadAdapter
    {
        public required Func<BankPair, Task<bool>> Load { get; init; }
        public Action<BankPair> Reconcile { get; init; } = _ => { };

        public Task<bool> LoadBankPairAsync(BankPair pair) => Load(pair);

        public void ReconcileMusicPair(BankPair pair) => Reconcile(pair);

        public bool IsWindowStillValid() => true;

        public void OnPreloaded(PreloadCandidate candidate, long elapsedMs) { }

        public void LogException(Exception exception) => Assert.Fail(exception.ToString());
    }
}
