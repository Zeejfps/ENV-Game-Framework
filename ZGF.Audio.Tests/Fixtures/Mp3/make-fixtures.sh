#!/bin/sh
# Generates the MP3 fixtures from our own signals, and each one's reference decode. Run by hand, not in CI; the outputs
# are committed, so the tests need neither tool.
#
# Pinned, and checked before anything is made: LAME 3.100 encodes; mpg123 1.33.0 decodes, gapless (its default, which
# trims the LAME tag's delay and padding and the decoder's 529 samples), into <name>.f32 (interleaved little-endian
# float32, unclamped) and <name>.json (channels, rate, frames, encoder, decoder, and the exact commands, quoted for
# the shell). A file without a LAME tag is decoded whole: mpg123 trims nothing from it.
set -eu
cd "$(dirname "$0")"
py="${PYTHON:-python3}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

fail() { echo "$*" >&2; exit 1; }
lame_version="$(lame --version | head -1 | sed 's/.*version \([0-9.]*\).*/\1/')"
mpg123_version="$(mpg123 --version | head -1 | cut -d' ' -f2)"
[ "$lame_version" = "3.100" ] || fail "needs LAME 3.100, found $lame_version"
[ "$mpg123_version" = "1.33.0" ] || fail "needs mpg123 1.33.0, found $mpg123_version"

quoted() { "$py" -c 'import shlex, sys; print(shlex.join(sys.argv[1:]))' "$@"; }

# make <name> <signal> <rate> <channels> <seconds> <output channels> <lame arguments...>
make() {
    name="$1" kind="$2" rate="$3" channels="$4" seconds="$5" out_channels="$6"; shift 6
    "$py" tools/mp3fixture.py signal "$work/$name.wav" "$kind" "$rate" "$channels" "$seconds"
    set -- lame --quiet --noreplaygain "$@" "$name.wav" "$name.mp3"
    made_by="tools/mp3fixture.py signal $name.wav $kind $rate $channels $seconds; $(quoted "$@")"
    (cd "$work" && "$@" && mv "$name.mp3" "$OLDPWD/")
    set -- mpg123 -q -e f32 -O "$name.f32" "$name.mp3"
    "$@"
    "$py" tools/mp3fixture.py sidecar "$name.json" "$name.f32" "$out_channels" "$rate" "LAME $lame_version" \
        "mpg123 $mpg123_version" "$made_by" "$(quoted "$@")"
}

# bench <make arguments...>: as make, keeping the sidecar but not the reference decode, which no test compares.
bench() {
    make "$@"
    rm "$1.f32"
}

# MPEG-1 at each rate, CBR and VBR, joint, plain and forced mid/side stereo.
make sine-stereo-44k sine 44100 2 0.5 2 -b 128
make sweep-stereo-48k-v2 sweep 48000 2 0.4 2 -V 2
make max-stereo-32k noise 32000 2 0.3 2 -b 320
make lr-stereo-44k noise 44100 2 0.3 2 -b 192 -m s
make ms-stereo-44k sweep 44100 2 0.3 2 -b 128 -m f
make vbr-stereo-44k-v0 sweep 44100 2 0.3 2 -V 0

# Short blocks, from clicks: block types 1, 2 and 3.
make clicks-stereo-44k clicks 44100 2 0.4 2 -b 160
make clicks-mono-24k clicks 24000 1 0.4 1 -b 48

# MPEG-2 and 2.5, down to 8 kb/s, where frames lean on the reservoir.
make noise-mono-22k noise 22050 1 0.5 1 -b 64
make tone-mono-11k sine 11025 1 0.5 1 -b 16
make low-stereo-8k sweep 8000 2 1.0 2 -b 8
make long-mono-8k sweep 8000 1 4.0 1 -b 8

# Frames with CRCs, frames without a reservoir, a file without a LAME tag.
make crc-stereo-44k sweep 44100 2 0.3 2 -b 128 -p
make nores-stereo-44k sine 44100 2 0.3 2 -b 128 --nores
make untagged-stereo-44k sine 44100 2 0.3 2 -b 128 -t

# Edges: full scale (decoded past ±1), silence, shorter than a frame.
make loud-stereo-44k square 44100 2 0.3 2 -b 128
make silence-stereo-44k silence 44100 2 0.3 2 -b 128
make short-mono-44k sine 44100 1 0.007 1 -b 128

# The benchmark's: five seconds of noise at 320 kb/s, the most bits a second.
bench bench-stereo-44k-320 noise 44100 2 5.0 2 -b 320

# Hand-made streams for the decode paths LAME never takes (ZGF.Audio.Tests/Mp3Synthetic.cs): written by the test
# project's builder, then decoded by mpg123 like the rest.
set -- dotnet test ../../ --filter "FullyQualifiedName~Mp3SyntheticTests.The_committed_stream_is_the_builders"
ZGF_WRITE_SYNTHETIC="$(pwd)" "$@" > "$work/synthetic.log" 2>&1 || { cat "$work/synthetic.log" >&2; fail "couldn't write the synthetic streams"; }
writer="$(quoted "$@")"
for name in synthetic-intensity-mpeg1 synthetic-intensity-mpeg2 synthetic-blocks-mpeg1 synthetic-blocks-mpeg2; do
    [ -f "$name.mp3" ] || fail "the builder didn't write $name.mp3"
    set -- mpg123 -q -e f32 -O "$name.f32" "$name.mp3"
    "$@"
    rate=32000
    case "$name" in *mpeg2) rate=16000 ;; esac
    "$py" tools/mp3fixture.py sidecar "$name.json" "$name.f32" 2 "$rate" "ZGF.Audio.Tests Mp3Synthetic.Make(\"$name\")" \
        "mpg123 $mpg123_version" "ZGF_WRITE_SYNTHETIC=. $writer" "$(quoted "$@")"
done
