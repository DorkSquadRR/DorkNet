"""Makes the 3D DorkNet logo for the client mod's old login screen from the
website's dorknet.svg: an oval plate, the D and the S in front of it, and the
glasses in front of those.

    pip install pillow numpy shapely mapbox_earcut
    python tools/build-logo-3d.py <dorknet.svg> DorkNet.ClientMod [preview.png]

Writes dorknet-logo-3d.bin (int32 corners, int32 triangles, then per corner
position, normal and picture place as floats, then uint16 corner numbers) and
dorknet-logo-3d.png (its picture). The logo is 1 wide, its middle is at 0, and
its front looks along -z, towards the player.
"""
import re
import sys
import xml.etree.ElementTree as ET

import mapbox_earcut
import numpy as np
from PIL import Image, ImageDraw
from shapely.geometry import LineString, MultiPolygon, Polygon
from shapely.geometry.polygon import orient
from shapely.ops import unary_union

SVG = '{http://www.w3.org/2000/svg}'
CELL, SWATCH, OVER = 1024, 32, 3  # picture sizes; drawn this much larger, then shrunk


def matrix(text):
    a, b, c, d, e, f = map(float, re.search(r'matrix\(([^)]*)\)', text).group(1).split(','))
    return np.array([[a, c, e], [b, d, f], [0, 0, 1]])


def put(m, points):
    points = np.asarray(points, float)
    return points @ m[:2, :2].T + m[:2, 2]


def lines(d, steps=24):
    """The path's closed and open lines; it only has M, L, C and Z."""
    out, at = [], None
    for command, numbers in re.findall(r'([MLCZ])([^MLCZ]*)', d):
        n = np.array([float(x) for x in re.findall(r'-?[\d.]+', numbers)]).reshape(-1, 2)
        if command == 'M':
            out.append([n[0]])
        elif command == 'L':
            out[-1].extend(n)
        elif command == 'C':
            for a, b, c in n.reshape(-1, 3, 2):
                p, t = out[-1][-1], np.linspace(0, 1, steps + 1)[1:, None]
                out[-1].extend((1 - t) ** 3 * p + 3 * (1 - t) ** 2 * t * a + 3 * (1 - t) * t ** 2 * b + t ** 3 * c)
    return [np.array(x) for x in out]


def even_odd(rings):
    shape = Polygon()
    for ring in rings:
        if len(ring) > 3:
            shape = shape.symmetric_difference(Polygon(ring).buffer(0))
    return shape


def color(text):
    return tuple(int(x) for x in re.findall(r'\d+', text)[:3])


class Paint:
    def __init__(self, shape, fill):
        self.shape, self.fill = shape, fill


def read(path):
    root = ET.parse(path).getroot()
    gradients = {}
    for g in root.iter(SVG + 'linearGradient'):
        stops = [color(re.search(r'stop-color:([^;]*\))', s.get('style')).group(1)) for s in g]
        gradients[g.get('id')] = (matrix(g.get('gradientTransform')), stops)
    clips = {c.get('id'): even_odd(lines(c[0].get('d'))) for c in root.iter(SVG + 'clipPath')}
    paints = []

    def walk(node, m, clip):
        for e in node:
            if e.tag in (SVG + 'defs', SVG + 'clipPath', SVG + 'rect'):
                continue
            mine = m @ matrix(e.get('transform')) if e.get('transform') else m
            style = e.get('style') or ''
            if e.tag == SVG + 'g':
                name = re.search(r'#(\w+)', e.get('clip-path') or '')
                shape = clip if not name else moved(clips[name.group(1)], mine)
                walk(e, mine, shape)
                continue
            if e.tag == SVG + 'ellipse':
                t = np.linspace(0, 2 * np.pi, 160, endpoint=False)
                ring = np.stack([float(e.get('cx')) + float(e.get('rx')) * np.cos(t), float(e.get('cy')) + float(e.get('ry')) * np.sin(t)], 1)
                shape = Polygon(ring)
            elif 'fill:none' in style:
                width = float(re.search(r'stroke-width:([\d.]+)', style).group(1))
                strokes = []
                for line in lines(e.get('d')):
                    closed = 'Z' in e.get('d')
                    line = LineString(np.vstack([line, line[:1]]) if closed else line)
                    strokes.append(Polygon(line.coords).exterior.buffer(width / 2, join_style='mitre', mitre_limit=4) if closed
                                   else line.buffer(width / 2, cap_style='flat', join_style='mitre', mitre_limit=10))
                shape = unary_union(strokes)
            else:
                shape = even_odd(lines(e.get('d')))
            shape = moved(shape, mine)
            if clip is not None:
                shape = shape.intersection(clip)
            text = re.search(r'(?:stroke|fill):((?:rgb|url|white)[^;]*)', style.replace('fill:none;', '')).group(1)
            if text.startswith('url'):
                g, stops = gradients[re.search(r'#(\w+)', text).group(1)]
                fill = (np.linalg.inv(mine @ g), stops)
            else:
                fill = (255, 255, 255) if text == 'white' else color(text)
            paints.append(Paint(shape, fill))

    walk(root, np.eye(3), None)
    return paints


def moved(shape, m):
    parts = [Polygon(put(m, p.exterior.coords), [put(m, i.coords) for i in p.interiors]) for p in polygons(shape)]
    return unary_union(parts)


def polygons(shape):
    if shape.is_empty:
        return []
    return [p for p in getattr(shape, 'geoms', [shape]) if isinstance(p, Polygon) and p.area > 1e-6]


def draw(paints, corner, size, back):
    """The paints as a square picture; `corner` and `size` in the logo's own measure."""
    n = CELL * OVER
    picture = np.full((n, n, 3), back, np.uint8)
    ys, xs = np.mgrid[0:n, 0:n]
    places = np.stack([xs + .5, ys + .5], -1) / n * size + corner
    for paint in paints:
        mask = Image.new('1', (n, n))
        pen = ImageDraw.Draw(mask)
        for p in polygons(paint.shape):
            pen.polygon([tuple((np.array(c) - corner) / size * n) for c in p.exterior.coords], fill=1)
            for i in p.interiors:
                pen.polygon([tuple((np.array(c) - corner) / size * n) for c in i.coords], fill=0)
        mask = np.array(mask)
        if len(paint.fill) == 2:
            inverse, stops = paint.fill
            t = np.clip(places[mask] @ inverse[0, :2] + inverse[0, 2], 0, 1)[:, None]
            picture[mask] = (np.array(stops[0]) * (1 - t) + np.array(stops[1]) * t).round()
        else:
            picture[mask] = paint.fill
    return Image.fromarray(picture).resize((CELL, CELL), Image.LANCZOS)


class Model:
    def __init__(self):
        self.places, self.normals, self.uvs, self.triangles, self.count = [], [], [], [], 0

    def add(self, places, normals, uvs, triangles):
        self.places.append(places); self.normals.append(normals); self.uvs.append(uvs)
        self.triangles.append(np.asarray(triangles).reshape(-1, 3) + self.count)
        self.count += len(places)

    def solid(self, shape, back, front, bevel, face, edge, side):
        """A shape with thickness. Its front, a sloping rim and its sides;
        nothing at the back, which nobody sees."""
        for p in polygons(shape.simplify(0.0004)):
            p = orient(p, -1.0)  # y goes up now
            rings = [np.array(r.coords)[:-1] for r in [p.exterior, *p.interiors]]
            tops = []
            for ring in rings:
                before, after = ring - np.roll(ring, 1, 0), np.roll(ring, -1, 0) - ring
                out = lambda d: np.stack([-d[:, 1], d[:, 0]], 1) / np.linalg.norm(d, axis=1)[:, None]
                a, b = out(before), out(after)
                middle = a + b
                middle /= np.maximum(np.linalg.norm(middle, axis=1), 1e-6)[:, None]
                reach = np.minimum(1 / np.maximum((middle * b).sum(1), 0.4), 2.0)
                top = ring - middle * (reach * bevel)[:, None]
                tops.append(top)
                sharp = (a * b).sum(1) < 0.8
                for (low, low_z, high, high_z, uv, up) in ((ring, back, ring, front + bevel, side, 0.0), (ring, front + bevel, top, front, edge, 1.0)):
                    n = len(ring)
                    first, second = np.arange(n), (np.arange(n) + 1) % n
                    normal_1 = np.where(sharp[first][:, None], b[first], middle[first])
                    normal_2 = np.where(sharp[second][:, None], b[first], middle[second])
                    corners = np.concatenate([np.c_[low[first], np.full(n, low_z)], np.c_[low[second], np.full(n, low_z)],
                                              np.c_[high[first], np.full(n, high_z)], np.c_[high[second], np.full(n, high_z)]])
                    normal = np.concatenate([normal_1, normal_2, normal_1, normal_2])
                    normal = np.c_[normal, np.full(len(normal), -up)]
                    normal /= np.linalg.norm(normal, axis=1)[:, None]
                    i = np.arange(n)
                    # Clockwise as the player sees it, as Unity wants it.
                    self.add(corners, normal, np.tile(uv, (4 * n, 1)), np.r_[np.c_[i, i + n, i + 2 * n], np.c_[i + n, i + 3 * n, i + 2 * n]])
            flat = np.vstack(tops)
            t = mapbox_earcut.triangulate_float64(flat, np.cumsum([len(r) for r in tops]).astype(np.uint32)).reshape(-1, 3)
            x, y = flat[t][:, :, 0], flat[t][:, :, 1]
            turn = (x[:, 1] - x[:, 0]) * (y[:, 2] - y[:, 0]) - (x[:, 2] - x[:, 0]) * (y[:, 1] - y[:, 0])
            t[turn > 0] = t[turn > 0][:, ::-1]
            self.add(np.c_[flat, np.full(len(flat), front)], np.tile([0., 0., -1.], (len(flat), 1)), face(flat), t)


def main(svg, folder, preview=None):
    paints = read(svg)
    # In the order of the file: plate, D (its three lines and its rim), S, glasses, D's three dots.
    plate = paints[0]
    white = [i for i, p in enumerate(paints) if len(p.fill) == 3 and p.fill == (255, 255, 255)]
    d, s = paints[1:white[0] + 1], paints[white[0] + 1:white[1] + 1]
    glasses, dots = paints[white[1] + 1:white[1] + 4], paints[white[1] + 4:]
    d = d[:-1] + dots + d[-1:]
    print('layers', len(d), len(s), [g.fill for g in glasses], len(dots))
    shape = lambda layer: unary_union([layer[0].shape, layer[-1].shape])

    everything = unary_union([p.shape for p in paints])
    left, top, right, bottom = everything.bounds
    width, middle = right - left, np.array([(left + right) / 2, (top + bottom) / 2])

    def flat(x):
        """In the model's measure: 1 wide, y up."""
        turned = [Polygon((np.array(p.exterior.coords) - middle) / width * [1, -1],
                          [(np.array(i.coords) - middle) / width * [1, -1] for i in p.interiors]) for p in polygons(x)]
        return MultiPolygon(turned)

    sheet = Image.new('RGB', (2 * CELL, CELL + SWATCH))
    faces = []
    for n, layer in enumerate((d, s)):
        x0, y0, x1, y1 = shape(layer).bounds
        size = max(x1 - x0, y1 - y0) * 1.02
        corner = np.array([(x0 + x1 - size) / 2, (y0 + y1 - size) / 2])
        sheet.paste(draw(layer, corner, size, (255, 255, 255)), (n * CELL, 0))

        def face(points, n=n, corner=corner, size=size):
            pixel = ((points * [1, -1]) * width + middle - corner) / size * CELL
            return np.c_[(pixel[:, 0] + n * CELL) / sheet.width, 1 - pixel[:, 1] / sheet.height]
        faces.append(face)

    def swatch(n, rgb):
        sheet.paste(rgb, (n * SWATCH, CELL, (n + 1) * SWATCH, CELL + SWATCH))
        return np.array([(n + .5) * SWATCH / sheet.width, SWATCH / 2 / sheet.height])
    light, light_side, blue, rim = (swatch(i, c) for i, c in enumerate(((200, 243, 255), (120, 190, 215), (9, 104, 146), (255, 255, 255))))
    grey, grey_side, black, black_side = (swatch(i + 4, c) for i, c in enumerate(((125, 132, 143), (92, 98, 108), (26, 26, 26), (16, 16, 16))))
    plain = lambda uv: lambda points: np.tile(uv, (len(points), 1))

    model = Model()
    model.solid(flat(plate.shape), .10, .055, .008, plain(light), light, light_side)
    model.solid(flat(shape(d)), .06, -.045, .006, faces[0], rim, blue)
    model.solid(flat(shape(s)), .06, -.085, .006, faces[1], rim, blue)
    model.solid(flat(unary_union([g.shape for g in glasses[:2]])), -.04, -.115, .003, plain(grey), grey, grey_side)
    model.solid(flat(glasses[2].shape), -.04, -.130, .004, plain(black), black, black_side)

    places, normals, uvs = (np.concatenate(x).astype('<f4') for x in (model.places, model.normals, model.uvs))
    triangles = np.concatenate(model.triangles)
    assert len(places) < 65536
    with open(folder + '/dorknet-logo-3d.bin', 'wb') as f:
        f.write(np.array([len(places), len(triangles)], '<i4').tobytes())
        f.write(np.hstack([places, normals, uvs]).astype('<f4').tobytes())
        f.write(triangles.astype('<u2').tobytes())
    sheet.save(folder + '/dorknet-logo-3d.png', optimize=True)
    print(len(places), 'corners', len(triangles), 'triangles', places.min(0), places.max(0))
    if preview:
        show(places, normals, uvs, triangles, np.asarray(sheet), preview)


def show(places, normals, uvs, triangles, picture, path, n=900):
    """A simple drawing of the model, turned to both sides."""
    out = []
    for turn, tilt in ((0, 0), (35, 8), (-35, 8)):
        a, b = np.radians([turn, tilt])
        spin = np.array([[1, 0, 0], [0, np.cos(b), -np.sin(b)], [0, np.sin(b), np.cos(b)]]) @ np.array([[np.cos(a), 0, np.sin(a)], [0, 1, 0], [-np.sin(a), 0, np.cos(a)]])
        p, q = places @ spin.T, normals @ spin.T
        away = 2.2 + p[:, 2]
        sx, sy = n / 2 + p[:, 0] / away * n * 1.9, n / 2 - p[:, 1] / away * n * 1.9
        image, depth = np.full((n, n, 3), 40.), np.full((n, n), 1e9)
        for t in triangles:
            x, y = sx[t], sy[t]
            area = (x[1] - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (y[1] - y[0])
            if area <= 1e-9:
                continue  # its back: must stay unseen, as in the game
            x0, x1, y0, y1 = int(max(x.min(), 0)), int(min(x.max() + 1, n - 1)), int(max(y.min(), 0)), int(min(y.max() + 1, n - 1))
            gx, gy = np.meshgrid(np.arange(x0, x1 + 1) + .5, np.arange(y0, y1 + 1) + .5)
            w1 = ((gx - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (gy - y[0])) / area
            w2 = ((x[1] - x[0]) * (gy - y[0]) - (gx - x[0]) * (y[1] - y[0])) / area
            w = np.stack([1 - w1 - w2, w1, w2], -1)
            z = w @ away[t]
            hit = (w >= -1e-6).all(-1) & (z < depth[y0:y1 + 1, x0:x1 + 1])
            if not hit.any():
                continue
            uv = w[hit] @ uvs[t]
            texel = picture[np.clip(((1 - uv[:, 1]) * picture.shape[0]).astype(int), 0, picture.shape[0] - 1), np.clip((uv[:, 0] * picture.shape[1]).astype(int), 0, picture.shape[1] - 1)]
            light = .45 + .6 * np.clip(w[hit] @ q[t] @ (np.array([-.3, .6, -.75])), 0, 1)
            depth[y0:y1 + 1, x0:x1 + 1][hit] = z[hit]
            image[y0:y1 + 1, x0:x1 + 1][hit] = np.minimum(texel * light[:, None], 255)
        out.append(image)
    Image.fromarray(np.hstack(out).astype(np.uint8)).save(path)


main(*sys.argv[1:])
