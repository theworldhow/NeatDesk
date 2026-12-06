"""Renders the NeatDesk demo video from real app screenshots (see capture/Program.cs).

    python make_video.py                 -> NeatDesk-Demo.mp4
    python make_video.py stills 3 12 30  -> preview/still_*.png at those seconds
"""
import json, math, os, random, subprocess, sys
from collections import OrderedDict
from PIL import Image, ImageDraw, ImageFilter, ImageFont
import numpy as np

W, H, FPS = 1920, 1080, 30
ROOT = os.path.dirname(os.path.abspath(__file__))
SHOTS = os.path.join(ROOT, "shots")

BLUE, BLUE_LIGHT = (37, 99, 235), (96, 165, 250)
WHITE, LIGHT, MUTED = (255, 255, 255), (203, 213, 225), (148, 163, 184)
PANEL, GREEN = (22, 33, 61), (52, 211, 153)

_fonts = {}
def font(size, weight="r"):
    key = (size, weight)
    if key not in _fonts:
        name = {"r": "segoeui.ttf", "b": "segoeuib.ttf", "s": "seguisb.ttf", "l": "segoeuil.ttf"}[weight]
        _fonts[key] = ImageFont.truetype(os.path.join(r"C:\Windows\Fonts", name), size)
    return _fonts[key]

def clamp(x, a=0.0, b=1.0): return max(a, min(b, x))
def seg(t, a, b): return clamp((t - a) / (b - a)) if b > a else float(t >= a)
def ease(x): x = clamp(x); return 1 - (1 - x) ** 3
def smooth(x): x = clamp(x); return x * x * (3 - 2 * x)
def lerp(a, b, x): return a + (b - a) * x

# ---------------------------------------------------------------- drawing helpers

def make_background():
    y = np.linspace(0, 1, H)[:, None]
    x = np.linspace(0, 1, W)[None, :]
    top, bottom = np.array([9, 14, 28.0]), np.array([16, 26, 52.0])
    img = top[None, None, :] * (1 - y[..., None]) + bottom[None, None, :] * y[..., None]
    img = np.repeat(img, W, axis=1)
    glow = np.exp(-(((x - 0.82) / 0.35) ** 2 + ((y - 0.12) / 0.45) ** 2))
    img += glow[..., None] * np.array([14, 34, 90.0])
    glow2 = np.exp(-(((x - 0.1) / 0.3) ** 2 + ((y - 0.95) / 0.35) ** 2))
    img += glow2[..., None] * np.array([8, 20, 60.0])
    return Image.fromarray(np.clip(img, 0, 255).astype(np.uint8)).convert("RGBA")

BG = make_background()

def paste(frame, img, x, y, a=1.0):
    """Alpha-composite img onto frame at (x, y), clipped to the frame, with extra opacity a."""
    if a <= 0.003: return
    x, y = int(round(x)), int(round(y))
    l, t = max(0, -x), max(0, -y)
    r, b = min(img.width, W - x), min(img.height, H - y)
    if r <= l or b <= t: return
    if (l, t, r, b) != (0, 0, img.width, img.height): img = img.crop((l, t, r, b))
    if a < 0.997:
        img = img.copy()
        img.putalpha(img.getchannel("A").point(lambda v: int(v * a)))
    frame.alpha_composite(img, (x + l, y + t))

_text_cache = {}
def text_img(s, f, fill):
    key = (s, f.path, f.size, fill)
    if key not in _text_cache:
        l, _, r, _ = f.getbbox(s)
        ascent, descent = f.getmetrics()   # fixed line box, so every string sits on the same baseline
        img = Image.new("RGBA", (r - l + 8, ascent + descent + 8), (0, 0, 0, 0))
        ImageDraw.Draw(img).text((4 - l, 4), s, font=f, fill=fill + (255,))
        _text_cache[key] = img
    return _text_cache[key]

def text(frame, x, y, s, f, fill=WHITE, a=1.0, anchor="mm"):
    img = text_img(s, f, fill)
    ox = {"l": 0, "m": img.width / 2, "r": img.width}[anchor[0]]
    oy = {"t": 0, "m": img.height / 2, "b": img.height}[anchor[1]]
    paste(frame, img, x - ox, y - oy, a)
    return img.width

def box_img(w, h, radius, fill=None, outline=None, width=0):
    img = Image.new("RGBA", (int(w) + 2, int(h) + 2), (0, 0, 0, 0))
    ImageDraw.Draw(img).rounded_rectangle((0, 0, int(w), int(h)), radius, fill=fill, outline=outline, width=width)
    return img

def box(frame, x, y, w, h, radius, fill=None, outline=None, width=0, a=1.0):
    paste(frame, box_img(w, h, radius, fill, outline, width), x, y, a)

def make_logo(size):
    s = size * 4
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((0, 0, s - 1, s - 1), s // 4.4, fill=BLUE + (255,))
    d.rounded_rectangle((s * .2, s * .30, s * .52, s * .46), s * .04, fill=(219, 234, 254, 255))
    d.rounded_rectangle((s * .2, s * .38, s * .8, s * .74), s * .05, fill=WHITE + (255,))
    d.line([(s * .39, s * .56), (s * .47, s * .64), (s * .62, s * .47)], fill=BLUE + (255,), width=int(s * .055), joint="curve")
    return img.resize((size, size), Image.LANCZOS)

LOGO_BIG, LOGO_SMALL = make_logo(150), make_logo(44)

def make_cursor():
    s = 4
    pts = [(0, 0), (0, 30), (8, 23), (13, 35), (18, 33), (13, 21), (23, 21)]
    img = Image.new("RGBA", (30 * s, 40 * s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.polygon([(2 * s + x * s, 2 * s + y * s) for x, y in pts], fill=WHITE + (255,), outline=(15, 23, 42, 255))
    d.line([(2 * s + x * s, 2 * s + y * s) for x, y in pts + pts[:1]], fill=(15, 23, 42, 255), width=s * 2)
    return img.resize((45, 60), Image.LANCZOS)

CURSOR = make_cursor()

SCRIM = Image.fromarray(np.dstack([
    np.full((300, W), 9, np.uint8), np.full((300, W), 14, np.uint8), np.full((300, W), 28, np.uint8),
    np.repeat((np.clip(np.linspace(0, 1, 300) / 0.42, 0, 1) ** 2 * (3 - 2 * np.clip(np.linspace(0, 1, 300) / 0.42, 0, 1))
               * 252).astype(np.uint8)[:, None], W, axis=1)]), "RGBA")

def caption(frame, tag, line1, line2=None, a=1.0, words_a=None):
    """words_a fades only the two text lines, so the band and step tag hold steady between captions."""
    if a <= 0: return
    paste(frame, SCRIM, 0, H - 300, a)
    y1 = 978 if line2 else 992
    if tag:
        tw = font(20, "b").getlength(tag) + 36
        box(frame, 960 - tw / 2, y1 - 72, tw, 34, 17, fill=BLUE + (255,), a=a)
        text(frame, 960, y1 - 56, tag, font(20, "b"), WHITE, a)
    if words_a is not None: a = a * words_a
    text(frame, 960, y1, line1, font(46, "s"), WHITE, a)
    if line2: text(frame, 960, 1034, line2, font(29), LIGHT, a)

# ---------------------------------------------------------------- app window shots

TITLE_H, PAD = 72, 140

def build_window(name):
    shot = Image.open(os.path.join(SHOTS, name + ".png")).convert("RGBA")
    w, h = shot.width, shot.height + TITLE_H
    win = Image.new("RGBA", (w, h), (243, 244, 246, 255))
    d = ImageDraw.Draw(win)
    d.rectangle((0, 0, w, TITLE_H), fill=(255, 255, 255, 255))
    win.alpha_composite(make_logo(40), (24, 16))
    d.text((78, 18), "NeatDesk", font=font(27, "s"), fill=(31, 41, 55, 255))
    for i, kind in enumerate(("min", "max", "close")):
        cx, cy = w - 236 + i * 88, TITLE_H // 2
        if kind == "min": d.line((cx - 11, cy, cx + 11, cy), fill=(75, 85, 99, 255), width=3)
        elif kind == "max": d.rectangle((cx - 10, cy - 10, cx + 10, cy + 10), outline=(75, 85, 99, 255), width=3)
        else:
            d.line((cx - 11, cy - 11, cx + 11, cy + 11), fill=(75, 85, 99, 255), width=3)
            d.line((cx - 11, cy + 11, cx + 11, cy - 11), fill=(75, 85, 99, 255), width=3)
    d.line((0, TITLE_H - 1, w, TITLE_H - 1), fill=(229, 231, 235, 255), width=2)
    win.alpha_composite(shot, (0, TITLE_H))
    mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, w - 1, h - 1), 26, fill=255)
    win.putalpha(mask)

    canvas = Image.new("RGBA", (w + 2 * PAD, h + 2 * PAD), (0, 0, 0, 0))
    shadow = Image.new("L", canvas.size, 0)
    ImageDraw.Draw(shadow).rounded_rectangle((PAD, PAD + 30, PAD + w, PAD + h + 30), 26, fill=170)
    shadow = shadow.filter(ImageFilter.GaussianBlur(45))
    canvas.putalpha(shadow)
    canvas.alpha_composite(win, (PAD, PAD))
    boxes = {}
    for b in json.load(open(os.path.join(SHOTS, name + ".json"), encoding="utf-8")):
        boxes.setdefault(b["label"], (b["x"], b["y"] + TITLE_H, b["w"], b["h"]))
    return canvas, boxes

WIN = {n: build_window(n) for n in
       ("01_empty", "02_selected", "03_preview", "05_organized", "06_history", "07_undone")}
WIN_W, WIN_H = WIN["01_empty"][0].width - 2 * PAD, WIN["01_empty"][0].height - 2 * PAD

class View:
    """Maps window pixels to screen pixels: a scale and one window point pinned to a screen point."""
    def __init__(self, s=0.48, fx=None, fy=None, sx=960, sy=452):
        self.s, self.fx, self.fy = s, WIN_W / 2 if fx is None else fx, WIN_H / 2 if fy is None else fy
        self.sx, self.sy = sx, sy
    def mix(self, other, x):
        return View(*(lerp(a, b, x) for a, b in zip(self.tuple(), other.tuple())))
    def tuple(self): return (self.s, self.fx, self.fy, self.sx, self.sy)
    def to_screen(self, x, y): return self.sx + (x - self.fx) * self.s, self.sy + (y - self.fy) * self.s
    def rect(self, r):
        x, y = self.to_screen(r[0], r[1])
        return x, y, r[2] * self.s, r[3] * self.s

BASE = View()
_scaled = OrderedDict()

def draw_window(frame, name, view, a=1.0):
    key = (name, round(view.s, 4))
    if key not in _scaled:
        src = WIN[name][0]
        _scaled[key] = src.resize((int(src.width * view.s), int(src.height * view.s)), Image.LANCZOS)
        if len(_scaled) > 8: _scaled.popitem(last=False)
    x, y = view.to_screen(-PAD, -PAD)
    paste(frame, _scaled[key], x, y, a)

def highlight(frame, view, rect, a=1.0, t=0.0, grow=10):
    x, y, w, h = view.rect(rect)
    g = grow + 3 * math.sin(t * 5)
    box(frame, x - g, y - g, w + 2 * g, h + 2 * g, 14, fill=BLUE + (36,), outline=BLUE + (255,), width=5, a=a)

def cursor(frame, t, t0, t1, start, end, click=None):
    """Moves the pointer from start to end during [t0, t1]; draws a click ripple at time `click`."""
    k = smooth(seg(t, t0, t1))
    x, y = lerp(start[0], end[0], k), lerp(start[1], end[1], k)
    if click is not None and 0 <= t - click < 0.45:
        p = (t - click) / 0.45
        r = 16 + 46 * p
        ring = Image.new("RGBA", (int(2 * r) + 8, int(2 * r) + 8), (0, 0, 0, 0))
        ImageDraw.Draw(ring).ellipse((4, 4, 2 * r + 4, 2 * r + 4), outline=BLUE_LIGHT + (255,), width=6)
        paste(frame, ring, x - r - 4, y - r - 4, 1 - p)
    paste(frame, CURSOR, x - 4, y - 3)

def center(view, rect):
    x, y, w, h = view.rect(rect)
    return x + w / 2, y + h / 2

# ---------------------------------------------------------------- file chips

PLAN = json.load(open(os.path.join(SHOTS, "plan.json"), encoding="utf-8"))
EXT_COLORS = {"docx": (59, 130, 246), "xlsx": (34, 197, 94), "csv": (34, 197, 94), "pptx": (249, 115, 22),
              "pdf": (239, 68, 68), "png": (168, 85, 247), "jpg": (168, 85, 247), "txt": (100, 116, 139),
              "zip": (234, 179, 8), "exe": (71, 85, 105), "": (245, 158, 11)}

def make_chip(name, angle):
    f = font(25, "s")
    w = int(f.getlength(name)) + 74
    img = Image.new("RGBA", (w, 54), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((0, 0, w - 1, 53), 14, fill=(248, 250, 252, 255), outline=(203, 213, 225, 255), width=2)
    ext = name.rsplit(".", 1)[-1].lower() if "." in name else ""
    d.rounded_rectangle((16, 15, 40, 39), 6, fill=EXT_COLORS.get(ext, (100, 116, 139)) + (255,))
    d.text((54, 9), name, font=f, fill=(30, 41, 59, 255))
    return img.rotate(angle, resample=Image.BICUBIC, expand=True)

random.seed(11)
EXTRA = ["final_FINAL_v7.pptx", "New Document (2).docx", "Untitled (3).xlsx", "IMG_4821.jpg",
         "download (5).pdf", "Book1.xlsx", "notes.txt", "Copy of Copy of plan.docx"]
HOOK_CHIPS = []
names = [p["Name"].rstrip("\\") for p in PLAN] + EXTRA
random.shuffle(names)
for i, n in enumerate(names):
    col, row = i % 6, i // 6
    HOOK_CHIPS.append(dict(img=make_chip(n, random.uniform(-16, 16)),
                           x=40 + col * 320 + random.uniform(-70, 70), y=60 + row * 170 + random.uniform(-60, 60),
                           ph=random.uniform(0, 6.28), delay=random.uniform(0, 1.3)))

FOLDERS = OrderedDict()
for p in PLAN: FOLDERS.setdefault(p["Category"], []).append(p["Name"].rstrip("\\"))
FOLDERS = OrderedDict(sorted(FOLDERS.items(), key=lambda kv: (-len(kv[1]), kv[0])))
CARD_W, CARD_H = 340, 150
def card_pos(i): return 70 + (i % 5) * (CARD_W + 20), 320 + (i // 5) * (CARD_H + 30)

random.seed(5)
FLY = []
for fi, (folder, files) in enumerate(FOLDERS.items()):
    for n in files:
        FLY.append(dict(img=make_chip(n, random.uniform(-14, 14)), folder=fi,
                        x=random.uniform(60, 1500), y=random.uniform(280, 860), delay=random.uniform(0, 2.6)))

def folder_icon(size, color=(250, 204, 21)):
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((0, size * .14, size * .5, size * .4), size * .08, fill=color + (255,))
    d.rounded_rectangle((0, size * .26, size - 1, size * .86), size * .1, fill=color + (255,))
    return img
FOLDER_ICON = folder_icon(46)

# ---------------------------------------------------------------- scenes

def scene_hook(f, t, d):
    for c in HOOK_CHIPS:
        a = ease(seg(t, c["delay"], c["delay"] + 0.5))
        dim = lerp(1.0, 0.5, smooth(seg(t, 1.4, 2.2)))
        paste(f, c["img"], c["x"] + 14 * math.sin(t * 0.7 + c["ph"]),
              c["y"] + 10 * math.cos(t * 0.6 + c["ph"]) - 40 * (1 - a), a * dim)
    v = smooth(seg(t, 1.3, 2.0))
    box(f, 240, 380, 1440, 320, 40, fill=(9, 14, 28, 235), a=v)
    line = "Where did I save that file?"
    shown = line[: int(len(line) * seg(t, 1.8, 3.4))]
    if shown:
        full = font(88, "b").getlength(line)
        w = text(f, 960 - full / 2, 500, shown, font(88, "b"), WHITE, 1, "lm")
        if int(t * 2.5) % 2 == 0: box(f, 960 - full / 2 + w + 2, 458, 6, 88, 2, fill=BLUE_LIGHT + (255,))
    a2 = ease(seg(t, 4.0, 4.7))
    text(f, 960, 615 + 20 * (1 - a2), "Messy folders steal minutes from every single day.", font(38), LIGHT, a2)

def scene_intro(f, t, d):
    a = ease(seg(t, 0.2, 0.9)); out = 1 - smooth(seg(t, 2.0, 2.5))
    text(f, 960, 540 - 30 * (1 - a), "What if one click fixed it?", font(84, "b"), WHITE, a * out)
    b = ease(seg(t, 2.6, 3.3))
    paste(f, LOGO_BIG, 960 - 75, 330 + 40 * (1 - b), b)
    text(f, 960, 580 + 40 * (1 - b), "NeatDesk", font(120, "b"), WHITE, b)
    c = ease(seg(t, 3.2, 3.9))
    text(f, 960, 690 + 20 * (1 - c), "Your smart digital housekeeper for Windows", font(40), LIGHT, c)

def scene_select(f, t, d):
    x = smooth(seg(t, 1.9, 2.2))
    draw_window(f, "01_empty", BASE, 1)
    if x > 0: draw_window(f, "02_selected", BASE, x)
    btn = WIN["01_empty"][1]["button:Select Folder"]
    if t < 1.9: highlight(f, BASE, btn, ease(seg(t, 0.4, 0.8)), t)
    cursor(f, t, 0.5, 1.5, (1150, 640), center(BASE, btn), click=1.6)
    caption(f, "STEP 1  ·  SELECT FOLDER", "Point it at any messy folder.",
            "Desktop, Downloads, a team share — your choice.", ease(seg(t, 0.2, 0.7)))

def rows_rect(names):
    b = WIN["03_preview"][1]
    rs = [b["row:" + n] for n in names]
    y0, y1 = min(r[1] for r in rs), max(r[1] + r[3] for r in rs)
    return (rs[0][0] + 14, y0, rs[0][2] - 60, y1 - y0)

def scene_analyze(f, t, d):
    b = WIN["03_preview"][1]
    grid = b["grid"]
    apollo = rows_rect([p["Name"] for p in PLAN if p["Category"] == "Apollo Launch"])
    secret = rows_rect(["Passwords.txt"])
    series = rows_rect(["Status Report Feb.docx", "Status Report Jan.docx"])
    why = (grid[0] + 1400, grid[1] + 8, 640, grid[3] - 16)
    def zoom(r): return View(0.66, WIN_W / 2, r[1] + r[3] / 2, 960, 430)
    whyview = View(0.60, WIN_W / 2, grid[1] + grid[3] / 2, 960, 420)
    stops = [(0.0, BASE, None, None), (2.9, BASE, None, None),
             (3.6, zoom(apollo), apollo, ("Groups by subject, not just file type.",
                                          "A document, a spreadsheet, a deck and an image — filed together.")),
             (6.4, zoom(secret), secret, ("Spots sensitive files.", "Passwords are kept apart in their own folder.")),
             (9.0, zoom(series), series, ("Keeps a series together.", "Monthly reports land in one place.")),
             (11.6, whyview, why, ("And it tells you why.", "Every move is explained before you approve it."))]
    view, focus, words, since = BASE, None, None, 0
    for i, (at, v, r, w) in enumerate(stops):
        if t >= at:
            prev = stops[i - 1][1] if i else BASE
            view = prev.mix(v, smooth(seg(t, at, at + 0.7)))
            focus, words, since = r, w, at
    if t < 1.2:
        draw_window(f, "02_selected", BASE)
        btn = WIN["02_selected"][1]["button:Analyze"]
        highlight(f, BASE, btn, ease(seg(t, 0.1, 0.4)), t)
        cursor(f, t, 0.1, 0.8, (700, 600), center(BASE, btn), click=0.9)
    x = smooth(seg(t, 1.1, 1.4))
    if x > 0: draw_window(f, "03_preview", view, x)
    if focus: highlight(f, view, focus, ease(seg(t, since + 0.6, since + 1.0)), t, grow=6)
    if words:
        caption(f, "STEP 2  ·  ANALYZE", words[0], words[1], 1, ease(seg(t, since + 0.15, since + 0.6)))
    else:
        caption(f, "STEP 2  ·  ANALYZE", "See the full plan first.", "Nothing has moved yet.", 1)

def scene_organize(f, t, d):
    T0 = 2.0
    if t < T0 + 0.4:
        a = 1 - smooth(seg(t, T0 - 0.3, T0 + 0.1))
        draw_window(f, "03_preview", BASE, a)
        btn = WIN["03_preview"][1]["button:Organize"]
        highlight(f, BASE, btn, ease(seg(t, 0.2, 0.5)) * a, t)
        if a > 0.5: cursor(f, t, 0.3, 1.2, (900, 650), center(BASE, btn), click=1.3)
        caption(f, "STEP 3  ·  ORGANIZE", "Happy with the plan? One click.", None, a)
    s = t - T0
    if s < 0: return
    a = smooth(seg(s, 0, 0.5))
    arrived = [0] * len(FOLDERS)
    flying = []
    for c in FLY:
        k = seg(s, 0.9 + c["delay"], 0.9 + c["delay"] + 0.9)
        if k >= 1: arrived[c["folder"]] += 1
        else: flying.append((c, k))
    done = sum(arrived) / len(FLY)
    text(f, 70, 110, "Team Share", font(64, "b"), WHITE, a, "lm")
    text(f, 70, 180, f"{sum(arrived)} of {len(FLY)} items filed  ·  {sum(1 for n in arrived if n)} folders",
         font(32), LIGHT, a, "lm")
    score = int(round(lerp(30, 100, done)))
    text(f, 1850, 96, "ORGANIZATION SCORE", font(22, "b"), MUTED, a, "rm")
    text(f, 1850, 160, f"{score}%", font(92, "b"), GREEN if done >= 1 else WHITE, a, "rm")
    box(f, 1450, 222, 400, 12, 6, fill=(51, 65, 85, 255), a=a)
    box(f, 1450, 222, max(12, 400 * score / 100), 12, 6, fill=(GREEN if done >= 1 else BLUE_LIGHT) + (255,), a=a)
    for i, (name, files) in enumerate(FOLDERS.items()):
        x, y = card_pos(i)
        lit = arrived[i] > 0
        box(f, x, y, CARD_W, CARD_H, 18, fill=PANEL + (255,),
            outline=(BLUE_LIGHT if lit else (51, 65, 85)) + (255,), width=3 if lit else 2, a=a)
        paste(f, FOLDER_ICON, x + 22, y + 22, a * (1 if lit else 0.35))
        text(f, x + 84, y + 46, name, font(26, "s"), WHITE if lit else MUTED, a, "lm")
        label = f"{arrived[i]} file{'s' if arrived[i] != 1 else ''}" if lit else "empty"
        text(f, x + 24, y + 106, label, font(23), LIGHT if lit else (100, 116, 139), a, "lm")
    for c, k in flying:
        tx, ty = card_pos(c["folder"])
        e = smooth(k)
        x = lerp(c["x"], tx + CARD_W / 2 - c["img"].width / 2, e)
        y = lerp(c["y"], ty + CARD_H / 2 - c["img"].height / 2, e) - 60 * math.sin(math.pi * e)
        paste(f, c["img"], x, y, a * (1 - seg(k, 0.75, 1.0)))
    if done >= 1:
        end = max(0.9 + c["delay"] + 0.9 for c in FLY)
        caption(f, None, f"{len(FLY)} items. {len(FOLDERS)} folders. One click.", None, ease(seg(s, end + 0.2, end + 0.8)))

def scene_undo(f, t, d):
    undo = WIN["05_organized"][1]["button:Undo"]
    if t < 2.8:
        draw_window(f, "05_organized", BASE)
        caption(f, "SAFETY NET", "Every run is recorded.", "Open History and restore any of them, any time.", ease(seg(t, 0.2, 0.7)))
        x = smooth(seg(t, 0.9, 1.2))
        if x > 0: draw_window(f, "06_history", BASE, x)
    elif t < 5.6:
        s = t - 2.8
        draw_window(f, "05_organized", BASE)
        highlight(f, BASE, undo, ease(seg(s, 0.2, 0.5)), t)
        cursor(f, s, 0.3, 1.4, (1000, 520), center(BASE, undo), click=1.6)
        x = smooth(seg(s, 1.9, 2.2))
        if x > 0: draw_window(f, "07_undone", BASE, x)
        if x < 0.5: caption(f, "UNDO", "Changed your mind?", "One click puts every file back.", 1 - 2 * x)
        else: caption(f, "UNDO", "Restored. Exactly where everything was.", None, 2 * x - 1)
    else:
        draw_window(f, "07_undone", BASE)
        caption(f, "UNDO", "Restored. Exactly where everything was.", None, 1)

def check_icon(size=54):
    img = Image.new("RGBA", (size * 2, size * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.ellipse((0, 0, size * 2 - 1, size * 2 - 1), fill=GREEN + (255,))
    s = size * 2
    d.line([(s * .27, s * .52), (s * .44, s * .68), (s * .74, s * .36)], fill=(6, 40, 30, 255), width=int(s * .1), joint="curve")
    return img.resize((size, size), Image.LANCZOS)
CHECK = check_icon()

SAFETY = [("Preview before anything moves", "You approve the plan, then it runs."),
          ("Full undo, every time", "Each move is recorded and reversible."),
          ("Never overwrites, never deletes a file", "Name clashes get a new name instead."),
          ("Works offline", "Reads file names only. Nothing leaves your PC."),
          ("Keeps out of system folders", "Windows, Program Files and AppData are refused.")]

def scene_safety(f, t, d):
    a = ease(seg(t, 0.1, 0.7))
    text(f, 960, 150 - 20 * (1 - a), "Built so you never lose a file", font(76, "b"), WHITE, a)
    for i, (head, sub) in enumerate(SAFETY):
        k = ease(seg(t, 0.9 + i * 0.9, 1.5 + i * 0.9))
        y = 290 + i * 140
        x = 400 + 60 * (1 - k)
        box(f, x, y, 1120, 112, 22, fill=PANEL + (255,), outline=(51, 65, 85, 255), width=2, a=k)
        paste(f, CHECK, x + 30, y + 29, k)
        text(f, x + 112, y + 38, head, font(36, "s"), WHITE, k, "lm")
        text(f, x + 112, y + 80, sub, font(26), LIGHT, k, "lm")

def scene_close(f, t, d):
    lines = ["Three buttons.", "A few seconds.", "A folder you can finally find things in."]
    out = 1 - smooth(seg(t, 4.2, 4.8))
    for i, s in enumerate(lines):
        k = ease(seg(t, 0.2 + i * 0.9, 0.9 + i * 0.9))
        text(f, 960, 400 + i * 130 + 30 * (1 - k), s, font(84 if i < 2 else 72, "b"),
             WHITE if i < 2 else BLUE_LIGHT, k * out)
    b = ease(seg(t, 4.9, 5.6))
    paste(f, LOGO_BIG, 960 - 75, 250 + 40 * (1 - b), b)
    text(f, 960, 500 + 40 * (1 - b), "NeatDesk", font(120, "b"), WHITE, b)
    c = ease(seg(t, 5.5, 6.2))
    text(f, 960, 615, "No install. Copy one file and run.", font(44, "s"), LIGHT, c)
    e = ease(seg(t, 6.2, 6.9))
    tw = font(34, "b").getlength("Try it on your messiest folder today") + 90
    box(f, 960 - tw / 2, 700, tw, 78, 39, fill=BLUE + (255,), a=e)
    text(f, 960, 738, "Try it on your messiest folder today", font(34, "b"), WHITE, e)
    g = ease(seg(t, 7.0, 7.7))
    text(f, 960, 880, "Created by Ashok Kumar Venkatesan", font(30), MUTED, g)

SCENES = [(scene_hook, 6.6), (scene_intro, 5.4), (scene_select, 4.6), (scene_analyze, 14.6),
          (scene_organize, 10.2), (scene_undo, 8.2), (scene_safety, 8.0), (scene_close, 10.0)]
TOTAL = sum(d for _, d in SCENES)
FADE = 0.35

def render(t):
    start = 0.0
    for i, (fn, dur) in enumerate(SCENES):
        if t < start + dur or i == len(SCENES) - 1:
            local = t - start
            frame = BG.copy()
            fn(frame, local, dur)
            a = 1.0
            if i > 0: a = min(a, seg(local, 0, FADE))
            if i < len(SCENES) - 1: a = min(a, 1 - seg(local, dur - FADE, dur))
            else: a = min(a, 1 - seg(local, dur - 0.6, dur))
            if a < 1: frame = Image.blend(BG, frame, a)
            return frame.convert("RGB")
        start += dur

def main():
    if len(sys.argv) > 1 and sys.argv[1] == "stills":
        os.makedirs(os.path.join(ROOT, "preview"), exist_ok=True)
        for s in sys.argv[2:]:
            render(float(s)).resize((1280, 720), Image.LANCZOS).save(os.path.join(ROOT, "preview", f"still_{float(s):05.1f}.png"))
        return
    import imageio_ffmpeg
    out = os.path.join(ROOT, "NeatDesk-Demo.mp4")
    cmd = [imageio_ffmpeg.get_ffmpeg_exe(), "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24",
           "-s", f"{W}x{H}", "-r", str(FPS), "-i", "-", "-c:v", "libx264", "-pix_fmt", "yuv420p",
           "-crf", "18", "-preset", "medium", "-movflags", "+faststart", out]
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    n = int(TOTAL * FPS)
    for i in range(n):
        proc.stdin.write(render(i / FPS).tobytes())
        if i % 150 == 0: print(f"{i}/{n}", flush=True)
    proc.stdin.close()
    proc.wait()
    print("done", out, f"{TOTAL:.1f}s", os.path.getsize(out))

if __name__ == "__main__":
    main()
