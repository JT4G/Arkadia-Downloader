#!/usr/bin/env python3
"""Generate Arkadia's original download badge. Optional developer tool; Pillow
is required only to regenerate the checked-in PNG and ICO, not to build/run the app."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageChops
import io
import struct

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)


def render(size):
    # Oversample every Windows icon size independently to keep edges sharp.
    factor = max(4, (1024 + size - 1) // size)
    n = size * factor
    scale = n / 256
    def coord(values):
        return tuple(round(v * scale) for v in values)
    def rounded_mask(box, radius):
        mask = Image.new("L", (n, n), 0)
        ImageDraw.Draw(mask).rounded_rectangle(coord(box), radius=round(radius * scale), fill=255)
        return mask
    def gradient(start, end, alpha):
        # Diagonal, understated surface shading and solid black-free transparency.
        vertical = Image.linear_gradient("L").resize((n, n))
        horizontal = vertical.transpose(Image.Transpose.ROTATE_90)
        layer = ImageChops.add(vertical, horizontal, scale=2.0)
        rgb = Image.merge("RGB", tuple(layer.point(lambda v, a=a, b=b: (a * (255-v) + b*v)//255) for a, b in zip(start, end)))
        rgba = rgb.convert("RGBA")
        rgba.putalpha(alpha)
        return rgba
    canvas = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    outer = rounded_mask((9, 9, 247, 247), 56)
    inner = rounded_mask((12, 12, 244, 244), 53)
    canvas.alpha_composite(gradient((57, 112, 111), (24, 61, 67), outer))
    canvas.alpha_composite(gradient((26, 62, 65), (12, 29, 39), inner))
    # Single recognizable, high-contrast download glyph matching Arkadia's UI.
    mask = Image.new("L", (n, n), 0)
    d = ImageDraw.Draw(mask)
    width = round(17 * scale)
    def stroke(points):
        pts = [coord(p) for p in points]
        d.line(pts, fill=255, width=width, joint="curve")
        r = width / 2
        for x, y in pts:
            d.ellipse((round(x-r), round(y-r), round(x+r), round(y+r)), fill=255)
    stroke(((128, 52), (128, 143)))
    stroke(((94, 109), (128, 143), (162, 109)))
    stroke(((65, 151), (65, 183), (191, 183), (191, 151)))
    canvas.alpha_composite(gradient((127, 243, 220), (65, 199, 185), mask))
    return canvas.resize((size, size), Image.Resampling.LANCZOS)


def dib(image):
    """32-bit Windows DIB, bottom-up BGRA plus padded one-bit AND mask.
    Use native DIBs at small sizes for classic icon readers, PNG at large sizes."""
    n = image.width
    rgba = image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes("raw", "BGRA")
    stride = ((n + 31) // 32) * 4
    and_mask = bytearray(stride * n)
    pix = image.load()
    for y in range(n):
        for x in range(n):
            if pix[x, n-1-y][3] == 0:
                and_mask[y * stride + x//8] |= 0x80 >> (x % 8)
    header = struct.pack("<IiiHHIIiiII", 40, n, n*2, 1, 32, 0, len(rgba), 0, 0, 0, 0)
    return header + rgba + and_mask


def main():
    ASSETS.mkdir(exist_ok=True)
    images = {size: render(size) for size in SIZES}
    images[256].save(ASSETS / "Arkadia.png", optimize=True)
    entries = []
    payloads = []
    offset = 6 + 16 * len(SIZES)
    for size, img in images.items():
        if size >= 64:
            stream = io.BytesIO(); img.save(stream, format="PNG", optimize=True)
            payload = stream.getvalue()
        else:
            payload = dib(img)
        edge = size if size < 256 else 0
        entries.append(struct.pack("<BBBBHHII", edge, edge, 0, 0, 1, 32, len(payload), offset))
        payloads.append(payload)
        offset += len(payload)
    icon = struct.pack("<HHH", 0, 1, len(SIZES)) + b"".join(entries) + b"".join(payloads)
    (ASSETS / "Arkadia.ico").write_bytes(icon)
    with Image.open(ASSETS / "Arkadia.ico") as actual:
        assert actual.ico.sizes() == {(size, size) for size in SIZES}
        for size in SIZES:
            assert actual.ico.getimage((size, size)).size == (size, size)
    print("Generated verified multi-resolution Windows icon:", ", ".join(map(str, SIZES)))

if __name__ == "__main__":
    main()
