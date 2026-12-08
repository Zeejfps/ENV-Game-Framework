using System.Numerics;
using ZGF.Audio.Decoding;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Engine;

/// <summary>Fills every voice's ring: decodes, folds to stereo, resamples to the mixer's rate and stamps each block. It
/// works in rounds, each voice making at most one block a round and the least buffered first, so one long sound can't
/// starve the others. One thread only (<c>zgf-audio-decode</c>, or a test calling <see cref="Step"/>).</summary>
internal sealed class DecodeWorker
{
    private const int MostChannels = 8;

    private readonly VoiceChannel[] _channels;
    private readonly Func<long> _takeDirty;
    private readonly WorkVoice[] _voices;
    private readonly int[] _order;
    private readonly float[] _read = new float[Block.MostFrames * MostChannels];
    private readonly float[] _stereo = new float[Block.MostFrames * 2];
    private readonly Dictionary<(int From, int To), ResampleTable> _tables = new();
    private int _generation = 1;

    public DecodeWorker(VoiceChannel[] channels, Func<long> takeDirty)
    {
        _channels = channels;
        _takeDirty = takeDirty;
        _voices = new WorkVoice[channels.Length];
        _order = new int[channels.Length];
        for (var i = 0; i < _voices.Length; i++)
        {
            _voices[i] = new WorkVoice();
        }
    }

    /// <summary>Takes what the mixer asked and fills rings until they are full or nothing more can be made; whether it
    /// did anything.</summary>
    public bool Step()
    {
        var did = TakeAsks();
        while (true)
        {
            did |= TakeAsks();
            if (Round() == 0)
            {
                return did;
            }

            did = true;
        }
    }

    private bool TakeAsks()
    {
        var dirty = _takeDirty();
        var any = dirty != 0;
        while (dirty != 0)
        {
            var slot = BitOperations.TrailingZeroCount(dirty);
            dirty &= dirty - 1;
            TakeAsk(slot);
        }

        return any;
    }

    private void TakeAsk(int slot)
    {
        var channel = _channels[slot];
        if (!channel.Asks.TryTake())
        {
            return;
        }

        var ask = channel.Asks.Front;
        var voice = _voices[slot];
        if (ask.Release)
        {
            Release(voice);
            Volatile.Write(ref channel.WorkerDone, ask.Play);
            return;
        }

        if (ask.Play != voice.Play)
        {
            var setup = channel.Setup;
            if (setup == null || setup.Play != ask.Play)
            {
                return;
            }

            Release(voice);
            voice.Play = ask.Play;
            voice.Setup = setup;
            voice.Decoder = setup.Source.NewDecoder();
        }

        if (ask.Generation > _generation)
        {
            Retire(ask.Generation, ask.Rate);
        }
        else if (ask.Generation < _generation)
        {
            // Asked before the output's rate moved on: the mixer asks every voice again for the new generation, and
            // building for the old one would bring back a table just retired.
            return;
        }

        var source = voice.Setup!.Source;
        if (voice.Resampler == null || voice.Rate != ask.Rate)
        {
            var from = source.Rate.Hertz;
            var moved = voice.Rate != 0;
            voice.Rate = ask.Rate;
            voice.Resampler = new Resampler(from, ask.Rate, from == ask.Rate ? null : Table(from, ask.Rate));
            if (moved)
            {
                DropUnusedTables();
            }
        }

        voice.Epoch = ask.Epoch;
        voice.Generation = ask.Generation;
        voice.Finished = false;
        voice.Resampler.Restart(ask.From * voice.Resampler.Den);
    }

    /// <summary>Tables built and held now.</summary>
    internal int TablesHeld => _tables.Count;

    /// <summary>The most tables it ever held at once.</summary>
    internal int MostTablesHeld { get; private set; }

    /// <summary>Lets go of every voice, as the engine is disposed and this thread has stopped.</summary>
    public void ReleaseAll()
    {
        foreach (var voice in _voices)
        {
            Release(voice);
        }

        _tables.Clear();
    }

    /// <summary>The output's rate moved on: every resampler for another rate is let go now, before any for the new rate
    /// is built (their blocks would be dropped anyway), so the old tables go before the new ones come and no more are
    /// held at once than voices at one rate need. Each voice builds its new resampler as its own ask arrives.</summary>
    private void Retire(int generation, int rate)
    {
        _generation = generation;
        foreach (var voice in _voices)
        {
            if (voice.Setup != null && voice.Rate != rate)
            {
                voice.Resampler = null;
                voice.Rate = 0;
                voice.Finished = true;
            }
        }

        DropUnusedTables();
    }

    private void Release(WorkVoice voice)
    {
        voice.Play = 0;
        voice.Setup = null;
        voice.Decoder = null;
        voice.Resampler = null;
        voice.Rate = 0;
        voice.Finished = true;
        DropUnusedTables();
    }

    /// <summary>Gives each voice with room one block, the least buffered first; how many blocks it made.</summary>
    private int Round()
    {
        var count = 0;
        for (var slot = 0; slot < _voices.Length; slot++)
        {
            var voice = _voices[slot];
            if (voice.Setup == null || voice.Finished || voice.Setup.Ring.Writable() == null)
            {
                continue;
            }

            // Insertion by how many blocks are buffered: a handful of voices, so this is cheap.
            var buffered = voice.Setup.Ring.Count;
            var at = count++;
            while (at > 0 && _voices[_order[at - 1]].Setup!.Ring.Count > buffered)
            {
                _order[at] = _order[at - 1];
                at--;
            }

            _order[at] = slot;
        }

        for (var i = 0; i < count; i++)
        {
            MakeBlock(_voices[_order[i]]);
        }

        return count;
    }

    private void MakeBlock(WorkVoice voice)
    {
        var setup = voice.Setup!;
        var ring = setup.Ring;
        var block = ring.Writable()!;
        var resampler = voice.Resampler!;
        var start = resampler.Time;
        var end = EndTicks(voice);
        var made = 0;
        string? failed = null;
        try
        {
            while (made < Block.MostFrames)
            {
                made += resampler.Produce(block.Samples.AsSpan(made * 2), end);
                if (made == Block.MostFrames || resampler.Time >= end)
                {
                    break;
                }

                Feed(voice, end);
            }
        }
        catch (AudioFormatException e)
        {
            failed = e.Message;
            made = 0;
        }

        block.Kind = failed != null ? BlockKind.Failed : made == 0 ? BlockKind.End : BlockKind.Audio;
        block.Why = failed;
        voice.Finished = made == 0;

        block.Epoch = voice.Epoch;
        block.Generation = voice.Generation;
        block.Valid = made;
        block.Position = start;
        block.Step = resampler.Step;
        block.Den = resampler.Den;
        ring.Written();
    }

    /// <summary>Where the voice's output ends, in resampler ticks, as its loop stands now: never while it loops; else
    /// at the end of the pass of its source it is in (the first, unless it looped before it was asked not to), so a
    /// loop turned off plays out the pass under way rather than jumping.</summary>
    private static long EndTicks(WorkVoice voice)
    {
        var frames = voice.Setup!.Source.Frames;
        if (voice.Setup.Loop && frames > 0)
        {
            return long.MaxValue;
        }

        var pass = frames * voice.Resampler!.Den;
        if (pass == 0)
        {
            return 0;
        }

        return Math.Max(1, (voice.Resampler.Time + pass - 1) / pass) * pass;
    }

    /// <summary>Feeds the resampler the next source frames: silence before the start and past <paramref name="end"/>;
    /// short of it, the source again from its start at each of its ends, so the filter runs across a loop's seam as
    /// across any other frames.</summary>
    private void Feed(WorkVoice voice, long end)
    {
        var resampler = voice.Resampler!;
        var source = voice.Setup!.Source;
        resampler.Compact();
        var want = Math.Min(resampler.Room, Block.MostFrames);
        var next = resampler.NextFeed;
        var frames = source.Frames;
        if (next < 0 || next >= end / resampler.Den || frames == 0)
        {
            var silence = next < 0 ? (int)Math.Min(want, -next) : want;
            _stereo.AsSpan(0, silence * 2).Clear();
            resampler.Feed(_stereo, silence);
            return;
        }

        var at = next % frames;
        var decoder = voice.Decoder!;
        if (decoder.Position != at)
        {
            decoder.Seek(at);
        }

        var channels = decoder.Channels;
        var asked = (int)Math.Min(want, frames - at);
        var read = decoder.Read(_read.AsSpan(0, asked * channels));
        if (read == 0)
        {
            throw new AudioFormatException("The sound ended before its length said.");
        }

        source.Fold.Fold(_read, read, _stereo);
        resampler.Feed(_stereo, read);
    }

    private ResampleTable Table(int from, int to)
    {
        if (!_tables.TryGetValue((from, to), out var table))
        {
            table = ResampleTable.Build(from, to);
            _tables[(from, to)] = table;
            MostTablesHeld = Math.Max(MostTablesHeld, _tables.Count);
        }

        return table;
    }

    private void DropUnusedTables()
    {
        if (_tables.Count == 0)
        {
            return;
        }

        foreach (var key in _tables.Keys.ToArray())
        {
            var used = false;
            foreach (var voice in _voices)
            {
                if (voice.Setup != null && voice.Setup.Source.Rate.Hertz == key.From && voice.Rate == key.To)
                {
                    used = true;
                    break;
                }
            }

            if (!used)
            {
                _tables.Remove(key);
            }
        }
    }

    private sealed class WorkVoice
    {
        public int Play;
        public VoiceSetup? Setup;
        public IAudioDecoder? Decoder;
        public Resampler? Resampler;
        public int Rate;
        public int Epoch;
        public int Generation;

        /// <summary>Its epoch's last block (end or failed) is written; nothing more until a new epoch.</summary>
        public bool Finished = true;
    }
}
