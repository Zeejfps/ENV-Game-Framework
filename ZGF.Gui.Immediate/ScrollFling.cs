namespace ZGF.Gui.Immediate;

/// <summary>
/// A scroll going on along one axis after a drag let go of it (<see cref="Ui.PointerDragScrolls"/>), at the speed the
/// pointer had, slowing as a phone's list does, until it is slow enough to stop or reaches an end. Anything else that
/// moves the scroll, a wheel, a press, <see cref="Ui.ScrollTo"/>, stops it where it is.
/// </summary>
internal sealed class ScrollFling
{
    /// <summary>How quickly the speed dies away: it falls to about a third every this many seconds.</summary>
    internal const float Tau = 0.325f;

    /// <summary>The speed, in points a second, under which a fling stops, and under which a release starts none.</summary>
    internal const float StopSpeed = 10f;

    private bool _moving;
    private float _velocity;
    private float _shown;

    public bool Moving => _moving;

    /// <summary>Starts from <paramref name="offset"/> at <paramref name="velocity"/> points a second, the offset growing
    /// as it is positive; too slow, it does not start.</summary>
    public void Start(float offset, float velocity)
    {
        if (MathF.Abs(velocity) < StopSpeed)
        {
            Stop();
            return;
        }
        _moving = true;
        _velocity = velocity;
        _shown = offset;
    }

    public void Stop()
    {
        _moving = false;
        _velocity = 0f;
    }

    /// <summary>Stops the fling when the offset is no longer where it left it.</summary>
    public void StopIfMoved(float offset)
    {
        if (_moving && offset != _shown)
            Stop();
    }

    /// <summary>Moves <paramref name="offset"/> a frame along the fling, never past 0 or <paramref name="max"/>, asking for
    /// the next frame until it stops.</summary>
    public float Step(Ui ui, float offset, float max)
    {
        if (!_moving)
            return offset;
        var dt = ui.DeltaTime;
        var decay = MathF.Exp(-dt / Tau);
        // The distance the decaying speed covers over the frame, exactly, whatever its length.
        offset += _velocity * Tau * (1f - decay);
        _velocity *= decay;
        if (offset <= 0f || offset >= max)
        {
            offset = Math.Clamp(offset, 0f, MathF.Max(0f, max));
            Stop();
        }
        else if (MathF.Abs(_velocity) < StopSpeed)
            Stop();
        else
            ui.RequestAnimationFrame();
        _shown = offset;
        return offset;
    }
}
