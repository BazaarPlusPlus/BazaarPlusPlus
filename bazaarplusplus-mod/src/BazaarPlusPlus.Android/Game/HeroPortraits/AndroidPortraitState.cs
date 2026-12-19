using System.Diagnostics.CodeAnalysis;

namespace BazaarPlusPlus.Android.Game.HeroPortraits;

// Wrappers can change between callbacks. Keep the live value for each native ID and
// check it again on lookup, even before the next discovery sweep.
internal sealed class PortraitIndex<T>(Func<T, bool> live)
{
    private readonly Dictionary<int, T> _entries = new();

    internal Dictionary<int, T>.ValueCollection Values => _entries.Values;

    internal void Set(int id, T value) => _entries[id] = value;

    internal bool TryGet(int id, [MaybeNullWhen(false)] out T value)
    {
        if (_entries.TryGetValue(id, out value))
        {
            if (live(value))
                return true;
            _entries.Remove(id);
        }
        value = default;
        return false;
    }

    internal void Prune()
    {
        List<int>? dead = null;
        foreach (var pair in _entries)
            if (!live(pair.Value))
                (dead ??= new List<int>()).Add(pair.Key);
        if (dead == null)
            return;
        foreach (var key in dead)
            _entries.Remove(key);
    }

    internal void Clear() => _entries.Clear();
}

internal sealed class PortraitPlaybackPolicy(Func<bool> motionEnabled, Action suppressed)
{
    private float _nextCheck;
    private bool _enabled;
    private bool _reported;

    internal bool Allows(bool enabled, float now)
    {
        if (!enabled)
        {
            _enabled = false;
            _nextCheck = 0;
        }
        else if (now >= _nextCheck)
        {
            _nextCheck = now + 0.25f;
            _enabled = motionEnabled();
            if (!_enabled && !_reported)
            {
                _reported = true;
                suppressed();
            }
        }
        return _enabled;
    }
}
