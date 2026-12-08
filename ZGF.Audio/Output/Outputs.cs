using System.Diagnostics;
using ZGF.Audio.Engine;

namespace ZGF.Audio.Output;

/// <summary>What opening a device found.</summary>
internal abstract record OutputOpen
{
    private OutputOpen()
    {
    }

    /// <summary>Open and not yet rendering: <see cref="IOutput.Start"/> starts it.</summary>
    public sealed record Opened(IOutput Output) : OutputOpen;

    public sealed record NoDevice(string Why) : OutputOpen;

    public sealed record Failed(string Why) : OutputOpen;
}

/// <summary>Opens devices. The control thread is the only caller.</summary>
internal interface IOutputs
{
    OutputOpen Open(Renderer renderer);

    /// <summary>Whether any device can ever be opened: false only where the platform has no output at all.</summary>
    bool Exists => true;
}

/// <summary>One open device, rendering through the <see cref="Renderer"/> it was opened with.</summary>
internal interface IOutput
{
    string Device { get; }

    int Rate { get; }

    TimeSpan Latency { get; }

    /// <summary>Whether the device went away, or changed so that it must be opened again; any thread may ask.</summary>
    bool Lost { get; }

    /// <summary>Gaps it says it played since it opened (<see cref="MixerCounters.Discontinuities"/>).</summary>
    long Discontinuities { get; }

    /// <summary>Jumps in its clock since it opened (<see cref="MixerCounters.ClockJumps"/>).</summary>
    long ClockJumps { get; }

    /// <summary>Starts rendering; why it couldn't, or null. One that couldn't is closed and tried again later, as a
    /// device that wouldn't open is.</summary>
    string? Start();

    /// <summary>Reads again what may have changed while it runs (its latency), never waiting on the OS: the control
    /// thread calls it each step. <paramref name="now"/> is the engine's time.</summary>
    void Refresh(DateTimeOffset now);

    /// <summary>Stops and lets the device go. Only once the gate is closed; may leak what doesn't let go in time, never
    /// frees it while in use.</summary>
    void Close();
}

/// <summary>No device on this platform yet: every open finds none.</summary>
internal sealed class NoOutputs(string why) : IOutputs
{
    public OutputOpen Open(Renderer renderer) => new OutputOpen.NoDevice(why);

    public bool Exists => false;
}

/// <summary>Opens <see cref="NullOutput"/>s.</summary>
internal sealed class NullOutputs : IOutputs
{
    public OutputOpen Open(Renderer renderer) => new OutputOpen.Opened(new NullOutput(renderer, Mixer.DefaultRate));
}

/// <summary>Plays to nothing, on a clock: renders in real time on its own thread, every frame heard as it is
/// rendered.</summary>
internal sealed class NullOutput(Renderer renderer, int rate) : IOutput
{
    private const int Chunk = 512;

    private readonly float[] _buffer = new float[Chunk * 2];
    private Thread? _thread;
    private volatile bool _stop;

    public string Device => "None";

    public int Rate { get; } = rate;

    public TimeSpan Latency => TimeSpan.Zero;

    public bool Lost => false;

    public long Discontinuities => 0;

    public long ClockJumps => 0;

    public string? Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "zgf-audio-null" };
        _thread.Start();
        return null;
    }

    public void Refresh(DateTimeOffset now)
    {
    }

    public void Close()
    {
        _stop = true;
        _thread?.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        var started = Stopwatch.GetTimestamp();
        long rendered = 0;
        while (!_stop)
        {
            var due = (long)(Stopwatch.GetElapsedTime(started).TotalSeconds * Rate);
            while (rendered + Chunk <= due && !_stop)
            {
                renderer.Render(_buffer, rendered);
                rendered += Chunk;
            }

            Thread.Sleep(5);
        }
    }
}
