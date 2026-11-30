"""Draws the AllScope radar icon at several sizes and writes allscope.ico."""
import math
import sys
from PIL import Image, ImageDraw, ImageFilter

BG = (8, 11, 17, 255)
ACCENT = (34, 211, 238)
RED = (255, 59, 92)
WHITE = (229, 236, 244)


def draw(size):
    s = size * 4  # supersample
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    pad = s * 0.03
    d.ellipse([pad, pad, s - pad, s - pad], fill=BG)
    cx = cy = s / 2
    r = s / 2 - pad
    # sweep wedge
    wedge = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    wd = ImageDraw.Draw(wedge)
    for i in range(12):
        a = int(150 * (1 - i / 12))
        wd.pieslice([cx - r * 0.93, cy - r * 0.93, cx + r * 0.93, cy + r * 0.93], -60 - (i + 1) * 5, -60 - i * 5, fill=ACCENT + (a,))
    img = Image.alpha_composite(img, wedge)
    d = ImageDraw.Draw(img)
    w = max(2, int(s * 0.045))
    d.ellipse([cx - r * 0.93, cy - r * 0.93, cx + r * 0.93, cy + r * 0.93], outline=ACCENT + (255,), width=w)
    if size >= 32:
        d.ellipse([cx - r * 0.55, cy - r * 0.55, cx + r * 0.55, cy + r * 0.55], outline=ACCENT + (150,), width=max(2, w * 2 // 3))
    # leaking blip with glow
    bx, by = cx + r * 0.42, cy - r * 0.40
    br = r * 0.17
    glow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse([bx - br * 2.2, by - br * 2.2, bx + br * 2.2, by + br * 2.2], fill=RED + (150,))
    glow = glow.filter(ImageFilter.GaussianBlur(s * 0.04))
    img = Image.alpha_composite(img, glow)
    d = ImageDraw.Draw(img)
    d.ellipse([bx - br, by - br, bx + br, by + br], fill=RED + (255,))
    cr = r * 0.11
    d.ellipse([cx - cr, cy - cr, cx + cr, cy + cr], fill=WHITE + (255,))
    return img.resize((size, size), Image.LANCZOS)


if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else "allscope.ico"
    sizes = [256, 64, 48, 32, 24, 16]
    base = draw(256)
    base.save(out, format="ICO", sizes=[(n, n) for n in sizes], append_images=[draw(n) for n in sizes[1:]])
    draw(512).save(out.replace(".ico", "-512.png"))
    print("wrote", out)
