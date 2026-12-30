using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;

namespace BazaarPlusPlus.Android.CombatReplay.PlaybackUi;

internal sealed class AndroidReplayPlayerHeroOverride
{
    private static AndroidReplayPlayerHeroOverride? _active;
    private EHero? _originalRunHero;
    private EHero? _originalMenuHero;
    private bool _warmBoard;

    internal static EHero? Current => _active?.ReplayHero;
    internal EHero? ReplayHero { get; private set; }

    public void Apply(string? hero)
    {
        Restore();
        if (_active != null)
            throw new InvalidOperationException("Another replay owns the player hero.");
        if (!ReplayIdentity.TryParseHero(hero, EHero.Common, out var replayHero))
            return;

        _originalRunHero =
            Data.Run is { WasCollected: false } run && run.Player is { WasCollected: false } player
                ? player.Hero
                : EHero.Common;
        _active = this;
        ReplayHero = replayHero;
        if (Data.MenuSelection is { WasCollected: false } menu && menu.Hero != replayHero)
        {
            _originalMenuHero = menu.Hero;
            menu.SetHero(replayHero, false);
        }
    }

    // Reset replaces the player. Both saved replay startup and full-run rewinds
    // need the replay hero on the new player before the first frame is applied.
    public void ResetRunData()
    {
        Data.ResetRunData();
        ApplyRunHero();
    }

    internal bool ApplyRunHero()
    {
        if (
            ReplayHero is { } hero
            && Data.Run is { WasCollected: false } run
            && run.Player is { WasCollected: false } player
        )
        {
            player.Hero = hero;
            return true;
        }
        return false;
    }

    public Task RefreshWarmBoardAsync() =>
        ApplyRunHero() ? RefreshPlayerPortraitAsync() : Task.CompletedTask;

    public void MarkWarmBoard() => _warmBoard = ReplayHero.HasValue;

    public void Restore()
    {
        if (_active != this)
            return;
        var replayHero = ReplayHero;
        _active = null;
        ReplayHero = null;
        var original = _originalRunHero;
        var refresh = _warmBoard;
        _originalRunHero = null;
        _warmBoard = false;
        var menuHero = _originalMenuHero;
        _originalMenuHero = null;
        try
        {
            if (
                menuHero is { } saved
                && Data.MenuSelection is { WasCollected: false } menu
                && ReplayIdentity.ShouldRestoreMenu(menu.Hero, replayHero)
            )
                menu.SetHero(saved, false);
        }
        finally
        {
            if (
                original is { } hero
                && Data.Run is { WasCollected: false } run
                && run.Player is { WasCollected: false } player
            )
            {
                player.Hero = hero;
                if (refresh)
                    _ = RefreshPlayerPortraitAsync();
            }
        }
    }

    private static async Task RefreshPlayerPortraitAsync()
    {
        try
        {
            var board = BoardManager.Instance;
            if (board is { WasCollected: false } && board != null)
                await Il2CppTasks.AwaitAsync(
                    board.RefreshPlayerPortraitAsync(
                        AndroidGameIds.Unboxed(() => board._loadedPlayerPortraitHero)
                            != Data.Run.Player.Hero
                    ),
                    "BoardManager.RefreshPlayerPortraitAsync"
                );
        }
        catch (Exception ex)
        {
            BppLog.DebugEvent(
                new BppLogEvent(
                    BppLogFeatureScope.CombatReplay,
                    "combat_replay.playback.cleanup_observed"
                ),
                ex,
                () => [("stage", "player_portrait")]
            );
        }
    }
}
