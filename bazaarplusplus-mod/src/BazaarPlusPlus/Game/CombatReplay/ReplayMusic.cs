#nullable enable
using Assets.Scripts.Audio;
using BazaarPlusPlus.Game.CombatReplay.Warmup;
using FMOD.Studio;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.Game.CombatReplay;

internal sealed class ReplayMusic : IReplayMusicPlayer
{
    internal static readonly ReplayMusicSession Session = new(new ReplayMusic());
    private static SoundManager? Manager => Services.TryGet<SoundManager>(out var manager);

    public ReplayMusicTrack Playing
    {
        get
        {
            if (SceneLoader.ActiveScene != SceneID.GameScene)
                return ReplayMusicTrack.Silent;
            var player = Manager?.MusicPlayer;
            if (
                player == null
                || !player.MusicEvent.isValid()
                || player.MusicEvent.getPlaybackState(out var state) != FMOD.RESULT.OK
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
        if (SceneLoader.ActiveScene != SceneID.GameScene)
            return;
        if (Manager is { } manager && manager.PlayingSoundTrackSO?.MusicTracks is { Length: > 0 })
            manager.UnpauseSoundtrackMusic();
    }

    public void StartCombat(bool pvp) =>
        StartIfReady(
            pvp,
            pvp && Data.SimPvpOpponent?.PlayerLoadout != null,
            static mode => Manager?.StartCombatMusic(mode)
        );

    internal static void StartIfReady(bool pvp, bool hasLoadout, Action<bool> start)
    {
        // The opponent can be gone by the time bank loading or a replay restart finishes.
        if (pvp && !hasLoadout)
            return;
        start(pvp);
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
            var board = pvp
                ? await SoundtrackWarmer.TryGetOpponentBoardAsync(collection, outcome)
                : await SoundtrackWarmer.TryGetPlayerBoardAsync(collection, outcome);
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
                if (
                    track == null
                    || track.EventReference.IsNull
                    || !await EnsureBankAsync(
                        manager,
                        FModBank.EBankType.Music,
                        track.BankName,
                        track.BankAssetName,
                        releaseOnExit: true
                    )
                )
                    return;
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
        bool releaseOnExit = false
    )
    {
        if (string.IsNullOrEmpty(metadata) || string.IsNullOrEmpty(assets))
            return false;
        var hadMetadata = manager.IsBankLoaded(metadata, false);
        var hadAssets = manager.IsBankLoaded(assets, false);
        if (hadMetadata && hadAssets)
            return true;
        var loaded = await manager.LoadBankAsync(type, metadata, assets);
        // Native RunInterrupted owns the player board and playlist, never a new opponent bank.
        if (loaded && releaseOnExit && !hadMetadata && !hadAssets)
            Session.ReleaseOnExit(() => manager.UnloadBank(metadata, assets));
        return loaded;
    }
}
