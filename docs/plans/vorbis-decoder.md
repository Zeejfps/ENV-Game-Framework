# Plan v3: Ogg Vorbis decoder for ZGF.Audio

Grounded in `ZGF.Audio/AudioOpener.cs`, `AudioOpen.cs`, `AudioSource.cs`, `AudioEngine.cs` (`OwnBytes`), `Decoding/*`, `Engine/DecodeWorker.cs`, `Signal/StereoFold.cs`, `ZGF.Audio.Tests/WavTests.cs`. v2 folded in round-1 findings 1-17; v3 folds in round-2 findings (packet prefix, classbooks, single-entry books, floor index guard, spanning header pages, two-pass anchors, cancellation granularity, worker-failure tests).

## Constraints the existing code imposes
- `AudioSource.Frames` must be exact at open: `DecodeWorker.Feed` throws "The sound ended before its length said" if `Read` returns 0 early. Vorbis therefore derives its length at open from packet accounting, and the decoder stops on exactly that frame.
- Looping calls `Seek(0)`; voices call `Seek(at)` with any frame. Both are sample-exact; `Seek(0)` is O(1) plus one packet.
- `AudioSource` is immutable and shared; `NewDecoder()` is called on the decode worker per voice, **outside** the worker's `AudioFormatException` catch (`DecodeWorker.cs:94`). So the decoder constructor must be total: it only allocates buffers whose sizes were validated at open.
- `AudioEngine.OwnBytes` charges `DecoderBytes` **per voice**. So `DecoderBytes` stays strictly per-decoder working memory; shared state (setup, anchors) is bounded separately (see Memory).
- `IAudioDecoder.Read` promises floats in [-1, 1]; `WavDecoder` maps NaN to 0 and clamps. Vorbis does the same at its output boundary.
- Open's closed result set (`Opened`/`Unsupported`/`Malformed`/`TooLarge`, plus `OperationCanceledException` on cancel) via the existing three exceptions.
- No package dependencies (as JpegSharp/PngSharp).

## Domain types (Rule 1)
Internal `readonly record struct`s, never mixed: `OggOffset` (byte offset in the file), `Granule` (a validated non-negative granule; the raw `-1` "no packet ends here" is parsed at the page boundary into `Granule?`), `DecodedFrame` (position in the decoder's own output before trimming), and the existing public frame positions (`long` on `IAudioDecoder`, played frames). Conversions between them live in one place, `VorbisTimeline` (below), with checked arithmetic.

## Routing Ogg files
`AudioIdentify.OggKind` only sees the first page, so a file whose first BOS page is not Vorbis never reaches a Vorbis decoder. Change: every `OggS` file (`Vorbis`, `Opus`, `OtherOgg`) goes to `OggStreams.Discover`, which reads the group of BOS pages at the start (RFC 3533: all BOS pages of a group precede any non-BOS page) and decides:
- exactly one Vorbis stream in the group: open it; other (multiplexed) serials are skipped page by page;
- more than one Vorbis stream: `Unsupported("Ogg with several Vorbis streams")`;
- no Vorbis stream: `Unsupported` naming the first stream's codec (Opus / Ogg) as today;
- **chains**: after the selected stream's EOS, a new BOS page (any codec) starts a new link: `Unsupported("Chained Ogg")`. Pages of other serials from the *first* group that continue after the Vorbis EOS are multiplexed, not a chain, and are ignored. A BOS page appearing *before* the Vorbis EOS (not in the initial group) is `Malformed`.
`AudioIdentify` keeps its kinds; only the opener's routing changes, and opener-level tests cover "another codec's BOS first".

## Page validation (`Ogg/OggPage.cs`, `Ogg/OggStreams.cs`)
For the selected serial: capture pattern, version 0, no header-type bits beyond 0-2, CRC-32 (poly 0x04C11DB7, init 0, no reflection), lacing table within the file, page sequence numbers consecutive from 0, BOS only on page 0, EOS only on the last page, the continuation flag set exactly when the previous page ended in a 255 lacing value, non-`-1` granules non-decreasing, and a granule (not `-1`) exactly on the pages where a packet completes (RFC 3533: `-1` means no packet finishes on the page). Header pages: a page on which a header packet **completes** carries granule 0; a page on which no packet completes (the middle of a comment or setup header spanning pages) carries `-1`. The third header ends its page, so the first audio packet starts on a fresh page (Vorbis I §A.2).

Damage policy:
- A page of the selected serial that fails any check, with **no** valid page of that serial after it: the stream is **truncated** there. Its end is the last validated completed audio packet (a page with granule `-1` contributes only packets that completed on it).
- A failed or missing page (sequence gap) **followed by** a valid page of that serial: `Malformed`. Damage inside the stream (between its first and last valid page) counts whichever stream it belonged to, since it can't be told: so up to the stream's end the file is whole pages, and packet walking never resynchronises (decided in milestone 1's review).
- A stream starting after the Vorbis stream's EOS, whatever its serial, is a chain.
- A page numbered out of turn is `Malformed` wherever it is, even as the last page: it is evidence of a missing or reordered page, not of a cut. So is a Vorbis BOS page that fails a check. An empty EOS page after a page left a packet open ends nothing: the stream is truncated.
- Headers incomplete, or no completed audio packet: `Malformed`.
- A dangling packet (continued past the last valid page) is dropped and makes the source truncated.

## Bit reading (`Vorbis/BitReader.cs`)
LSB-first `ref struct` over a packet. `bool TryRead(int bits, out uint value)`; once a read runs past the end, the reader is **sticky at end-of-packet**: every later `TryRead` fails, including zero-bit reads (which succeed only before EOP). No numeric value is ever substituted. Each stage handles EOP itself:
- headers: EOP is `Malformed`;
- audio **packet prefix**, parsed by one shared function `VorbisPrefix.TryRead` used by both the timeline pass and the decoder: packet-type bit (must be 0), mode number (`ilog(modes-1)` bits, must be < mode count), and for a long-block mode **both** previous/next window flags. If any of these is missing (EOP) or invalid, the packet is **skipped**: no output, overlap history and `N_{k-1}` unchanged (libvorbis `OV_ENOTAUDIO` / `OV_EBADPACKET`). Zero-length packets are skipped the same way. Because both passes use the same prefix parser, `Frames` never counts a packet synthesis discards;
- floor decode: per spec §4.3.2 the channel's floor is "unused" (zero output for it), decoding continues with the next stage;
- residue decode: §8.6.2, what was decoded stays, the rest is zero, decoding goes on to inverse coupling;
- a Huffman code matching no entry in audio data is treated exactly as EOP at that point (libvorbis does the same).
So audio content never throws: `Read`/`Seek` throw `AudioFormatException` only for broken invariants (a bug), and corrupt-but-CRC-valid audio degrades to silence or noise, finite and clamped.

## Setup (`Vorbis/VorbisSetup.cs`, `Codebook.cs`, `Floor1.cs`, `Residue.cs`)
Identification header: version 0, channels 1-255 (> `MostChannels` is `TooLarge(Channels)`), rate via `SampleRate.TryOf` (out of range is `TooLarge(SampleRate)`, 0 is `Malformed`), block sizes 64-8192 with short <= long, framing bit. Comment header: walked in place by its length fields (vendor, count, each comment) to its framing bit, never materialised; running out of packet or a cleared framing bit is `Malformed`. Setup header, every count and index checked against the spec:
- codebooks: dimensions >= 1, entries >= 1; lengths for ordered and sparse forms (ordered runs must not exceed `entries`); the Huffman tree must be complete, except a book with exactly **one used entry** (dense or sparse): its length must be 1, each decode consumes one bit and either bit value selects that entry (Vorbis I erratum; libvorbis `sharedbook.c`), EOP propagates as usual; and a sparse book with **no used entry**, which libvorbis also accepts: it has no codes, so decoding from it is end-of-packet (decided in milestone 2's review); over-specified trees are `Malformed`; lookup types 0, 1, 2 (others `Malformed`); `lookup1_values` computed exactly in integers;
- floors: type 0 is `Unsupported("Vorbis floor 0")`; floor 1 partitions, classes, subclass books, X list with no duplicates (duplicate X is `Malformed`), at most 65 X values;
- residues: types 0/1/2, begin <= end, partition size > 0; the **classbook** exists and may have any lookup type (it decodes scalar classifications; lookup 0 is normal), and its dimensions are consistent with the classification count; **stage books** (the per-class, per-pass books that supply residue vectors) must exist and have lookup 1 or 2, else `Malformed`;
- mappings: type 0 only, coupling magnitude != angle and both < channels, reserved bits 0, mux values < submaps;
- modes: window/transform type 0, mapping index valid.
Cancellation: `ct` checked before each codebook, floor, residue, and inside the long loops of a single structure: every 64Ki codeword lengths parsed, every 64Ki Huffman entries built, every 64Ki VQ values expanded (each after a whole block, never before the first item, so tests can tell a periodic check from one at the start without timing). Walking past a large comment header is page skipping, covered by discovery's check every 256 pages.

## Memory (`AudioOpenLimits`)
Three bounds, each computed with checked `long` arithmetic **before** the allocation it covers:
- **Per-decoder** (`DecoderBytes`, checked against `MostDecoderBytes`, charged per voice by `OwnBytes`): overlap history (channels x longN/2 floats), PCM work (channels x longN), floor and residue scratch, IMDCT scratch, pending-output buffer, and a packet buffer sized to the **largest audio packet** seen at open (a pathological packet makes the source `TooLarge(DecoderMemory)` instead of an unbounded copy). `Read` allocates nothing.
- **Shared per source** (new public `AudioOpenLimits.MostSourceBytes`, default 16 MiB, new `AudioLimit.SourceMemory`): codebooks (lengths, Huffman tables, VQ value tables: type 2 is entries x dimensions, which can reach 2^40 and is rejected before allocating), floors, residues, IMDCT twiddles and windows for both block sizes, and the seek anchors.
- **Open-time peak**: temporary Huffman construction scratch and the discovery pass, counted against `MostSourceBytes` too. Headers are read in place across page segments, not assembled into copies, except the setup header, whose assembly is counted.
- Everything setup reading allocates goes through `SourceBudget` (`Array<T>`, `References<T>`, `TakeObject`), which takes the bytes, array header included, **before** allocating; temporaries are freed back. Discovery takes the same budget: its table of serial numbers grows through it (`Grow`, both old and new held while copying) and is freed once the stream is found. A test holds GC-measured allocation of discovery plus setup to what was taken.
This adds a public limit and enum value (API change, flagged below).

## Timeline (`Vorbis/VorbisTimeline.cs`)
One pass at open (after setup) walks every audio packet, reading only its mode number to get its block size `N_k` (shared function with the decoder, so the two can't disagree). Packet output: the first audio packet yields 0 frames; packet k yields `N_{k-1}/4 + N_k/4`. Skipped packets yield nothing and don't change `N_{k-1}`. `D_k` is the cumulative decoded frames after packet k.

From granules (vorbis-clip.txt): let the first page carrying a granule that is **not** EOS be page P with last completed packet k: `S = g_P - D_k`.
- leading discard = `max(-S, 0)` (decoded frames dropped from the start);
- origin = `max(S, 0)` (granule of played frame 0);
- decoded frame d maps to granule `d + S`; played frame f maps to decoded `f + discard`.
- libvorbis itself applies a leading trim inside the block whose page carries the first granule (block.c clamps it to that block), so its PCM for a stream starting before 0 keeps the early frames and drops others mid-stream, though `ov_pcm_total` agrees with the rule above. We follow the rule; the `start-trimmed` fixture is checked against its untrimmed source's reference from frame 300 (found in milestone 3's review).
- If the only granule-bearing audio page is EOS (a single-page stream) and `S < 0`, then `S = 0` and its granule is an **end** trim (libvorbis block.c). With `S >= 0` it is an origin as for any other page (libvorbisfile `_initial_pcmoffset`; found against the `start-offset` fixture during milestone 4).
End: with EOS page granule `g_E` and its last completed packet e: `g_E` must satisfy `D_{e-1} + S <= g_E <= D_e + S` (trim within the last packet's output, as libvorbis enforces); otherwise `Malformed`. `Frames = g_E - origin` (equivalently `D_e + S - trim - origin`, which equals `D_e - discard - trim`).
Middle granules: must be non-decreasing; timing comes from packet accounting, so a middle page whose granule disagrees with `D_k + S` is tolerated (libvorbisfile tolerates it), and never makes the source claim frames it can't produce.
Truncated: `Frames = D_last - discard` (last validated completed packet), `Truncated = true`, not gapless.
All in checked `long`; any overflow, negative `Frames`, or `discard > D_last` is `Malformed`. Duration: `Frames` against `Longest` computed in `decimal`/`Int128` before any narrowing; over is `TooLarge(Duration)`.

## Seeking (`VorbisTimeline` anchors)
An **anchor** is a packet k >= 1 together with the location (page index, segment index) of its predecessor k-1 and `D_{k-1}` (where k's output begins). Anchors are built in a **second** packet-accounting pass, after the first pass has fixed `Frames`, discard and trim, so the spacing is known up front: at least `max(4096, D_last / 65536)` decoded frames apart, plus one at the first audio packet. So anchor storage is allocated once at its final size (<= 65,537 anchors, ~1.5 MiB), counted in `MostSourceBytes` before allocation; the first pass allocates nothing per packet. Both passes check `ct` every 4096 packets walked, counted across the two (so a test can reach the second pass's check without the first's), and both are covered by cancellation tests. The anchor array and the timeline object are taken from the budget before they are made. The second pass reuses `VorbisPrefix` and must reproduce the first pass's `D_k` exactly (asserted). Anchors are found by packet starts, not page granules, so packets that begin several pages back and long runs of `-1` granules are handled.
`Seek(f)`: target `d = f + discard`; binary-search the last anchor with `D_{k-1} <= d`; position at packet k-1, decode it to prime overlap (discarding its output), then decode forward discarding `d - D_{k-1}` frames. `Seek(0)` uses the first-packet anchor and the leading discard. Seeks inside the end-trimmed last packet work because `Read` caps at `Frames`, not at a page.

## Decoding a packet (`VorbisDecoder.cs`, `Floor1.cs`, `Residue.cs`, `Imdct.cs`)
Spec §4.3 order: mode, window shape (long blocks read prev/next flags), per channel floor 1 decode recording `floor_used[ch]`; **nonzero propagation**: for each coupling step, if either channel's floor is used, both are marked as needing residue (`no_residue` cleared); residue decode per submap over that submap's channel bundle (`do_not_decode` from the propagated flags), residue type 2 interleaving explicitly; inverse coupling in **reverse** step order; floor curve x residue (channels whose original floor was unused output zero); IMDCT; window (with the Vorbis power-sine window for the transition shapes); overlap-add with the previous block, returning `N_{k-1}/4 + N_k/4` frames. Output finite-and-clamp at the boundary (NaN to 0, clamp to +-1).
**Where libvorbis is followed over a literal reading** (found in milestone 4 against hand-made streams libvorbis decoded): the overlap is shaped by the two neighbouring blocks' actual sizes (block.c `vorbis_synthesis_blockin`), not by a long block's window flags, which libvorbis reads and ignores; each block's right half is kept unwindowed until the next block's size is known. A book with no entry used decodes nothing without reading or ending the packet (`vorbis_book_decode` returns -1 untouched), so a floor using it is unused and the next channel reads on; as a residue stage book it adds nothing and the residue goes on (`vorbis_book_decodev*_add` return 0).
**Guards inside synthesis** (clamping the output is too late to prevent an out-of-range index), as libvorbis `floor1.c` keeps floor 1 (corrected in milestone 4's review: the first draft said values were clamped to the range, which libvorbis does not do and which would change the output of files it plays): the first two Y values are read raw (`ilog(range-1)` bits, so with multiplier 3 up to 127 for a range of 86) and predictions use them as they are; each reconstructed value is kept to 15 bits (`& 0x7FFF`, so one past 32767 wraps); only a point times the multiplier is kept to at most 255, where it indexes the 256-entry inverse-dB table (§10.1's literal values, held by `VorbisSynthesis`). The `synthetic-floor-extremes` fixture has libvorbis check both. Codebook entry numbers from Huffman decode index VQ tables only after the decode succeeded, so they are in range by construction. A residue classword at or past classifications^dimensions stops that residue (libvorbis res0.c); a residue whose classes have no stage book reads nothing, not even classwords; type 2 lays its partitions over the channels as libvorbis' `vorbis_book_decodevv_add` does, which differs from the spec's flat vector where a partition doesn't start or end on a whole round of channels.

## Wiring
- `AudioOpener`: every Ogg kind goes to `OggStreams.Discover` then `VorbisSource.Open`.
- New `AudioFormat.Vorbis` (public enum; grep consumers).
- `AudioSource` takes `gapless` as a constructor argument; `WavSource` passes `!truncated` (unchanged behaviour), `VorbisSource` passes `!truncated && hasEosGranule`. Removes the format check from the property.
- `StereoFold.ForVorbis(channels)`, built from an explicit per-channel speaker list (small refactor of `StereoFold` so `ForWav`'s mask path builds the same list). Vorbis I §4.3.9 orders: 1 M; 2 L R; 3 L C R; 4 FL FR RL RR; 5 FL C FR RL RR; 6 FL C FR RL RR LFE; 7 FL C FR SL SR RC LFE; 8 FL C FR SL SR RL RR LFE. Over 8 channels is already `TooLarge(Channels)` by `ChannelCeiling`.
- Cancellation checked every 256 pages in discovery and every 4096 packets in the timeline pass, plus the setup checks above.
- `ZGF.Audio.Sample` plays `.ogg`: its file picker takes `.wav` and `.ogg`, and `--smoke [--none] [file]` opens and plays a file to its end without a window (a tone without one), so the shipped binary can be checked on a real Vorbis file.

## Files (under `ZGF.Audio/Decoding/`)
`Ogg/OggPage.cs`, `Ogg/OggStreams.cs` (discovery, validation, segment walking), `Vorbis/BitReader.cs`, `Vorbis/VorbisSetup.cs`, `Vorbis/Codebook.cs`, `Vorbis/Floor1.cs`, `Vorbis/Residue.cs`, `Vorbis/Imdct.cs`, `Vorbis/VorbisTimeline.cs`, `VorbisSource.cs`, `VorbisDecoder.cs`. No shared "Ogg codec" interface until Opus is a second case (Rule 2).

## Milestones
1. Ogg pages, discovery, validation, segment walking. Opener routing.
2. BitReader + setup + memory accounting.
3. Timeline pass, `Frames`, truncation, duration.
4. Packet decode to PCM.
5. Seeking via anchors.
6. Wiring (`AudioFormat`, `Gapless`, `StereoFold`, sample app).
7. Fuzzing, integration, benchmark (44.1 kHz stereo >= 100x real time on one core).

## Testing
**Reference.** A small C harness `ZGF.Audio.Tests/Fixtures/tools/vorbis-ref.c` linked against libvorbisfile (pinned version, recorded) decodes with `ov_read_float` and writes `<name>.f32` (unclamped floats) plus `<name>.json`: channels, rate, `ov_pcm_total`, channel order, libvorbis version, and the exact command that produced the `.ogg`. Encoding uses `ffmpeg -c:a libvorbis` (pinned version recorded). FFmpeg's native Vorbis decoder is never used as the oracle. Fixtures and sidecars are committed; `make-fixtures.sh` reruns only to change them. Tests need neither tool.

**Hand-made decode streams** (`VorbisSynthetic.cs`): complete books, so audio packets are a prefix then random bytes; random block sizes and window flags; residue 0/1/2 with begin/end inside the block; four channels in two submaps with a chain of couplings; every floor multiplier; single-entry and empty books. `make-fixtures.sh` has the test project write them (`ZGF_WRITE_SYNTHETIC`) and libvorbis decode them; a test checks the committed files are still what the builders make.

**Synthetic streams.** A test-side `OggBuilder` (writes pages, recomputes CRCs, sets granules/sequence/flags freely) and `VorbisSetupBuilder` (BitWriter) produce hand-made streams; those with audio are also decoded by the harness at generation time for an oracle.

**Comparisons.** Decoder output with clamping disabled (an internal test hook) vs `.f32` within 1e-4; frame count == `ov_pcm_total` exactly. Separately, the public decoder's NaN/clamp policy on near-full-scale fixtures.

**Read helper.** Replaces `WavTests.ReadAll` pattern for Vorbis: asserts total read == `Frames`, `Position == Frames`, and a further non-empty `Read` returns 0 (twice). Read sizes are varied: 1 frame, prime frame counts, sizes straddling packet and block boundaries, and destination spans whose length is not a multiple of `Channels` (reads `Length / Channels` frames, the rest untouched); the concatenated output must equal a single large read.

**Cases.**
- Encoder fixtures: mono, stereo, every layout 3-8 with an isolated tone per speaker (checks `ForVorbis` folding per channel); 8 / 22.05 / 44.1 / 48 / 96 kHz; quality -1, 3, 10; shorter than one block; silence (unused floors); length not a multiple of a block.
- Prefix: one-byte packet in a stream with 33-64 modes holding only one window flag (skipped, not counted), invalid mode index (skipped), first bit 1 (skipped), zero-length packet (skipped); each checks both `Frames` and overlap continuity of the next packet.
- Timing: negative S (leading discard), positive S (origin), single audio page with EOS, end trim at both bounds and one past (`Malformed`), forged final granule greater than packets produce (`Malformed`), long runs of `-1`, packet spanning many pages.
- Transitions: short-short, short-long, long-short, long-long output counts.
- Floor guards (synthetic): initial Y values beyond the range for each multiplier, subclass-book values pushing amplitudes past 255; output finite, no exception.
- Decode paths (synthetic): asymmetric floor use within a coupled pair, multiple coupling steps, multiple submaps, residue 0/1/2, residue boundary begin/end, EOP mid-floor and mid-residue, invalid Huffman code in audio.
- Setup (synthetic): single-entry book and sparse book with a single used entry (length 1, one bit consumed, either bit value), length-0 single entry (`Malformed`), lookup-0 classbook with lookup-1/2 stage books (valid), lookup-0 stage book (`Malformed`), sparse book, over-specified tree, lookup 0/1/2, ordered run past entries, duplicate floor X, invalid coupling/mux, reserved bits, floor 0, oversize VQ table (`TooLarge(SourceMemory)`).
- Container: comment and setup headers each spanning three or more pages (middle pages granule `-1`), a header-completing page with a non-zero granule (`Malformed`), other codec's BOS first, two Vorbis streams, multiplexed unrelated stream continuing after EOS (not a chain), chain of two Vorbis links (same and different format), mixed-codec chain, page deleted / duplicated / reordered (CRC-valid), bad tail page (truncated), bad middle page (`Malformed`), header-only file.
- Seeking: every frame of a short fixture, random targets on long ones, block boundaries, inside the trimmed last packet, last frame, negative and past-end (clamped), seek after EOF, interleaved independent decoders on one source.
- Limits: just below / at / above `MostDecoderBytes`, `MostSourceBytes`, `MostChannels`, rate bounds, `Longest`; extreme granules.
- Cancellation: during discovery, codeword-length parsing, Huffman build, VQ expansion, both timeline passes; the opener's semaphore is released (a following open proceeds).
- Gapless: decode N loops and compare to the reference decode repeated N times (exact length, no inserted/missing frames). Engine-level loop seam at equal and different output rates through `AudioEngine`.
- Engine integration: CRC-valid corrupted audio plays finite output. Worker failure isolation (the path Vorbis content never reaches, but its invariant checks could): an `AudioSource` built in the test project (InternalsVisibleTo) around a fault-injecting `IAudioDecoder` that throws `AudioFormatException` mid-`Read`, played beside a good Vorbis voice: the faulty voice becomes `VoiceState.Failed`, the good one keeps playing sample-exact.

**Benchmark.** `VorbisBenchmarkTests` decodes `bench-stereo-44k-q6` (5 s of stereo noise under tones at quality 6, the most bits a second of the fixtures; its metadata kept, its 1.7 MB decode not) alone in its collection, best of seven runs after a warm-up: at least 100x real time where the decoder's assembly is JIT-optimized (about 250x at milestone 7 on an Apple Silicon core), and at least 40x in a debug build, whose JIT doesn't optimize (about 145x), as a guard against a slower algorithm. The bit reader reads a whole word where eight bytes are left (milestone 7: 190x to 250x).

**Fuzzing.** CRC-recomputing mutations of every fixture (payload bytes, lacing, granules) plus direct fuzzing of setup and audio packets through the builders. Assertions for valid limits and an uncancelled token: open yields one of the four results; `Read`/`Seek` never throw; output finite; each case terminates within a time bound; allocation after open measured by `GC.GetAllocatedBytesForCurrentThread` is zero in `Read`/`Seek`.

## API changes (Rule 3, level 2)
`AudioFormat.Vorbis`; `AudioOpenLimits.MostSourceBytes`; `AudioLimit.SourceMemory`; `AudioSource` constructor (internal) takes `gapless`. Consumers of `AudioFormat` and `AudioLimit` (switches in the sample and tests) are updated in the same change.

## Decisions taken
1. Chained Ogg: `Unsupported("Chained Ogg")`.
2. Bad page followed by valid pages: `Malformed`; bad tail: truncated.
3. Fixtures committed (~1-2 MB), generated by pinned tools.
4. Middle granules that disagree with packet accounting: tolerated (timing is from packets).
