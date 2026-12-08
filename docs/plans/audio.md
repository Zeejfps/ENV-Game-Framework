# Audio

Status: **draft**. Designed with Codex and agreed 2026-12-05 after five rounds of review; not yet approved by the user.

The framework plays sound. First for a consumer that previews one sound at a time with play, pause, seek and its time
(RUN.world Desktop's Studio assets, `vesper/docs/plans/studio-assets.md`), but built as a small mixer, so interface
sounds, music and the framework's own games join later without a rewrite.

Decided with the user (2026-12-05):

- **A mixer, preview first.** Many voices mixed to one output, each with gain, pan, loop and seek. Built only as far
  as preview needs first; buses, effects, a limiter and positional sound are later and not designed here.
- **Our own decoders in C#, the operating system's output.** Decoding, resampling and mixing are managed code; only
  handing mixed samples to the device is a thin call into each OS: WASAPI on Windows, Core Audio on macOS, PulseAudio
  else ALSA on Linux. No native library is shipped.
- **WAV, MP3 and Ogg Vorbis.** Anything else (AAC, Opus, FLAC, MIDI) is recognised by its bytes and said to be
  unsupported, never guessed at.

## Shape

| Project | What | References |
|---|---|---|
| `ZGF.Audio` | The engine: its API, voices, the decode worker, the resampler, the mixer, WAV, Ogg Vorbis (`Decoding/Ogg`, `Decoding/Vorbis`; see [vorbis-decoder.md](vorbis-decoder.md)), MP3 (`Decoding/Mp3`; see [mp3-decoder.md](mp3-decoder.md)), the decoder seam and the platform outputs (`Platforms/`). No UI. `IsAotCompatible`. net10. | none |
| `ZGF.Audio.Tests` | The engine's tests, over scripted outputs and a decode worker the test steps. | `ZGF.Audio` |
| `ZGF.Audio.Sample` | A `ZGF.Gui.Immediate` app: open a file, play, pause, seek, loop, several voices, the output's state, latency and glitch counts; `--smoke` plays a generated tone and exits 0. How each OS is checked. | `ZGF.Audio`, `ZGF.Gui.Immediate` |

`ZGF.Audio` references no `ZGF.Gui*`
or `ZGF.Desktop`: a game without the GUI can play sound. An app owns its engine and passes it to what needs it; there is
no static `Audio.Current` (coding rule 2). On iOS (built, not run) `Start` gives an engine whose output is
`NoDevice(Unsupported)`.

## The API

```csharp
using var audio = AudioEngine.Start(new AudioEngineOptions());   // on the thread that will use it; never throws for want of a device

// Opening parses at the edge, off the UI thread, cancellably; any thread may open, through the engine's opener,
// which holds the limits and how many opens run at once.
AudioOpen opened = await audio.Opener.OpenAsync(bytes, ct);
// Opened(source) | Unsupported(format) | Malformed(why) | TooLarge(limit)
if (opened is not AudioOpen.Opened ok) { /* say why */ }
AudioSource source = ok.Source;   // Format, Channels, Rate, Duration, Gapless (true only where the file says how)

PlayResult result = audio.Play(source, new PlayOptions(Gain.Unity, Pan.Centre, loop: false, startAt: TimeSpan.Zero));
// Started(voice) | NoVoiceFree | OverBudget
audio.Pause(voice); audio.Resume(voice); audio.Seek(voice, TimeSpan.FromSeconds(12)); audio.Stop(voice);
audio.SetGain(voice, Gain.Of(0.5f)); audio.SetPan(voice, Pan.Of(-0.3f));

audio.Update();                     // once a frame, on the engine's thread: sends what was asked, takes in what happened
VoiceState now = audio.StateOf(voice);
// Starting | Playing(heard) | Paused(heard) | Seeking(to) | Ended | Failed(why) | Gone
AudioOutputState output = audio.Output;
// Idle | Opening | Running(device, rate, latency) | Lost(reopening) | NoDevice(why) | Failed(why)
```

- **`Update`** is the only place state moves: it hands what was asked since the last one to the mixer, reads what the
  audio threads published (below) and makes one snapshot that every `StateOf` and `Output` reads until the next. So a
  frame reads one coherent state. Its owner calls it each frame, as it draws.
- **What is asked is a desired state, not a list of commands.** Each voice slot has one record of what is wanted: the
  transport (playing, paused or stopped; stop is final), the newest seek asked with its serial, gain and pan, and the
  play's own serial. It reaches the mixer through the slot's **triple buffer**: `Update` writes the back copy and swaps
  it with the middle (`Interlocked.Exchange` on one word holding the indices and a fresh bit, a full fence either way,
  so it holds on ARM64 as on x64); the mixer, as it renders, swaps the middle with its front only when fresh. Neither
  ever waits or touches the copy the other holds, the newest always wins, and nothing piles up however long the mixer
  is away (opening, stalled). The mixer applies the seek before the transport, so a seek while paused stays paused, and
  acts on a seek only when its serial is newer than the last it applied.
- **What comes back can't be lost or block.** The same, the other way: per slot the mixer publishes the voice's state
  and position heard through a triple buffer, each render, so `Update` always reads a whole, recent report and the
  previous one stands if none is fresh. An end or a failure also sets the slot's terminal word once (`Interlocked`), so
  it is never missed. The output's state is one triple buffer the control thread writes. There are no queues between
  the engine's thread and the audio threads.
- **`Voice`** is (engine id, slot, generation). Another engine's handle, or one whose slot was reused (its generation
  moved on), reads `Gone` and its commands do nothing. A voice that ended or failed keeps saying so until its slot is
  reused. A slot is free again only when the mixer has marked it terminal, the worker has acknowledged releasing its
  decoder and ring, and an `Update` has seen the end; `Play` takes the least recently freed slot.
- **`AudioSource`** is immutable and may be played by many voices at once, each with its own decoder state over it.
  The opener copies the bytes (after checking them against the compressed limit, 256 MB), so the caller can't change
  what plays; a file source (`AudioSource.OpenFileAsync`, after
  the first slice) reads by position (`RandomAccess.Read` on one handle), so voices never share a cursor; the handle
  closes when the source is disposed and no voice still plays it. A read that fails mid-play fails that voice with
  `Io(why)`, never `Malformed`.
- **Opening** (identifying, reading headers, building MP3's frame index, finding Vorbis's length) runs on the thread
  pool, cancellable, at most two at a time per opener, so switching assets quickly drops the stale open. The opener
  holds `AudioOpenLimits` (immutable: compressed size, channels, rates, length, a decoder's working memory); a decoder
  past a limit throws its `…LimitException`, which is `TooLarge(limit)`, never `Malformed`.
- **Types.** `Gain` (linear, finite, 0 to 4, `Gain.Of` clamps and rejects non-finite), `Pan` (−1 to 1),
  `SampleRate` (8 to 192 kHz), and inside, `SourceFrame` and `OutputFrame` (`long`), never mixed. Every state is a
  closed record switched on exhaustively, the last arm throwing (coding rule 1).
- **Limits** (`AudioEngineOptions`): 16 voices (64 allowed); one budget, 48 MB, for what voices hold: rings, each
  decoder's working memory (Vorbis's setup counts), resampler tables (one per source rate playing, at most 8 rates, so
  at most 8 tables at any output rate). A table and each voice's resampler are counted at the most they can hold at
  any output rate (the longest filter, downsampling to 8 kHz: about 0.7 MB for 44.1 kHz, 3 MB for 192 kHz), so what a
  voice holds is fixed when it starts and no change of output moves the count; the worker, which builds them, lets go
  of every resampler for an old rate before it builds any for the new; sources of 1 to 8 channels, 8 to 192 kHz, at most 2 hours. A source past a limit fails at open; a `Play` past
  the voices or the budget is `NoVoiceFree` or `OverBudget`.
- **Releasing the device.** The output opens at the first `Play`: `Update` sees a voice wanted while the output is
  `Idle` and signals the control thread, which opens it; until it renders, the mixer belongs to the control thread,
  voices say `Starting`, and their wanted state waits in their records. It closes after 30 s with no voice playing, so
  one preview doesn't hold headphones until the app quits.
- **No device.** When the device is lost, voices hold where they were heard (`Output` is `Lost`, then `NoDevice` if
  none opens) and play on from there when one returns; their time doesn't move while nothing can be heard.
  `AudioEngineOptions.WhenSilent = RunOn` instead lets time run without a device (a game's clock, a headless test), by
  `NullOutput`.

## Threads and what each owns

| Thread | Owns | Talks through |
|---|---|---|
| The engine's (UI) | Wanted states, the snapshot | The slots' triple buffers both ways and terminal words; the output's record |
| Decode worker (`zgf-audio-decode`) | Every voice's decoder, resampler state and the writing end of its ring | Mailboxes from the mixer (seeks, releases); each voice's ring (blocks); release acknowledgements |
| Output | The mixer, while the gate (below) admits it: the OS's callback (Core Audio) or our loop (WASAPI, Pulse, ALSA) | Rings (reading end); mailboxes to the worker; the slots' triple buffers |
| Control (`zgf-audio-control`) | Opening, closing and reopening devices, and the mixer while no output renders; device notifications land here as a signal | The gate; the output's record; teardown threads it supervises |

The mixer asks the worker through **per-slot mailboxes**, not a queue: each slot's record holds the newest seek asked
(its epoch, target and loop) and a release flag that, once set, stays set; the mixer writes it through the slot's
triple buffer to the worker and sets the slot's bit in a 64-bit word (`Interlocked.Or`); the worker, each round, takes
the word (`Interlocked.Exchange` to 0) and reads the slots it names. However long the worker stalls, a slot holds one
request, the newest, and a release is never lost. OS device callbacks never write anything but the control thread's
signal. The worker's failures reach the mixer as a block (below), so it has
no other way in.

**Rings carry blocks, not a stream.** Each voice's ring is a fixed set of blocks of up to 1,024 output frames, each
stamped with the voice's **epoch**, the engine's **format generation**, its valid frame count, the source position at
its first frame and its step per output frame, and a kind: audio, end of source, or failed (with why). The position is
**unwrapped**: source frames consumed since the epoch began, in fixed point with 32 bits of fraction, never going back
at a loop; the epoch carries its loop (start and end), so where in the file a frame is, is
`start + (unwrapped − start) mod (end − start)` once past the end. So a block may span any number of wraps, and a
one-frame loop costs no more blocks than a long sound. **A block never spans the source's end**: the worker ends it
there, short. The worker writes, the mixer reads; neither ever
resets the other's index. A seek bumps the epoch: the mixer ramps the old audio out over 5 ms from blocks it already
holds, asks the worker for the new place under the new epoch, and drops every block of an older epoch it meets. A late
block of an old seek is dropped the same way.

**The worker decodes, folds and resamples.** It turns a source into stereo float at the mixer's rate: decode, fold to
stereo (below), resample, write blocks. So the output thread only copies, gains, pans, sums and clamps. It works in
**rounds**: each round serves every voice that needs work at most one quantum (a block, or a slice of a seek's preroll),
least buffered first; so a seeking voice whose ring stays empty can't take every turn, and one expensive seek doesn't
starve the rest. Rings hold half a second (a quarter while over half the budget is used).

**The gate.** No OS promises that stopping a stream means its callback has returned (Core Audio's
`AudioOutputUnitStop` and `AudioUnitUninitialize` don't), so every output reaches the mixer only through a gate the
engine owns: a state word (open, closing, closed) and a count of renders in flight. A render enters (`Interlocked`
increment), and touches the mixer only if the gate is open; otherwise it writes silence; then it leaves. To take the
mixer away, the control thread sets closing and waits for the count to reach zero (spinning briefly, then sleeping, up
to 2 s). Only then is the mixer someone else's. A late callback, however late, finds the gate closed and writes
silence: its context (the `GCHandle` behind its user-data pointer) is kept alive until the callback and listeners are
removed and the unit or stream disposed, and forever if teardown never returns.

**If the count never reaches zero**, a render is stuck inside the mixer (the render core doesn't wait, so this is a bug
or a suspended thread). Closing admits no one new, but can't revoke one already in: so the mixer and everything it
reaches (rings, sources, decoders) are **kept forever and given to no one**; every voice becomes `Failed`, `Output`
`Failed(why)`, and the engine plays nothing more. The app may start a new engine.

**Handing the mixer over.** The mixer belongs to exactly one output at a time, or to the control thread. To change
outputs (device lost, default changed, idle close, rate change), the control thread closes the gate, then tears the old
output down, then opens a new one and gives it the mixer through a new gate. Every voice not yet ended is then
re-seeked, under a new epoch, to **what it should play next**: a seek asked and not yet heard, to its target; a voice
starting and not yet heard, to its `StartAt`; otherwise to where it was heard, so what was rendered to the old device
but not heard is played again, not lost. If the rate changed, the **format generation** moves on, the worker
rebuilds resamplers for it, and the mixer drops any block of an older generation, so no block made for the old rate is
ever played at the new.

**Deadlines.** A blocking native call can't be abandoned by the thread inside it, so every native teardown runs on a
thread the control thread **supervises**, waiting 2 s, never on the control thread itself. Which thread is the OS's
rule: WASAPI's objects are released, and `CoUninitialize` called, on the output thread that made them (`IAudioRenderClient`
and `IAudioClock` must be released on the thread that got them), so that thread tears itself down and is the one
supervised; Pulse's and ALSA's handles likewise by their own loop threads, the only ones that touch them; Core Audio's
unit and notification unregistering, which have no such rule, on a teardown thread of their own. Every join is waited
on the same way. One that doesn't finish is abandoned: the gate is already closed so it can't reach the mixer;
its thread, handles and context are left alive and reachable (leaked, not freed), and `Output` says `Failed(why)`. A
decode worker that doesn't join keeps its rings and decoders: they are never freed.

**Shutdown**, in order: the gate closed (if renders never leave, as above); the output torn down (watched);
notifications unregistered (watched); the control and decode threads signalled and joined (watched); then only what no
abandoned thread can reach is freed: rings and decoders if the worker joined, native objects if their teardown
finished; native libraries left loaded.

**A voice's phase.** In the mixer each voice is in exactly one phase, an exhaustive switch everywhere it is read:
`Waiting` (its epoch asked for, nothing of it mixed; it starts at its first block if wanted playing, holds if not),
`Sounding`, `Fading` (to silence, then pause, seek or stop), `Holding` (paused, its place kept), `Finished` (its source
ended or it was stopped: nothing more is mixed) and `Done`. Apart from the phase, it keeps only the last output frame
it mixed on this output. Each request (stop, seek, pause, resume) is one transition from each phase; what a voice
reports, whether it needs the output (so whether the device may be let go) and when it ends are each read off the
phase in one place, and a voice ends in one place only: `Finished`, and all it mixed heard. Detached, fades complete
at once and a stop ends; a hand-over turns each phase into what to play next (above).

## What is heard, when (the timeline)

The mixer keeps a history of **segments** per voice: for each run of output frames, the output frame it began at,
its epoch (and so its loop), its length and its unwrapped source position and step. A block that continues the last
segment (same epoch and step, its position where the last one's ends) **extends it** rather than adding one, so
segments count discontinuities (seeks, underruns, ends), not blocks, and a one-frame loop is one segment. The history
is sized when the output opens to cover 2 s at its rate with every segment a separate block (`2 × rate / 1,024`, so
375 at 192 kHz) plus 32; full, the oldest is dropped and counted, and a position older than the history shows the
oldest held. The output reports which
output frame is being heard now, each against its own clock, the mapping restarted whenever its stream restarts:

- WASAPI: `IAudioClock::GetPosition` (with its QPC time), scaled from its frequency.
- Core Audio: frames rendered less the latency, in the output's frames: the device's latency, safety offset and I/O
  buffer and its first stream's latency (frames at the **device's** rate, `kAudioDevicePropertyNominalSampleRate`,
  converted), and the unit's own (`kAudioUnitProperty_Latency`, seconds). Read as the output opens, and again (off the
  control thread) after it starts and whenever the buffer size, latency or safety offset says it changed; never in the
  callback. Accurate to about one I/O buffer, since what is heard is taken as the buffer's start throughout it; the
  callback's `AudioTimeStamp` host time would place it within the buffer, and is the refinement if previews ever need
  it.
- PulseAudio: frames written less `pa_simple_get_latency`.
- ALSA: frames written less `snd_pcm_delay`.
- None: frames rendered, on a clock.

`StateOf` maps the frame heard back through the segments to the source position heard, then through the epoch's loop
to the place in the file. **Seeking** is two things kept apart: whether the seek is ready (its first block is in the
ring) and what is heard. A playing voice says `Seeking(to)` until the new epoch's first block is heard; a **paused**
voice's seek ends when it is ready, saying `Paused(at: to)`, since nothing will be heard until it plays.
`Paused(heard)` holds where the ramp-out was heard; `Ended`
comes when the last frame is heard, not when it was mixed; an empty source ends at once. An underrun (the ring dry)
plays silence, is a gap in the segments, and doesn't move the source on. A loop's wrap is no boundary: the epoch's
loop maps the unwrapped position, so time heard goes back to the loop's start exactly when it is heard. The resampler's delay is accounted for in each block's
source position. A reported latency longer than the history (it shouldn't be) shows the oldest position held and
counts it. Where an OS reports latency short (some Bluetooth), the time runs ahead by the difference; said, not fixed.

## Signal

- **Format**: the mixer is 32-bit float stereo at the output's rate (WASAPI's mix format's rate; the device's own rate for
  Core Audio, 48 kHz where that is past 8 to 192 kHz; 48 kHz for PulseAudio and ALSA, which convert to the device).
- **Channels**: a source's channels are named first (a WAV's speaker mask; Vorbis's order from its spec for 1 to 8;
  else mono and stereo only), then folded to stereo by fixed matrices for mono, stereo, 3.0, quad, 5.0, 5.1, 6.1 and
  7.1 (ITU-R BS.775 coefficients, LFE dropped). More than two channels in no known layout is `Unsupported(layout)`.
- **Ramps**: start, stop, pause, resume and seek ramp over exactly 5 ms with a raised cosine; gain and pan changes
  glide over the same 5 ms. A seek is: old out, a gap while the new place decodes, new in. A **loop** is no seek: the
  worker reads on from the start into the same epoch, the resampler running straight through, so the loop is as
  seamless as the file's own ends (gapless where the source is).
- **No limiter yet.** The sum is clamped to ±1 and clamps are counted. One voice at unity gain passes untouched but for
  resampling. A limiter is designed with interface sounds.
- **Resampler** (`Resampler`): polyphase windowed sinc, built per (from, to) pair on the worker, never on the output
  thread, one per source rate playing (8 at most, counted in the budget at their most). Cutoff at 0.45 of the lower of the two rates; as proposed, to be
  settled by measurement: Kaiser β 9, 32 taps a side scaled by from/to when downsampling, 512 phases with linear
  interpolation between them, float tables. History carries across blocks; the end is flushed with zeros. **A seek
  primes it**: the worker decodes the filter's half-length of source frames before the target (beyond the decoder's
  own preroll, which the decoder discards itself) and runs them through, keeping none of the output. Required, at
  44.1→48, 22.05→48, 48→44.1 and 192→48 kHz: passband within ±0.1 dB up to 0.4 of the **lower** of the two rates;
  images (upsampling) and aliases (downsampling) each under −80 dB; output identical however the input is split into
  calls; and a seek's output matching resampling from the target with full history, within 1e-6.

## Outputs (`ZGF.Audio/Platforms/`)

One seam, `IAudioOutput`: open the default device, say its rate and latency, render the mixer, report the frame heard,
report loss; chosen once at `Start` as `WindowPlatform` chooses. Each output reaches its OS through a thin calls seam
(`IWasapiCalls`, `ICoreAudioCalls`, `IPulseCalls`, `IAlsaCalls`) so its protocol is tested against scripted fakes
without hardware. Interop as the framework does it: `LibraryImport` or function pointers, COM through its vtable,
callbacks `UnmanagedCallersOnly`. Every callback gets the engine's context through its user-data pointer (a
`GCHandle` the engine holds until the callback can no longer run) and catches everything: an exception escaping into
native code would end the process, so one becomes `Failed(why)` and silence.

- **Windows 10 or later, WASAPI shared mode, event driven** (`Output/Wasapi/`). Everything WASAPI makes is made, used
  and released on the output's own thread (`zgf-audio-wasapi`): `CoInitializeEx` (MTA), MMCSS "Pro Audio";
  `IMMDeviceEnumerator`, the listener registered before the default is read, so a change from then on is seen; the
  default render endpoint (`eConsole`; none is `NoDevice`) and its friendly name → `IAudioClient::Initialize` (shared,
  `EVENTCALLBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`, both durations 0, our format: float stereo at the mix
  format's rate, 48 kHz where that is past 8 to 192 kHz, which Windows maps to the device's channels and mask) →
  `GetBufferSize`, `SetEventHandle`, `IAudioRenderClient`, `IAudioClock` and its frequency. The control thread waits
  5 s for that answer and again for the start, never calling WASAPI itself; an open that doesn't answer in time is
  abandoned and releases what it made when it does. Starting fills the buffer with silence, then `Start`; each event:
  `GetCurrentPadding`, the clock's position, render buffer size less padding. What is heard is the clock's position
  (scaled from its frequency) less the silence it began with; `Latency` is the buffer and `GetStreamLatency`. Any call
  failing while it plays (`AUDCLNT_E_DEVICE_INVALIDATED` when the device is removed, disabled or its format changed),
  or no event for 2 s, makes it lost, and the control thread reopens. Closing sets a stop event the loop also waits
  on; the thread then stops the stream, unregisters, releases and calls `CoUninitialize` itself, watched for 2 s.
  **`IMMNotificationClient`** is a COM object we build (`EndpointListener`): native memory holding a vtable of
  `UnmanagedCallersOnly` functions, `QueryInterface` answering `IUnknown` and `IMMNotificationClient` only, an
  `Interlocked` reference count, freed when it reaches zero, and held by the output from
  `RegisterEndpointNotificationCallback` until after `UnregisterEndpointNotificationCallback` returns (registration
  doesn't hold it). Its callbacks only mark the output lost on a new default for `eRender`/`eConsole`, writing to an int
  of native memory never freed, and return at once.
- **macOS, Core Audio's default output unit** (`kAudioUnitSubType_DefaultOutput`, which follows the system's default;
  `Output/CoreAudio/`). On the control thread: the unit's current device, its nominal rate (8 to 192 kHz, else 48 kHz),
  its latency in frames (the device's latency, safety offset and buffer, and its first output stream's latency) and
  name, each listened to before it is read (the default device before the unit is even made), so a change at any
  moment after is seen; stream format on the **input** scope, element 0, linear PCM float, packed, interleaved, 2
  channels, **at the device's own rate**, so the unit converts only channels and our resampler is the only one; render callback set;
  `AudioUnitInitialize`; the latency read; then, once the mixer is attached and the gate open, `AudioOutputUnitStart`,
  and the latency read again (starting may change the device's buffer). The callback renders whatever frame count it
  is asked for straight into Core Audio's buffer (the mixer needs no scratch of its own), only as many as the buffer
  holds; a buffer list that isn't one interleaved stereo buffer is silence, flagged as such. What is heard is what was
  rendered less the latency, counted at the device's rate and converted, plus the unit's own. Listeners (the system's
  default output device; the device's nominal rate and whether it is alive) make the output lost; the device's buffer
  size, latency and safety offset have the device's latency read again (`IOutput.Refresh`, each control step, which
  only starts it): on the thread pool, one read at a time, touching only the device and never the unit, so a stalled
  call never holds up closing or reopening and a late result after the output is let go of is dropped; a failed read
  keeps the last good value and is tried again after a second. The unit's own latency is read once, as it opens; properties Core Audio passes that weren't listened for are ignored. A lost output is closed and the control
  thread opens a fresh one, which the hand-over continues from where each voice was heard; the device's processor overload is counted (`Discontinuities`), and a jump in the callback's
  sample time too (`ClockJumps`). The listeners write only to a small block of native memory, never freed (Core Audio
  doesn't say when a removed listener has finished running), so a late one never touches freed memory. Every unit
  made, opened or not (a failed open too), is let go of the same way: on a thread of its own, unlistened, then stopped
  and uninitialized if it was initialized, then disposed; a call that never returns (`coreaudiod` hung) is abandoned
  after 2 s. The handle the callback finds the output by is freed only when the dispose returned success, since only
  then can the callback not run again; otherwise it is kept for good, so a late callback finds a shut gate and plays
  silence. A unit that won't start is closed and tried again after the usual wait, not at once.
  Reached through `AudioToolbox`, `CoreAudio` and `CoreFoundation` by their paths in `/System/Library/Frameworks`, as
  `MacOsWindowPlatform` reaches `libobjc`, every argument blittable. Output needs no permission or entitlement (only
  input would).
- **Any output's callback** renders through the `Renderer`, which never throws: an exception from the mix becomes
  silence and a fault the control thread sees (the exception kept as it is; its words are made on the control thread), and it fails the engine with that reason (`Failed(why)`), as a render
  stuck in the gate does. Out of the callback it would escape into native code and end the process.
- **Linux, PulseAudio else ALSA.** `libpulse-simple.so.0`: `pa_simple_new` (float32le, stereo, 48 kHz, a 40 ms target
  length); `pa_simple_write` on our thread, the only thread that touches the handle. Its calls can block on a server
  that stops answering, so the gate and the deadline (above) are what bound shutdown: the loop renders only through
  the gate, and a write that never returns leaves its thread and handle abandoned, not freed under it. Where it routes
  is the server's policy; it says nothing of devices changing, so a failed write is a loss, retried on the timer. If the
  library is missing **or connecting fails**, `libasound.so.2`: `snd_pcm_open("default")`, `snd_pcm_set_params`
  (float LE, interleaved, 2 channels, 48 kHz, soft resampling, 50 ms), then `snd_pcm_get_params` for what was granted;
  `snd_pcm_writei` looping over partial writes; `-EINTR` again; `-EPIPE` `snd_pcm_prepare`; `-ESTRPIPE`
  `snd_pcm_resume` again while it says `-EAGAIN`, waiting 100 ms between tries (cancellably), `snd_pcm_prepare` only if
  resume fails; `-ENODEV` reported to the control thread, which asks the loop to close and reopen. A prepare drops what the device held: the mapping
  of frames written to frames heard restarts from `snd_pcm_delay` after it, and the frames dropped are counted.
  Neither library: `NoDevice`.
- **None** (`NullOutput`): renders on a timer at 48 kHz, so voices move and end silently. Chosen by
  `AudioEngineOptions.Output = OutputChoice.None` (tests, headless), or when no device opens and
  `WhenSilent = RunOn`; otherwise no device means voices hold (above).

A device that can't be opened or is lost becomes `NoDevice(why)` or `Failed(why)`; the control thread tries the default
again on a device notification (Windows, macOS) or every 5 s, doubling to 60 s (Linux, and after failures anywhere).

## Real time, honestly

The **render core** (the mixer's render function) never allocates, locks, logs or waits; that is tested. The loops
around it do wait: WASAPI on its event, Pulse and ALSA in their writes. A garbage collection that blocks still stops
the output thread; allocation-free code doesn't prevent that, only a buffer long enough to ride it out. So what is
counted is kept apart, and named for what it shows, not more:

- **Starvation**: a voice's ring dry when rendered (the worker behind). Certain.
- **Confirmed discontinuities**: ALSA's `-EPIPE`; Core Audio's processor overload notification
  (`kAudioDeviceProcessorOverload`).
- **Risks seen**, never taken as proof: WASAPI's padding at 0 when we wake (empty then, not necessarily heard; not
  counted yet, as no counter says it); a jump
  in Core Audio's sample times (which may be a restart); **clock anomalies**: WASAPI's `IAudioClock` position unmoved
  across three wakes in a row while QPC moved three periods or more, not counted in a stream's first 100 ms (the API
  allows equal readings and a start at zero, and a clock that moves proves nothing either).
- **Render time** per call, as a histogram (not built yet: step 2 counts gaps and clock jumps only).

Every baseline restarts when the stream does. Pulse reports none of these. Checked by hand: a sound previewing while
the app decodes pictures and forces full collections; only the confirmed counts and starvation decide whether
buffers grow.

## Decoders

Each is a library of its own with no dependencies, as `PngSharp` is: `Identify(bytes)`, open, `Duration`, decode the
next frames into a caller's `Span<float>` of any size, `Seek(frame)`. Malformed input throws its own
`…FormatException`; input that is well formed but past a limit throws its `…LimitException`; cancellation asked for
throws `OperationCanceledException`; nothing else, and it never hangs. **Memory** is bounded where it is allocated,
not only from the header, each bound given by the caller's limits: MP3's index (16 bytes a frame; 2 hours is about
4.4 MB), Vorbis's setup (codebooks and floors) at most 4 MB, a Vorbis packet at most 1 MB, each a `…LimitException`
past it, which the opener turns into `TooLarge`.

- **WAV** (in `ZGF.Audio`): RIFF/WAVE with every chunk's extent checked against the file and its parent, odd sizes
  padded, unknown chunks skipped, `fmt ` before `data`, block alignment checked against channels and depth, truncated
  `data` read to what is there (and said: `Truncated`). PCM 8, 16, 24 and 32-bit, IEEE float 32 and 64,
  `WAVE_FORMAT_EXTENSIBLE` with its subtype (PCM or float) and valid bits checked and its speaker mask used. NaN reads
  as 0 and infinities as ±1. RF64, RIFX, ADPCM and µ-law: `Unsupported`.
- **MP3** — *superseded by [mp3-decoder.md](mp3-decoder.md)* (built 2026-12-08 inside `ZGF.Audio`, as Vorbis is, not as a submodule; the LAME tag found where LAME writes it; a frame cut by the end of the file, or damage with no frame after it, ends the stream `Truncated`). The original draft, kept for its history: Layer III of MPEG-1 (1,152 samples a frame), 2 and 2.5 (576); Layers I and II and free format
  `Unsupported`. ID3v2 (with its footer) and ID3v1 skipped; a Xing, Info or VBRI frame read for its LAME tag and not
  played.
  - **The index** is built at open by walking frame headers: per frame its offset, its main-data bytes (frame size less
    header, CRC and side information) and its `main_data_begin`. It is the timeline: length is its frames.
  - **Damage.** Where a header is bad, the walk resynchronises on the next header that a second, consistent header
    follows, within 64 KB (else the stream ends there, `Truncated`); the bytes between are not frames and not in the
    timeline, which is said (`Resynced`, counted). A frame whose header is good but whose CRC or main data fails decodes
    as silence of its own length. A frame changing rate or channels ends the stream there (`Truncated`).
  - **Gapless.** The decoder's own delay `D` is 529 samples, which a test proves against the reference decoder's
    alignment. Let `N` be the index's audio frames times samples per frame (1,152 or 576), not counting anything
    flushed. With a valid LAME tag, the samples kept are `[encoderDelay + D, N − padding + D)`, so the length is
    `N − encoderDelay − padding`; at the end the decoder is **flushed** (silent granules fed through) so the `D`
    samples still in its filters exist to be kept, and the end must lie within what the flush made available.
    `Gapless: true` only when all of it holds: the tag is valid, the Xing frame count matches the index, nothing was
    resynced or truncated, and the interval lies wholly within the PCM produced. Otherwise only `D` is trimmed from the start, nothing from the end, and `Gapless: false`; nothing is ever
    trimmed negatively or clamped into a claim.
  - **Seeking** to frame `t`: first the **granules** whose spectra `t`'s output depends on: its own and the two before
    it (the IMDCT's overlap comes from the one before, and the synthesis filter's 512 samples of history from that
    one's output, which in turn holds the overlap of the one before that), so in MPEG-1 the frame before `t`, and in
    MPEG-2 and 2.5 (one granule a frame) the two before. The earliest of those frames, `e`, must have its main data
    whole, so from `e` the index is walked back, adding up earlier frames' main-data bytes until they cover `e`'s
    `main_data_begin` (up to 511 bytes in MPEG-1, 255 in MPEG-2 and 2.5, which at 8 kb/s can be dozens of frames
    back); decoding starts there, every later frame finding its reservoir in what was just decoded, and everything
    before `t` is dropped. The bit-exact tests decide: if they show more granules matter, the count grows. Tested bit
    for bit against decoding from the start, at every frame of files that include MPEG-2 8 kb/s stereo, other low
    bitrates built to lean on the reservoir, and a file where `t − 1` needs no reservoir but `t − 2` does.
- **Vorbis** — *superseded by [vorbis-decoder.md](vorbis-decoder.md)* (decided with the user 2026-12-06: inside `ZGF.Audio`, not a submodule; a chained file is `Unsupported`; a missing or damaged page with the stream going on after it is `Malformed`, not silence). The original draft, kept for its history: Ogg pages (CRC checked), packets assembled across pages; Vorbis I as modern encoders write it
  and the fixtures cover: codebooks, floor 1, residues 0, 1 and 2, coupling, the inverse MDCT and windows. **Floor 0**
  (written by no encoder since 2000) is `Unsupported(Floor0)`, as is anything the fixtures don't exercise: nothing is
  claimed that isn't tested. The **first logical stream** (by its serial, from its BOS page) is the source; a chained
  file says `Chained: true`.
  - **Positions.** The source's frame 0 is its first sample to be played. The **raw start** is the granule of the
    first audio page that has one, less the samples its packets (and any before it) yield, from their block sizes and
    overlaps; it may be negative. The **played start** is `max(rawStart, 0)`: a negative raw start trims `−rawStart`
    samples from the front; a positive one is an offset into the stream's timeline, subtracted so playing still starts
    at 0. Length is the last granule (of that serial, not −1) less the played start (raw start −100 and last granule
    10,000 is 10,000 frames); the end is trimmed to it. A first audio page that is also the last: its granule is the
    end, the raw start taken as 0. Seek targets are in the same normalised frames.
  - **Seeking**: bisection over that serial's pages by granule (pages of granule −1 skipped), then the packet before
    the target decoded to prime the overlap and dropped.
  - **Holes.** A gap in page sequence numbers drops the packet across it and the overlap is primed again from the next
    (its first half discarded, as at a stream's start). The next page's granule says where the stream is: up to a second
    of gap plays as silence so the timeline holds; more ends the stream (`Truncated`). Counted either way.
  - Opus in Ogg is `Unsupported(Opus)`.
- **Verification**:
  - Fixtures are generated: our own signals (sines, sweeps, noise, silence, clicks, a loop that should be seamless)
    encoded by pinned encoders (LAME 3.100 at CBR, VBR and low bitrates; MPEG-2 and 2.5 rates; oggenc 1.4.2 across
    qualities, mono to 5.1), so we hold the rights to every byte; `fixtures/PROVENANCE.md` records each command.
  - Expected PCM in float from pinned reference decoders, generated by scripts kept beside the fixtures and run by
    hand, not in CI: `mpg123` 1.33's float output; for Vorbis, a small C program over libvorbisfile 1.3.7's
    `ov_read_float` (`oggdec` writes 8 or 16-bit only), its channel order normalised to ours. Compared within stated
    bounds: for MP3, the ISO 11172-4 full-accuracy figures (RMS under 2⁻¹⁵/√12, peak under 2⁻¹⁴), used as a
    differential bound, not a claim of certification; for Vorbis, 1e-5 peak against float output.
  - Seeking to many frames compared with decoding from the start; reads with spans of 1, 7 and 4,096 frames giving the
    same samples; EOF read again and again.
  - A **fuzzer** each, as `WebPSharp.Fuzz`, over sequences, not only whole decodes: identify, open, reads of random
    sizes, seeks, reads past the end, truncated files, cancellation; a watchdog fails anything over 10 s. Clean
    outcomes are its `FormatException`, its `LimitException`, and `OperationCanceledException` when the fuzzer asked
    to cancel; failures are any other exception, allocating past the bounds given, and decoding differently over
    different rented memory. A fixed-seed run is among the tests.

## Testing the engine

- **Deterministic.** The worker is stepped by the test (`DecodeWorker.Step`), time is a `TimeProvider`, and the
  scripted output is pulled by the test a buffer at a time.
- **Signal**: a known tone arrives at the gain and pan asked; the ramp is the raised cosine, frame for frame; a pause,
  resume and seek land where asked and are heard where the timeline says; a loop is sample-continuous, including loops
  shorter than a block; two voices sum; a clamp is counted; a dry ring is silence and doesn't move the source; an empty
  source ends; a partial last block ends where it should; an output clock restarting keeps positions right.
- **Hand-over**: a rate change while a voice is paused, one seeking and one starting: none plays a block of the old
  generation, each resumes where it was heard; a same-rate device change replays what was rendered but not heard; a
  late render after the gate closes writes silence and touches nothing.
- **Mailboxes**: the worker suspended while a voice is seeked a hundred times and others stopped: on waking it acts on
  each slot's newest seek once and on every release.
- **Reports and wants**: `Update` not called for 10 s while voices end: the ends are all there afterwards, and
  rendering never waited; `Update` called every frame for 10 s while the output opens or the mixer is stalled: the
  newest wanted state is the one applied, nothing grows; the triple buffers stressed from two threads, a writer
  suspended mid-write, on x64 and ARM64 (osx-arm64 in CI).
- **Timeline edges**: a one-frame loop heard through 200 ms of reported latency gives the right place; at 192 kHz,
  seeks every 50 ms heard through 500 ms of latency map right, and overflowing the history is counted; a paused seek
  ends as `Paused(at: to)`; a hand-over with a seek asked and not heard plays from the seek's target, and one with a
  voice starting plays from its `StartAt`.
- **Teardown**: a render held inside the gate past 2 s fails the engine and frees nothing; a teardown call that never
  returns is abandoned and the engine goes on; a worker that never joins keeps its rings.
- **Handles and states**: each state's case; another engine's handle and a reused slot are `Gone`; coalescing keeps
  the last gain and seek; `NoVoiceFree` and `OverBudget`.
- **Protocols**, against scripted calls that assert which thread calls them (WASAPI's objects only on the thread
  that made them): WASAPI's negotiated format, padding, invalidation mid-render and reopen
  failing; Core Audio asked for odd frame counts and a frame count over its maximum, a callback arriving after stop;
  ALSA's partial writes and each error; Pulse failing to connect then ALSA; a device change mid-voice keeping its place;
  shutdown finishing within its bound with a callback in flight.
- **No allocation**: the render core run 10,000 times with voices starting, seeking and ending,
  `GC.GetAllocatedBytesForCurrentThread` unmoved.
- **Platforms**: `ZGF.Audio.Sample --smoke` published with Native AOT and run on all four (win-x64, osx-arm64,
  osx-x64, linux-x64) in CI with `OutputChoice.None` and with the real output, which may be `NoDevice` there; warning-free.
  By hand on each: play, pause, seek, loop, eight voices, headphones in and out mid-sound, the default device and its
  rate changed in settings, the audio service restarted (Windows `audiosrv`, macOS `coreaudiod`, PipeWire), sleep and
  wake, Bluetooth; and on macOS, the app signed and packaged.

## Order of work

Each step ships its tests and docs.

1. **The engine with WAV, on scripted and null outputs.** API, `Update`, voices, mailboxes and triple buffers, the decode worker, rings and
   epochs, the timeline, the resampler, the mixer, WAV, `NullOutput`. The first slice's voice count and in-memory
   sources only.
2. **macOS output** and `ZGF.Audio.Sample`.
3. **RUN.world's Studio, first sound.** The submodule bumped; the app makes the engine and passes it to the studio
   through its host seam, calling `Update` each frame and disposing it at shutdown; an asset's page plays WAV with
   Play/Stop, seek and time on macOS, with opens cancelled on switching assets (a stale open never plays) and the voice
   stopped as the page, the pane or the game closes (the assets plan's step 5). Elsewhere the page says sound can't
   play here yet.
4. **Linux outputs.**
5. **MP3**, inside `ZGF.Audio` ([mp3-decoder.md](mp3-decoder.md)): decoder, index, gapless, seek, fixtures, fuzzer, benchmark.
6. **`VorbisSharp`.** The same.
7. **Later**: file sources, `AudioClip`, 64 voices measured, a limiter, buses; each with the use that needs it.

## Risks

- **The garbage collector on the output thread.** See "Real time, honestly": measured, not promised.
- **Writing Vorbis.** The largest piece. If it runs long, WAV and MP3 ship and Vorbis files say they can't play yet.
  NVorbis (MIT, managed) is the fallback to vendor rather than the plan.
- **Hand-built COM on Windows.** `IMMNotificationClient` and its lifetime are the riskiest interop; its protocol is
  tested against scripted calls and by hand on real hardware.
- **Linux variety.** Pulse, PipeWire, bare ALSA: each tried, `NoDevice` otherwise; checked on one PipeWire and one
  ALSA-only system.
- **Bluetooth** latency reported short makes the time run ahead; said, not fixed.
