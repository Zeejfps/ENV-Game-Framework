# MP3 decoder for ZGF.Audio

Status: **built** 2026-12-08. MPEG-1, 2 and 2.5 Layer III, inside `ZGF.Audio` (`Decoding/Mp3/`, `Decoding/Mp3Source.cs`),
as Vorbis is, not the `Mp3Sharp` submodule [audio.md](audio.md) first planned. No package dependencies.

## Opening (`Mp3Stream`)

- **What it is.** `AudioIdentify` already says MP3 for an ID3v2 tag or an MPEG audio sync at byte 0. The first header
  after the tags decides: Layer I and II are `Unsupported("MPEG Layer I")` / `("MPEG Layer II")`, a bitrate index of
  0 is `Unsupported("Free-format MP3")`.
- **Tags.** Every ID3v2 tag at the start (its footer counted; one running past the file is `Malformed`); at the end
  ID3v1, APEv2 (with its header where its flags say so) and Lyrics3 v2, in any order.
- **The first frame** is the first Layer III header within 64 KB whose frame is followed by another header of the same
  version, rate and channel count, or ends the audio. None is `Malformed`.
- **Xing, Info and VBRI frames** are not played. A LAME tag is read after the Xing fields: where LAME puts it, at
  4 bytes plus the side information's size even when the frame has a CRC (LAME 3.100 with `-p` does), else after the
  CRC. It is trusted only if its CRC-16/ARC over the frame up to it holds.
- **The index** is built by walking headers: per frame its offset, its `main_data_begin` and its own main data bytes
  (8 bytes a frame, grown through `SourceBudget`, so counted in `MostSourceBytes`; two hours at 48 kHz is about
  2.7 MB). Cancellation is checked every 4,096 frames, and a stream past `Longest` is `TooLarge(Duration)` before its
  index grows past what that allows.
- **Damage.** A bad header at a frame's place: the walk resynchronises on the next header that continues the stream
  and is followed by another, within 64 KB; the bytes between are not frames (counted as `Resyncs`, internal). No such
  header: the stream ends there, `Truncated` unless everything left is zero bytes (padding). A frame cut by the end of
  the file, or a stream of another rate or channel count going on from a frame's place, ends the stream, `Truncated`.

## Timeline and gapless

The decoder's own delay is 529 samples (what mpg123, ffmpeg and LAME's tag all assume). With `N` the index's frames
times 1,152 (MPEG-1) or 576:

- **Gapless**, when the LAME tag is valid, its Xing frame count equals the index's (LAME counts audio frames only),
  nothing was resynced or truncated, and delay plus padding fit in `N`: frames `[delay + 529, N − padding + 529)`. The
  end can pass `N` (padding under 529), so past the last frame the decoder runs one frame of silence through its
  filters (the flush).
- **Otherwise** only the 529 are trimmed, nothing from the end, and `Gapless` is false. MP3s too small to carry a LAME
  tag (8 kb/s, 16 kb/s at 11 kHz) are this case.

## Decoding (`Mp3Decoder`)

Per frame: side information, the bit reservoir (the last 511 bytes of main data kept), then per granule and channel
the scalefactors (MPEG-1 with scfsi; MPEG-2's partitions, including intensity stereo's own tables), Huffman big values
in three regions and count1 quadruples, requantization, joint stereo, short-block reordering, alias reduction, the
inverse MDCT with its overlap, frequency inversion and the polyphase filterbank.

- **What decodes as silence** (zero spectra, so the overlap and filterbank still carry the frame before through it):
  a frame whose CRC fails, whose side information is impossible (more than 288 big values, a switched window of block
  type 0), whose `main_data_begin` reaches past the reservoir or whose part 2 and 3 lengths run past its main data; a
  granule whose scalefactors run past its part 2 and 3. Every frame's main data still goes into the reservoir.
- **Huffman tables 4 and 14**, which no encoder may select, code zeros and read nothing, as mpg123 and ffmpeg have it. A
  count1 quadruple running past part 3 is dropped, as they drop it.
- **Reads allocate nothing** and give samples made finite and clamped; `ReadUnclamped` is the synthesis' own output
  for the reference comparisons. The shared tables (Huffman lookups, n^(4/3), the windows, the filterbank's) are built
  once, when the first decoder is made.
- **Speed.** The filterbank is vectorised across rows and output samples, never across a sum, so a value is summed in
  the same order at any vector width. About 590 times real time for 320 kb/s 44.1 kHz stereo in an optimised build,
  77 in a debug one; the benchmark holds it to 100 and 30.

### Where decoders disagree

mpg123 is the reference, and the decoder matches it within ISO/IEC 11172-4's full-accuracy bounds everywhere the
standard defines the result. Where it doesn't, ffmpeg was decoded too (by hand, not in the tests), and the decoder
follows the standard:

| Case | mpg123 | ffmpeg | Here |
|---|---|---|---|
| Joint stereo with the two channels' block types or mixed flags differing (13818-3 and 11172-3 require them equal) | stereo after reordering | stereo before reordering | before, as ffmpeg and minimp3 |
| MPEG-1 intensity position 8 to 15 (only a 4-bit scalefactor can hold one) | tan of angles past 90° | not intensity | not intensity |
| MPEG-2 intensity position equal to its width's largest value (13818-3: illegal) | intensity, unless it is 7 | intensity | not intensity, as minimp3 |
| MPEG-2 mixed block, intensity coded | positions where MPEG-1 lays them out | differs from both | 6 long bands then short bands from 3, as 13818-3 lays the scalefactors |

## Seeking

To frame `t` in frame `k`: decoding starts at the earliest frame whose granules `t`'s output depends on (the IMDCT's
overlap from the granule before, the filterbank's 16 slots of history from that one's output), so `k − 1` in MPEG-1
and `k − 2` in MPEG-2 and 2.5, and the samples before `t` are dropped. The reservoir is first filled with the main
data of the frames before that, back until it holds what reading from the start would (511 bytes, or every frame), so
a seek reads bit for bit what reading from the start reads, damaged frames included. At most three frames are decoded.

## Tests and fixtures

`ZGF.Audio.Tests/Fixtures/Mp3/make-fixtures.sh` (run by hand; it checks its tools' versions) makes our own signals,
encodes them with LAME 3.100 and decodes them with mpg123 1.33.0's float output, gapless: MPEG-1 at 32, 44.1 and
48 kHz, CBR and VBR, joint, plain and forced mid/side stereo; short blocks; MPEG-2 and 2.5 down to 8 kb/s; CRCs, no
reservoir, no LAME tag; full scale, silence, shorter than a frame; and a 320 kb/s benchmark file whose decode isn't
kept. Its regeneration is byte for byte. Hand-made streams (`Mp3Synthetic.cs`) cover what LAME never writes:
intensity stereo in MPEG-1 and 2, mixed blocks, every switched block type and scfsi, within the cases above where
decoders agree; a test checks the committed files are still what the builder makes, and another that illegal
positions leave their bands alone.

The tests compare every fixture with mpg123; seek to every frame edge of every fixture, and to every frame of four,
against reading from the start; open tags, junk, other layers, cuts, damage between frames, CRC failures, a format
change, a damaged LAME tag, a wrong Xing count, each limit and cancellation; play MP3 voices in the engine, looped
without a seam and resampled; fuzz every fixture's frames (bits flipped, frames dropped, repeated and swapped, junk
inserted, files cut) and random bytes after a header, each case bounded in time, finite, clamped and allocating
nothing; and check a decoder holds what its source counts.

## Not done

- Free format, Layer I and II.
- `Resyncs` isn't public: a source says only `Truncated` and `Gapless`.
- MPEG 2.5's 8 kHz mixed blocks follow ffmpeg's band layout (the long part is its first 6 long bands, the short from
  band 3); no encoder or fixture exercises them.
