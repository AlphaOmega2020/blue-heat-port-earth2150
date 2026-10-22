#!/usr/bin/env python3
"""Earth 2150: Escape from the Blue Planet -- LND / MIS / TEREN.dat / terrain TEX reader.

Reference implementation for docs/formats/LND.md and docs/formats/MIS.md.
Pure standard library (own PNG encoder); imports wd.py from this folder.

Run with an isolated interpreter (-B: no __pycache__ in the repo), e.g.:
  python -I -B lnd_mis.py list
  python -I -B lnd_mis.py info !111
  python -I -B lnd_mis.py objects _Skirmish8 --limit 40
  python -I -B lnd_mis.py render _Skirmish8 OUTDIR [--px 8] [--crop x0,y0,x1,y1]   (px: power of two <= 64)
  python -I -B lnd_mis.py validate
Options: --wd DIR   (default: GOG install WDFiles folder; files are only read)
"""
import os
import re
import struct
import sys
import zlib
import array
import collections

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from wd import WD  # noqa: E402

DEFAULT_WD_DIR = 'C:/Program Files (x86)/GOG Galaxy/Games/Earth 2150/WDFiles'
LEVEL_ARCHIVES = ['Levels.wd'] + ['Update%03d.wd' % i for i in range(1, 9)]  # later overrides earlier

TAG_LD = 0x444C  # 'L','D' -> LandData  (rtype 0x0?00444C, low 16 bits)
TAG_MD = 0x444D  # 'M','D' -> MapData   (rtype 0x0?00444D)
TAG_TD = 0x4454  # 'T','D' -> TerrainData


# --------------------------------------------------------------------------- utilities

class Reader:
    def __init__(self, data, pos=0):
        self.d = data
        self.p = pos

    def u8(self):
        v = self.d[self.p]
        self.p += 1
        return v

    def u16(self):
        v = struct.unpack_from('<H', self.d, self.p)[0]
        self.p += 2
        return v

    def u32(self):
        v = struct.unpack_from('<I', self.d, self.p)[0]
        self.p += 4
        return v

    def raw(self, n):
        v = self.d[self.p:self.p + n]
        if len(v) != n:
            raise ValueError('unexpected end of data at %d (+%d)' % (self.p, n))
        self.p += n
        return v

    def lstr(self):
        """u32 length + cp1252 bytes (no terminator)."""
        return self.raw(self.u32()).decode('cp1252')


def split_resource_magic(data, item_rtype, tag):
    """Return (version, payload).

    The editor writes a 4-byte magic ``<tag lo> <tag hi> 00 <version>`` (u32 LE 0x0V00TTTT) at the start of
    LND/MIS/DAT files. Inside WD archives the packer either keeps it inline (item has no resource type,
    seen for LND v3 / MIS v6) or moves it into the item's resource-type field and strips it from the data
    (LND v4 / MIS v7 / TEREN.dat v5)."""
    if item_rtype is not None and (item_rtype & 0xFFFF) == tag:
        return item_rtype >> 24, data
    if len(data) >= 4 and struct.unpack_from('<H', data, 0)[0] == tag and data[2] == 0:
        return data[3], data[4:]
    raise ValueError('no %04X magic (inline or in archive item)' % tag)


def write_png(path, width, height, pixels, channels=3):
    """Minimal PNG encoder. pixels: bytes/bytearray, row-major, `channels` bytes per pixel (1=gray, 3=RGB)."""
    color_type = {1: 0, 3: 2, 4: 6}[channels]
    stride = width * channels
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        raw += pixels[y * stride:(y + 1) * stride]

    def chunk(kind, body):
        return (struct.pack('>I', len(body)) + kind + body +
                struct.pack('>I', zlib.crc32(kind + body) & 0xFFFFFFFF))

    with open(path, 'wb') as f:
        f.write(b'\x89PNG\r\n\x1a\n')
        f.write(chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, color_type, 0, 0, 0)))
        f.write(chunk(b'IDAT', zlib.compress(bytes(raw), 9)))
        f.write(chunk(b'IEND', b''))


# --------------------------------------------------------------------------- archives

class GameData:
    def __init__(self, wd_dir=DEFAULT_WD_DIR):
        self.dir = wd_dir
        self._wd = {}
        self.levels = {}  # lower-case item name -> (archive, item)
        for a in LEVEL_ARCHIVES:
            w = self.archive(a)
            if w is None:
                continue
            for it in w.items:
                n = it['name'].lower()
                if n.endswith('.lnd') or n.endswith('.mis'):
                    self.levels[n] = (a, it)

    def archive(self, name):
        if name not in self._wd:
            p = os.path.join(self.dir, name)
            self._wd[name] = WD(p) if os.path.exists(p) else None
        return self._wd[name]

    def read_item(self, archive, suffix):
        w = self.archive(archive)
        for it in w.items:
            if it['name'].lower().endswith(suffix.lower()):
                return w.read(it), it
        raise KeyError(suffix)

    def level_names(self):
        return sorted({os.path.splitext(n)[0] for n in self.levels})

    def resolve(self, level):
        key = level.lower().replace('/', '\\')
        if not key.startswith('levels\\'):
            key = 'levels\\' + key
        key = os.path.splitext(key)[0] if key.endswith(('.lnd', '.mis')) else key
        if key + '.lnd' not in self.levels:
            raise KeyError('unknown level %r' % level)
        return key

    def load_level(self, level):
        key = self.resolve(level)
        a, it = self.levels[key + '.lnd']
        lnd = parse_lnd(self.archive(a).read(it), it['rtype'])
        mis = None
        if key + '.mis' in self.levels:
            a2, it2 = self.levels[key + '.mis']
            mis = parse_mis(self.archive(a2).read(it2), it2['rtype'])
        return lnd, mis

    def load_tileset(self, index):
        """index 0..6 -> (TerenDat, [TexTile]) for TEREN{index+1}."""
        n = 'TEREN%d' % (index + 1)
        dat, it = self.read_item('Terrains.wd', n + '.dat')
        tex, _ = self.read_item('TerrainsEx.wd', n + '.TEX')
        return parse_teren_dat(dat, it['rtype']), parse_tex(tex)


# --------------------------------------------------------------------------- LND

class Lnd:
    pass


def parse_lnd(data, item_rtype=None):
    version, payload = split_resource_magic(data, item_rtype, TAG_LD)
    r = Reader(payload)
    L = Lnd()
    L.version = version
    L.width = r.u32()
    L.height = r.u32()
    L.margin = r.u32()               # 16 in 108/109 files (1 in !246); non-playable border width
    L.name = r.lstr()                # translation key (campaign) or display name (skirmish)
    if version >= 4:
        L.extra16 = r.raw(16)        # EA EA EA EA 50 21 50 21 00 01 00 00 00 00 00 <tileset>
        L.tileset = L.extra16[15]
        L.tileset_name = 'TEREN%d' % (L.tileset + 1)
    else:
        L.extra16 = None
        L.tileset_name = r.lstr()    # 'teren1'..'teren7' (any case)
        L.tileset = int(L.tileset_name[-1]) - 1
    W, H = L.width, L.height
    N = W * H
    L.header_size = r.p
    L.heights = array.array('H')
    L.heights.frombytes(r.raw(2 * N))     # u16, 8.8 fixed point, 256 = 1 cell width
    L.tunnel = r.raw(N)                   # u8: 0x40 = solid rock; else bits0-5 = Tunnels.atd type; 0x41 = locked rock?
    L.terrain = r.raw(N)                  # u8: bits0-2 type, bit3 decorated tile, bit4 'trash', bit7 diagonal
    L.resources = r.raw(N)                # u8: resource amount (multiples of 5 in practice)
    L.water_default = r.u32()             # editor water level (not per-cell); purpose unconfirmed
    L.water = array.array('H')
    L.water.frombytes(r.raw(2 * N))       # u16: bits0-12 level (8.8), bit13 flag
    if r.p != len(payload):
        raise ValueError('LND: %d trailing bytes' % (len(payload) - r.p))
    if sys.byteorder != 'little':
        L.heights.byteswap()
        L.water.byteswap()
    return L


def lnd_cell(L, x, y):
    return y * L.width + x


def terrain_type(L, x, y):
    return L.terrain[y * L.width + x] & 7


def is_wet(L, i):
    return (L.water[i] & 0x1FFF) > L.heights[i]


# --------------------------------------------------------------------------- TEREN.dat / TEX

class TerenDat:
    pass


def parse_teren_dat(data, item_rtype=None):
    version, payload = split_resource_magic(data, item_rtype, TAG_TD)
    r = Reader(payload)
    T = TerenDat()
    T.version = version
    T.index = r.u8()
    T.codes = []
    while True:
        c = r.u16()
        if c == 0xFFFF:
            break
        T.codes.append(c)                 # 492 entries; tile i of TEREN?.TEX
    T.name = r.lstr()
    T.colors = [tuple(r.raw(4)) for _ in range(8)]   # per terrain type RGBA, purpose unknown
    if r.p != len(payload):
        raise ValueError('TEREN.dat: %d trailing bytes' % (len(payload) - r.p))
    return T


def tile_corners(code):
    """(c0, c1, c2, c3) = terrain type at tile-image bottom-left, bottom-right, top-right, top-left."""
    return (code & 7, (code >> 3) & 7, (code >> 6) & 7, (code >> 9) & 7)


def tile_is_decorated(code):
    return bool(code & 0x1000)


class TexTile:
    __slots__ = ('w', 'h', 'mips', 'flags', 'fmt', 'mipdata')


def parse_tex(data):
    """TEX container (flags & 0x80000000) or single TEX. Pixels are R,G,B,A bytes, rows top-down."""
    if data[:4] != b'TEX\0':
        raise ValueError('not a TEX file')
    _ver, flags, count = struct.unpack_from('<III', data, 4)
    pos = 16
    if not flags & 0x80000000:
        count, pos = 1, 0
    tiles = []
    for _ in range(count):
        if data[pos:pos + 4] != b'TEX\0':
            raise ValueError('bad TEX sub-header at %d' % pos)
        _v2, fl, fmt, w, h, mips = struct.unpack_from('<IIIIII', data, pos + 4)
        pos += 28
        t = TexTile()
        t.w, t.h, t.mips, t.flags, t.fmt = w, h, mips, fl, fmt
        t.mipdata = []
        ww, hh = w, h
        for _m in range(mips):
            n = ww * hh * 4
            t.mipdata.append((ww, hh, data[pos:pos + n]))
            pos += n
            ww, hh = max(1, ww // 2), max(1, hh // 2)
        tiles.append(t)
    return tiles


def tile_rgb(tile, size):
    """size x size RGB bytes, from the best mip (box-filtered if no exact mip exists)."""
    best = None
    for (w, h, px) in tile.mipdata:
        if w >= size:
            best = (w, h, px)
    w, h, px = best
    f = w // size
    out = bytearray(size * size * 3)
    for y in range(size):
        for x in range(size):
            r = g = b = 0
            for yy in range(y * f, y * f + f):
                o = (yy * w + x * f) * 4
                for xx in range(f):
                    r += px[o]; g += px[o + 1]; b += px[o + 2]
                    o += 4
            n = f * f
            k = (y * size + x) * 3
            out[k] = r // n; out[k + 1] = g // n; out[k + 2] = b // n
    return out


# --------------------------------------------------------------------------- tile selection

# Quad corner order used everywhere: 0 = BL, 1 = BR, 2 = TR, 3 = TL (cyclic), with the map drawn
# x -> right, row y -> down (matches the in-game minimap / InsideEarth gallery orientation).
# For quad (x, y): TL = vertex (x, y), TR = (x+1, y), BR = (x+1, y+1), BL = (x, y+1).
# Tile image corners use the same order with image row 0 at the top: c0 = (u0,v1), c1 = (u1,v1),
# c2 = (u1,v0), c3 = (u0,v0)  [UV with v pointing down].
CORNER_UV = ((0, 1), (1, 1), (1, 0), (0, 0))

# The 8 symmetries of the square as corner permutations perm[k] = tile corner placed at quad corner k.
DIHEDRAL = [tuple((k + r) % 4 for k in range(4)) for r in range(4)] + \
           [tuple((r - k) % 4 for k in range(4)) for r in range(4)]


class TileSelector:
    def nearest(self, q):
        """Fallback for the 64 (of 3.64M) quads whose corner combination has no tile in any orientation
        (diagonal a/b/a/b, four distinct types, or a/b/a/c): take the oriented non-decorated tile matching
        the most corners. The game's own fallback is unknown."""
        best = None
        for oq, lst in self.by_quad.items():
            score = sum(1 for k in range(4) if oq[k] == q[k])
            plain = [c for c in lst if not c[2]] or lst
            if best is None or score > best[0]:
                best = (score, plain[0][0], plain[0][1])
        return best[1], best[2]

    def __init__(self, teren, fallback=False):
        self.fallback = fallback
        self.codes = teren.codes
        self.by_quad = collections.defaultdict(list)   # quad corner tuple -> [(tile, perm_id, decorated)]
        for ti, code in enumerate(teren.codes):
            c = tile_corners(code)
            for pid, perm in enumerate(DIHEDRAL):
                q = tuple(c[perm[k]] for k in range(4))
                self.by_quad[q].append((ti, pid, tile_is_decorated(code)))

    def quad_types(self, L, x, y):
        t = L.terrain
        W = L.width
        return (t[(y + 1) * W + x] & 7, t[(y + 1) * W + x + 1] & 7, t[y * W + x + 1] & 7, t[y * W + x] & 7)

    def select(self, L, x, y):
        """Return (tile_index, perm_id) for quad (x, y) or None. Variant choice is a deterministic hash
        (the game's own variant/orientation choice among equivalent candidates is not stored/unknown)."""
        q = self.quad_types(L, x, y)
        cands = self.by_quad.get(q)
        if not cands:
            return None if not self.fallback else self.nearest(q)
        want_deco = bool(L.terrain[y * L.width + x] & 0x08)
        pref = [c for c in cands if c[2] == want_deco] or [c for c in cands if not c[2]] or cands
        h = ((x * 73856093) ^ (y * 19349663)) & 0x7FFFFFFF
        tiles = sorted({c[0] for c in pref})
        ti = tiles[h % len(tiles)]
        opts = [c for c in pref if c[0] == ti]
        ti, pid, _ = opts[(h // 7) % len(opts)]
        return ti, pid

    @staticmethod
    def quad_uvs(pid):
        """UV (u, v down) for quad corners BL, BR, TR, TL."""
        perm = DIHEDRAL[pid]
        return tuple(CORNER_UV[perm[k]] for k in range(4))


def transformed_tile(rgb, size, pid):
    """Apply the dihedral corner permutation to a size x size RGB tile (affine map of the unit square)."""
    uv = TileSelector.quad_uvs(pid)
    tl, tr, bl = uv[3], uv[2], uv[0]
    out = bytearray(size * size * 3)
    for j in range(size):
        v = (j + 0.5) / size
        for i in range(size):
            u = (i + 0.5) / size
            su = tl[0] + u * (tr[0] - tl[0]) + v * (bl[0] - tl[0])
            sv = tl[1] + u * (tr[1] - tl[1]) + v * (bl[1] - tl[1])
            sx = min(size - 1, int(su * size))
            sy = min(size - 1, int(sv * size))
            s = (sy * size + sx) * 3
            o = (j * size + i) * 3
            out[o:o + 3] = rgb[s:s + 3]
    return out


# --------------------------------------------------------------------------- MIS

class Mis:
    pass


RACES = {1: 'UCS', 2: 'ED', 3: 'LC'}
_RX_OBJ = re.compile(r'((?:-?\d+, )*-?\d+) (\S+)(?: # (.+))?')
_RX_BRIDGE = re.compile(r'bridge (\S+) (-?\d+), (-?\d+), (-?\d+), (-?\d+), (-?\d+)')


def parse_object_record(s):
    m = _RX_BRIDGE.fullmatch(s)
    if m:
        x, y, heading, z, part = map(int, m.groups()[1:])
        return dict(kind='bridge', type=m.group(1), x=x, y=y, heading=heading, height=z, part=part)
    m = _RX_OBJ.fullmatch(s)
    if not m:
        return dict(kind='unknown', text=s)
    n = [int(v) for v in m.group(1).split(', ')]
    rec = dict(kind='building' if len(n) == 13 else 'object', type=m.group(2),
               addons=m.group(3).split(' ') if m.group(3) else [],
               x=n[0], y=n[1], layer=n[2], heading=n[3], player=n[4], hp=n[5],
               u6=n[6], u7=n[7], u8=n[8], ints=n)
    if len(n) == 13:
        rec['links'] = [(n[9], n[10]) if n[9] >= 0 else None, (n[11], n[12]) if n[11] >= 0 else None]
    elif len(n) != 9:
        rec['kind'] = 'unknown'
    return rec


def parse_mis(data, item_rtype=None):
    version, payload = split_resource_magic(data, item_rtype, TAG_MD)
    r = Reader(payload)
    M = Mis()
    M.version = version
    M.reserved0 = r.u32()
    M.ident = r.raw(16) if version >= 7 else r.lstr()     # v7: GUID, v6: level id string e.g. '!113'
    M.mode = r.u8()                                       # 0..2, unknown (2 ~ volcanic/lava missions)
    M.total_resources = r.u32()                           # == sum(LND.resources)
    M.width = r.u16()
    M.height = r.u16()
    M.const1 = r.u32()                                    # always 1
    M.players = []
    for slot in range(16):
        flags = r.u32()
        pos = r.u16()
        active = bool(flags & 1)
        M.players.append(dict(slot=slot, flags=flags, active=active,
                              race=RACES.get((flags >> 2) & 3) if active else None,
                              has_objects=bool(flags & 2),
                              start=(pos & 0xFF, pos >> 8) if active else None, raw_pos=pos))
    M.const0 = r.u16()                                    # always 0
    M.markers = []
    for _ in range(r.u16()):
        idx = r.u32()
        v = r.u32()
        M.markers.append(dict(id=idx, x=v & 0xFF, y=(v >> 8) & 0xFF, layer=(v >> 16) & 0xFF, raw=v))
    M.records = []
    while True:
        n = r.u32()
        if n == 0:
            break
        M.records.append(r.raw(n).decode('cp1252'))
    if r.p != len(payload):
        raise ValueError('MIS: %d trailing bytes' % (len(payload) - r.p))
    M.objects = [parse_object_record(s) for s in M.records]
    return M


# --------------------------------------------------------------------------- renderers

TYPE_PALETTE = [(200, 170, 110), (120, 110, 90), (180, 180, 170), (110, 80, 50),
                (90, 160, 60), (230, 210, 120), (240, 240, 230), (60, 120, 40)]
PLAYER_PALETTE = [(255, 255, 255), (60, 140, 255), (255, 60, 60), (60, 230, 60), (255, 230, 0),
                  (255, 120, 0), (200, 0, 255), (0, 230, 230), (255, 128, 192), (128, 128, 128),
                  (160, 255, 160), (128, 64, 0), (255, 255, 160), (64, 0, 160), (0, 96, 96), (96, 0, 0)]


def render_height(L, path, scale=2):
    hs = L.heights
    mn, mx = min(hs), max(hs)
    span = max(1, mx - mn)
    W, H = L.width, L.height
    out = bytearray(W * scale * H * scale)
    for y in range(H * scale):
        row = (y // scale) * W
        for x in range(W * scale):
            out[y * W * scale + x] = (hs[row + x // scale] - mn) * 255 // span
    write_png(path, W * scale, H * scale, out, 1)


def render_features(L, M, path, scale=2):
    """Terrain types (palette), water (level > height), tunnels, resources, objects, start positions."""
    W, H = L.width, L.height
    hs = L.heights
    mn, mx = min(hs), max(hs)
    span = max(1, mx - mn)
    img = bytearray(W * H * 3)
    for i in range(W * H):
        c = TYPE_PALETTE[L.terrain[i] & 7]
        s = 0.55 + 0.45 * (hs[i] - mn) / span
        c = [int(v * s) for v in c]
        if is_wet(L, i):
            c = [c[0] // 4, c[1] // 3, min(255, c[2] // 2 + 140)]
        if not (L.tunnel[i] & 0x40):
            c = [0, 200, 220]
        if L.resources[i]:
            c = [255, 0, 255]
        img[i * 3:i * 3 + 3] = bytes(c)
    if M is not None:
        for o in M.objects:
            if o['kind'] in ('object', 'building', 'bridge') and 0 <= o['x'] < W and 0 <= o['y'] < H:
                i = o['y'] * W + o['x']
                if o['kind'] == 'bridge':
                    col = (90, 60, 30)
                elif o['type'].startswith('PA_TREE'):
                    col = (0, 90, 0)
                else:
                    col = PLAYER_PALETTE[o['player'] % 16]
                img[i * 3:i * 3 + 3] = bytes(col)
    out = bytearray(W * scale * H * scale * 3)
    for y in range(H * scale):
        for x in range(W * scale):
            s = ((y // scale) * W + x // scale) * 3
            o = (y * W * scale + x) * 3
            out[o:o + 3] = img[s:s + 3]
    if M is not None:   # start positions: 3x3 (scaled) yellow-outlined squares
        for p in M.players:
            if p['active']:
                sx, sy = p['start']
                for dy in range(-2 * scale, 3 * scale):
                    for dx in range(-2 * scale, 3 * scale):
                        X, Y = sx * scale + dx, sy * scale + dy
                        if 0 <= X < W * scale and 0 <= Y < H * scale and (abs(dx) >= 2 * scale - 1 or abs(dy) >= 2 * scale - 1):
                            o = (Y * W * scale + X) * 3
                            out[o:o + 3] = b'\xff\xff\x00'
    write_png(path, W * scale, H * scale, out, 3)


def render_composite(L, teren, tiles, path, px=8, crop=None, shade=True, water=True):
    sel = TileSelector(teren, fallback=True)
    W, H = L.width, L.height
    x0, y0, x1, y1 = crop if crop else (0, 0, W - 1, H - 1)
    ow, oh = (x1 - x0) * px, (y1 - y0) * px
    out = bytearray(ow * oh * 3)
    base_cache, cache = {}, {}
    missing = 0
    hs = L.heights

    def vshade(i, x, y):   # per-vertex hillshade, light from the north-west; heights in 1/256 cell
        if not shade:
            return 1.0
        xa, xb = max(0, x - 1), min(W - 1, x + 1)
        ya, yb = max(0, y - 1), min(H - 1, y + 1)
        dx = (hs[y * W + xb] - hs[y * W + xa]) / (256.0 * (xb - xa))
        dy = (hs[yb * W + x] - hs[ya * W + x]) / (256.0 * (yb - ya))
        return max(0.5, min(1.35, 1.0 - 0.45 * (dx + dy)))

    for y in range(y0, y1):
        for x in range(x0, x1):
            s = sel.select(L, x, y)
            if s is None:
                missing += 1
                continue
            ti, pid = s
            key = (ti, pid)
            if key not in cache:
                if ti not in base_cache:
                    base_cache[ti] = tile_rgb(tiles[ti], px)
                cache[key] = transformed_tile(base_cache[ti], px, pid)
            t = cache[key]
            i00, i10 = y * W + x, y * W + x + 1
            i01, i11 = i00 + W, i10 + W
            s00, s10, s01, s11 = vshade(i00, x, y), vshade(i10, x + 1, y), vshade(i01, x, y + 1), vshade(i11, x + 1, y + 1)
            if water:
                w00, w10, w01, w11 = (1.0 if is_wet(L, i) else 0.0 for i in (i00, i10, i01, i11))
            else:
                w00 = w10 = w01 = w11 = 0.0
            for j in range(px):
                v = (j + 0.5) / px
                o = ((y - y0) * px + j) * ow * 3 + (x - x0) * px * 3
                ts = j * px * 3
                for i in range(px):
                    u = (i + 0.5) / px
                    f = (s00 * (1 - u) + s10 * u) * (1 - v) + (s01 * (1 - u) + s11 * u) * v
                    wet = 0.6 * ((w00 * (1 - u) + w10 * u) * (1 - v) + (w01 * (1 - u) + w11 * u) * v)
                    for k, tint in ((0, 30), (1, 70), (2, 140)):
                        c = t[ts + i * 3 + k] * f * (1 - wet) + tint * wet
                        out[o + i * 3 + k] = 255 if c > 255 else int(c)
    write_png(path, ow, oh, out, 3)
    return missing


# --------------------------------------------------------------------------- CLI

def cmd_info(gd, level):
    L, M = gd.load_level(level)
    print('LND v%d  %dx%d  margin=%d  name=%r  tileset=%d (%s)' %
          (L.version, L.width, L.height, L.margin, L.name, L.tileset, L.tileset_name))
    if L.extra16:
        print('  v4 extra16:', L.extra16.hex(' '))
    hs = L.heights
    print('  heights: min %d max %d  (= %.2f .. %.2f cells)' % (min(hs), max(hs), min(hs) / 256, max(hs) / 256))
    wet = sum(1 for i in range(L.width * L.height) if is_wet(L, i))
    flag = sum(1 for v in L.water if v & 0x2000)
    print('  water: wet cells %d, flag 0x2000 cells %d, water_default %d' % (wet, flag, L.water_default))
    tun = sum(1 for v in L.tunnel if not v & 0x40)
    print('  tunnel cells %d, resource cells %d (sum %d)' % (tun, sum(1 for v in L.resources if v), sum(L.resources)))
    if M:
        ident = M.ident.hex() if isinstance(M.ident, bytes) else M.ident
        print('MIS v%d  ident=%s mode=%d total_resources=%d size=%dx%d markers=%d records=%d' %
              (M.version, ident, M.mode, M.total_resources, M.width, M.height, len(M.markers), len(M.records)))
        for p in M.players:
            if p['active']:
                print('  player slot %2d flags=0x%X race=%s start=%s has_objects=%s' %
                      (p['slot'], p['flags'], p['race'], p['start'], p['has_objects']))
        for mk in M.markers:
            print('  marker %d at (%d,%d) layer %d' % (mk['id'], mk['x'], mk['y'], mk['layer']))
        kinds = collections.Counter(o['kind'] for o in M.objects)
        print('  record kinds:', dict(kinds))


def cmd_objects(gd, level, limit):
    _, M = gd.load_level(level)
    for o in M.objects[:limit]:
        print(o)


def cmd_render(gd, level, outdir, px, crop):
    L, M = gd.load_level(level)
    os.makedirs(outdir, exist_ok=True)
    base = os.path.join(outdir, os.path.basename(gd.resolve(level)).lstrip('!_'))
    render_height(L, base + '_height.png')
    render_features(L, M, base + '_features.png')
    teren, tiles = gd.load_tileset(L.tileset)
    missing = render_composite(L, teren, tiles, base + '_composite.png', px=px, crop=crop)
    print('wrote %s_{height,features,composite}.png  (unrendered quads: %d)' % (base, missing))


def cmd_validate(gd):
    teren = {}
    selectors = {}
    stats = collections.Counter()
    for key in gd.level_names():
        L, M = gd.load_level(key)
        stats['levels'] += 1
        stats['lnd_v%d' % L.version] += 1
        if L.tileset not in teren:
            teren[L.tileset], _ = gd.load_tileset(L.tileset)
            selectors[L.tileset] = TileSelector(teren[L.tileset])
        sel = selectors[L.tileset]
        for y in range(L.height - 1):
            for x in range(L.width - 1):
                stats['quads_ok' if sel.select(L, x, y) else 'quads_unmatched'] += 1
        if M is None:
            stats['missing_mis'] += 1
            continue
        stats['mis_v%d' % M.version] += 1
        stats['dims_match' if (M.width, M.height) == (L.width, L.height) else 'DIMS_MISMATCH'] += 1
        stats['resources_match' if M.total_resources == sum(L.resources) else 'RESOURCES_MISMATCH'] += 1
        pos = set()
        for o in M.objects:
            stats['rec_' + o['kind']] += 1
            if o['kind'] == 'unknown':
                print('unparsed record in', key, repr(o['text']))
                continue
            inside = 0 <= o['x'] < L.width and 0 <= o['y'] < L.height
            stats['obj_inside' if inside else 'OBJ_OUTSIDE'] += 1
            pos.add((o['x'], o['y']))
            if o['kind'] != 'bridge' and o['layer'] == 1:
                stats['layer1_on_tunnel' if not L.tunnel[o['y'] * L.width + o['x']] & 0x40 else 'LAYER1_OFF_TUNNEL'] += 1
        for o in M.objects:
            for ln in o.get('links') or []:
                if ln:
                    stats['link_ok' if ln in pos else 'LINK_DANGLING'] += 1
        for p in M.players:
            if p['active']:
                sx, sy = p['start']
                m = L.margin
                stats['start_in_playable' if m <= sx < L.width - m and m <= sy < L.height - m else 'START_OUTSIDE'] += 1
    for k in sorted(stats):
        print('%-22s %d' % (k, stats[k]))


def main(argv):
    wd_dir = DEFAULT_WD_DIR
    if '--wd' in argv:
        i = argv.index('--wd')
        wd_dir = argv[i + 1]
        del argv[i:i + 2]
    px, crop, limit = 8, None, 50
    if '--px' in argv:
        i = argv.index('--px'); px = int(argv[i + 1]); del argv[i:i + 2]
    if '--crop' in argv:
        i = argv.index('--crop'); crop = tuple(int(v) for v in argv[i + 1].split(',')); del argv[i:i + 2]
    if '--limit' in argv:
        i = argv.index('--limit'); limit = int(argv[i + 1]); del argv[i:i + 2]
    if not argv:
        print(__doc__)
        return 1
    gd = GameData(wd_dir)
    cmd = argv[0]
    if cmd == 'list':
        for n in gd.level_names():
            a, it = gd.levels[n + '.lnd']
            print('%-28s %s' % (n, a))
    elif cmd == 'info':
        cmd_info(gd, argv[1])
    elif cmd == 'objects':
        cmd_objects(gd, argv[1], limit)
    elif cmd == 'render':
        cmd_render(gd, argv[1], argv[2], px, crop)
    elif cmd == 'validate':
        cmd_validate(gd)
    else:
        print(__doc__)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
