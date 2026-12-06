using System.Diagnostics;

namespace ZGF.Audio.Engine;

/// <summary>The only way an output reaches the mixer. A render enters by counting itself in and then checking the gate is
/// open; closing marks it shut and then waits for the count to reach zero. Both sides use full fences
/// (<see cref="Interlocked"/>), so either the render sees the gate shut or the closer sees the render counted: once
/// <see cref="Close"/> returns true no render is inside, and none will be until <see cref="Open"/>.</summary>
internal sealed class Gate
{
    private int _open;
    private int _inside;

    public bool IsOpen => Volatile.Read(ref _open) == 1;

    public bool TryEnter()
    {
        Interlocked.Increment(ref _inside);
        if (Interlocked.CompareExchange(ref _open, 1, 1) == 1)
        {
            return true;
        }

        Interlocked.Decrement(ref _inside);
        return false;
    }

    public void Exit()
    {
        Interlocked.Decrement(ref _inside);
    }

    public void Open()
    {
        Interlocked.Exchange(ref _open, 1);
    }

    /// <summary>Shuts the gate and waits up to <paramref name="wait"/> for any render inside to leave; whether none is
    /// inside now. Control thread only.</summary>
    public bool Close(TimeSpan wait)
    {
        Interlocked.Exchange(ref _open, 0);
        var started = Stopwatch.GetTimestamp();
        var spin = new SpinWait();
        while (Interlocked.CompareExchange(ref _inside, 0, 0) != 0)
        {
            if (Stopwatch.GetElapsedTime(started) >= wait)
            {
                return false;
            }

            spin.SpinOnce(sleep1Threshold: 20);
        }

        return true;
    }
}

/// <summary>What an output calls to fill its buffer: the mix, if the gate lets it in, else silence.</summary>
internal sealed class Renderer(Mixer mixer, Gate gate)
{
    private Exception? _fault;

    /// <summary>Why a render threw, if one did: the control thread then fails the engine. Any thread may read it; the
    /// words are made by the reader, never on the audio thread.</summary>
    public string? Fault => Volatile.Read(ref _fault) is Exception e ? $"The audio mixer failed: {e.Message}" : null;

    /// <summary>Fills <paramref name="stereo"/>; <paramref name="heard"/> is the frame of this output heard now, counted
    /// from its first render, or −1 if it can't say. Never throws: it is called from the OS's audio thread, where an
    /// exception would end the process.</summary>
    public void Render(Span<float> stereo, long heard)
    {
        if (Volatile.Read(ref _fault) != null || !gate.TryEnter())
        {
            stereo.Clear();
            return;
        }

        try
        {
            mixer.Render(stereo, heard);
        }
        // Not swallowed: the fault is kept, the output goes silent and the control thread fails the engine with it. Out
        // of here, it would escape into native code.
        catch (Exception e)
        {
            stereo.Clear();
            Interlocked.CompareExchange(ref _fault, e, null);
        }
        finally
        {
            gate.Exit();
        }
    }
}
