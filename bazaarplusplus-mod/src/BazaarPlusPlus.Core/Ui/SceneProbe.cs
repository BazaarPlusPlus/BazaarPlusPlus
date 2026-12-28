namespace BazaarPlusPlus.Core.Ui;

/// <summary>
/// Paces a scene search that found nothing: the first try is immediate, then the delay doubles from
/// the initial value up to the maximum. A new scene searches at once.
/// </summary>
public sealed class SceneProbe(float initial, float maximum)
{
    private int? _scene;
    private float _next;
    private float _delay;

    public void Reset() => _scene = null;

    public bool TryStart(int scene, float now)
    {
        if (_scene != scene)
        {
            _scene = scene;
            _delay = initial;
        }
        else if (now < _next)
            return false;
        _next = now + _delay;
        _delay = Math.Min(maximum, _delay * 2);
        return true;
    }
}
