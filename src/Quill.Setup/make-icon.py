"""Draws Quill.ico and QuillLogo.png next to this script, and the SSMS menu icons (the feather alone, no tile; My Servers)
into ../Quill.Ssms/Resources. Needs Pillow: pip install pillow."""
import math
from PIL import Image, ImageDraw

S = 1024
def feather(size):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # Rounded tile with a vertical gradient.
    tile = Image.new("RGBA", (S, S))
    top, bottom = (58, 92, 204), (33, 52, 138)
    for y in range(S):
        t = y / (S - 1)
        c = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        ImageDraw.Draw(tile).line([(0, y), (S, y)], fill=c)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([24, 24, S - 24, S - 24], radius=220, fill=255)
    img.paste(tile, (0, 0), mask)

    # Feather: a vane drawn along an axis from bottom-left to top-right.
    ax0, ay0 = 250, 790   # where the vane starts (near the nib)
    ax1, ay1 = 800, 210   # tip
    L = math.hypot(ax1 - ax0, ay1 - ay0)
    ux, uy = (ax1 - ax0) / L, (ay1 - ay0) / L
    nx, ny = -uy, ux
    pts_left, pts_right = [], []
    n = 60
    for i in range(n + 1):
        t = i / n
        # Vane width: grows quickly, then tapers to the tip; the left side is a bit fuller.
        w = math.sin(math.pi * min(1.0, t * 1.05)) ** 0.8
        wl = 175 * w * (1 - 0.15 * t)
        wr = 120 * w
        px, py = ax0 + ux * L * t, ay0 + uy * L * t
        pts_left.append((px + nx * wl, py + ny * wl))
        pts_right.append((px - nx * wr, py - ny * wr))
    vane = pts_left + list(reversed(pts_right))
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    d.polygon(vane, fill=(255, 255, 255, 255))
    # Notches in the vane.
    for t, side in ((0.45, 1), (0.62, -1), (0.33, -1)):
        px, py = ax0 + ux * L * t, ay0 + uy * L * t
        w = 220
        a = (px + nx * w * side - ux * 60, py + ny * w * side - uy * 60)
        b = (px + nx * 70 * side + ux * 10, py + ny * 70 * side + uy * 10)
        d.line([a, b], fill=(0, 0, 0, 0), width=22)
    img.alpha_composite(layer)
    d = ImageDraw.Draw(img)
    # Rachis (shaft) running through the vane and out as the nib.
    sx0, sy0 = 175, 865
    d.line([(sx0, sy0), (ax0 + ux * L * 0.92, ay0 + uy * L * 0.92)], fill=(44, 66, 160, 255), width=22)
    d.line([(sx0, sy0), (ax0 + 10, ay0 - 10)], fill=(255, 255, 255, 255), width=30)
    img = img.resize((size, size), Image.LANCZOS)
    return img

FEATHER = (74, 120, 224)  # reads on SSMS's dark and light menus alike

def menu_feather(size):
    """The feather on its own, in one blue, filling the square: for the Tools > Quill menu."""
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ax0, ay0, ax1, ay1 = 250, 790, 800, 210
    L = math.hypot(ax1 - ax0, ay1 - ay0)
    ux, uy = (ax1 - ax0) / L, (ay1 - ay0) / L
    nx, ny = -uy, ux
    left, right = [], []
    for i in range(61):
        t = i / 60
        w = math.sin(math.pi * min(1.0, t * 1.05)) ** 0.8
        px, py = ax0 + ux * L * t, ay0 + uy * L * t
        left.append((px + nx * 175 * w * (1 - 0.15 * t), py + ny * 175 * w * (1 - 0.15 * t)))
        right.append((px - nx * 120 * w, py - ny * 120 * w))
    d = ImageDraw.Draw(img)
    d.polygon(left + list(reversed(right)), fill=FEATHER + (255,))
    # One notch, wide enough to survive 16 px.
    t = 0.5
    px, py = ax0 + ux * L * t, ay0 + uy * L * t
    d.line([(px + nx * 230 - ux * 70, py + ny * 230 - uy * 70), (px + nx * 60 + ux * 10, py + ny * 60 + uy * 10)], fill=(0, 0, 0, 0), width=48)
    # The nib: the shaft running out below the vane.
    d.line([(130, 910), (ax0 + 20, ay0 - 20)], fill=FEATHER + (255,), width=70)
    box = img.getbbox()
    side = max(box[2] - box[0], box[3] - box[1])
    cx, cy = (box[0] + box[2]) / 2, (box[1] + box[3]) / 2
    img = img.crop((int(cx - side / 2), int(cy - side / 2), int(cx + side / 2), int(cy + side / 2)))
    return img.resize((size, size), Image.LANCZOS)

def menu_server(size):
    """Two stacked server units with a light each, in the feather's blue: for My Servers."""
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    for top in (150, 560):
        d.rounded_rectangle((110, top, 914, top + 330), radius=70, fill=FEATHER + (255,))
        d.ellipse((690, top + 115, 790, top + 215), fill=(0, 0, 0, 0))
        d.rounded_rectangle((220, top + 140, 560, top + 190), radius=25, fill=(0, 0, 0, 0))
    return img.resize((size, size), Image.LANCZOS)

if __name__ == "__main__":
    import os
    here = os.path.dirname(os.path.abspath(__file__))
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    imgs = [feather(s) for s in sizes]
    imgs[-1].save(os.path.join(here, "Quill.ico"), format="ICO", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
    feather(128).save(os.path.join(here, "QuillLogo.png"))
    menu = os.path.join(here, "..", "Quill.Ssms", "Resources")
    os.makedirs(menu, exist_ok=True)
    # A strip of 16 px images, in the order of usedList in Quill.vsct: the feather, then My Servers.
    strip = Image.new("RGBA", (32, 16), (0, 0, 0, 0))
    strip.paste(menu_feather(16), (0, 0))
    strip.paste(menu_server(16), (16, 0))
    strip.save(os.path.join(menu, "QuillMenu.png"))
