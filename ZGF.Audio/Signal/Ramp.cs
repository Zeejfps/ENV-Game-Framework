namespace ZGF.Audio.Signal;

/// <summary>A value gliding from one level to another along a raised cosine over a fixed number of frames, 5 ms at the
/// mixer's rate; stepped one frame at a time.</summary>
internal struct Ramp
{
    private float _from;
    private float _to;
    private int _at;
    private int _length;

    public Ramp(float value)
    {
        _from = value;
        _to = value;
        _at = 0;
        _length = 0;
    }

    public float Target => _to;

    public bool Moving => _at < _length;

    /// <summary>The value now.</summary>
    public float Value(float[] shape)
    {
        return _at >= _length ? _to : _from + (_to - _from) * shape[_at];
    }

    /// <summary>Glides from where it is now to <paramref name="to"/> over <c>shape.Length − 1</c> frames.</summary>
    public void GlideTo(float to, float[] shape)
    {
        if (to == _to && !Moving)
        {
            return;
        }

        _from = Value(shape);
        _to = to;
        _at = 0;
        _length = shape.Length - 1;
    }

    /// <summary>Is <paramref name="value"/> now and from now on.</summary>
    public void Set(float value)
    {
        _from = value;
        _to = value;
        _at = 0;
        _length = 0;
    }

    /// <summary>Carries a glide under way from one rate's shape to another's: from where it is now, the whole new length
    /// to go.</summary>
    public void Rescale(float[] old, float[] shape)
    {
        if (!Moving)
        {
            return;
        }

        _from = Value(old);
        _at = 0;
        _length = shape.Length - 1;
    }

    public void Advance()
    {
        if (_at < _length)
        {
            _at++;
        }
    }

    /// <summary>The raised cosine over <paramref name="frames"/> frames: frames + 1 values from 0 to 1.</summary>
    public static float[] Shape(int frames)
    {
        var shape = new float[frames + 1];
        for (var i = 0; i <= frames; i++)
        {
            shape[i] = (float)((1 - Math.Cos(Math.PI * i / frames)) / 2);
        }

        return shape;
    }
}
