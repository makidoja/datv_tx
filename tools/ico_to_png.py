"""Write each PNG image inside a Windows .ico to <out>/<w>x<h>/datvtx.png (the hicolor icon layout).

    python3 tools/ico_to_png.py Assets/DatvTx.ico out/icons
"""
import os
import struct
import sys


def main(ico_path, out_dir):
    data = open(ico_path, "rb").read()
    count = struct.unpack("<H", data[4:6])[0]
    written = 0
    for i in range(count):
        entry = data[6 + 16 * i: 22 + 16 * i]
        w = entry[0] or 256
        h = entry[1] or 256
        size, offset = struct.unpack("<II", entry[8:16])
        img = data[offset: offset + size]
        if not img.startswith(b"\x89PNG"):
            continue  # BMP entries: skip, the PNG sizes cover the menu
        d = os.path.join(out_dir, "%dx%d" % (w, h))
        os.makedirs(d, exist_ok=True)
        with open(os.path.join(d, "datvtx.png"), "wb") as f:
            f.write(img)
        written += 1
    print("wrote %d icon sizes to %s" % (written, out_dir))
    return 0 if written else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2]))
