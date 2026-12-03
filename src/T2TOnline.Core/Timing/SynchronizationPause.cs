namespace T2TOnline.Core.Timing;

/// <summary>A synchronization hold may restore only a positive scale it actually stopped.</summary>
public sealed class SynchronizationPause
{
    private float? _saved;

    /// <summary>Returns the held scale, preserving native ownership of menu pauses.</summary>
    public float Hold(float current, bool menuPaused)
    {
        if (menuPaused)
        {
            _saved = null;
            return current;
        }

        if (current > 0.001f) _saved = current;
        return _saved.HasValue ? 0 : current;
    }

    /// <summary>Releases only this hold; preserves menu pauses and external positive scales.</summary>
    public float Release(float current, bool menuPaused)
    {
        float result = !menuPaused && current < 0.001f && _saved is float saved ? saved : current;
        _saved = null;
        return result;
    }
}
