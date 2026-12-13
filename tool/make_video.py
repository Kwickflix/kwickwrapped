"""KwickWrapped - one member's year as a video for the TV.

    python make_video.py <member data json> <output mp4> [--tz America/Chicago] [--silent]

(To make every member's video in one go, use make_videos.py. This is the one-video maker it calls.)

The Jellyfin TV apps cannot show the cards, but every one of them can play a plain video.
This turns ONE member's numbers (the same shape the cards read: year, me, community) into
a 1920x1080 video that says what the cards say, slide for slide, in the same order and
under the same rules. Pillow draws the slides, ffmpeg joins them. A data file with no "me"
part makes the video for everybody else: the whole server's year, and where to find your own.

Needs:  pip install pillow numpy qrcode   and ffmpeg on the PATH.

Rules carried over from the cards (web/kwickwrapped.js):
  * never a member total, a per-title member count, or two numbers a total could be
    worked out from;
  * a member sees a place (the ten biggest watchers) OR a percentage (the rest of the top
    half), never both, and the lower half get no rank slide;
  * a quiet year gets the short version.

What is different on a TV: no buttons, so "Tap To Start" and "Save it as a picture" are
gone and the wrap-up slide carries a QR code to the page with the cards instead (share_page
in config.json; left off when there is none); the clock slide cannot ask the viewer's own
clock, so it uses the time zone in config.json or --tz.

The name on the slides, the site and the page come from the data file's "host" part, then
config.json. Posters are read from your Jellyfin signed out (pictures only, nothing else). A
poster that cannot be read becomes a letter tile, as on the cards. Prints counts only: never
a username and never a title.
"""

import argparse
import datetime
import hashlib
import io
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
import wave
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

import kww_config

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
BANNER = ROOT / "plugin" / "art" / "KwickWrapped Rewind Chevron Banner.png"
# Where the fonts are. Windows' own Segoe is the look it was drawn for; anywhere else it uses
# DejaVu Sans Bold if that is installed, and Pillow's built-in font if not. KWW_FONT_DIR names
# another folder (it must hold the three Segoe files named below, or the fallbacks are used).
FONT_DIR = Path(os.environ.get("KWW_FONT_DIR") or Path(os.environ.get("WINDIR", r"C:\Windows")) / "Fonts")
OTHER_FONTS = ("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", "/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf",
               "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf", "/Library/Fonts/Arial Bold.ttf",
               "/System/Library/Fonts/Supplemental/Arial Bold.ttf")

# ---------------------------------------------------------------- the look
W, H, FPS = 1920, 1080, 30
S = 2                                   # everything is drawn at twice the size, then shrunk (smooth edges)
LEFT, RIGHT, TOP, BOTTOM = 96, 1824, 54, 1026   # nothing sits outside this box (TVs cut the edges off)

BG = (18, 17, 19)                       # #121113
BG2 = (26, 24, 25)                      # #1a1819
LINE = (59, 57, 61)                     # #3b393d
BLUE = (8, 105, 252)                    # #0869fc
YELLOW = (254, 198, 28)                 # #fec61c
TEXT = (251, 251, 251)                  # #fbfbfb
SOFT = (216, 213, 220)                  # body words
MUTED = (165, 162, 170)                 # small words
HEART = (240, 62, 92)

BLACK, BOLD, SEMI = "seguibl.ttf", "segoeuib.ttf", "seguisb.ttf"
WIDE_FACES = ("YuGothB.ttc", "malgunbd.ttf", "msyhbd.ttc")     # for titles Segoe cannot draw

MONTHS = ["January", "February", "March", "April", "May", "June", "July", "August", "September",
          "October", "November", "December"]
DAYS = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"]

T_SLIDE, T_BEAT, T_OPEN = 0.6, 0.4, 0.7      # seconds each change takes

# Standard-time hour offsets, used when this computer has no time zone table.
ZONES = {"america/new_york": -5, "america/chicago": -6, "america/denver": -7, "america/phoenix": -7,
         "america/los_angeles": -8, "america/anchorage": -9, "pacific/honolulu": -10, "utc": 0,
         "europe/london": 0, "europe/berlin": 1, "europe/paris": 1, "australia/sydney": 10}


# ---------------------------------------------------------------- wording, same as the cards
def js_round(x):
    return int(math.floor(x + 0.5))


def whole(n):
    return f"{js_round(n):,}"


def one_place(x):
    """Math.round(x * 10) / 10 as JavaScript prints it: 19 not 19.0, 14.4 stays 14.4."""
    r = js_round(x * 10) / 10
    return str(int(r)) if r == int(r) else str(r)


def hrs(h):
    return whole(h) if h >= 100 else one_place(h)


def counted(v):
    """The big number with one decimal place: 14.4, 5.0, and no decimals from 100 up."""
    r = js_round(v * 10) / 10
    return f"{r:.0f}" if v >= 100 else f"{r:.1f}"


def plural(n, one, many):
    return whole(n) + " " + (one if n == 1 else many)


def day(iso, long=False):
    try:
        d = datetime.date.fromisoformat(str(iso or ""))
    except ValueError:
        return ""
    short = f"{MONTHS[d.month - 1]} {d.day}"
    return f"{DAYS[d.weekday()]}, {short}" if long else short


def clock(h):
    return f"{12 if h % 12 == 0 else h % 12} {'AM' if h < 12 else 'PM'}"


def standing(me):
    rank = me.get("rank") or 0
    rank = rank if 0 < rank <= 10 else 0
    pct = me.get("top_pct") or 0
    pct = pct if (not rank and 0 < pct <= 50) else 0
    return rank, pct


def utc_offset(tz, year):
    """Whole hours ahead of world time, in winter (the cards ask the viewer's clock in December)."""
    try:
        return int(round(float(tz)))
    except (TypeError, ValueError):
        pass
    try:
        import zoneinfo
        when = datetime.datetime(int(year), 12, 15, 12, tzinfo=zoneinfo.ZoneInfo(tz))
        return int(round(when.utcoffset().total_seconds() / 3600))
    except Exception:                                            # noqa: BLE001  (no zone table on this computer)
        pass
    key = str(tz).strip().lower()
    if key in ZONES:
        return ZONES[key]
    raise SystemExit("Time zone not known here. Run  pip install tzdata  or give hours instead, like --tz -6")


# ---------------------------------------------------------------- drawing helpers
_fonts = {}


def font(face, px):
    key = (face, int(px))
    if key not in _fonts:
        made = None
        for path in [FONT_DIR / face, FONT_DIR / "segoeui.ttf", *OTHER_FONTS]:
            try:
                made = ImageFont.truetype(str(path), int(px))
                break
            except OSError:
                continue
        _fonts[key] = made or ImageFont.load_default(int(px))    # Pillow's own font (10.1 and newer)
    return _fonts[key]


def face_for(face, text):
    """Segoe has no Chinese, Japanese or Korean letters; swap in a font that does."""
    if any(ord(ch) >= 0x2E80 for ch in text):
        for wide in WIDE_FACES:
            if (FONT_DIR / wide).exists():
                return wide
    return face


def tw(text, face, size):
    return font(face_for(face, text), round(size * S)).getlength(text) / S


def clip(text, face, size, max_w):
    if tw(text, face, size) <= max_w:
        return text
    while len(text) > 1 and tw(text + "\u2026", face, size) > max_w:
        text = text[:-1].rstrip()
    return text + "\u2026"


def wrap(text, face, size, max_w, max_lines):
    """Lines that fit max_w. Returns (lines, cut) where cut says words had to be dropped."""
    words, lines, cur = str(text).split(), [], ""
    for i, word in enumerate(words):
        trial = (cur + " " + word).strip()
        if cur and tw(trial, face, size) > max_w:
            lines.append(cur)
            cur = word
            if len(lines) == max_lines:
                lines[-1] = clip(lines[-1] + " " + " ".join(words[i:]), face, size, max_w)
                return lines, True
        else:
            cur = trial
    if cur:
        lines.append(cur)
    cut = False
    for i, ln in enumerate(lines):
        if tw(ln, face, size) > max_w:
            lines[i], cut = clip(ln, face, size, max_w), True
    return lines, cut


def fit(text, face, sizes, max_w, max_lines):
    """The biggest size in `sizes` at which the text fits in max_lines; else the smallest, cut."""
    for size in sizes:
        lines, cut = wrap(text, face, size, max_w, max_lines)
        if not cut:
            return size, lines
    return sizes[-1], wrap(text, face, sizes[-1], max_w, max_lines)[0]


def P(v):
    return int(round(v * S))


class Canvas:
    """A 1920x1080 page. Give it TV pixels; it draws at twice the size and shrinks at the end."""

    def __init__(self, base=None):
        self.im = Image.new("RGB", (W * S, H * S), BG) if base is None else base
        self.d = ImageDraw.Draw(self.im)

    def text(self, x, y, s, face, size, fill, anchor="ls", shadow=None, stroke=None):
        f = font(face_for(face, s), round(size * S))
        if shadow:
            self.d.text((P(x + shadow[0]), P(y + shadow[1])), s, font=f, fill=shadow[2], anchor=anchor)
        if stroke:
            self.d.text((P(x), P(y)), s, font=f, fill=fill, anchor=anchor, stroke_width=P(stroke[0]), stroke_fill=stroke[1])
        else:
            self.d.text((P(x), P(y)), s, font=f, fill=fill, anchor=anchor)

    def rect(self, x0, y0, x1, y1, fill=None, outline=None, width=2):
        self.d.rectangle([P(x0), P(y0), P(x1) - 1, P(y1) - 1], fill=fill, outline=outline, width=P(width) if outline else 0)

    def panel(self, x0, y0, x1, y1, fill=BG2, border=YELLOW, shadow=BLUE, off=8, width=2):
        """A box in the cards' look: a hard shadow down and to the right, a 2px border."""
        if shadow:
            self.rect(x0 + off, y0 + off, x1 + off, y1 + off, fill=shadow)
        self.rect(x0, y0, x1, y1, fill=fill, outline=border, width=width)

    def mark(self, x, y, h, fade=1.0, colours=(BLUE, YELLOW)):
        """The two rewind chevrons from the banner."""
        k = h / 24.0
        for pts, col in (([(14, 3.5), (5, 12), (14, 20.5)], colours[0]), ([(28, 3.5), (19, 12), (28, 20.5)], colours[1])):
            col = tuple(int(BG[i] + (col[i] - BG[i]) * fade) for i in range(3))
            xy = [(P(x + px * k), P(y + py * k)) for px, py in pts]
            wd = max(2, P(5.5 * k))
            self.d.line(xy, fill=col, width=wd, joint="curve")
            r = wd / 2
            for cx, cy in xy:
                self.d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=col)

    def heart(self, cx, cy, size, fill=HEART, shadow=None, off=0):
        pts = []
        for i in range(200):
            t = 2 * math.pi * i / 200
            hx = 16 * math.sin(t) ** 3
            hy = 13 * math.cos(t) - 5 * math.cos(2 * t) - 2 * math.cos(3 * t) - math.cos(4 * t)
            pts.append((hx / 32.0 * size, -hy / 32.0 * size))
        if shadow:
            self.d.polygon([(P(cx + off + px), P(cy + off + py)) for px, py in pts], fill=shadow)
        self.d.polygon([(P(cx + px), P(cy + py)) for px, py in pts], fill=fill)

    def picture(self, img, x, y, w, h, title, off=10, border=TEXT):
        """A poster, cut to fit, with the hard shadow. No picture: a letter tile."""
        self.rect(x + off, y + off, x + w + off, y + h + off, fill=BLUE)
        if img is None:
            self.rect(x, y, x + w, y + h, fill=BG2)
            letter = (str(title or "?").strip()[:1] or "?").upper()
            self.text(x + w / 2, y + h / 2, letter, BLACK, h * 0.42, YELLOW, anchor="mm")
        else:
            tw_, th_ = P(w), P(h)
            src = img
            scale = max(tw_ / src.width, th_ / src.height)
            src = src.resize((max(tw_, round(src.width * scale)), max(th_, round(src.height * scale))), Image.LANCZOS)
            lx, ty = (src.width - tw_) // 2, (src.height - th_) // 2
            self.im.paste(src.crop((lx, ty, lx + tw_, ty + th_)), (P(x), P(y)))
        self.d.rectangle([P(x), P(y), P(x + w) - 1, P(y + h) - 1], outline=border, width=P(2))

    def done(self):
        return self.im.resize((W, H), Image.LANCZOS)


def rich(c, x, y, text, size, max_w, line_h, align="left", tail_heart=False, max_lines=4):
    """A sentence with **bold** parts, wrapped. y is the first line's baseline. Returns the last baseline."""
    toks, pending = [], False
    for i, part in enumerate(str(text).split("**")):
        for j, word in enumerate(part.split(" ")):
            if j > 0:
                pending = True
            if word:
                toks.append((word, i % 2 == 1, pending))
                pending = False
    space = tw(" ", SEMI, size)
    lines, cur, cur_w = [], [], 0.0
    for word, bold, gap in toks:
        w = tw(word, BOLD if bold else SEMI, size)
        lead = space if (gap and cur) else 0.0
        if cur and gap and cur_w + lead + w > max_w and len(lines) < max_lines - 1:
            lines.append((cur, cur_w))
            cur, cur_w, lead = [], 0.0, 0.0
        cur.append((word, bold, lead, w))
        cur_w += lead + w
    if cur:
        lines.append((cur, cur_w))
    end_x = x
    for n, (row, row_w) in enumerate(lines):
        px = x if align == "left" else (x - row_w / 2 if align == "center" else x - row_w)
        for word, bold, lead, w in row:
            px += lead
            c.text(px, y + n * line_h, word, BOLD if bold else SEMI, size, YELLOW if bold else SOFT)
            px += w
        end_x = px
    last = y + (len(lines) - 1) * line_h
    if tail_heart:
        c.heart(end_x + size * 0.62, last - size * 0.30, size * 0.92)
    return last


def kicker(c, text, y=210, x=LEFT):
    c.rect(x, y - 34, x + 10, y + 4, fill=BLUE)
    c.text(x + 28, y, text, BOLD, 44, YELLOW)


def big_number(c, x, baseline, s, size, max_w):
    while size > 110 and tw(s, BLACK, size) > max_w:
        size -= 10
    off = max(5, size * 0.03)
    c.text(x, baseline, s, BLACK, size, YELLOW, shadow=(off, off, BLUE))
    return size


def name_line(c, baseline, text, fill, size, max_w, shadow=7, floor=0.5, room=60, draw=True):
    """A big headline that holds the server's name, which can be any length.

    A name that nearly fits is shrunk a little (down to `floor` of the full size) and stays on
    one line. A longer one goes onto two lines, as big as will fit, instead of being shrunk to
    nothing or cut off; only a name too long even for that is cut. Returns how far down the
    rest of the slide has to move to make room for a second line (0 when there is none, never
    more than `room`). draw=False only measures."""
    one = size
    while one > size * floor and tw(text, BLACK, one) > max_w:
        one -= 4
    if tw(text, BLACK, one) <= max_w:
        if draw:
            c.text(LEFT - 6, baseline, text, BLACK, one, fill, shadow=(shadow, shadow, BLUE))
        return 0

    def drop(s):                                     # two lines of size s, their top where the big line's was
        return s * 1.08 - (size - s) * 0.72
    sizes = [s for s in (round(size * f) for f in (0.74, 0.68, 0.62, 0.56, 0.5, 0.44, 0.38)) if drop(s) <= room]
    two, lines = fit(text, BLACK, sizes or [round(size * 0.38)], max_w, 2)
    first = baseline - (size - two) * 0.72
    off = max(4, round(shadow * two / size))
    for n, line in enumerate(lines if draw else ()):
        c.text(LEFT - 6, first + n * two * 1.08, line, BLACK, two, fill, shadow=(off, off, BLUE))
    return max(0, round(drop(two))) if len(lines) > 1 else 0


def badge(c, x, y, text, size=40):
    """An outlined label (never filled with the accent colour)."""
    w = tw(text, BOLD, size) + 56
    h = size * 1.9
    c.panel(x, y, x + w, y + h, fill=BG, border=YELLOW, shadow=BLUE, off=6)
    c.text(x + w / 2, y + h / 2 - size * 0.04, text, BOLD, size, TEXT, anchor="mm")
    return w


# ---------------------------------------------------------------- posters (pictures only, read signed out)
POSTER_PATH = re.compile(r"^/Items/[0-9a-fA-F]{32}/Images/[A-Za-z]+(/\d+)?(\?[\w=&%.\-]*)?$")


class Posters:
    def __init__(self, base, cache_dir=None, enabled=True):
        self.base, self.enabled, self.mem = base.rstrip("/"), enabled, {}
        self.cache = Path(cache_dir) if cache_dir else None
        self.asked = self.got = 0
        if self.cache:
            self.cache.mkdir(parents=True, exist_ok=True)

    def get(self, path):
        if not self.enabled or not path or not POSTER_PATH.match(str(path)):
            return None
        if path in self.mem:
            return self.mem[path]
        self.asked += 1
        img, raw = None, None
        spot = self.cache / (hashlib.sha1(path.encode("utf-8")).hexdigest() + ".jpg") if self.cache else None
        try:
            if spot and spot.exists():
                raw = spot.read_bytes()
            else:
                url = self.base + path + ("&" if "?" in path else "?") + "fillWidth=600&fillHeight=900&quality=90"
                req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0", "Accept": "image/*"})
                with urllib.request.urlopen(req, timeout=30) as r:
                    if not str(r.headers.get("Content-Type", "")).startswith("image/"):
                        raise ValueError("not a picture")
                    raw = r.read(8 * 1024 * 1024)
                if spot:                                         # whole file or nothing: videos are made side by side
                    part = spot.with_name(f"{spot.name}.{os.getpid()}.{threading.get_ident()}.part")
                    part.write_bytes(raw)
                    os.replace(part, spot)
            img = Image.open(io.BytesIO(raw))
            img.load()
            img = img.convert("RGB")
            self.got += 1
        except Exception:                                        # noqa: BLE001  (any failure = letter tile)
            img = None
        self.mem[path] = img
        return img


# ---------------------------------------------------------------- the slides
def look_for(data, config=None):
    """The name, site, page and server the slides use: the data file's "host" part first (so the
    video says what the cards say), then config.json, then the server's own name as the data
    file has it, then plain "Jellyfin"."""
    config = kww_config.load() if config is None else config
    host = data.get("host") if isinstance(data.get("host"), dict) else {}
    page = kww_config.share_page(config)
    return {
        "brand": str(host.get("brand") or config.get("brand") or "").strip() or str(data.get("server") or "").strip() or "Jellyfin",
        "site": str(host.get("site") or config.get("site") or "").strip(),
        "page": page,
        "server": str(config.get("jellyfin_url") or "").strip(),
    }


def shown(address):
    """An address as it is printed under the QR code: no https://, no slash on the end."""
    return re.sub(r"^https?://", "", str(address or "")).rstrip("/")


class Ctx:
    def __init__(self, data, posters, shift, look=None):
        self.data, self.me, self.com = data, data.get("me") or {}, data.get("community") or {}
        self.year = int(data.get("year") or self.me.get("year") or datetime.date.today().year)
        self.posters, self.shift = posters, shift
        look = look or {}
        self.brand = look.get("brand") or "Jellyfin"
        self.site = look.get("site") or ""
        self.page = look.get("page") or ""
        self.total = 1


def page(ctx, idx, word):
    """A fresh page with the things every slide has: faint word, the mark, the progress line."""
    c = Canvas()
    if word:
        size = 380
        while size > 140 and tw(word, BLACK, size) > 1180:
            size -= 10
        c.text(1876, 992, word, BLACK, size, (21, 20, 23), anchor="rs", stroke=(2, (42, 40, 46)))
    c.mark(LEFT, 56, 36)
    lx = LEFT + 36 * 33 / 24 + 16
    c.text(lx, 86, "KwickWrapped", BOLD, 30, TEXT)
    c.text(lx + tw("KwickWrapped ", BOLD, 30), 86, str(ctx.year), BOLD, 30, YELLOW)
    n, gap = ctx.total, 8
    seg = (RIGHT - LEFT - gap * (n - 1)) / n
    for i in range(n):
        x0 = LEFT + i * (seg + gap)
        c.rect(x0, 1002, x0 + seg, 1008, fill=YELLOW if i <= idx else (52, 50, 56))
    return c


def s_intro(ctx, c, full):
    me = ctx.me
    c.mark(1120, 250, 580, fade=0.22)
    kicker(c, "KwickWrapped", y=330)
    c.text(LEFT - 6, 500, "Your " + str(ctx.year), BLACK, 160, TEXT, shadow=(7, 7, BLUE))
    down = name_line(c, 660, "On " + ctx.brand, YELLOW, 160, RIGHT - LEFT, shadow=7)
    last = rich(c, LEFT, 770 + down, "Every show, every movie, every late night. Here is your year in review.", 46, 1100, 62)
    through = str(me.get("through") or ctx.data.get("through") or "")
    if through and through < f"{ctx.year}-12-31":
        c.text(LEFT, last + 84, "Covers January 1 to " + day(through) + ".", SEMI, 36, MUTED)


def s_quiet(ctx, c, full):
    me = ctx.me
    hours = me.get("hours") or 0
    kicker(c, "A Quiet Year")
    big_number(c, LEFT - 8, 530, counted(hours), 340, 900)
    c.text(LEFT, 644, "Hour Watched" if hours == 1 else "Hours Watched", BLACK, 70, TEXT)
    if full:
        rich(c, LEFT, 754, "Not much on the screen this year, so there is not enough to build your full Wrapped. "
                           "Watch a little more and next year's is yours.", 46, 1300, 62)


def s_hours(ctx, c, full):
    me = ctx.me
    counts = me.get("counts") or {}
    kicker(c, "Time Watched")
    big_number(c, LEFT - 8, 530, whole(me["hours"]), 340, 880)
    c.text(LEFT, 644, "Hours Watched", BLACK, 70, TEXT)     # low enough to clear a comma in the number
    if not full:
        return
    days = me["hours"] / 24
    rich(c, LEFT, 754,f"That is **{one_place(days)} days** of non-stop watching." if days >= 2
         else f"Every minute of it on {ctx.brand}.", 48, 860, 64)
    tiles = [(whole(me.get("plays") or 0), "Plays"), (whole(me.get("days_active") or 0), "Days Watched"),
             (whole((counts.get("shows") or 0) + (counts.get("movies") or 0)), "Titles")]
    for i, (value, label) in enumerate(tiles):
        y0 = 215 + i * 232
        c.panel(1040, y0, 1812, y0 + 190)
        size = 104
        while size > 60 and tw(value, BLACK, size) > 380:
            size -= 6
        c.text(1086, y0 + 132, value, BLACK, size, YELLOW)
        c.text(1766, y0 + 122, label, BOLD, 44, SOFT, anchor="rs")


def poster_row(ctx, c, items):
    """Up to five posters side by side: place number, title, two short lines."""
    n = len(items)
    pw, ph, gap = 300, 450, 51
    x = LEFT + (RIGHT - LEFT - (n * pw + (n - 1) * gap)) / 2
    y = 332
    for i, (title, img, line1, line2) in enumerate(items):
        x0 = x + i * (pw + gap)
        c.picture(ctx.posters.get(img), x0, y, pw, ph, title)
        c.rect(x0 - 4, y - 14 + 6, x0 + 60 + 2, y + 50 + 6, fill=BLUE)
        c.rect(x0 - 10, y - 14, x0 + 56, y + 50, fill=YELLOW, outline=BG, width=2)
        c.text(x0 + 23, y + 17, str(i + 1), BLACK, 44, BG, anchor="mm")
        size, lines = fit(title, BOLD, [34, 30, 27], pw, 2)
        by = y + ph + 54
        for ln in lines:
            c.text(x0, by, ln, BOLD, size, TEXT)
            by += 42
        c.text(x0, by + 2, line1, BOLD, 29, YELLOW)
        if line2:
            c.text(x0, by + 40, line2, SEMI, 29, MUTED)


def s_shows(ctx, c, full):
    shows = (ctx.me.get("top_shows") or [])[:5]
    kicker(c, "Top Shows", y=190)
    c.text(LEFT, 282, "Your Top " + (f"{len(shows)} Shows" if len(shows) > 1 else "Show"), BLACK, 80, TEXT)
    poster_row(ctx, c, [(s["title"], s.get("img"), hrs(s["hours"]) + " Hours",
                         plural(s.get("episodes") or 0, "Episode", "Episodes")) for s in shows])


def s_show1(ctx, c, full):
    s1 = ctx.me["top_shows"][0]
    c.picture(ctx.posters.get(s1.get("img")), 150, 196, 440, 660, s1["title"], off=14)
    x, max_w = 700, RIGHT - 700
    size, lines = fit(s1["title"], BLACK, [124, 108, 92, 80, 68], max_w, 3)
    top = 300 + (3 - len(lines)) * 48
    kicker(c, "Your #1 Show", y=top, x=x)
    by = top + 40 + size * 0.86
    for ln in lines:
        c.text(x - 4, by, ln, BLACK, size, TEXT, shadow=(max(4, size * 0.045), max(4, size * 0.045), BLUE))
        by += size * 1.12
    if not full:
        return
    by = by - size * 1.12 + 96
    by = rich(c, x, by, "**" + hrs(s1["hours"]) + " hours** across " + plural(s1.get("episodes") or 0, "episode", "episodes") + ".",
              50, max_w, 66)
    fan = s1.get("fan")
    label = f"You Are Its #{fan} Fan" if fan in (1, 2, 3) else ("Top 10% Of Its Fans" if fan == "top10" else None)
    if label:
        badge(c, x, by + 48, label, 42)


def s_movies(ctx, c, full):
    movies = (ctx.me.get("top_movies") or [])[:5]
    kicker(c, "Top Movies", y=190)
    c.text(LEFT, 282, "Your Top " + (f"{len(movies)} Movies" if len(movies) > 1 else "Movie"), BLACK, 80, TEXT)
    rows = []
    for m in movies:
        title = m["title"] + (f" ({m['year']})" if m.get("year") else "")
        times = m.get("times") or 0
        rows.append((title, m.get("img"), f"Watched {times} Times" if times > 1 else hrs(m["hours"]) + " Hours",
                     hrs(m["hours"]) + " Hours" if times > 1 else ""))
    poster_row(ctx, c, rows)


def s_binge(ctx, c, full):
    b = ctx.me["binge"]
    kicker(c, "Biggest Binge")
    big_number(c, LEFT - 8, 510, counted(b["hours"]), 310, 900)
    c.text(LEFT, 604, "Hours In One Day", BLACK, 70, TEXT)
    if not full:
        return
    c.text(LEFT, 730, day(b.get("date"), True), BLACK, 76, YELLOW)
    title = clip(str(b.get("title") or ""), BOLD, 48, 900)
    eps = b.get("episodes") or 0
    rich(c, LEFT, 820, f"Mostly **{title}**, {eps} episodes of it." if eps > 1 else f"Mostly **{title}**.", 48, 1500, 64)


def bar_chart(c, values, labels, top, bar_w, y_top=388, y_base=800, label_size=36):
    n = len(values)
    peak = max(list(values) + [0.0001])
    gap = (RIGHT - LEFT - n * bar_w) / (n - 1)
    c.rect(LEFT, y_base, RIGHT, y_base + 3, fill=LINE)
    for i, v in enumerate(values):
        x0 = LEFT + i * (bar_w + gap)
        h = max(8, (y_base - y_top) * (v / peak))
        c.rect(x0, y_base - h, x0 + bar_w, y_base, fill=YELLOW if i == top else BLUE)
        if labels[i]:
            half = tw(labels[i], BOLD, label_size) / 2
            mid = min(max(x0 + bar_w / 2, LEFT + half), RIGHT - half)
            c.text(mid, y_base + 58, labels[i], BOLD, label_size, YELLOW if i == top else MUTED, anchor="ms")


def s_months(ctx, c, full):
    me = ctx.me
    top = (me.get("top_month") or 1) - 1
    kicker(c, "Your Year", y=190)
    head = MONTHS[top] + " Was Your Biggest Month"
    size, lines = fit(head, BLACK, [84, 76, 68], RIGHT - LEFT, 1)
    c.text(LEFT, 288, lines[0], BLACK, size, TEXT)
    if not full:
        return
    bar_chart(c, me["months"], [m[0] for m in MONTHS], top, 96)
    rich(c, LEFT, 950, "**" + hrs(me["months"][top]) + " hours** watched that month.", 48, 1600, 64)


def s_clock(ctx, c, full):
    me = ctx.me
    utc = me["hours_utc"]
    local = [utc[((h - ctx.shift) % 24 + 24) % 24] or 0 for h in range(24)]
    peak = local.index(max(local))

    def six(start):
        return sum(local[(start + i) % 24] for i in range(6))

    kinds = sorted([("Night Owl", six(22)), ("Early Bird", six(4)), ("Daytime Watcher", six(10)),
                    ("Prime Time Regular", six(16))], key=lambda k: -k[1])
    wd = me.get("weekdays") or []
    best = wd.index(max(wd)) if wd else -1
    kicker(c, "When You Watch", y=190)
    c.text(LEFT, 288, "You Are A " + kinds[0][0], BLACK, 84, TEXT)
    if not full:
        return
    labels = ["12AM" if i == 0 else "6AM" if i == 6 else "12PM" if i == 12 else "6PM" if i == 18 else "" for i in range(24)]
    bar_chart(c, local, labels, peak, 52, label_size=32)
    rich(c, LEFT, 950, "Your peak hour is **" + clock(peak) + "**" +
         (", and **" + DAYS[best] + "** is your biggest day." if best >= 0 else "."), 48, 1700, 64)


def s_devices(ctx, c, full):
    dev = (ctx.me.get("devices") or [])[:5]
    kicker(c, "Where You Watch")
    size, lines = fit("Mostly On " + str(dev[0]["name"]), BLACK, [96, 84, 72, 60, 50], RIGHT - LEFT, 1)
    c.text(LEFT, 312, lines[0], BLACK, size, TEXT)
    pitch = min(190, (960 - 380) / len(dev))
    name_size = 50 if pitch >= 150 else 40
    for i, d in enumerate(dev):
        y0 = 380 + i * pitch
        pct = d.get("pct") or 0
        c.text(LEFT, y0 + name_size, clip(str(d["name"]), BOLD, name_size, 1300), BOLD, name_size, TEXT)
        c.text(RIGHT, y0 + name_size, f"{pct}%", BLACK, name_size, YELLOW, anchor="rs")
        ty = y0 + name_size + 22
        th = 40 if pitch >= 150 else 28
        c.rect(LEFT + 6, ty + 6, RIGHT + 6, ty + th + 6, fill=(12, 11, 13))
        c.rect(LEFT, ty, RIGHT, ty + th, fill=BG2, outline=LINE, width=2)
        c.rect(LEFT, ty, LEFT + (RIGHT - LEFT) * max(2, min(100, pct)) / 100.0, ty + th, fill=YELLOW if i == 0 else BLUE)


def s_streak(ctx, c, full):
    st = ctx.me["streak"]
    kicker(c, "Longest Streak")
    big_number(c, LEFT - 8, 530, whole(st["days"]), 340, 900)
    c.text(LEFT, 644, "Days In A Row", BLACK, 70, TEXT)
    if full:
        rich(c, LEFT, 754,"From **" + day(st.get("from")) + "** to **" + day(st.get("to")) + "** you did not miss a day.",
             48, 1500, 64)


def s_rank(ctx, c, full):
    rank, pct = standing(ctx.me)
    kicker(c, "Among Members")
    if rank:
        big_number(c, LEFT - 8, 520, "#" + str(rank), 320, 900)
        c.text(LEFT, 622, "By Hours Watched", BLACK, 70, TEXT)
        if full:
            rich(c, LEFT, 732, f"**Nobody** watched more than you in {ctx.year}." if rank == 1
                 else f"One of the **ten biggest watchers** of {ctx.year}.", 48, 1500, 64)
    else:
        big_number(c, LEFT - 8, 480, f"Top {pct}%", 240, 1500)
        c.text(LEFT, 640, "Of All Members", BLACK, 70, TEXT)
        if full:
            rich(c, LEFT, 750, f"You watched more than **{100 - pct}%** of members this year.", 48, 1500, 64)


def s_all(ctx, c, full):
    com = ctx.com
    rows = []
    if (com.get("top_shows") or [None])[0]:
        rows.append((com["top_shows"][0], "Most-Watched Show"))
    if (com.get("top_movies") or [None])[0]:
        rows.append((com["top_movies"][0], "Most-Watched Movie"))
    kicker(c, "All Of Us")
    big_number(c, LEFT - 6, 470, whole(com["hours"]), 230, 880 if rows else 1600)
    c.text(LEFT, 584, "Hours Watched Together", BLACK, 62, TEXT)
    if not full:
        return
    rich(c, LEFT, 686,f"Everyone's **{ctx.year}**, added up.", 48, 860, 64)
    for i, (item, label) in enumerate(rows):
        y0 = 200 + i * 340
        c.panel(1040, y0, 1812, y0 + 290, border=LINE, off=8)
        c.picture(ctx.posters.get(item.get("img")), 1068, y0 + 28, 156, 234, item.get("title"), off=0, border=LINE)
        size, lines = fit(str(item.get("title") or ""), BOLD, [50, 44, 38], 520, 3)
        c.text(1258, y0 + 70, label, BOLD, 32, YELLOW)
        by = y0 + 70 + 24 + size
        for ln in lines:
            c.text(1258, by, ln, BOLD, size, TEXT)
            by += size * 1.2


def qr_box(c, x0, y0, side, url):
    import qrcode
    q = qrcode.QRCode(error_correction=qrcode.constants.ERROR_CORRECT_M, box_size=1, border=0)
    q.add_data(url)
    q.make(fit=True)
    grid = q.get_matrix()
    n = len(grid)
    pad = 26
    c.panel(x0, y0, x0 + side, y0 + side, fill=TEXT, border=TEXT, shadow=BLUE, off=10)
    cell = (side - 2 * pad) / n
    for r, row in enumerate(grid):
        for k, on in enumerate(row):
            if on:
                c.d.rectangle([P(x0 + pad + k * cell), P(y0 + pad + r * cell),
                               P(x0 + pad + (k + 1) * cell) - 1, P(y0 + pad + (r + 1) * cell) - 1], fill=BG)


def s_end(ctx, c, full):
    me = ctx.me
    rank, pct = standing(me)
    kicker(c, "Your " + str(ctx.year))
    c.text(LEFT - 6, 340, "That's A Wrap", BLACK, 128, TEXT, shadow=(6, 6, BLUE))
    tiles = [(hrs(me["hours"]), "Hours", False)]
    stood = bool(rank or pct)
    streak = me.get("streak")
    if rank:
        tiles.append(("#" + str(rank), "Among Members", False))
    elif pct:
        tiles.append((f"Top {pct}%", "Of Members", False))
    elif streak:
        tiles.append((str(streak["days"]), "Day Streak", False))
    if (me.get("top_shows") or [None])[0]:
        tiles.append((me["top_shows"][0]["title"], "Top Show", True))
    if (me.get("top_movies") or [None])[0]:
        tiles.append((me["top_movies"][0]["title"], "Top Movie", True))
    if me.get("binge"):
        tiles.append((hrs(me["binge"]["hours"]) + "h", "Biggest Binge", False))
    if streak and stood and len(tiles) < 6:
        tiles.append((str(streak["days"]), "Day Streak", False))
    tiles = tiles[:6]
    tw_, th_, gx, gy = 540, 158, 36, 30
    for i, (value, label, wordy) in enumerate(tiles):
        x0 = LEFT + (i % 2) * (tw_ + gx)
        y0 = 410 + (i // 2) * (th_ + gy)
        c.panel(x0, y0, x0 + tw_, y0 + th_, off=7)
        if wordy:
            size, lines = fit(str(value), BOLD, [46, 40, 34], tw_ - 60, 1)
            c.text(x0 + 30, y0 + 76, lines[0], BOLD, size, TEXT)
        else:
            c.text(x0 + 30, y0 + 84, value, BLACK, 70, YELLOW)
        c.text(x0 + 30, y0 + 128, label, SEMI, 30, MUTED)
    side, qx = 330, 1392
    mid = qx + side / 2
    if ctx.page:
        # the TV has no Save Picture button: send them to the page with the cards, on their phone
        qr_box(c, qx, 300, side, ctx.page)
        c.text(mid, 708, "See It Again And Save", BOLD, 36, TEXT, anchor="ms")
        c.text(mid, 754, "Your Picture On Your Phone", BOLD, 36, TEXT, anchor="ms")
        size, lines = fit(shown(ctx.page), BOLD, [32, 28, 24, 20], 500, 1)
        c.text(mid, 812, lines[0], BOLD, size, YELLOW, anchor="ms")
    else:
        c.mark(qx + 10, 330, 270, fade=0.55)
    c.text(mid, 912, f"See you in {ctx.year + 1}.", SEMI, 40, SOFT, anchor="ms")


def s_end_quiet(ctx, c, full):
    c.mark(1120, 250, 580, fade=0.22)
    kicker(c, "Your " + str(ctx.year), y=380)
    c.text(LEFT - 6, 550, "See You In " + str(ctx.year + 1), BLACK, 132, TEXT, shadow=(6, 6, BLUE))
    rich(c, LEFT, 670,f"Thanks for being part of {ctx.brand}.", 50, 1300, 66)


def s_share(ctx, c, full):
    # The headline stops short of the heart on the right (it starts at about x=1300), however long
    # the name is. A name that needs a second line pushes the rest down; the whole block is lifted
    # by half of that, so it stays in the middle and the site badge keeps clear of the bottom.
    words = "Share " + ctx.brand
    down = name_line(c, 410, words, TEXT, 136, 1160, shadow=6, floor=0.7, room=70, draw=False)
    up = down // 2
    kicker(c, "One Last Thing", y=250 - up)
    name_line(c, 410 - up, words, TEXT, 136, 1160, shadow=6, floor=0.7, room=70)
    c.text(LEFT - 6, 556 + down - up, "With A Friend", BLACK, 136, YELLOW, shadow=(6, 6, BLUE))
    rich(c, LEFT, 668 + down - up, "Know someone who would love it? Send them our way. Members telling their friends is "
                                   "**what keeps our servers alive**", 46, 1080, 62, tail_heart=True)
    if ctx.site:
        badge(c, LEFT, 836 + down - up, clip(ctx.site, BOLD, 44, 1000), 44)
    c.heart(1520, 500, 420, shadow=BLUE, off=14)


# ---- the video for everybody who has no video of their own: the whole server's year

def s_intro_all(ctx, c, full):
    c.mark(1120, 250, 580, fade=0.22)
    kicker(c, "KwickWrapped", y=330)
    c.text(LEFT - 6, 500, str(ctx.year), BLACK, 160, TEXT, shadow=(7, 7, BLUE))
    down = name_line(c, 660, "On " + ctx.brand, YELLOW, 160, RIGHT - LEFT, shadow=7)
    last = rich(c, LEFT, 770 + down, "Every show, every movie, every late night. Here is the year we all had.", 46, 1100, 62)
    through = str(ctx.data.get("through") or "")
    if through and through < f"{ctx.year}-12-31":
        c.text(LEFT, last + 84, "Covers January 1 to " + day(through) + ".", SEMI, 36, MUTED)


def s_all_shows(ctx, c, full):
    shows = (ctx.com.get("top_shows") or [])[:5]
    kicker(c, "All Of Us", y=190)
    c.text(LEFT, 282, "Our Top " + (f"{len(shows)} Shows" if len(shows) > 1 else "Show"), BLACK, 80, TEXT)
    # titles only: the order is "watched by the most of us", which the hours would seem to argue with
    poster_row(ctx, c, [(str(s.get("title") or ""), s.get("img"), "", "") for s in shows])


def s_all_movies(ctx, c, full):
    movies = (ctx.com.get("top_movies") or [])[:5]
    kicker(c, "All Of Us", y=190)
    c.text(LEFT, 282, "Our Top " + (f"{len(movies)} Movies" if len(movies) > 1 else "Movie"), BLACK, 80, TEXT)
    poster_row(ctx, c, [(str(m.get("title") or ""), m.get("img"), str(m.get("year") or ""), "") for m in movies])


def s_all_day(ctx, c, full):
    b = ctx.com["busiest_day"]
    kicker(c, "Our Biggest Day")
    big_number(c, LEFT - 8, 500, whole(b["hours"]), 310, 1500)
    c.text(LEFT, 630, "Hours In One Day", BLACK, 70, TEXT)      # low enough to clear a comma in the number
    if full:
        c.text(LEFT, 752, day(b.get("date"), True), BLACK, 76, YELLOW)
        rich(c, LEFT, 840, "The day we watched the most, all of us together.", 48, 1500, 64)


def s_end_all(ctx, c, full):
    kicker(c, str(ctx.year) + " On " + clip(ctx.brand, BOLD, 44, 900), y=300)
    c.text(LEFT - 6, 470, "Your Own Year", BLACK, 128, TEXT, shadow=(6, 6, BLUE))
    c.text(LEFT - 6, 610, "Is Waiting", BLACK, 128, YELLOW, shadow=(6, 6, BLUE))
    side, qx = 330, 1392
    mid = qx + side / 2
    if ctx.page:
        rich(c, LEFT, 720, "Your hours, your top shows and movies, your biggest binge. Point your phone's camera "
                           "at the code to see **your own year**.", 46, 1100, 62)
        qr_box(c, qx, 300, side, ctx.page)
        c.text(mid, 708, "See Your Own Year", BOLD, 36, TEXT, anchor="ms")
        c.text(mid, 754, "On Your Phone", BOLD, 36, TEXT, anchor="ms")
        size, lines = fit(shown(ctx.page), BOLD, [32, 28, 24, 20], 500, 1)
        c.text(mid, 812, lines[0], BOLD, size, YELLOW, anchor="ms")
    else:
        rich(c, LEFT, 720, f"Your hours, your top shows and movies, your biggest binge. Open {ctx.brand} in a web "
                           "browser to see **your own year**.", 46, 1100, 62)
        c.mark(qx + 10, 330, 270, fade=0.55)
    c.text(mid, 912, f"See you in {ctx.year + 1}.", SEMI, 40, SOFT, anchor="ms")


def plan_all(ctx):
    """The slides of the video for everybody else: totals and titles only, nobody's own numbers."""
    com = ctx.com
    slides = [("intro", "", s_intro_all, (6.0,))]
    if com.get("hours"):
        slides.append(("all", "US", s_all, (1.4, 6.0)))
    if com.get("top_shows"):
        slides.append(("shows", "", s_all_shows, (7.5,)))
    if com.get("top_movies"):
        slides.append(("movies", "", s_all_movies, (7.5,)))
    if (com.get("busiest_day") or {}).get("hours"):
        slides.append(("day", "DAY", s_all_day, (1.4, 5.4)))
    slides.append(("end", "", s_end_all, (9.0,)))
    slides.append(("share", "SHARE", s_share, (8.0,)))
    return slides


def plan(ctx):
    """The slides for this member, in the cards' order: (id, faint word, drawer, seconds per beat).
    The faint word is left off where a chart, posters or a QR code already fill the page."""
    me, com, year = ctx.me, ctx.com, ctx.year
    slides = [("intro", "", s_intro, (6.0,))]
    if not me.get("enough"):
        slides.append(("quiet", "QUIET", s_quiet, (1.5, 7.5)))
    else:
        slides.append(("hours", "HOURS", s_hours, (1.5, 6.0)))
        if me.get("top_shows"):
            slides.append(("shows", "", s_shows, (7.5,)))
            slides.append(("show1", "#1", s_show1, (1.4, 5.6)))
        if me.get("top_movies"):
            slides.append(("movies", "", s_movies, (7.5,)))
        if me.get("binge"):
            slides.append(("binge", "BINGE", s_binge, (1.4, 5.4)))
        if me.get("months"):
            slides.append(("months", "", s_months, (1.4, 5.6)))
        if me.get("hours_utc"):
            slides.append(("clock", "", s_clock, (1.4, 5.8)))
        if me.get("devices"):
            slides.append(("devices", "", s_devices, (6.0,)))
        if me.get("streak") and me["streak"].get("days", 0) >= 3:
            slides.append(("streak", "STREAK", s_streak, (1.4, 5.0)))
        if any(standing(me)):
            slides.append(("rank", "RANK", s_rank, (1.4, 5.0)))
    if com.get("hours"):
        slides.append(("all", "US", s_all, (1.4, 6.0)))
    if me.get("enough"):
        slides.append(("end", "", s_end, (8.5,)))
    else:
        slides.append(("end", "", s_end_quiet, (6.0,)))
    slides.append(("share", "SHARE", s_share, (8.0,)))
    return slides


# ---------------------------------------------------------------- sound
def music(path, seconds):
    """A soft, slow pad made here (nothing borrowed): four warm chords going round, quiet bell notes on top."""
    import numpy as np
    sr = 48000
    n = int(seconds * sr) + sr
    left, right = np.zeros(n), np.zeros(n)
    chords = [[130.81, 196.00, 329.63, 493.88], [110.00, 164.81, 261.63, 392.00],
              [87.31, 130.81, 220.00, 329.63], [98.00, 146.83, 246.94, 440.00]]
    bar, rise, fall = 4.5, 1.6, 2.4

    def env(length, up, down):
        e = np.ones(length)
        u, d = int(up * sr), int(down * sr)
        e[:u] = 0.5 - 0.5 * np.cos(np.linspace(0, np.pi, u))
        e[-d:] = 0.5 + 0.5 * np.cos(np.linspace(0, np.pi, d))
        return e

    k = 0
    while k * bar < seconds:
        start = int(k * bar * sr)
        length = min(int((bar + fall) * sr), n - start)
        if length <= int((rise + fall) * sr):
            break
        t = np.arange(length) / sr
        e = env(length, rise, fall)
        for j, f in enumerate(chords[k % len(chords)]):
            level = 0.20 if j == 0 else 0.13
            tone_l = np.sin(2 * np.pi * f * 0.9985 * t) + 0.18 * np.sin(2 * np.pi * 2 * f * t) + 0.05 * np.sin(2 * np.pi * 3 * f * t)
            tone_r = np.sin(2 * np.pi * f * 1.0015 * t + 0.7) + 0.18 * np.sin(2 * np.pi * 2 * f * t + 0.4) + 0.05 * np.sin(2 * np.pi * 3 * f * t)
            left[start:start + length] += level * e * tone_l
            right[start:start + length] += level * e * tone_r
        # quiet bell notes, one every beat and a half, walking up the chord
        notes = chords[k % len(chords)]
        for b, pick in enumerate((1, 2, 3)):
            at = start + int(b * 1.5 * sr)
            ln = min(int(1.4 * sr), n - at)
            if ln <= 0:
                continue
            tt = np.arange(ln) / sr
            f = notes[pick] * 2
            hit = (np.sin(2 * np.pi * f * tt) + 0.25 * np.sin(2 * np.pi * 2 * f * tt)) * np.exp(-tt / 0.38) * np.minimum(1, tt / 0.008)
            pan = 0.35 if (k + b) % 2 else 0.65
            left[at:at + ln] += 0.085 * (1 - pan) * 2 * hit
            right[at:at + ln] += 0.085 * pan * 2 * hit
        k += 1
    total = int(seconds * sr)
    left, right = left[:total], right[:total]
    sway = 1 + 0.06 * np.sin(2 * np.pi * 0.07 * np.arange(total) / sr)
    left, right = left * sway, right * sway
    peak = max(np.abs(left).max(), np.abs(right).max(), 1e-9)
    gain = 0.30 / peak                                           # about -10 dB: quiet, never clipping
    shape = np.ones(total)
    fi, fo = int(2.0 * sr), int(min(3.5, seconds / 3) * sr)
    shape[:fi] = np.linspace(0, 1, fi) ** 2
    shape[-fo:] = np.linspace(1, 0, fo) ** 2
    both = np.stack([left * gain * shape, right * gain * shape], axis=1)
    with wave.open(str(path), "wb") as wv:
        wv.setnchannels(2)
        wv.setsampwidth(2)
        wv.setframerate(sr)
        wv.writeframes((np.clip(both, -1, 1) * 32767).astype("<i2").tobytes())


# ---------------------------------------------------------------- putting it together
def banner_frame():
    """The KwickWrapped banner cut to the TV's shape, or None when the picture is not there."""
    if not BANNER.exists():
        return None
    art = Image.open(BANNER).convert("RGB")
    scale = max(W / art.width, H / art.height)
    art = art.resize((round(art.width * scale), round(art.height * scale)), Image.LANCZOS)
    lx, ty = (art.width - W) // 2, (art.height - H) // 2
    return art.crop((lx, ty, lx + W, ty + H))


def picture(out_path, year, look=None):
    """The picture the video wears in Jellyfin's library (poster.jpg): the banner, or a drawn title."""
    art = banner_frame()
    if art is None:
        ctx = Ctx({"year": year}, Posters("", None, False), 0, look)
        c = Canvas()
        c.mark(1120, 250, 580, fade=0.22)
        kicker(c, "KwickWrapped", y=380)
        c.text(LEFT - 6, 560, "Your " + str(ctx.year), BLACK, 170, TEXT, shadow=(7, 7, BLUE))
        c.text(LEFT - 6, 730, "In Review", BLACK, 170, YELLOW, shadow=(7, 7, BLUE))
        art = c.done()
    out_path = Path(out_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    art.save(out_path, "JPEG", quality=90, optimize=True)
    return out_path


def render(data, out_path, tz="America/Chicago", silent=False, work=None, poster_cache=None,
           use_posters=True, server=None, quality=22, look=None):
    """Make one video: a member's own when the data has a "me" part, else the one for everybody.
    Returns a small report (numbers only)."""
    t0 = time.time()
    year = int(data.get("year") or (data.get("me") or {}).get("year") or datetime.date.today().year)
    look = look_for(data) if look is None else look
    server = server or look.get("server") or ""
    posters = Posters(server, poster_cache, use_posters and bool(server))
    ctx = Ctx(data, posters, utc_offset(tz, year), look)
    slides = plan(ctx) if isinstance(data.get("me"), dict) else plan_all(ctx)
    ctx.total = len(slides)

    made_here = work is None
    work = Path(tempfile.mkdtemp(prefix="kww-tv-")) if made_here else Path(work)
    work.mkdir(parents=True, exist_ok=True)
    try:
        clips = []                                               # (png, seconds, change name, change seconds, slide id)
        art = banner_frame()
        if art is not None:
            art.save(work / "00-banner.png", compress_level=1)
            clips.append((work / "00-banner.png", 3.0, None, 0.0, "banner"))
        for idx, (sid, word, draw, beats) in enumerate(slides):
            for b, seconds in enumerate(beats):
                full = b == len(beats) - 1
                c = page(ctx, idx, word)
                draw(ctx, c, full)
                png = work / f"{idx + 1:02d}-{sid}-{b + 1}.png"
                c.done().save(png, compress_level=1)
                if not clips:
                    change = (None, 0.0)
                elif b > 0:
                    change = ("fade", T_BEAT)
                elif clips[-1][4] == "banner":
                    change = ("fade", T_OPEN)
                else:
                    change = ("smoothleft", T_SLIDE)
                clips.append((png, seconds, change[0], change[1], sid))

        # where each clip lands on the clock
        length, marks = 0.0, []
        for i, (_, seconds, _, change_s, sid) in enumerate(clips):
            start = length - change_s if i else 0.0
            length = start + seconds
            marks.append({"id": sid, "start": round(start, 3), "end": round(length, 3)})
        (work / "timings.json").write_text(json.dumps({"length": round(length, 3), "clips": marks}, indent=1), encoding="utf-8")

        cmd = ["ffmpeg", "-hide_banner", "-loglevel", "error", "-nostats", "-y"]
        for png, _, _, _, _ in clips:
            cmd += ["-framerate", str(FPS), "-i", str(png)]
        if silent:
            cmd += ["-f", "lavfi", "-t", f"{length:.3f}", "-i", "anullsrc=r=48000:cl=stereo"]
        else:
            music(work / "bed.wav", length)
            cmd += ["-i", str(work / "bed.wav")]
        graph = []
        for i, (_, seconds, _, _, _) in enumerate(clips):
            graph.append(f"[{i}:v]scale={W}:{H}:out_color_matrix=bt709:out_range=tv,format=yuv420p,"
                         f"tpad=stop_mode=clone:stop_duration={seconds:.3f},trim=duration={seconds:.3f},"
                         f"fps={FPS},settb=AVTB,setpts=PTS-STARTPTS[c{i}]")
        last, run = "c0", clips[0][1]
        for i in range(1, len(clips)):
            _, seconds, name, change_s, _ = clips[i]
            graph.append(f"[{last}][c{i}]xfade=transition={name}:duration={change_s:.3f}:offset={run - change_s:.3f}[x{i}]")
            last, run = f"x{i}", run - change_s + seconds
        graph.append(f"[{last}]fade=t=in:st=0:d=0.5,fade=t=out:st={length - 0.9:.3f}:d=0.9,format=yuv420p[v]")
        out_path = Path(out_path)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        cmd += ["-filter_complex", ";".join(graph), "-map", "[v]", "-map", f"{len(clips)}:a",
                "-t", f"{length:.3f}", "-r", str(FPS),
                "-c:v", "libx264", "-preset", "medium", "-crf", str(int(quality)),"-profile:v", "high", "-level:v", "4.1",
                "-pix_fmt", "yuv420p", "-g", str(FPS * 2), "-keyint_min", str(FPS * 2), "-sc_threshold", "0",
                "-maxrate", "8M", "-bufsize", "16M",
                "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv",
                "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2",
                "-movflags", "+faststart", str(out_path)]
        done = subprocess.run(cmd, capture_output=True, text=True)
        if done.returncode != 0:
            raise SystemExit("ffmpeg could not make the video:\n" + done.stderr[-1500:].encode("ascii", "replace").decode("ascii"))
        return {"slides": [s[0] for s in slides], "clips": len(clips), "length": round(length, 1),
                "size_mb": round(out_path.stat().st_size / 1048576, 2), "took": round(time.time() - t0, 1),
                "posters_asked": posters.asked, "posters_read": posters.got, "work": str(work)}
    finally:
        if made_here:
            shutil.rmtree(work, ignore_errors=True)


def main():
    config = kww_config.load()
    ap = argparse.ArgumentParser(description="Make one KwickWrapped TV video: a member's own, or the one for everybody.")
    ap.add_argument("data", help="one member's data file (year, me, community), like sample/sample-member.json. "
                                 "With no 'me' part it makes the video for everybody")
    ap.add_argument("out", help="where to write the .mp4")
    ap.add_argument("--tz", default=config.get("timezone") or "America/Chicago",
                    help="time zone for the clock slide, or hours like -6 (default: config.json's)")
    ap.add_argument("--silent", action="store_true", help="no music (a silent sound track is still written)")
    ap.add_argument("--no-posters", action="store_true", help="letter tiles instead of posters")
    ap.add_argument("--poster-cache", help="folder to keep read posters in, so the next video is quicker")
    ap.add_argument("--work", help="folder for the slide pictures (kept afterwards); default is a temp folder")
    ap.add_argument("--server", help="where posters are read from (default: jellyfin_url in config.json)")
    ap.add_argument("--brand", help="the name on the slides (default: the data file's, then config.json's)")
    ap.add_argument("--page", help="the address behind the QR code (default: share_page in config.json)")
    ap.add_argument("--quality", type=int, default=22, help="18 (biggest file, sharpest) to 26 (smallest); default 22")
    a = ap.parse_args()
    data = json.loads(Path(a.data).read_text(encoding="utf-8"))
    look = look_for(data, config)
    if a.brand:
        look["brand"] = a.brand
    if a.page is not None:
        look["page"] = a.page
    rep = render(data, a.out, tz=a.tz, silent=a.silent, work=a.work, poster_cache=a.poster_cache,
                 use_posters=not a.no_posters, server=a.server, quality=a.quality, look=look)
    print(f"video made: {rep['length']} seconds, {rep['size_mb']} MB, {len(rep['slides'])} slides "
          f"({rep['clips']} pictures), posters read {rep['posters_read']} of {rep['posters_asked']}, "
          f"took {rep['took']} seconds")
    print("slides: " + ", ".join(rep["slides"]))


if __name__ == "__main__":
    main()
