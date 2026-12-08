"""Writes the MP3 fixtures' source signals as 16-bit WAVs, and their reference sidecars.

  signal <out.wav> <kind> <rate> <channels> <seconds>   kinds: sine, sweep, noise, clicks, square, silence
  sidecar <out.json> <reference.f32> <channels> <rate> <encoder> <decoder> <made_by> <decoded_by>
"""
import json
import math
import struct
import sys


def samples(kind, rate, channels, frames):
    seed = 12345
    for i in range(frames):
        t = i / rate
        frame = []
        for c in range(channels):
            if kind == "sine":
                v = 0.5 * math.sin(2 * math.pi * (440 + 220 * c) * t)
            elif kind == "sweep":
                v = 0.5 * math.sin(2 * math.pi * ((100 + 50 * c) + rate / 6 * t) * t)
            elif kind == "noise":
                seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
                v = 0.4 * (seed / 0x7FFFFFFF * 2 - 1)
            elif kind == "clicks":
                v = 0.9 * (1 if c == 0 else -1) if (i + c * rate // 40) % (rate // 20) < rate // 1000 else 0.0
            elif kind == "square":
                v = 1.0 if math.sin(2 * math.pi * 330 * t + c) >= 0 else -1.0
            elif kind == "silence":
                v = 0.0
            else:
                raise SystemExit(f"unknown signal {kind}")
            frame.append(max(-32768, min(32767, round(v * 32767))))
        yield frame


def signal(out, kind, rate, channels, seconds):
    rate, channels = int(rate), int(channels)
    frames = round(float(seconds) * rate)
    data = bytearray()
    for frame in samples(kind, rate, channels, frames):
        data += struct.pack("<%dh" % channels, *frame)
    with open(out, "wb") as f:
        f.write(b"RIFF" + struct.pack("<I", 36 + len(data)) + b"WAVE")
        f.write(b"fmt " + struct.pack("<IHHIIHH", 16, 1, channels, rate, rate * channels * 2, channels * 2, 16))
        f.write(b"data" + struct.pack("<I", len(data)) + data)


def sidecar(out, reference, channels, rate, encoder, decoder, made_by, decoded_by):
    with open(reference, "rb") as f:
        size = len(f.read())
    channels = int(channels)
    with open(out, "w", newline="\n") as f:
        json.dump({"channels": channels, "rate": int(rate), "frames": size // 4 // channels, "encoder": encoder,
                   "decoder": decoder, "made_by": made_by, "decoded_by": decoded_by}, f, indent=2)
        f.write("\n")


if __name__ == "__main__":
    {"signal": signal, "sidecar": sidecar}[sys.argv[1]](*sys.argv[2:])
