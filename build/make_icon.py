"""Draws the NeatDesk app icon and writes the PNG, .ico and .icns files the Mac app uses."""
import os, subprocess, sys, tempfile
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
ASSETS = os.path.join(HERE, "..", "src", "NeatDesk.Mac", "Assets")
S = 1024

def rounded(draw, box, r, fill):
    draw.rounded_rectangle(box, radius=r, fill=fill)

def icon():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    # macOS icon grid: 824px body centred in 1024 canvas.
    body = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    grad = Image.new("RGBA", (S, S))
    gd = ImageDraw.Draw(grad)
    top, bottom = (59, 130, 246), (29, 78, 216)
    for y in range(S):
        t = y / S
        gd.line([(0, y), (S, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((100, 100, 924, 924), radius=185, fill=255)
    body.paste(grad, (0, 0), mask)
    img = Image.alpha_composite(img, body)

    d = ImageDraw.Draw(img)
    # Three stacked folders = tidy.
    colors = [(191, 219, 254), (224, 236, 255), (255, 255, 255)]
    for i, c in enumerate(colors):
        y = 330 + i * 120
        rounded(d, (260, y - 40, 470, y + 10), 22, c)          # tab
        rounded(d, (260, y, 764, y + 190), 30, c)              # folder body
    # Check mark on the front folder.
    d.line([(430, 690), (500, 760), (630, 620)], fill=(37, 99, 235), width=46, joint="curve")
    for x, y in [(430, 690), (500, 760), (630, 620)]:
        d.ellipse((x - 23, y - 23, x + 23, y + 23), fill=(37, 99, 235))
    return img

def main():
    os.makedirs(ASSETS, exist_ok=True)
    img = icon()
    img.save(os.path.join(ASSETS, "icon-1024.png"))
    img.resize((256, 256), Image.LANCZOS).save(os.path.join(ASSETS, "icon-256.png"))
    img.save(os.path.join(ASSETS, "NeatDesk.ico"), sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    with tempfile.TemporaryDirectory() as tmp:
        iconset = os.path.join(tmp, "NeatDesk.iconset")
        os.makedirs(iconset)
        for size in [16, 32, 128, 256, 512]:
            img.resize((size, size), Image.LANCZOS).save(os.path.join(iconset, f"icon_{size}x{size}.png"))
            img.resize((size * 2, size * 2), Image.LANCZOS).save(os.path.join(iconset, f"icon_{size}x{size}@2x.png"))
        subprocess.run(["iconutil", "-c", "icns", iconset, "-o", os.path.join(HERE, "NeatDesk.icns")], check=True)
    print("icons written")

if __name__ == "__main__":
    sys.exit(main())
