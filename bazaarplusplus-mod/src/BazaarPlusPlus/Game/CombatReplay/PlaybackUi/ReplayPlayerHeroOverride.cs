#nullable enable
using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;

namespace BazaarPlusPlus.Game.CombatReplay.PlaybackUi;

internal sealed class ReplayPlayerHeroOverride
{
    private static ReplayPlayerHeroOverride? _active;
    private EHero? _originalRunHero;
    private Action? _restoreSelection;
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

        _originalRunHero = Data.Run?.Player?.Hero ?? EHero.Common;
        _active = this;
        ReplayHero = replayHero;
        _restoreSelection = OverrideSelection(
            typeof(Data),
            typeof(Data).Assembly.GetType("TheBazaar.ClientCache"),
            replayHero
        );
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
        if (ReplayHero is { } hero && Data.Run?.Player is { } player)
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
        _active = null;
        ReplayHero = null;
        var original = _originalRunHero;
        var refresh = _warmBoard;
        _originalRunHero = null;
        _warmBoard = false;
        var restore = _restoreSelection;
        _restoreSelection = null;
        try
        {
            restore?.Invoke();
        }
        finally
        {
            if (original is { } hero && Data.Run?.Player is { } player)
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
            var board = Singleton<BoardManager>.Instance;
            if (board == null)
                return;
            var refresh = typeof(BoardManager).GetMethod(
                "RefreshPlayerPortraitAsync",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [typeof(bool)],
                null
            );
            var loaded = typeof(BoardManager)
                .GetField(
                    "_loadedPlayerPortraitHero",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                )
                ?.GetValue(board);
            var forceRebuild = loaded is not EHero hero || hero != Data.Run.Player.Hero;
            if (refresh?.Invoke(board, [forceRebuild]) is Task task)
                await task;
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

    internal static Action? OverrideSelection(Type data, Type? clientCache, EHero replayHero)
    {
        const BindingFlags flags =
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var menu = data.GetField("MenuSelection", flags);
        // Modern RunConfig.SetSelectedHero broadcasts HeroChanged even while the lobby is live.
        return menu != null
            ? OverrideHero(menu.GetValue(null), true, replayHero)
            : OverrideHero(
                clientCache?.GetField("RunConfig", flags)?.GetValue(null),
                false,
                replayHero
            );
    }

    private static Action? OverrideHero(object? target, bool menu, EHero replayHero)
    {
        if (
            target?.GetType().GetProperty("Hero")?.GetValue(target) is not EHero original
            || original == replayHero
        )
            return null;

        var setter = menu
            ? target.GetType().GetMethod("SetHero", [typeof(EHero), typeof(bool)])
            : target.GetType().GetMethod("SetSelectedHero", [typeof(EHero)]);
        if (setter == null)
            return null;

        void Set(EHero hero) => setter.Invoke(target, menu ? [hero, false] : [hero]);
        Set(replayHero);
        return () =>
        {
            if (
                target.GetType().GetProperty("Hero")?.GetValue(target) is EHero current
                && ReplayIdentity.ShouldRestoreMenu<EHero>(current, replayHero)
            )
                Set(original);
        };
    }
}
