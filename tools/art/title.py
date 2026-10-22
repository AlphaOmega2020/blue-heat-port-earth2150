# Puts the "BLUE HEAT PORT" title on the cover: icy white-to-blue letters with a blue glow, left of the Earth.
# Usage: python -I title.py cover_base.png cover_final.png
import sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter, ImageChops

src, dst = sys.argv[1], sys.argv[2]
base = Image.open(src).convert("RGB")
W, H = base.size

def font(size, weight="Bold"):
    f = ImageFont.truetype("bahnschrift.ttf", size)
    f.set_variation_by_name(weight)
    return f

def tracked(draw, xy, text, fnt, tracking, fill):
    """Draws text with extra letter spacing; returns the width."""
    x, y = xy
    for ch in text:
        draw.text((x, y), ch, font=fnt, fill=fill)
        x += draw.textlength(ch, font=fnt) + tracking
    return x - xy[0] - tracking

def width(text, fnt, tracking):
    d = ImageDraw.Draw(Image.new("L", (1, 1)))
    return sum(d.textlength(c, font=fnt) for c in text) + tracking * (len(text) - 1)

lines = [("BLUE HEAT", 172, 19), ("PORT", 172, 19)]
left = int(W * 0.065)
fnts = [(t, font(s), tr) for t, s, tr in lines]
asc = [f.getbbox("H")[3] - f.getbbox("H")[1] for _, f, _ in fnts]
gap = int(asc[0] * 0.30)
block_h = sum(asc) + gap
top = (H - block_h) // 2 - int(H * 0.02)

mask = Image.new("L", (W, H), 0)
d = ImageDraw.Draw(mask)
y = top
for (text, f, tr), a in zip(fnts, asc):
    y0 = y - f.getbbox("H")[1]
    tracked(d, (left, y0), text, f, tr, 255)
    y += a + gap

# A thin rule under the title, as long as the first line.
rule_y = top + block_h + int(asc[0] * 0.42)
rule_w = int(width(lines[0][0], fnts[0][1], lines[0][2]))
d.rectangle([left + 4, rule_y, left + rule_w, rule_y + max(3, H // 400)], fill=200)

# Fill: icy white at the top of each letter to a cold blue at the bottom.
grad = Image.new("RGB", (1, H))
for yy in range(H):
    t = min(max((yy - top) / max(block_h, 1), 0), 1)
    c = (int(245 - 70 * t), int(250 - 40 * t), 255)
    grad.putpixel((0, yy), c)
grad = grad.resize((W, H))

# Glow: tight cyan halo plus a wide blue bloom.
glow_tight = Image.merge("RGB", [mask.point(lambda v: v * 0.25), mask.point(lambda v: v * 0.62), mask]).filter(ImageFilter.GaussianBlur(H / 220))
glow_wide = Image.merge("RGB", [mask.point(lambda v: v * 0.02), mask.point(lambda v: v * 0.22), mask.point(lambda v: v * 0.85)]).filter(ImageFilter.GaussianBlur(H / 45))
shadow = mask.filter(ImageFilter.GaussianBlur(H / 160))
out = base.copy()
out = ImageChops.subtract(out, Image.merge("RGB", [shadow.point(lambda v: v * 0.5)] * 3))
out = ImageChops.screen(out, glow_wide)
out = ImageChops.screen(out, glow_tight)
out.paste(grad, (0, 0), mask)
out.save(dst)
print("title at", left, top, "block", block_h)
