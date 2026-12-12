#!/usr/bin/env python3
"""Generate Windows, macOS, and website icons from packaging/linux/*.png (requires Pillow)."""

import io
from pathlib import Path
import shutil
import struct

from PIL import Image, ImageChops, ImageDraw, ImageOps


ROOT = Path(__file__).resolve().parents[1]
PACKAGING = ROOT / "packaging"
ICNS_SIZES = [(b"icp4", 16), (b"icp5", 32), (b"icp6", 64),
              (b"ic07", 128), (b"ic08", 256), (b"ic09", 512)]
ICO_SIZES = (16, 24, 32, 48, 64, 128, 256)
APPS = [
    ("radio-playout", "icon", "icon-emi"),
    ("radio-playout-schedule", "schedule", "icon-pro"),
    ("radio-playout-import", "import", "icon-import"),
    ("radio-playout-rec", "rec", "icon-rec"),
    ("radio-playout-tempo", "tempo", "icon-tempo"),
    ("radio-playout-online", "online", "icon-online"),
]


def compact_icon(icon):
    """Keep the original symbol legible where the lettering is too small to read."""
    symbol = icon.crop((0, 0, icon.width, int(icon.height * 0.55)))
    red, green, blue, _ = symbol.split()
    brightness = ImageChops.lighter(ImageChops.lighter(red, green), blue)
    alpha = brightness.point(lambda value: max(0, min(255, (value - 42) * 5)))
    symbol.putalpha(alpha)
    symbol = symbol.crop(alpha.getbbox())
    symbol = ImageOps.contain(symbol, (420, 420), Image.Resampling.LANCZOS)

    compact = Image.new("RGBA", (512, 512))
    ImageDraw.Draw(compact).rounded_rectangle((15, 15, 496, 496), 100, fill="#0c1522")
    compact.alpha_composite(symbol, ((512 - symbol.width) // 2, (512 - symbol.height) // 2))
    return compact


def png(image):
    stream = io.BytesIO()
    image.save(stream, format="PNG", optimize=True)
    return stream.getvalue()


def write_icns(path, frames):
    chunks = []
    for kind, size in ICNS_SIZES:
        image = png(frames[size])
        chunks.append(struct.pack(">4sI", kind, len(image) + 8) + image)
    body = b"".join(chunks)
    path.write_bytes(struct.pack(">4sI", b"icns", len(body) + 8) + body)


def write_ico(path, frames):
    entries = []
    images = []
    offset = 6 + 16 * len(ICO_SIZES)
    for size in ICO_SIZES:
        frame = frames[size]
        if size == 256:
            data = png(frame)
        else:
            # Keep the smaller frames as Windows bitmaps for the installer and older icon loaders.
            pixels = frame.tobytes("raw", "BGRA", 0, -1)
            mask = frame.getchannel("A").point(lambda value: 255 if value == 0 else 0).convert("1")
            mask = mask.tobytes("raw", "1", ((size + 31) // 32) * 4, -1)
            data = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(pixels), 0, 0, 0, 0) + pixels + mask
        edge = size % 256
        entries.append(struct.pack("<BBBBHHII", edge, edge, 0, 0, 1, 32, len(data), offset))
        images.append(data)
        offset += len(data)
    path.write_bytes(struct.pack("<HHH", 0, 1, len(entries)) + b"".join(entries + images))


def main():
    for linux, desktop, website in APPS:
        source = PACKAGING / "linux" / f"{linux}.png"
        with Image.open(source) as image:
            icon = image.convert("RGBA")
        if icon.size != (512, 512):
            raise ValueError(f"{source} must be 512 × 512 pixels")
        compact = compact_icon(icon)
        frames = {size: (compact if size <= 48 else icon).resize((size, size), Image.Resampling.LANCZOS)
                  for size in set(ICO_SIZES) | {edge for _, edge in ICNS_SIZES}}
        write_ico(ROOT / "src" / "Playout.App" / "Assets" / f"{desktop}.ico", frames)
        write_icns(PACKAGING / "macos" / f"{desktop}.icns", frames)
        shutil.copyfile(source, ROOT / "website" / "img" / f"{website}.png")


if __name__ == "__main__":
    main()
