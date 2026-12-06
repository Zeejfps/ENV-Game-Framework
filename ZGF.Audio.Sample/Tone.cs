namespace ZGF.Audio.Sample;

/// <summary>A WAV file made here, so the sample plays without one of its own.</summary>
internal static class Tone
{
    /// <summary>16-bit stereo PCM: a sine at <paramref name="hertz"/>, faded in and out over 10 ms, at
    /// <paramref name="rate"/> Hz. Its rate is deliberately not the output's, so the resampler is heard too.</summary>
    public static byte[] Wav(double hertz, TimeSpan length, int rate = 44_100)
    {
        var frames = (int)(length.TotalSeconds * rate);
        var fade = rate / 100;
        var data = frames * 4;
        var bytes = new byte[44 + data];
        var w = new BinaryWriter(new MemoryStream(bytes));
        w.Write("RIFF"u8);
        w.Write(36 + data);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(rate);
        w.Write(rate * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(data);
        for (var i = 0; i < frames; i++)
        {
            var envelope = Math.Min(1.0, Math.Min(i, frames - 1 - i) / (double)fade);
            var sample = (short)(Math.Sin(2 * Math.PI * hertz * i / rate) * envelope * 0.3 * short.MaxValue);
            w.Write(sample);
            w.Write(sample);
        }

        return bytes;
    }
}
