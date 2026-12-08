"""Rewrites an Ogg Vorbis file's audio pages, recomputing each page's CRC, for timing fixtures no encoder writes.

usage: regranule.py in.ogg out.ogg shift N          add N to every audio page's granule (not -1, not headers)
       regranule.py in.ogg out.ogg cut-tail N       drop the last N bytes (a file cut short)
"""
import struct
import sys


def crc(data):
    table = []
    for i in range(256):
        r = i << 24
        for _ in range(8):
            r = ((r << 1) ^ 0x04C11DB7) if r & 0x80000000 else (r << 1)
        table.append(r & 0xFFFFFFFF)
    c = 0
    for b in data:
        c = ((c << 8) & 0xFFFFFFFF) ^ table[((c >> 24) ^ b) & 0xFF]
    return c


def pages(data):
    at = 0
    while at < len(data):
        segments = data[at + 26]
        body = sum(data[at + 27:at + 27 + segments])
        end = at + 27 + segments + body
        yield bytearray(data[at:end])
        at = end


def main():
    source, target, action, amount = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4])
    data = open(source, 'rb').read()
    if action == 'cut-tail':
        open(target, 'wb').write(data[:-amount])
        return
    out = bytearray()
    packets_ended = 0
    for page in pages(data):
        lacing = page[27:27 + page[26]]
        before = packets_ended
        packets_ended += sum(1 for v in lacing if v < 255)
        granule = struct.unpack_from('<q', page, 6)[0]
        # The three headers end on the first pages; audio granules are on pages where the fourth packet or later ends.
        if action == 'shift' and granule != -1 and packets_ended > 3 and before >= 3:
            struct.pack_into('<q', page, 6, granule + amount)
            struct.pack_into('<I', page, 22, 0)
            struct.pack_into('<I', page, 22, crc(page))
        out += page
    open(target, 'wb').write(out)


main()
