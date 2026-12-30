#nullable enable
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.CombatReplay;
using Il2Cpp;
using Il2CppAssets.Scripts.Audio;
using Il2CppFMOD.Studio;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.CombatReplay;

internal sealed class AndroidReplayMusic : IReplayMusicPlayer
{
    internal static readonly ReplayMusicSession Session = new(new AndroidReplayMusic());
    private static SoundManager? Manager => Services.TryGet<SoundManager>(out var manager);

    public ReplayMusicTrack Playing
    {
        get
        {
            if (AndroidLobbyScene.IsActive() || !SceneLoader.IsSceneLoaded(SceneID.GameScene))
                return ReplayMusicTrack.Silent;
            var player = Manager?.MusicPlayer;
            if (
                player == null
                || !player.MusicEvent.isValid()
                || player.MusicEvent.getPlaybackState(out var state) != Il2CppFMOD.RESULT.OK
                || state is PLAYBACK_STATE.STOPPED or PLAYBACK_STATE.STOPPING
            )
                return ReplayMusicTrack.Silent;
            return player.IsCombatMusic() ? ReplayMusicTrack.Combat : ReplayMusicTrack.Soundtrack;
        }
    }

    public void StartSoundtrack()
    {
        var manager = Manager;
        if (manager?.MusicPlayer == null)
            return;
        if (
            manager.PlayingSoundTrackSO?.MusicTracks is { Length: > 0 } tracks
            && tracks[0] is { } first
            && manager.IsBankLoaded(first.BankName, false)
            && manager.IsBankLoaded(first.BankAssetName, false)
        )
            manager.PlayTrack(0);
    }

    public void PauseSoundtrack() => Manager?.PauseSoundtrackMusic();

    public void ResumeSoundtrack()
    {
        if (AndroidLobbyScene.IsActive() || !SceneLoader.IsSceneLoaded(SceneID.GameScene))
            return;
        if (Manager is { } manager && manager.PlayingSoundTrackSO?.MusicTracks is { Length: > 0 })
            manager.UnpauseSoundtrackMusic();
    }

    public void StartCombat(bool pvp)
    {
        // The opponent can be gone by the time bank loading or a replay restart finishes.
        if (pvp && Data.SimPvpOpponent?.PlayerLoadout == null)
            return;
        Manager?.StartCombatMusic(pvp);
    }

    public void Stop() => Manager?.MusicPlayer?.Stop(true);

    internal static async Task BeginCombatAsync(string? kind, IReplayPlaybackOutcomeSink outcome)
    {
        try
        {
            var manager = Manager;
            var collection = Services.Get<CollectionManager>();
            if (manager?.MusicPlayer == null || collection == null)
                return;
            var pvp = kind != "Combat" && Data.SimPvpOpponent?.PlayerLoadout != null;
            manager.PauseBusses(false);
#pragma warning disable CS0618
            var board = await Il2CppTasks.AwaitAsync(
                pvp
                    ? collection.GetEquippedBoard(Data.SimPvpOpponent!.PlayerLoadout)
                    : collection.GetEquippedBoard(),
                "Replay combat board"
            );
#pragma warning restore CS0618
            if (board != null)
            {
                if (
                    board.pvpCombatMusic.IsNull
                    || !await EnsureBankAsync(
                        manager,
                        FModBank.EBankType.SFX,
                        board.boardBank,
                        board.boardAssetBank,
                        releaseOnExit: pvp
                    )
                )
                    return;
            }
            else
            {
                var track = manager.PlayingSoundTrackSO?.PVEMusicTrack;
                if (track == null || track.EventReference.IsNull)
                    return;
                var metadata = track.BankName;
                var assets = track.BankAssetName;
                AndroidSoundtrackWindowController.ProtectExternalMusicBankPair(metadata, assets);
                var protectedBySession = false;
                try
                {
                    if (
                        !await EnsureBankAsync(
                            manager,
                            FModBank.EBankType.Music,
                            metadata,
                            assets,
                            releaseOnExit: true,
                            timeout: Timeout.InfiniteTimeSpan
                        )
                    )
                        return;
                    Session.ReleaseOnExit(() =>
                        AndroidSoundtrackWindowController.ReleaseExternalMusicBankPair(
                            metadata,
                            assets
                        )
                    );
                    protectedBySession = true;
                }
                finally
                {
                    if (!protectedBySession)
                        AndroidSoundtrackWindowController.ReleaseExternalMusicBankPair(
                            metadata,
                            assets
                        );
                }
            }
            Session.BeginCombat(pvp);
        }
        catch (Exception ex)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.AudioWarmupFailed, ex);
        }
    }

    private static async Task<bool> EnsureBankAsync(
        SoundManager manager,
        FModBank.EBankType type,
        string metadata,
        string assets,
        bool releaseOnExit = false,
        TimeSpan? timeout = null
    )
    {
        if (string.IsNullOrEmpty(metadata) || string.IsNullOrEmpty(assets))
            return false;
        var hadMetadata = manager.IsBankLoaded(metadata, false);
        var hadAssets = manager.IsBankLoaded(assets, false);
        if (hadMetadata && hadAssets)
            return true;
        var loaded = await Il2CppTasks.AwaitAsync(
            manager.LoadBankAsync(type, metadata, assets),
            "Replay audio bank",
            timeout: timeout
        );
        // Native RunInterrupted owns the player board and playlist, never a new opponent bank.
        if (loaded && releaseOnExit && !hadMetadata && !hadAssets)
            Session.ReleaseOnExit(() =>
            {
                if (
                    type != FModBank.EBankType.Music
                    || !AndroidSoundtrackWindowController.IsBankProtectedOrActiveSoundtrack(
                        manager,
                        metadata,
                        assets
                    )
                )
                    manager.UnloadBank(metadata, assets);
            });
        return loaded;
    }

    internal static async Task StartRunAsync()
    {
        try
        {
            var manager = Manager;
            var board = BoardManager.Instance?.HeroBoardController?.AssociatedDataSO;
            if (manager == null || board == null)
                return;
            manager.PauseBusses(false);
            await EnsureBankAsync(
                manager,
                FModBank.EBankType.SFX,
                board.boardBank,
                board.boardAssetBank
            );
            if (
                manager.PlayingSoundTrackSO?.MusicTracks is { Length: > 0 } tracks
                && tracks[0] is { } first
            )
                await EnsureBankAsync(
                    manager,
                    FModBank.EBankType.Music,
                    first.BankName,
                    first.BankAssetName
                );
            else if (board.soundtrack != null)
                manager.LoadSoundtrack(board.soundtrack);
            Session.StartRun();
        }
        catch (Exception ex)
        {
            BazaarPlusPlus.Infrastructure.BppLog.WarnEvent(
                new BazaarPlusPlus.Infrastructure.Logging.BppLogEvent(
                    BazaarPlusPlus.Infrastructure.Logging.BppLogFeatureScope.CombatReplay,
                    "combat_replay.audio.warmup_failed"
                ),
                ex
            );
        }
    }
}
