"""Writes a standard Windows .ico: 32-bit BMP frames for small sizes, PNG only for 256 px.
Windows' shell, shortcut and resource loaders all read this format reliably."""
import io, struct, sys
from PIL import Image

def dib(img):
    w, h = img.size
    px = img.convert("RGBA").tobytes("raw", "BGRA")
    row = w * 4
    xor = b"".join(px[(h - 1 - y) * row:(h - y) * row] for y in range(h))  # bottom-up
    mask_row = ((w + 31) // 32) * 4
    and_mask = b"\x00" * (mask_row * h)  # alpha channel does the transparency
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(xor) + len(and_mask), 0, 0, 0, 0)
    return header + xor + and_mask

def write_ico(frames, path):
    frames = sorted(frames, key=lambda im: im.size[0])
    blobs = []
    for im in frames:
        if im.size[0] >= 256:
            buf = io.BytesIO(); im.save(buf, "PNG"); blobs.append(buf.getvalue())
        else:
            blobs.append(dib(im))
    out = struct.pack("<HHH", 0, 1, len(frames))
    offset = 6 + 16 * len(frames)
    for im, blob in zip(frames, blobs):
        s = im.size[0]
        out += struct.pack("<BBBBHHII", 0 if s >= 256 else s, 0 if s >= 256 else s, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    with open(path, "wb") as f:
        f.write(out + b"".join(blobs))

if __name__ == "__main__":
    # Re-pack an existing .ico (any format Pillow reads) into the standard format.
    src = Image.open(sys.argv[1])
    frames = []
    for size in sorted(src.info["sizes"]):
        src.size = size
        frames.append(src.copy().convert("RGBA"))
    write_ico(frames, sys.argv[2])
