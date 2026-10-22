"""Minimal Earth 2150 WD archive reader for format exploration."""
import struct, zlib, sys, os, collections

def read_7bit(buf, pos):
    result = shift = 0
    while True:
        b = buf[pos]; pos += 1
        result |= (b & 0x7F) << shift
        if not b & 0x80:
            return result, pos
        shift += 7

def read_str(buf, pos):
    n, pos = read_7bit(buf, pos)
    return buf[pos:pos + n].decode('cp1252'), pos + n

class WD:
    def __init__(self, path):
        self.path = path
        with open(path, 'rb') as f:
            self.data = f.read()
        d = self.data
        desc_len = struct.unpack_from('<i', d, len(d) - 4)[0]
        cd = zlib.decompress(d[len(d) - desc_len:len(d) - 4])
        pos = 8
        count = struct.unpack_from('<h', cd, pos)[0]; pos += 2
        self.items = []
        for _ in range(count):
            name, pos = read_str(cd, pos)
            flags = cd[pos]; pos += 1
            off, clen, dlen = struct.unpack_from('<iii', cd, pos); pos += 12
            tid = rtype = guid = None
            if flags & 8: tid, pos = read_str(cd, pos)
            if flags & 16: rtype = struct.unpack_from('<i', cd, pos)[0]; pos += 4
            if flags & 32: guid = cd[pos:pos + 16]; pos += 16
            self.items.append(dict(name=name, flags=flags, off=off, clen=clen, dlen=dlen, tid=tid, rtype=rtype))

    def read(self, item):
        raw = self.data[item['off']:item['off'] + item['clen']]
        return zlib.decompress(raw) if item['flags'] & 1 else raw

if __name__ == '__main__':
    root = sys.argv[1]
    mode = sys.argv[2] if len(sys.argv) > 2 else 'summary'
    for fn in sorted(os.listdir(root)):
        if not fn.lower().endswith('.wd'):
            continue
        try:
            wd = WD(os.path.join(root, fn))
        except Exception as e:
            print(f'{fn}: ERROR {e}'); continue
        exts = collections.Counter(os.path.splitext(i['name'])[1].lower() for i in wd.items)
        print(f'== {fn}: {len(wd.items)} items  {dict(exts.most_common())}')
        if mode == 'full':
            for i in wd.items[:40]:
                print(f"   {i['name']}  flags={i['flags']:#x} size={i['dlen']} rtype={i['rtype']}")
