# Paints a ring of blue flame tongues round a rendered Earth (transparent PNG) and composites the result.
# Run inside Blender (for numpy): blender --background --factory-startup --python flames.py --
#     --in EARTH.png --out OUT.png [--layout icon|cover] [--seed N]
# icon: transparent background (alpha from the Earth and the flames' glow); cover: space with stars.
import bpy, sys, math
import numpy as np

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
def arg(name, default):
    return argv[argv.index(name) + 1] if name in argv else default
IN, OUT = arg("--in", "earth.png"), arg("--out", "out.png")
LAYOUT = arg("--layout", "icon")
rng = np.random.default_rng(int(arg("--seed", "11")))

img = bpy.data.images.load(IN)
w, h = img.size
px = np.empty(w * h * 4, np.float32)
img.pixels.foreach_get(px)
earth = px.reshape(h, w, 4)[::-1].copy()          # top-down rows
ea = earth[..., 3:4]
ys, xs = np.nonzero(ea[..., 0] > 0.5)
cx, cy = (xs.min() + xs.max()) / 2, (ys.min() + ys.max()) / 2
R = (xs.max() - xs.min()) / 2
print("earth centre", cx, cy, "radius", R)

yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
dx, dy = xx - cx, yy - cy
r = np.hypot(dx, dy)
theta = np.arctan2(dy, dx)
u = (r - R) / R

PERM = np.tile(rng.permutation(256), 2)
GRAD = np.array([[1,1,0],[-1,1,0],[1,-1,0],[-1,-1,0],[1,0,1],[-1,0,1],[1,0,-1],[-1,0,-1],
                 [0,1,1],[0,-1,1],[0,1,-1],[0,-1,-1]], np.float32)

def perlin(x, y, z):
    """Improved Perlin noise in 3D, vectorised, about -1..1."""
    xi, yi, zi = np.floor(x).astype(np.int64), np.floor(y).astype(np.int64), np.floor(z).astype(np.int64)
    xf, yf, zf = x - xi, y - yi, z - zi
    xi, yi, zi = xi & 255, yi & 255, zi & 255
    def fade(t):
        return t * t * t * (t * (t * 6 - 15) + 10)
    fu, fv, fw = fade(xf), fade(yf), fade(zf)
    def g(ix, iy, iz, dx, dy, dz):
        hsh = PERM[PERM[PERM[ix] + iy] + iz] % 12
        gr = GRAD[hsh]
        return gr[..., 0] * dx + gr[..., 1] * dy + gr[..., 2] * dz
    x1, y1, z1 = (xi + 1) & 255, (yi + 1) & 255, (zi + 1) & 255
    def lerp(a, b, t):
        return a + t * (b - a)
    c000 = g(xi, yi, zi, xf, yf, zf); c100 = g(x1, yi, zi, xf - 1, yf, zf)
    c010 = g(xi, y1, zi, xf, yf - 1, zf); c110 = g(x1, y1, zi, xf - 1, yf - 1, zf)
    c001 = g(xi, yi, z1, xf, yf, zf - 1); c101 = g(x1, yi, z1, xf - 1, yf, zf - 1)
    c011 = g(xi, y1, z1, xf, yf - 1, zf - 1); c111 = g(x1, y1, z1, xf - 1, yf - 1, zf - 1)
    return lerp(lerp(lerp(c000, c100, fu), lerp(c010, c110, fu), fv),
                lerp(lerp(c001, c101, fu), lerp(c011, c111, fu), fv), fw)

def fbm(x, y, z, octaves=5, lac=2.0, gain=0.5):
    acc = np.zeros_like(x); amp = 1.0; tot = 0.0
    for o in range(octaves):
        acc += amp * perlin(x, y, z)
        tot += amp; amp *= gain; x, y, z = x * lac, y * lac, z * lac
    return acc / tot

band = (u > -0.12) & (u < 1.1)
th, uu = theta[band], np.maximum(u[band], -0.12)
# Noise coordinates wrap round the circle (periodic in theta); the radial axis is squeezed so tongues stretch outwards.
A, B = 4.2, 1.05
cxn, cyn, zn = np.cos(th) * A, np.sin(th) * A, uu * B
# Domain warp: the tongues curl and lick sideways, more so further out.
wq = fbm(cxn + 5.2, cyn + 1.3, zn * 0.8 + 7.1, 4)
bend = (0.15 + 0.9 * np.clip(uu, 0, 1)) * wq * 0.9
thw = th + bend * 0.35
cxw, cyw = np.cos(thw) * A, np.sin(thw) * A
n = fbm(cxw, cyw, zn - 0.0, 6)                     # turbulence, about -0.6..0.6
big = fbm(cxw * 0.55 + 11.0, cyw * 0.55 - 3.0, zn * 0.3, 3)   # which directions burn tallest
H0 = 0.30 + 0.26 * np.clip(big * 2.2, -1, 1)
# Ridged noise sharpens the tips into pointed tongues.
ridge = 0.45 - np.abs(fbm(cxw * 1.3 + 3.3, cyw * 1.3 - 8.1, zn * 0.9 + 2.0, 4))
inten = 1 - np.maximum(uu, 0) / H0 + 1.55 * n + 0.9 * ridge * np.clip(np.maximum(uu, 0) * 4, 0, 1)
inten *= np.clip(1 - np.maximum(uu, 0) / 0.95, 0, 1)   # nothing beyond about one radius
inten *= np.clip((uu + 0.06) / 0.06, 0, 1)             # roots slightly over the Earth's edge
inten = np.clip(inten, 0, 1)
inten = inten ** 1.7
I = np.zeros((h, w), np.float32)
I[band] = inten

# Colour ramp (display space): deep blue at the tips, electric blue, cyan, white-hot roots.
stops = np.array([0.0, 0.14, 0.34, 0.58, 0.8, 1.0], np.float32)
cols = np.array([[0.0, 0.0, 0.0], [0.03, 0.05, 0.42], [0.04, 0.24, 0.98], [0.18, 0.58, 1.0], [0.6, 0.88, 1.0], [0.96, 0.99, 1.0]], np.float32)
flame = np.stack([np.interp(I, stops, cols[:, c]) for c in range(3)], -1) * np.clip(I * 1.9, 0, 1)[..., None]

def box_blur(a, rad):
    """Separable box blur via cumulative sums (3 passes approximate a gaussian)."""
    rad = max(int(rad), 1)
    for axis in (0, 1):
        pad = [(0, 0)] * a.ndim
        pad[axis] = (rad + 1, rad)
        c = np.cumsum(np.pad(a, pad, mode="edge"), axis=axis, dtype=np.float64)
        hi = np.take(c, np.arange(2 * rad + 1, c.shape[axis]), axis=axis)
        lo = np.take(c, np.arange(0, c.shape[axis] - 2 * rad - 1), axis=axis)
        a = ((hi - lo) / (2 * rad + 1)).astype(np.float32)
    return a

def blur(a, sigma):
    rad = sigma * 0.9
    return box_blur(box_blur(box_blur(a, rad), rad), rad)

glow = blur(flame, R * 0.035) * 0.9 + blur(flame, R * 0.14) * 0.55 + blur(flame, R * 0.4) * 0.35

# Background.
if LAYOUT == "cover":
    bg = np.zeros((h, w, 3), np.float32)
    # Faint blue haze round the Earth, fading into black space; a vignette.
    haze = np.exp(-np.clip(u, 0, None) * 1.6)[..., None] * np.array([0.0, 0.025, 0.09], np.float32)
    bg += haze
    n_stars = int(w * h / 900)
    sx, sy = rng.integers(0, w, n_stars), rng.integers(0, h, n_stars)
    sb = rng.random(n_stars) ** 6 * 1.4 + 0.05
    stars = np.zeros((h, w), np.float32)
    np.add.at(stars, (sy, sx), sb)
    stars = blur(stars[..., None], 0.7)[..., 0] * 3.0 + stars * 0.5
    tint = np.stack([0.85 + 0.15 * (sx * 0), 0.9 + 0 * sx, np.ones_like(sx, float)], -1)
    bg += np.clip(stars, 0, 1)[..., None] * np.array([0.85, 0.9, 1.0], np.float32)
    vy = (yy / h - 0.5) * 2
    vx = (xx / w - 0.5) * 2
    vign = np.clip(1 - 0.35 * (vx ** 2 * 0.6 + vy ** 2), 0.4, 1)[..., None]
    base = bg * vign
else:
    base = np.zeros((h, w, 3), np.float32)

# Back flames, then the Earth over them, then the roots over the Earth's rim and the glow.
rgb = base + flame
rgb = rgb * (1 - ea) + earth[..., :3] * ea
rim = np.clip(1 - np.abs(u) / 0.06, 0, 1)[..., None] * (u < 0)[..., None]
rgb = rgb + flame * rim * 0.9
rgb = 1 - (1 - rgb) * (1 - np.clip(glow, 0, 1))  # screen
rgb = np.clip(rgb, 0, 1)

if LAYOUT == "cover":
    alpha = np.ones((h, w, 1), np.float32)
else:
    lum = np.max(np.clip(flame + glow, 0, 1), axis=-1, keepdims=True)
    alpha = np.clip(np.maximum(ea, np.clip(lum * 1.35, 0, 1)), 0, 1)
    rgb = np.where(alpha > 1e-4, np.clip(rgb / np.maximum(alpha, 1e-4), 0, 1) * (alpha > 0), 0)
    rgb = np.where(ea > 0.5, rgb, rgb)

out = np.concatenate([rgb, alpha], -1)[::-1].astype(np.float32)
res = bpy.data.images.new("out", w, h, alpha=True, float_buffer=False)
res.pixels.foreach_set(out.ravel())
res.filepath_raw = OUT
res.file_format = "PNG"
res.save()
print("WROTE", OUT)
