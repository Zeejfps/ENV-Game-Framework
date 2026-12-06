using System.Buffers.Binary;
using ZGF.Audio.Engine;
using ZGF.Audio.Output;

namespace ZGF.Audio.Tests;

/// <summary>Writes WAV files for tests.</summary>
internal static class Wav
{
    /// <summary>A 16-bit PCM WAV of <paramref name="samples"/>, interleaved, in −1 to 1.</summary>
    public static byte[] Pcm16(int rate, int channels, float[] samples)
    {
        var data = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), value);
        }

        return File(Fmt(1, channels, rate, 16), data);
    }

    /// <summary>A 32-bit float WAV of <paramref name="samples"/>.</summary>
    public static byte[] Float32(int rate, int channels, float[] samples)
    {
        var data = new byte[samples.Length * 4];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), samples[i]);
        }

        return File(Fmt(3, channels, rate, 32), data);
    }

    public static byte[] Fmt(ushort tag, int channels, int rate, int bits)
    {
        var fmt = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(fmt, tag);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(4), (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(8), (uint)(rate * channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), (ushort)(channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14), (ushort)bits);
        return fmt;
    }

    public static byte[] Extensible(int channels, int rate, int bits, uint mask, ushort subFormat = 1)
    {
        var fmt = new byte[40];
        Fmt(0xFFFE, channels, rate, bits).CopyTo(fmt, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(16), 22);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(18), (ushort)bits);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(20), mask);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(24), subFormat);
        byte[] tail = [0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71];
        tail.CopyTo(fmt, 26);
        return fmt;
    }

    public static byte[] File(byte[] fmt, byte[] data, params (string Id, byte[] Body)[] before)
    {
        var chunks = new List<(string, byte[])>(before) { ("fmt ", fmt), ("data", data) };
        return Riff(chunks.ToArray());
    }

    public static byte[] Riff(params (string Id, byte[] Body)[] chunks)
    {
        using var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(0u);
        writer.Write("WAVE"u8);
        foreach (var (id, body) in chunks)
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes(id));
            writer.Write((uint)body.Length);
            writer.Write(body);
            if (body.Length % 2 == 1)
            {
                writer.Write((byte)0);
            }
        }

        writer.Flush();
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    public static AudioSource Open(byte[] bytes)
    {
        var open = AudioOpener.Open(bytes, AudioOpenLimits.Default, CancellationToken.None);
        return Assert.IsType<AudioOpen.Opened>(open).Source;
    }

    public static float[] Sine(int rate, int channels, int frames, double hertz, float amplitude = 0.5f)
    {
        var samples = new float[frames * channels];
        for (var i = 0; i < frames; i++)
        {
            var value = (float)(amplitude * Math.Sin(2 * Math.PI * hertz * i / rate));
            for (var c = 0; c < channels; c++)
            {
                samples[i * channels + c] = value;
            }
        }

        return samples;
    }

    /// <summary>A ramp from one sample to the next, so where a frame came from can be read off its value.</summary>
    public static float[] Ramp(int frames)
    {
        var samples = new float[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var value = (i % 30_000) / 32768f;
            samples[i * 2] = value;
            samples[i * 2 + 1] = -value;
        }

        return samples;
    }
}

/// <summary>Outputs a test pulls: each open hands out the next scripted result, and an opened output renders only when
/// the test calls <see cref="ScriptedOutput.Pull"/>, on the test's thread.</summary>
internal sealed class ScriptedOutputs : IOutputs
{
    private readonly Queue<Func<Renderer, OutputOpen>> _script = new();

    public List<ScriptedOutput> Opened { get; } = [];

    public int Opens { get; private set; }

    /// <summary>Next, an output at <paramref name="rate"/> that is heard <paramref name="latency"/> frames after it
    /// renders.</summary>
    public ScriptedOutputs Then(int rate, int latency = 0)
    {
        _script.Enqueue(renderer =>
        {
            var output = new ScriptedOutput(renderer, rate, latency);
            Opened.Add(output);
            return new OutputOpen.Opened(output);
        });
        return this;
    }

    public ScriptedOutputs ThenNoDevice()
    {
        _script.Enqueue(_ => new OutputOpen.NoDevice("Nothing plugged in."));
        return this;
    }

    public OutputOpen Open(Renderer renderer)
    {
        Opens++;
        return _script.Count > 0 ? _script.Dequeue()(renderer) : new OutputOpen.NoDevice("The script ran out.");
    }

    public ScriptedOutput Last => Opened[^1];
}

internal sealed class ScriptedOutput(Renderer renderer, int rate, int latency) : IOutput
{
    public string Device => "Scripted";

    public int Rate { get; } = rate;

    public TimeSpan Latency => TimeSpan.Zero;

    public bool Lost { get; set; }

    public long Discontinuities { get; set; }

    public long ClockJumps { get; set; }

    public bool Started { get; private set; }

    public bool Closed { get; private set; }

    /// <summary>Frames rendered.</summary>
    public long Rendered { get; private set; }

    /// <summary>The frame heard as a pull starts: everything rendered before it, less the latency; −1 before the first
    /// is heard.</summary>
    public long Heard => Rendered >= latency ? Rendered - latency : -1;

    public string? Start()
    {
        Started = true;
        return null;
    }

    public void Refresh(DateTimeOffset now)
    {
    }

    public void Close() => Closed = true;

    public float[] Pull(int frames)
    {
        var stereo = new float[frames * 2];
        renderer.Render(stereo, Heard);
        Rendered += frames;
        return stereo;
    }

    public void PullInto(float[] stereo)
    {
        renderer.Render(stereo, Heard);
        Rendered += stereo.Length / 2;
    }
}

/// <summary>A stepped engine over scripted outputs, and the moves a test makes with it.</summary>
internal sealed class Rig : IDisposable
{
    public Rig(ScriptedOutputs outputs, AudioEngineOptions? options = null)
    {
        Outputs = outputs;
        Engine = AudioEngine.Stepped(options ?? new AudioEngineOptions(), outputs);
    }

    public ScriptedOutputs Outputs { get; }

    public AudioEngine Engine { get; }

    public ScriptedOutput Output => Outputs.Last;

    /// <summary>Sends what was asked, lets control and the worker run, and takes in what they said.</summary>
    public void Settle()
    {
        Engine.Update();
        Engine.Step();
        Engine.Step();
        Engine.Update();
    }

    /// <summary>Pulls <paramref name="frames"/> in output blocks of <paramref name="chunk"/>, the worker filling between,
    /// as threads would.</summary>
    public float[] Pull(int frames, int chunk = 256)
    {
        Engine.Update();
        var all = new float[frames * 2];
        var at = 0;
        while (at < frames)
        {
            var n = Math.Min(chunk, frames - at);
            Engine.Step();
            Output.Pull(n).CopyTo(all, at * 2);
            at += n;
        }

        Engine.Step();
        Engine.Update();
        return all;
    }

    public Voice Play(AudioSource source, PlayOptions? options = null)
    {
        var result = Engine.Play(source, options);
        return Assert.IsType<PlayResult.Started>(result).Voice;
    }

    public void Dispose() => Engine.Dispose();
}
