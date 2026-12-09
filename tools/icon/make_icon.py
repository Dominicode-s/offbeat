"""Draws Offbeat's app icon: the wordmark's "o" as a ring, with its accent square just off it, on an ink tile.

Writes src/Offbeat.Resources/Icons/offbeat.ico (16 to 256 px) and offbeat.png (256 px, for the window).
Run from the repo root: python tools/icon/make_icon.py  (needs Pillow)
"""
from pathlib import Path
from PIL import Image, ImageDraw

INK = (0x13, 0x12, 0x11, 255)
EDGE = (0x2E, 0x2C, 0x29, 255)
SIGNAL = (0xF2, 0xCC, 0x4B, 255)
PAPER = (0xEC, 0xE6, 0xDC, 255)
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
SCALE = 8  # supersampling


def draw(size: int) -> Image.Image:
    s = size * SCALE
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    u = s / 32  # one unit on a 32-px grid

    # Small sizes drop the tile's breathing room so the disc stays legible.
    small = size <= 24
    inset = 0 if small else 1 * u
    radius = (5 if small else 6) * u
    d.rounded_rectangle([inset, inset, s - inset - 1, s - inset - 1], radius=radius, fill=INK)
    if not small:
        d.rounded_rectangle([inset, inset, s - inset - 1, s - inset - 1], radius=radius, outline=EDGE, width=max(1, int(0.5 * u)))

    # The wordmark in one glyph: the "o" as a ring, and its accent square just off it, up and to the right.
    cx, cy = (15 if small else 14.5) * u, (17.5 if small else 17.5) * u
    r, w = (9.5 if small else 8) * u, (4 if small else 3.2) * u
    d.ellipse([cx - r, cy - r, cx + r, cy + r], outline=PAPER, width=int(w))
    q = (6 if small else 4.6) * u
    x, y = (22.5 if small else 21.5) * u, (4 if small else 6.5) * u
    d.rectangle([x, y, x + q, y + q], fill=SIGNAL)

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    out = Path("src/Offbeat.Resources/Icons")
    out.mkdir(parents=True, exist_ok=True)
    images = [draw(n) for n in SIZES]
    images[-1].save(out / "offbeat.ico", sizes=[(n, n) for n in SIZES], append_images=images[:-1])
    images[-1].save(out / "offbeat.png")


if __name__ == "__main__":
    main()
