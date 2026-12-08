#!/bin/sh
# Generates the Vorbis fixtures from our own signals, and each one's reference decode. Run by hand, not in CI; the
# outputs are committed, so the tests need neither tool.
#
# Pinned, and checked before anything is made: ffmpeg 8.0 with libvorbis 1.3.7 encodes (ffmpeg's own Vorbis decoder is
# never the reference); libvorbisfile 1.3.7 decodes, through tools/vorbis-ref.c, into <name>.f32 (interleaved
# little-endian float32, unclamped, in Vorbis's channel order) and <name>.json (channels, rate, frames, ov_pcm_total,
# decoder, encoder, and the exact command that made the file, quoted for the shell).
# Timing fixtures no encoder writes are rewritten by tools/regranule.py, which recomputes each page's CRC.
set -eu
cd "$(dirname "$0")"
tools="$(pwd)/tools"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Where libvorbis is installed (Homebrew's by default); ffmpeg links the same one.
prefix="${VORBIS_PREFIX:-/opt/homebrew}"
cc -O2 -I"$prefix/include" "$tools/vorbis-ref.c" -L"$prefix/lib" -lvorbisfile -lvorbis -logg -o "$work/vorbis-ref"

fail() { echo "$*" >&2; exit 1; }
ffmpeg_version="$(ffmpeg -hide_banner -version | head -1 | cut -d' ' -f3)"
vorbis_version="$("$work/vorbis-ref" --version)"
[ "$ffmpeg_version" = "8.0" ] || fail "needs ffmpeg 8.0, found $ffmpeg_version"
[ "$vorbis_version" = "Xiph.Org libVorbis 1.3.7" ] || fail "needs libvorbis 1.3.7, found $vorbis_version"

# The encoder's libvorbis must be the reference's own: ffmpeg's libavcodec has to link libvorbisenc from the same
# install (macOS: otool). A static or other libvorbis can't be told apart, so it's refused.
avcodec="$(otool -L "$(realpath "$(command -v ffmpeg)")" | awk '/libavcodec/ { print $1; exit }')"
encoder_lib="$(otool -L "$avcodec" | awk '/libvorbisenc/ { print $1; exit }')"
reference_lib="$(otool -L "$work/vorbis-ref" | awk '/libvorbis\./ { print $1; exit }')"
[ -n "$encoder_lib" ] || fail "ffmpeg's libavcodec doesn't link libvorbisenc, so its version can't be checked"
[ "$(dirname "$(realpath "$encoder_lib")")" = "$(dirname "$(realpath "$reference_lib")")" ] ||
    fail "ffmpeg encodes with $(realpath "$encoder_lib"), the reference decodes with $(realpath "$reference_lib")"
encoder="ffmpeg $ffmpeg_version, encoding with $(realpath "$encoder_lib") ($vorbis_version)"

# The sidecars' strings must stay JSON whatever a command holds.
escaped="$("$work/vorbis-ref" --escape "$(printf 'a\nb\tc"d\\e\001')")"
[ "$escaped" = '"a\nb\tc\"d\\e\u0001"' ] || fail "vorbis-ref escapes JSON wrongly: $escaped"

# The arguments, each quoted for the shell.
quoted() { python3 -c 'import shlex, sys; print(shlex.join(sys.argv[1:]))' "$@"; }

# The serial number is pinned so the same command writes the same bytes.
# encode <output.ogg> <ffmpeg input and codec arguments...>: sets $command to the exact command run.
encode() {
    out="$1"; shift
    set -- ffmpeg -hide_banner -loglevel error -y "$@" -fflags +bitexact -flags:a +bitexact -serial_offset 1000 -f ogg "$out"
    command="$(quoted "$@")"
    "$@"
}

# ref <name> <encoder> <how it was made>
ref() { "$work/vorbis-ref" "$1.ogg" "$1.f32" "$1.json" "$2" "$3"; }

# make <name> <ffmpeg arguments...>: encodes and decodes, recording the command.
make() {
    name="$1"; shift
    encode "$name.ogg" "$@"
    ref "$name" "$encoder" "$command"
}

# rewrite <name> <regranule.py arguments...>: rewrites a fixture's pages, recording the command.
rewrite() {
    name="$1"; shift
    set -- python3 "tools/regranule.py" "$@"
    "$@"
    ref "$name" "$encoder, then tools/regranule.py" "$(quoted "$@")"
}

tone() { echo "sine=frequency=$1:sample_rate=$2:duration=$3"; }

# Half a second of 440 Hz, stereo, 44.1 kHz, quality 0: the first fixture, used by the Ogg and setup tests too.
make sine-stereo-44k -f lavfi -i "$(tone 440 44100 0.5)" -ac 2 -c:a libvorbis -q:a 0

# Rates and qualities: different codebooks, residue types, block sizes and coupling.
make noise-mono-8k-qm1 -f lavfi -i "anoisesrc=color=pink:sample_rate=8000:duration=0.5:seed=1" -c:a libvorbis -q:a -1
make sweep-stereo-22k-q3 -f lavfi -i "aevalsrc=0.5*sin(2*PI*(100+4000*t)*t)|0.4*sin(2*PI*(300+2000*t)*t):s=22050:d=0.4" -c:a libvorbis -q:a 3
make sweep-stereo-48k-q10 -f lavfi -i "aevalsrc=0.6*sin(2*PI*(50+9000*t)*t)|0.6*sin(2*PI*(80+7000*t)*t+1):s=48000:d=0.3" -c:a libvorbis -q:a 10
make tone-mono-96k-q3 -f lavfi -i "$(tone 1000 96000 0.25)" -c:a libvorbis -q:a 3
make clicks-stereo-44k-q5 -f lavfi -i "aevalsrc=if(lt(mod(t\,0.05)\,0.001)\,0.9\,0)|if(lt(mod(t+0.025\,0.05)\,0.001)\,-0.9\,0):s=44100:d=0.3" -c:a libvorbis -q:a 5

# Lengths: shorter than one block; not a multiple of any block; silence (unused floors).
make short-mono-44k -f lavfi -i "aevalsrc=0.5*sin(2*PI*440*t):s=44100:d=0.002" -c:a libvorbis -q:a 3
make odd-length-stereo-44k -f lavfi -i "aevalsrc=0.5*sin(2*PI*330*t)|0.5*sin(2*PI*550*t):s=44100" -af atrim=end_sample=12345 -c:a libvorbis -q:a 3
make silence-stereo-44k -f lavfi -i "anullsrc=channel_layout=stereo:sample_rate=44100" -t 0.2 -c:a libvorbis -q:a 3

# Every layout from 3 to 8 channels, each channel its own tone (110 Hz times its number), so a channel's place is
# heard in it. ffmpeg's libvorbis writes Vorbis's order for these layouts.
layouts="3:3.0 4:quad 5:5.0 6:5.1 7:6.1 8:7.1"
for entry in $layouts; do
    channels="${entry%%:*}"; layout="${entry#*:}"
    expr=""
    for c in $(seq 1 "$channels"); do
        expr="$expr${expr:+|}0.3*sin(2*PI*$((110 * c))*t)"
    done
    make "layout-$channels" -f lavfi -i "aevalsrc=$expr:s=44100:d=0.1:c=$layout" -c:a libvorbis -q:a 3
done

# A file of several audio pages, the source of the timing fixtures below.
make long-mono-8k-q3 -f lavfi -i "aevalsrc=0.5*sin(2*PI*(200+300*t)*t):s=8000:d=3" -c:a libvorbis -q:a 3

# Timing: the encoder's own granules all moved, so the stream starts before 0 (a leading trim, set by its first audio
# page, which isn't its last) or after it (an origin).
rewrite start-trimmed long-mono-8k-q3.ogg start-trimmed.ogg shift -300
rewrite start-offset long-mono-8k-q3.ogg start-offset.ogg shift 5000

# Cut short inside its last page: no EOS, played to its last whole packet.
rewrite truncated long-mono-8k-q3.ogg truncated.ogg cut-tail 700

# For the decode speed benchmark: five seconds of stereo noise under tones, which takes the most bits to code. Its
# metadata only (pcm_total and provenance): its decode, 1.7 MB, isn't kept.
encode bench-stereo-44k-q6.ogg -f lavfi -i "aevalsrc=0.25*random(0)-0.125+0.3*sin(2*PI*440*t)|0.25*random(1)-0.125+0.3*sin(2*PI*587*t):s=44100:d=5" -c:a libvorbis -q:a 6
"$work/vorbis-ref" bench-stereo-44k-q6.ogg "$work/bench.f32" bench-stereo-44k-q6.json "$encoder" "$command"

# Hand-made streams for the decode paths no encoder takes (ZGF.Audio.Tests/VorbisSynthetic.cs): written by the test
# project's builders, then decoded by libvorbis like the rest.
set -- dotnet test ../../ --filter "FullyQualifiedName~VorbisSyntheticTests.The_committed_stream_is_the_builders"
ZGF_WRITE_SYNTHETIC="$(pwd)" "$@" > "$work/synthetic.log" 2>&1 || { cat "$work/synthetic.log" >&2; fail "couldn't write the synthetic streams"; }
for name in synthetic-mono-r0 synthetic-stereo-r1 synthetic-stereo-r2 synthetic-submaps synthetic-single-entry synthetic-empty-books synthetic-residue-edges synthetic-type2-unaligned synthetic-floor-extremes; do
    [ -f "$name.ogg" ] || fail "the builders didn't write $name.ogg"
    ref "$name" "ZGF.Audio.Tests VorbisSynthetic.Make(\"$name\")" "ZGF_WRITE_SYNTHETIC=. $(quoted "$@")"
done
