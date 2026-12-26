namespace BazaarPlusPlus.Game.LegendaryPosition;

public sealed class RankSubscriptionRetry
{
    private float _nextAttempt;

    public void Reset() => _nextAttempt = 0;

    public bool TryStart(float now)
    {
        if (now < _nextAttempt)
            return false;
        _nextAttempt = now + 1f;
        return true;
    }
}
