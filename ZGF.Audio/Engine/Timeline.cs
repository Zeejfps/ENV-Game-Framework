namespace ZGF.Audio.Engine;

/// <summary>Which output frames played which source positions, for one voice's epoch: runs of output frames, each at a
/// source position moving a fixed step a frame. A run that carries straight on from the last is merged into it, so a
/// voice playing steadily holds one run however long it plays. Holds at most <see cref="Capacity"/> runs, dropping the
/// oldest. Mixer only; never allocates after it is made.</summary>
internal sealed class Timeline
{
    private readonly long[] _out;
    private readonly long[] _count;
    private readonly long[] _position;
    private readonly long[] _step;
    private readonly long[] _den;
    private int _first;
    private int _size;
    private bool _dropped;

    public Timeline(int capacity)
    {
        Capacity = capacity;
        _out = new long[capacity];
        _count = new long[capacity];
        _position = new long[capacity];
        _step = new long[capacity];
        _den = new long[capacity];
    }

    public int Capacity { get; }

    public int Runs => _size;

    /// <summary>Output frames <paramref name="outStart"/> on played <paramref name="count"/> frames from
    /// <paramref name="position"/> (in ticks of 1/<paramref name="den"/> source frame) on, <paramref name="step"/> ticks a
    /// frame. Whether the oldest run was dropped to make room.</summary>
    public bool Add(long outStart, int count, long position, long step, long den)
    {
        if (_size > 0)
        {
            var last = (_first + _size - 1) % Capacity;
            if (_out[last] + _count[last] == outStart && _step[last] == step && _den[last] == den &&
                _position[last] + _count[last] * step == position)
            {
                _count[last] += count;
                return false;
            }
        }

        var dropped = false;
        if (_size == Capacity)
        {
            _first = (_first + 1) % Capacity;
            _size--;
            dropped = true;
            _dropped = true;
        }

        var at = (_first + _size) % Capacity;
        _out[at] = outStart;
        _count[at] = count;
        _position[at] = position;
        _step[at] = step;
        _den[at] = den;
        _size++;
        return dropped;
    }

    /// <summary>The source position, in ticks of 1/<paramref name="den"/> frame, heard at output frame
    /// <paramref name="outFrame"/>: within a run, where it was; after one (a pause, a starved buffer), where it stopped;
    /// before the oldest run kept, that run's start if older ones were dropped (the oldest held), else −1 (nothing of
    /// the epoch was heard).</summary>
    public long PositionAt(long outFrame, out long den)
    {
        for (var i = _size - 1; i >= 0; i--)
        {
            var at = (_first + i) % Capacity;
            if (outFrame >= _out[at])
            {
                den = _den[at];
                var into = Math.Min(outFrame - _out[at], _count[at]);
                return _position[at] + into * _step[at];
            }
        }

        if (_dropped && _size > 0)
        {
            den = _den[_first];
            return _position[_first];
        }

        den = 1;
        return -1;
    }

    public void Clear()
    {
        _first = 0;
        _size = 0;
        _dropped = false;
    }
}

/// <summary>What the mixer counts, for <see cref="AudioEngine.Counters"/>; written with Interlocked by the mixer.</summary>
internal sealed class MixerCounters
{
    public long Renders;

    /// <summary>Frames a playing voice had nothing ready for.</summary>
    public long Starved;

    /// <summary>Samples past ±1 the mix clamped.</summary>
    public long Clamped;

    /// <summary>Timeline runs dropped for room.</summary>
    public long HistoryDropped;

    /// <summary>Gaps the output says it played (Core Audio's overload, ALSA's underrun).</summary>
    public long Discontinuities;

    /// <summary>Times the output's clock jumped: a gap may have been heard, or the stream restarted.</summary>
    public long ClockJumps;
}
