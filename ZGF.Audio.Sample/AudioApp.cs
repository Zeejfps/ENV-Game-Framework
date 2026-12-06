using System.Globalization;
using ZGF.Audio.Sample.Localization;
using ZGF.Desktop;
using ZGF.Gui.Immediate;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Audio.Sample;

/// <summary>One voice the sample started, and what its controls hold.</summary>
internal sealed class SampleVoice(Voice voice, AudioSource source)
{
    public Voice Voice { get; } = voice;
    public AudioSource Source { get; } = source;
    public float Gain = 1f;
    public float Pan;
    public bool Paused;
}

/// <summary>Opens a sound, plays it on as many voices as asked, each paused, sought, turned up or panned on its own,
/// and says what the output and the engine count. How each OS's output is checked by hand.</summary>
internal sealed class AudioApp(AudioEngine audio) : ImmediateGuiApp<DefaultUiState>(new DefaultUiState())
{
    private const double FramesPerSecond = 30;

    private readonly List<SampleVoice> _voices = [];
    private AudioSource? _source;
    private string? _sourceName;
    private string? _problem;
    private bool _opening;
    private bool _loop;

    protected override void OnUpdate(Ui<DefaultUiState> ui)
    {
        audio.Update();
        var t = Strings.For(Locale.En);
        using var screen = ui.Screen();
        var theme = ui.Theme;
        ui.Heading(t.AppTitle);
        Source(ui, t);
        ui.Separator();
        if (_voices.Count == 0)
        {
            ui.Label(t.VoicesEmpty, theme.TextMuted);
        }

        SampleVoice? removed = null;
        foreach (var voice in _voices)
        {
            if (VoiceRow(ui, t, voice))
            {
                removed = voice;
            }
        }

        if (removed != null)
        {
            _voices.Remove(removed);
        }

        ui.Separator();
        ui.Label(OutputLine(t, audio.Output), theme.TextMuted);
        var c = audio.Counters;
        ui.Label(t.Counters(c.Starved, c.Clamped, c.Discontinuities, c.ClockJumps, audio.BytesHeld / 1024), theme.TextMuted);

        // Positions move while anything plays: keep drawing.
        if (_opening || _voices.Exists(v => audio.State(v.Voice) is not (VoiceState.Ended or VoiceState.Failed or VoiceState.Gone)))
        {
            ui.RequestUpdateIn(1 / FramesPerSecond);
        }
    }

    private void Source(Ui<DefaultUiState> ui, Strings t)
    {
        var theme = ui.Theme;
        using (ui.Row())
        {
            if (ui.Button(t.ActionOpen, id: "open", enabled: !_opening))
            {
                ui.PickFile(t.OpenTitle, null, [new FileFilter("WAV", ["*.wav"])], path => OpenFile(ui, path));
            }

            if (ui.Button(t.ActionTone, id: "tone", enabled: !_opening))
            {
                OpenTone(ui);
            }

            ui.Checkbox(t.Loop, ref _loop, id: "loop");
            ui.Spacer();
            if (ui.Button(t.ActionClear, id: "clear", variant: ButtonVariant.Ghost))
            {
                _voices.RemoveAll(v => audio.State(v.Voice) is VoiceState.Ended or VoiceState.Failed or VoiceState.Gone);
            }
        }

        if (_opening)
        {
            ui.Label(t.SourceOpening, theme.TextMuted);
        }
        else if (_source == null)
        {
            ui.Label(t.SourceNone, theme.TextMuted);
        }
        else
        {
            using (ui.Row())
            {
                ui.Label(t.SourceAbout(_sourceName ?? "", _source.Channels, _source.Rate.Hertz, Time(_source.Duration)));
                ui.Spacer();
                if (ui.Button(t.ActionPlay, id: "play", variant: ButtonVariant.Primary))
                {
                    Play(_source);
                }
            }
        }

        if (_problem != null)
        {
            ui.Label(_problem, theme.Danger);
        }
    }

    /// <summary>What reading a file found.</summary>
    private abstract record FileRead
    {
        public sealed record Read(byte[] Bytes) : FileRead;

        public sealed record TooLarge : FileRead;

        public sealed record Unreadable(string Why) : FileRead;
    }

    /// <summary>Reads the file wholly on the thread pool (opening and its length can stall too, on a network mount),
    /// refusing one past the opener's size before reading it, and saying why one can't be read rather than
    /// throwing.</summary>
    private async void OpenFile(Ui ui, string path)
    {
        var t = Strings.For(Locale.En);
        _opening = true;
        _problem = null;
        try
        {
            var limit = audio.Opener.Limits.MostBytes;
            switch (await Task.Run(() => ReadBounded(path, limit)))
            {
                case FileRead.Read read:
                    await Open(Path.GetFileName(path), read.Bytes);
                    break;
                case FileRead.TooLarge:
                    _problem = t.SourceFailed($"larger than {limit / (1024 * 1024)} MB");
                    break;
                case FileRead.Unreadable unreadable:
                    _problem = t.SourceFailed(unreadable.Why);
                    break;
                default:
                    throw new InvalidOperationException("Unknown file read.");
            }
        }
        finally
        {
            _opening = false;
            ui.RequestFrame();
        }
    }

    /// <summary>The file's bytes, its length taken once and checked: a file that grows meanwhile is read only as far as
    /// it was, and one that shrinks fails the read.</summary>
    private static FileRead ReadBounded(string path, long limit)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = file.Length;
            if (length > limit || length > Array.MaxLength)
            {
                return new FileRead.TooLarge();
            }

            var bytes = new byte[length];
            file.ReadExactly(bytes);
            return new FileRead.Read(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new FileRead.Unreadable(e.Message);
        }
    }

    private async void OpenTone(Ui ui)
    {
        _opening = true;
        _problem = null;
        try
        {
            await Open("440 Hz", Tone.Wav(440, TimeSpan.FromSeconds(3)));
        }
        finally
        {
            _opening = false;
            ui.RequestFrame();
        }
    }

    private async Task Open(string name, byte[] bytes)
    {
        var t = Strings.For(Locale.En);
        var opened = await audio.Opener.OpenAsync(bytes);
        switch (opened)
        {
            case AudioOpen.Opened ok:
                _source = ok.Source;
                _sourceName = name;
                Play(ok.Source);
                break;
            case AudioOpen.Unsupported unsupported:
                _problem = t.SourceFailed(unsupported.Format);
                break;
            case AudioOpen.Malformed malformed:
                _problem = t.SourceFailed(malformed.Why);
                break;
            case AudioOpen.TooLarge tooLarge:
                _problem = t.SourceFailed(tooLarge.Limit.ToString());
                break;
            default:
                throw new InvalidOperationException($"Unknown open result {opened}.");
        }
    }

    private void Play(AudioSource source)
    {
        var t = Strings.For(Locale.En);
        switch (audio.Play(source, new PlayOptions { Loop = _loop }))
        {
            case PlayResult.Started started:
                _voices.Add(new SampleVoice(started.Voice, source));
                _problem = null;
                break;
            case PlayResult.NoVoiceFree:
                _problem = t.PlayRefused("no voice free");
                break;
            case PlayResult.OverBudget over:
                _problem = t.PlayRefused($"over budget: needs {over.Needed / 1024} KB, {over.Left / 1024} KB left");
                break;
            default:
                throw new InvalidOperationException("Unknown play result.");
        }
    }

    /// <summary>One voice's state and controls; whether it was let go of.</summary>
    private bool VoiceRow(Ui<DefaultUiState> ui, Strings t, SampleVoice v)
    {
        var theme = ui.Theme;
        var state = audio.State(v.Voice);
        var length = v.Source.Duration;
        var live = state is not (VoiceState.Ended or VoiceState.Failed or VoiceState.Gone);
        using var id = ui.Id($"voice-{v.Voice.Slot}-{v.Voice.Generation}");
        using var panel = ui.Panel();
        var removed = false;
        using (ui.Row())
        {
            ui.Label(StateLine(t, state, length), live ? null : theme.TextMuted);
            ui.Spacer();
            if (live)
            {
                if (ui.Button(v.Paused ? t.ActionResume : t.ActionPause, id: "pause"))
                {
                    v.Paused = !v.Paused;
                    if (v.Paused)
                    {
                        audio.Pause(v.Voice);
                    }
                    else
                    {
                        audio.Resume(v.Voice);
                    }
                }

                if (ui.Button(t.ActionStop, id: "stop"))
                {
                    audio.Stop(v.Voice);
                }
            }
            else
            {
                removed = ui.Button("×", id: "remove", variant: ButtonVariant.Ghost);
            }
        }

        if (!live)
        {
            return removed;
        }

        // The seek bar follows what is heard, until it is dragged.
        var heard = state switch
        {
            VoiceState.Playing playing => playing.Heard,
            VoiceState.Paused paused => paused.At,
            VoiceState.Seeking seeking => seeking.To,
            _ => TimeSpan.Zero,
        };
        var seek = length > TimeSpan.Zero ? (float)(heard / length) : 0f;
        if (ui.Slider("seek", ref seek, 0f, 1f))
        {
            audio.Seek(v.Voice, length * seek);
        }

        using (ui.Row())
        {
            ui.Label(t.VoiceGain, theme.TextMuted);
            if (ui.Slider("gain", ref v.Gain, 0f, 2f))
            {
                audio.SetGain(v.Voice, ZGF.Audio.Gain.Of(v.Gain));
            }

            ui.Label(t.VoicePan, theme.TextMuted);
            if (ui.Slider("pan", ref v.Pan, -1f, 1f))
            {
                audio.SetPan(v.Voice, ZGF.Audio.Pan.Of(v.Pan));
            }
        }

        return false;
    }

    private static string StateLine(Strings t, VoiceState state, TimeSpan length)
    {
        return state switch
        {
            VoiceState.Starting => t.VoiceStarting,
            VoiceState.Playing playing => t.VoicePlaying(Time(playing.Heard), Time(length)),
            VoiceState.Paused paused => t.VoicePaused(Time(paused.At), Time(length)),
            VoiceState.Seeking seeking => t.VoiceSeeking(Time(seeking.To)),
            VoiceState.Ended => t.VoiceEnded,
            VoiceState.Failed failed => t.VoiceFailed(failed.Why),
            VoiceState.Gone => t.VoiceGone,
            _ => throw new InvalidOperationException($"Unknown voice state {state}."),
        };
    }

    private static string OutputLine(Strings t, AudioOutputState output)
    {
        return output switch
        {
            AudioOutputState.Idle => t.OutputIdle,
            AudioOutputState.Opening => t.OutputOpening,
            AudioOutputState.Running running => t.OutputRunning(running.Device, running.Rate.Hertz,
                Math.Round(running.Latency.TotalMilliseconds, 1).ToString(CultureInfo.InvariantCulture)),
            AudioOutputState.Lost => t.OutputLost,
            AudioOutputState.NoDevice none => t.OutputNone(none.Why),
            AudioOutputState.Failed failed => t.OutputFailed(failed.Why),
            _ => throw new InvalidOperationException($"Unknown output state {output}."),
        };
    }

    private static string Time(TimeSpan at) => at.ToString(@"m\:ss\.f", CultureInfo.InvariantCulture);
}
