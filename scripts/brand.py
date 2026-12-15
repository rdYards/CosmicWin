#!/usr/bin/env python3
"""Generate the CosmicWin brand assets: SVG sources, PNG exports, .ico and social preview.

Standard library only (no Pillow, Inkscape or ImageMagick), so it runs in WSL as-is.
The scene description below is the single source of truth: the SVG files and the PNG
rasters are both produced from it.

    scripts/brand.py             # writes assets/brand/ and src/CosmicWin.App/cosmicwin.ico
    scripts/brand.py --out DIR   # writes somewhere else

The wordmark is converted to outlines from a TrueType font, so the SVGs carry no font
dependency. Override the fonts with COSMICWIN_FONT_BOLD / COSMICWIN_FONT_REGULAR.
"""
import argparse
import math
import os
import struct
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
APP_ICON = os.path.join(ROOT, "src", "CosmicWin.App", "cosmicwin.ico")  # exe and tray icon

FONT_SEARCH = {
    "bold": ["/mnt/c/Windows/Fonts/Roboto-Bold.ttf",
             "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans-Bold.ttf",
             "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"],
    "regular": ["/mnt/c/Windows/Fonts/Roboto-Regular.ttf",
                "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"],
}

ICO_SIZES = [16, 24, 32, 48, 256]
PNG_SIZES = [16, 24, 32, 48, 64, 128, 256, 512, 1024]

# Windows blue plus the COSMIC Dark theme palette (libcosmic cosmic-theme/src/model/dark.ron).
PALETTE = {"plate": "#1B1B1B",      # COSMIC gray_1
           "primary": "#0078D4",    # Windows accent blue
           "secondary": "#63D0DF",  # COSMIC accent_blue
           "tertiary": "#A1C0EB",   # COSMIC accent_indigo
           "accent": "#FFAD00",     # COSMIC accent_orange
           "ring": "#FFFFFF", "ink": "#1B1B1B", "paper": "#FFFFFF",
           "win_on_light": "#0078D4", "win_on_dark": "#63D0DF",
           "muted": "#9E9E9E"}      # COSMIC neutral_7


# ---------------------------------------------------------------- scene model

class Shape:
    """A filled region: polygon contours for the rasteriser, an SVG element for the file."""

    def __init__(self, fill, contours, svg):
        self.fill, self.contours, self.svg = fill, contours, svg


class Group:
    def __init__(self, items, dx=0.0, dy=0.0, scale=1.0):
        self.items, self.dx, self.dy, self.scale = items, dx, dy, scale


def num(v):
    return ("%.2f" % v).rstrip("0").rstrip(".")


def arc(cx, cy, r, a0, a1, steps):
    return [(cx + r * math.cos(a0 + (a1 - a0) * i / steps),
             cy + r * math.sin(a0 + (a1 - a0) * i / steps)) for i in range(steps + 1)]


def rrect(x, y, w, h, r, fill, extra=""):
    r = min(r, w / 2, h / 2)
    q = math.pi / 2
    pts = (arc(x + w - r, y + r, r, -q, 0, 24) + arc(x + w - r, y + h - r, r, 0, q, 24) +
           arc(x + r, y + h - r, r, q, 2 * q, 24) + arc(x + r, y + r, r, 2 * q, 3 * q, 24)) if r > 0 \
        else [(x, y), (x + w, y), (x + w, y + h), (x, y + h)]
    svg = '<rect x="%s" y="%s" width="%s" height="%s"%s fill="%s"%s/>' % (
        num(x), num(y), num(w), num(h), ' rx="%s"' % num(r) if r > 0 else "", fill, extra)
    return Shape(fill, [pts], svg)


def circle(cx, cy, r, fill):
    return Shape(fill, [arc(cx, cy, r, 0, 2 * math.pi, 360)[:-1]],
                 '<circle cx="%s" cy="%s" r="%s" fill="%s"/>' % (num(cx), num(cy), num(r), fill))


def ring(cx, cy, rx, ry, hole, tilt, fill):
    """A tilted elliptical ring; `hole` is the inner ellipse as a fraction of the outer."""
    def ellipse(k, n=240):
        ct, st = math.cos(tilt), math.sin(tilt)
        return [(cx + k * (rx * math.cos(t) * ct - ry * math.sin(t) * st),
                 cy + k * (rx * math.cos(t) * st + ry * math.sin(t) * ct))
                for t in (2 * math.pi * i / n for i in range(n))]

    def sub(k, sweep):
        ax, ay = k * rx * math.cos(tilt), k * rx * math.sin(tilt)
        a = "A%s %s %s 1 %d" % (num(k * rx), num(k * ry), num(math.degrees(tilt)), sweep)
        return "M%s %s%s %s %s%s %s %sZ" % (num(cx + ax), num(cy + ay), a, num(cx - ax), num(cy - ay),
                                            a, num(cx + ax), num(cy + ay))

    svg = '<path fill="%s" d="%s%s"/>' % (fill, sub(1, 1), sub(hole, 0))
    return Shape(fill, [ellipse(1), ellipse(hole)[::-1]], svg)


def half_disc(cx, cy, r, tilt, fill):
    """The half of a disc above a tilted diameter: the part of a planet in front of its ring."""
    pts = arc(cx, cy, r, tilt + math.pi, tilt + 2 * math.pi, 180)
    (ax, ay), (bx, by) = pts[0], pts[-1]
    svg = '<path fill="%s" d="M%s %sA%s %s 0 0 1 %s %sZ"/>' % (
        fill, num(ax), num(ay), num(r), num(r), num(bx), num(by))
    return Shape(fill, [pts], svg)


def flatten(items, dx=0.0, dy=0.0, scale=1.0):
    """Yield (fill, contours) in drawing order with group transforms applied."""
    for it in items:
        if isinstance(it, Group):
            yield from flatten(it.items, dx + it.dx * scale, dy + it.dy * scale, scale * it.scale)
        else:
            yield it.fill, [[(dx + x * scale, dy + y * scale) for x, y in c] for c in it.contours]


def svg_items(items, indent="  "):
    out = []
    for it in items:
        if isinstance(it, Group):
            out.append('%s<g transform="translate(%s %s) scale(%s)">' % (
                indent, num(it.dx), num(it.dy), ("%.4f" % it.scale).rstrip("0").rstrip(".")))
            out.append(svg_items(it.items, indent + "  "))
            out.append("%s</g>" % indent)
        else:
            out.append(indent + it.svg)
    return "\n".join(out)


def write_svg(path, w, h, items, defs="", title="CosmicWin"):
    body = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 %s %s" width="%s" height="%s" role="img">'
            % (num(w), num(h), num(w), num(h)), "  <title>%s</title>" % title]
    if defs:
        body.append("  <defs>%s</defs>" % defs)
    body.append(svg_items(items))
    body.append("</svg>\n")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(body))


# ---------------------------------------------------------------- the marks

def snapper(size):
    """Round coordinates (96-unit space) to whole pixels for small icon sizes."""
    if size is None or size > 48:
        return (lambda v: v), 0.0
    u = 96.0 / size
    return (lambda v: math.floor(v / u + 0.5) * u), u


def mark(size=None, plate=True):
    """Planet pane: four panes in a square, the bottom-right one a planet."""
    p = PALETTE
    sn, u = snapper(size)
    half = max(sn(3.5), u) if u else 3.5
    x0 = sn(14)
    x1, x2, x3 = 48 - half, 48 + half, 96 - x0
    cell = x1 - x0
    r = 5 if size is None or size >= 32 else 3
    items = [rrect(0, 0, 96, 96, 20, p["plate"])] if plate else []
    items += [
        rrect(x0, x0, cell, cell, r, p["primary"]),
        rrect(x2, x0, cell, cell, r, p["secondary"]),
        rrect(x0, x2, cell, cell, r, p["tertiary"]),
    ]
    c = (x2 + x3) / 2
    small = size is not None and size <= 24
    tilt = math.radians(-24)
    body = cell * (0.32 if small else 0.40)
    rx, ry = cell * 0.62, cell * (0.24 if small else 0.20)
    hole = 0.50 if small else 0.70
    items.append(circle(c, c, body, p["accent"]))
    if not small:
        items.append(ring(c, c, rx * 1.10, ry * 1.28, hole * 0.80, tilt, p["plate"]))
    items.append(ring(c, c, rx, ry, hole, tilt, p["ring"]))
    items.append(half_disc(c, c, body, tilt, p["accent"]))
    return items, ""


# ---------------------------------------------------------------- TrueType outlines

class Font:
    """Just enough of a TrueType reader to turn Latin text into outlines."""

    def __init__(self, path):
        with open(path, "rb") as f:
            self.d = f.read()
        self.path = path
        self.tables = {}
        for i in range(self.u16(4)):
            tag, _, off, _ = struct.unpack(">4sIII", self.d[12 + 16 * i:28 + 16 * i])
            self.tables[tag.decode("latin-1")] = off
        head = self.tables["head"]
        self.upm = self.u16(head + 18)
        self.long_loca = self.i16(head + 50) == 1
        self.n_hmetrics = self.u16(self.tables["hhea"] + 34)
        self.cmap = self._find_cmap()

    def u16(self, o):
        return struct.unpack(">H", self.d[o:o + 2])[0]

    def i16(self, o):
        return struct.unpack(">h", self.d[o:o + 2])[0]

    def u32(self, o):
        return struct.unpack(">I", self.d[o:o + 4])[0]

    def _find_cmap(self):
        base = self.tables["cmap"]
        for i in range(self.u16(base + 2)):
            plat, enc, off = struct.unpack(">HHI", self.d[base + 4 + 8 * i:base + 12 + 8 * i])
            if (plat, enc) in ((3, 1), (0, 3)) and self.u16(base + off) == 4:
                return base + off
        raise ValueError("no format 4 cmap in " + self.path)

    def glyph_id(self, ch):
        c, o = ord(ch), self.cmap
        segs = self.u16(o + 6) // 2
        ends, starts = o + 14, o + 16 + 2 * segs
        deltas, ranges = starts + 2 * segs, starts + 4 * segs
        for i in range(segs):
            if self.u16(ends + 2 * i) >= c:
                start = self.u16(starts + 2 * i)
                if start > c:
                    return 0
                delta, ro = self.u16(deltas + 2 * i), self.u16(ranges + 2 * i)
                if ro == 0:
                    return (c + delta) & 0xFFFF
                gid = self.u16(ranges + 2 * i + ro + 2 * (c - start))
                return (gid + delta) & 0xFFFF if gid else 0
        return 0

    def advance(self, gid):
        return self.u16(self.tables["hmtx"] + 4 * min(gid, self.n_hmetrics - 1))

    def _loca(self, gid):
        o = self.tables["loca"]
        return self.u32(o + 4 * gid) if self.long_loca else 2 * self.u16(o + 2 * gid)

    def contours(self, gid):
        """Contours as lists of (x, y, on_curve) in font units."""
        start, end = self._loca(gid), self._loca(gid + 1)
        if start == end:
            return []
        o = self.tables["glyf"] + start
        n = self.i16(o)
        if n < 0:
            return self._composite(o + 10)
        end_pts = [self.u16(o + 10 + 2 * i) for i in range(n)]
        count = end_pts[-1] + 1
        p = o + 10 + 2 * n
        p += 2 + self.u16(p)
        flags = []
        while len(flags) < count:
            fl = self.d[p]
            p += 1
            flags.append(fl)
            if fl & 8:
                flags += [fl] * self.d[p]
                p += 1
        coords = []
        for short, same in ((2, 16), (4, 32)):
            v, vals = 0, []
            for fl in flags:
                if fl & short:
                    v += self.d[p] if fl & same else -self.d[p]
                    p += 1
                elif not fl & same:
                    v += self.i16(p)
                    p += 2
                vals.append(v)
            coords.append(vals)
        pts = [(coords[0][i], coords[1][i], bool(flags[i] & 1)) for i in range(count)]
        out, s = [], 0
        for e in end_pts:
            out.append(pts[s:e + 1])
            s = e + 1
        return out

    def _composite(self, p):
        out = []
        while True:
            flags, gid = self.u16(p), self.u16(p + 2)
            p += 4
            if flags & 1:
                dx, dy = self.i16(p), self.i16(p + 2)
                p += 4
            else:
                dx, dy = struct.unpack(">bb", self.d[p:p + 2])
                p += 2
            if flags & 0x08 or flags & 0x40 or flags & 0x80:
                raise ValueError("scaled composite glyphs are not supported")
            out += [[(x + dx, y + dy, on) for x, y, on in c] for c in self.contours(gid)]
            if not flags & 0x20:
                return out


def outline(contour):
    """TrueType quadratic contour -> list of ('M'|'L'|'Q', points...) commands."""
    pts = list(contour)
    if not pts[0][2]:
        if pts[-1][2]:
            pts = [pts[-1]] + pts[:-1]
        else:
            pts = [((pts[0][0] + pts[-1][0]) / 2, (pts[0][1] + pts[-1][1]) / 2, True)] + pts
    start = pts[0][:2]
    cmds, ctrl = [("M", start)], None
    for x, y, on in pts[1:] + [pts[0]]:
        if on:
            cmds.append(("L", (x, y)) if ctrl is None else ("Q", ctrl, (x, y)))
            ctrl = None
        else:
            if ctrl is not None:
                cmds.append(("Q", ctrl, ((ctrl[0] + x) / 2, (ctrl[1] + y) / 2)))
            ctrl = (x, y)
    return cmds


def text(string, font, size, x, baseline, fill, tracking=0.0):
    """Outlined text. Returns (Shape, advance width)."""
    s = size / font.upm
    pen, d, contours = x, [], []
    for ch in string:
        gid = font.glyph_id(ch)
        for contour in font.contours(gid):
            poly, cur = [], None
            for cmd in outline(contour):
                pts = [(pen + px * s, baseline - py * s) for px, py in cmd[1:]]
                if cmd[0] == "M":
                    d.append("M%s %s" % (num(pts[0][0]), num(pts[0][1])))
                    poly.append(pts[0])
                elif cmd[0] == "L":
                    d.append("L%s %s" % (num(pts[0][0]), num(pts[0][1])))
                    poly.append(pts[0])
                else:
                    d.append("Q%s %s %s %s" % (num(pts[0][0]), num(pts[0][1]), num(pts[1][0]), num(pts[1][1])))
                    for i in range(1, 11):
                        t = i / 10
                        poly.append(((1 - t) ** 2 * cur[0] + 2 * t * (1 - t) * pts[0][0] + t * t * pts[1][0],
                                     (1 - t) ** 2 * cur[1] + 2 * t * (1 - t) * pts[0][1] + t * t * pts[1][1]))
                cur = pts[-1]
            d.append("Z")
            contours.append(poly)
        pen += font.advance(gid) * s + tracking * size
    return Shape(fill, contours, '<path fill="%s" d="%s"/>' % (fill, "".join(d))), pen - x


# ---------------------------------------------------------------- rasteriser

def rgb(hex_colour):
    return tuple(int(hex_colour[i:i + 2], 16) / 255.0 for i in (1, 3, 5))


def render(items, scene_w, out_w, out_h, ss=8):
    """Scanline fill (non-zero winding, exact horizontal coverage, ss vertical samples).

    Returns out_h rows of RGBA bytes. Colours are composited in sRGB, as browsers do.
    """
    scale = out_w / scene_w
    layers = []
    for fill, contours in flatten(items, 0.0, 0.0, scale):
        buckets = {}
        for c in contours:
            for i, (xb, yb) in enumerate(c):
                xa, ya = c[i - 1]
                if ya == yb:
                    continue
                direction = 1
                if ya > yb:
                    xa, ya, xb, yb, direction = xb, yb, xa, ya, -1
                edge = (ya, yb, xa, (xb - xa) / (yb - ya), direction)
                for row in range(max(0, int(ya)), min(out_h - 1, int(yb)) + 1):
                    buckets.setdefault(row, []).append(edge)
        layers.append((rgb(fill), buckets))

    rows = []
    for py in range(out_h):
        r = [0.0] * out_w
        g = [0.0] * out_w
        b = [0.0] * out_w
        a = [0.0] * out_w
        for (cr, cg, cb), buckets in layers:
            edges = buckets.get(py)
            if not edges:
                continue
            delta = [0.0] * (out_w + 2)
            lo, hi = out_w, 0
            for s in range(ss):
                y = py + (s + 0.5) / ss
                xs = sorted((e[2] + (y - e[0]) * e[3], e[4]) for e in edges if e[0] <= y < e[1])
                wind, x_in = 0, 0.0
                for x, direction in xs:
                    if wind == 0:
                        x_in = x
                    wind += direction
                    if wind == 0:
                        x0, x1 = max(0.0, x_in), min(float(out_w), x)
                        if x1 <= x0:
                            continue
                        i0, i1 = int(x0), int(x1)
                        f0, f1 = x0 - i0, x1 - i1
                        delta[i0] += 1 - f0
                        delta[i0 + 1] += f0
                        delta[i1] -= 1 - f1
                        delta[i1 + 1] -= f1
                        lo, hi = min(lo, i0), max(hi, i1)
            cov = 0.0
            for x in range(lo, min(hi + 1, out_w)):
                cov += delta[x]
                c = cov / ss
                if c <= 0.0:
                    continue
                if c > 1.0:
                    c = 1.0
                k = 1.0 - c
                r[x] = r[x] * k + cr * c
                g[x] = g[x] * k + cg * c
                b[x] = b[x] * k + cb * c
                a[x] = a[x] * k + c
        row = bytearray(out_w * 4)
        for x in range(out_w):
            al = a[x]
            if al > 0.0:
                row[4 * x] = int(r[x] / al * 255 + 0.5)
                row[4 * x + 1] = int(g[x] / al * 255 + 0.5)
                row[4 * x + 2] = int(b[x] / al * 255 + 0.5)
                row[4 * x + 3] = int(al * 255 + 0.5)
        rows.append(bytes(row))
    return rows


def png_bytes(rows, w, h):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    raw = b"".join(b"\x00" + row for row in rows)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def write_png(path, items, scene_w, out_w, out_h):
    data = png_bytes(render(items, scene_w, out_w, out_h), out_w, out_h)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)
    return data


def write_ico(path, pngs):
    """pngs: {size: png bytes}. PNG-compressed entries, as Windows Vista and later accept."""
    sizes = sorted(pngs)
    out = struct.pack("<HHH", 0, 1, len(sizes))
    offset = 6 + 16 * len(sizes)
    for s in sizes:
        out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(pngs[s]), offset)
        offset += len(pngs[s])
    with open(path, "wb") as f:
        f.write(out + b"".join(pngs[s] for s in sizes))


# ---------------------------------------------------------------- compositions

def load_fonts():
    fonts = {}
    for weight, candidates in FONT_SEARCH.items():
        override = os.environ.get("COSMICWIN_FONT_" + weight.upper())
        path = next((p for p in ([override] if override else candidates) if os.path.exists(p)), None)
        if path is None:
            raise SystemExit("No %s font found; set COSMICWIN_FONT_%s" % (weight, weight.upper()))
        fonts[weight] = Font(path)
    return fonts


def wordmark(fonts, size, x, baseline, cosmic_fill, win_fill):
    first, w1 = text("Cosmic", fonts["bold"], size, x, baseline, cosmic_fill, -0.015)
    second, w2 = text("Win", fonts["regular"], size, x + w1, baseline, win_fill, -0.015)
    return [first, second], w1 + w2


def lockup(fonts, on_dark):
    """Mark plus wordmark on a transparent background. Returns (items, defs, width, height)."""
    p = PALETTE
    shapes, defs = mark()
    words, width = wordmark(fonts, 58, 120, 68.5, p["paper"] if on_dark else p["ink"],
                            p["win_on_dark"] if on_dark else p["win_on_light"])
    return shapes + words, defs, math.ceil(120 + width + 4), 96


def social(fonts):
    p = PALETTE
    shapes, defs = mark(plate=False)
    items = [rrect(0, 0, 1280, 640, 0, p["plate"])]
    for sx, sy, sr in ((84, 92, 3), (1180, 70, 4), (1108, 560, 3), (330, 580, 2.5), (700, 96, 2.5),
                       (1216, 318, 2.5), (520, 548, 2), (960, 150, 2)):
        items.append(circle(sx, sy, sr, p["muted"]))
    items.append(Group(shapes, 92, 152, 3.5))
    words, _ = wordmark(fonts, 128, 492, 318, p["paper"], p["win_on_dark"])
    items += words
    items.append(text("COSMIC-style tiling for Windows", fonts["regular"], 40, 496, 388, p["paper"])[0])
    items.append(text("No admin rights. No drivers. Your taskbar stays the same.", fonts["regular"], 28, 496, 436,
                      p["muted"])[0])
    return items, defs


def build(out, fonts):
    """Write every asset into `out`."""
    pngs = {}
    for size in PNG_SIZES:
        items, _ = mark(size)
        pngs[size] = write_png(os.path.join(out, "png", "cosmicwin-%d.png" % size), items, 96, size, size)
    write_ico(APP_ICON, {s: pngs[s] for s in ICO_SIZES})

    items, defs = mark()
    write_svg(os.path.join(out, "mark.svg"), 96, 96, items, defs)
    items, defs = mark(16)
    write_svg(os.path.join(out, "mark-small.svg"), 96, 96, items, defs)
    for on_dark in (False, True):
        items, defs, w, h = lockup(fonts, on_dark)
        name = "logo-dark" if on_dark else "logo-light"
        write_svg(os.path.join(out, name + ".svg"), w, h, items, defs)
        write_png(os.path.join(out, "png", name + ".png"), items, w, w * 4, h * 4)
    items, defs = social(fonts)
    write_svg(os.path.join(out, "social.svg"), 1280, 640, items, defs)
    write_png(os.path.join(out, "social-preview.png"), items, 1280, 1280, 640)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--out", default=os.path.join(ROOT, "assets", "brand"), help="output directory")
    args = ap.parse_args()
    build(args.out, load_fonts())


if __name__ == "__main__":
    main()
