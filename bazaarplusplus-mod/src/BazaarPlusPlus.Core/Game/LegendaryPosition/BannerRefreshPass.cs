#nullable enable
namespace BazaarPlusPlus.Game.LegendaryPosition;

// Unity calls the name/rank Harmony patches synchronously inside a refresh.
// Share only instance IDs with those callbacks, never the scene wrappers.
public sealed class BannerRefreshPass : IDisposable
{
    [ThreadStatic]
    private static BannerRefreshPass? _current;
    private readonly BannerRefreshPass? _previous = _current;
    private HashSet<int>? _opponents;

    public BannerRefreshPass() => _current = this;

    public static bool IsOpponent(int id, Func<HashSet<int>> collect)
    {
        var pass = _current;
        var ids = pass == null ? collect() : pass._opponents ??= collect();
        return ids.Contains(id);
    }

    public void Dispose() => _current = _previous;
}
