# The itch.io cover (630x500, made at 2x): the Earth in its blue flame with the "BLUE HEAT PORT" title above it, in the
# cover's lettering. Usage: python itch_cover.py cover_base.png out_1260x1000.png [out_630x500.png]
import sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter, ImageChops

src, dst = sys.argv[1], sys.argv[2]
small = sys.argv[3] if len(sys.argv) > 3 else None
base = Image.open(src).convert("RGB")
BW, BH = base.size
W, H = 1260, 1000

# Background: the cover's star field from its empty left side, mirrored to the full width (no stretched stars).
half = base.crop((0, 140, W // 2, 140 + H))
bg = Image.new("RGB", (W, H))
bg.paste(half, (0, 0))
bg.paste(half.transpose(Image.FLIP_LEFT_RIGHT), (W // 2, 0))

# The Earth and its flames: a square around the globe, faded out towards the edges so the flame tips end softly.
cx = int(BW * 0.67)
side = BH
earth = base.crop((cx - side // 2, 0, cx + side // 2, side))
S = 790
earth = earth.resize((S, S), Image.LANCZOS)
mask = Image.radial_gradient("L").resize((S, S))          # 0 in the centre, 255 at the corners
mask = mask.point(lambda v: 255 if v < 150 else max(0, int(255 - (v - 150) * 255 / 70)))
ex, ey = (W - S) // 2, H - S + 10
layer = Image.new("RGB", (W, H))
layer.paste(Image.composite(earth, Image.new("RGB", (S, S)), mask), (ex, ey))
out = ImageChops.lighter(bg, layer)


def font(size):
    f = ImageFont.truetype("bahnschrift.ttf", size)
    f.set_variation_by_name("Bold")
    return f


def width(text, fnt, tracking):
    d = ImageDraw.Draw(Image.new("L", (1, 1)))
    return sum(d.textlength(c, font=fnt) for c in text) + tracking * (len(text) - 1)


# Title: one line, centred, as wide as fits.
text = "BLUE HEAT PORT"
size = 140
while True:
    tr = int(size * 0.11)
    f = font(size)
    tw = width(text, f, tr)
    if tw <= W * 0.86:
        break
    size -= 2
cap = f.getbbox("H")[3] - f.getbbox("H")[1]
top = int(H * 0.07)
left = int((W - tw) / 2)
tmask = Image.new("L", (W, H), 0)
d = ImageDraw.Draw(tmask)
x, y0 = left, top - f.getbbox("H")[1]
for ch in text:
    d.text((x, y0), ch, font=f, fill=255)
    x += d.textlength(ch, font=f) + tr
rule_y = top + cap + int(cap * 0.38)
d.rectangle([left + 4, rule_y, left + int(tw), rule_y + 3], fill=200)

grad = Image.new("RGB", (1, H))
for yy in range(H):
    t = min(max((yy - top) / max(cap, 1), 0), 1)
    grad.putpixel((0, yy), (int(245 - 70 * t), int(250 - 40 * t), 255))
grad = grad.resize((W, H))
glow_tight = Image.merge("RGB", [tmask.point(lambda v: v * 0.25), tmask.point(lambda v: v * 0.62), tmask]).filter(ImageFilter.GaussianBlur(H / 220))
glow_wide = Image.merge("RGB", [tmask.point(lambda v: v * 0.02), tmask.point(lambda v: v * 0.22), tmask.point(lambda v: v * 0.85)]).filter(ImageFilter.GaussianBlur(H / 45))
shadow = tmask.filter(ImageFilter.GaussianBlur(H / 160))
out = ImageChops.subtract(out, Image.merge("RGB", [shadow.point(lambda v: v * 0.5)] * 3))
out = ImageChops.screen(out, glow_wide)
out = ImageChops.screen(out, glow_tight)
out.paste(grad, (0, 0), tmask)
out.save(dst)
if small:
    out.resize((630, 500), Image.LANCZOS).save(small)
print("title size", size, "width", int(tw), "top", top)
