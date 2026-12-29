using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.History;

internal sealed class TouchHistoryBadges : IDisposable
{
    private readonly List<UnityEngine.Object> _owned = new();
    private Sprite[] _runStates = [];

    private TouchHistoryBadges() { }

    public Sprite? Win { get; private set; }

    public Sprite? Loss { get; private set; }

    public Sprite? RunState(int index) =>
        index >= 0 && index < _runStates.Length ? _runStates[index] : null;

    public static TouchHistoryBadges? TryLoad()
    {
        var badges = new TouchHistoryBadges();
        try
        {
            var results = badges.LoadAtlas("battle-result-badges.png", 2);
            badges.Win = results[0];
            badges.Loss = results[1];
            badges._runStates = badges.LoadAtlas("run-state-badges.png", 3);
            return badges;
        }
        catch (Exception exception)
        {
            badges.Dispose();
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Touch,
                    "touch.history.badges_failed",
                    storm: ["reason_code"]
                ),
                exception,
                ("reason_code", exception.GetType().Name)
            );
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var owned in _owned)
        {
            if (owned != null)
                UnityEngine.Object.Destroy(owned);
        }
        _owned.Clear();
        _runStates = [];
        Win = Loss = null;
    }

    private Sprite[] LoadAtlas(string name, int count) =>
        TouchEmbeddedArtwork.LoadAtlas(_owned, "HistoryPanel." + name, count);
}
