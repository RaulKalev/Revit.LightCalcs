#!/usr/bin/env python3
"""Reference values for LightCalcs.Tests/RoomLightingTests.cs: path tracing, shares no code with the plugin.

Needs numpy. Prints direct + reflected illuminance (lx) and UGR at points, with the standard error of the random paths.
Luminaire: flat rectangle facing down, 1000 cd x cos(gamma). Surfaces: ceiling 0.7, walls 0.5, floor 0.2, diffuse.
"""
import sys
from multiprocessing import Pool
import numpy as np

RHO = dict(ceiling=0.7, wall=0.5, floor=0.2)
RECT = [(0, 0), (6, 0), (6, 4), (0, 4)]
L = [(0, 0), (8, 0), (8, 3), (3, 3), (3, 7), (0, 7)]
SCENES = {
    # name: outline, room height, screens (x1, y1, x2, y2, height), luminaires (x, y, z), size, points, height of the points
    "rectangle": (RECT, 3.0, [], [(1.5, 2, 3.0), (4.5, 2, 3.0)], 0.6, [(0.5, 0.5), (1.5, 2), (3, 2), (5.5, 3.5)], 0.8),
    "suspended": (RECT, 3.0, [], [(1.5, 1, 2.4)], 0.6, [(0.5, 0.5), (3, 2), (5.5, 3.5)], 0.0),
    "lshape": (L, 2.8, [], [(6, 1.5, 2.8)], 0.6, [(1.5, 1.5), (6, 1.5), (1.5, 6.5), (2.5, 3.5)], 0.8),
    "screen": (RECT, 3.0, [(3, 0, 3, 4, 1.8)], [(1.5, 2, 3.0)], 0.6, [(1.5, 2), (3.5, 2), (5.5, 3.5)], 0.8),
}


def walls_of(outline, height, screens):
    n = len(outline)
    return np.array([(*outline[i], *outline[(i + 1) % n], height) for i in range(n)] + list(screens), float)


def wall_hits(o, d, walls):
    """Distance to every wall along each ray, inf for a miss. o, d: (n, 3)."""
    t = np.full((len(walls), len(o)), np.inf)
    for i, (x1, y1, x2, y2, h) in enumerate(walls):
        wx, wy = x2 - x1, y2 - y1
        den = d[:, 0] * wy - d[:, 1] * wx
        with np.errstate(divide="ignore", invalid="ignore"):
            s = ((x1 - o[:, 0]) * wy - (y1 - o[:, 1]) * wx) / den
            u = ((x1 - o[:, 0]) * d[:, 1] - (y1 - o[:, 1]) * d[:, 0]) / den
            z = o[:, 2] + s * d[:, 2]
        ok = (s > 1e-7) & (u >= 0) & (u <= 1) & (z <= h)
        t[i, ok] = s[ok]
    return t


def direct(p, n, scene, rng):
    outline, height, screens, lights, size, _, _ = scene
    walls = walls_of(outline, height, screens)
    e = np.zeros(len(p))
    for l in lights:
        q = np.array(l) + np.c_[(rng.random((len(p), 2)) - 0.5) * size, np.zeros(len(p))]
        r = p - q
        d2 = (r ** 2).sum(1)
        cosl = -r[:, 2] / np.sqrt(d2)
        coss = -(r * n).sum(1) / np.sqrt(d2)
        ok = (cosl > 0) & (coss > 0)
        hidden = (wall_hits(q, r, walls) < 1 - 1e-6).any(0)
        e += np.where(ok & ~hidden, 1000 * cosl * coss / d2, 0)
    return e


def bounce(n, rng):
    """Direction with a cosine distribution about the normals n."""
    a, b = rng.random(len(n)) * 2 * np.pi, rng.random(len(n))
    v = np.c_[np.sqrt(b) * np.cos(a), np.sqrt(b) * np.sin(a), np.sqrt(1 - b)]
    t = np.where(np.abs(n[:, 2:3]) > 0.9, [[1.0, 0, 0]], [[0, 0, 1.0]])
    u = np.cross(t, n)
    u /= np.linalg.norm(u, axis=1, keepdims=True)
    w = np.cross(n, u)
    return u * v[:, :1] + w * v[:, 1:2] + n * v[:, 2:]


def indirect(p, n, scene, paths, seed):
    rng = np.random.default_rng(seed)
    outline, height, screens, *_ = scene
    walls = walls_of(outline, height, screens)
    o, n = np.tile(np.array(p, float), (paths, 1)), np.tile(np.array(n, float), (paths, 1))
    weight, total = np.ones(paths), np.zeros(paths)
    for _ in range(24):
        d = bounce(n, rng)
        tw = wall_hits(o, d, walls)
        i = tw.argmin(0)
        t = tw.min(0)
        with np.errstate(divide="ignore"):
            tz = np.where(d[:, 2] > 0, (height - o[:, 2]) / d[:, 2], np.where(d[:, 2] < 0, -o[:, 2] / d[:, 2], np.inf))
        flat = tz < t
        t = np.where(flat, tz, t)
        o = o + d * t[:, None]
        w = walls[i]
        nw = np.c_[-(w[:, 3] - w[:, 1]), w[:, 2] - w[:, 0], np.zeros(paths)]
        nw /= np.linalg.norm(nw, axis=1, keepdims=True)
        nw *= -np.sign((nw * d).sum(1, keepdims=True))
        n = np.where(flat[:, None], np.c_[np.zeros((paths, 2)), -np.sign(d[:, 2])], nw)
        o = o + n * 1e-6
        weight = weight * np.where(flat, np.where(d[:, 2] > 0, RHO["ceiling"], RHO["floor"]), RHO["wall"])
        total += weight * direct(o, n, scene, rng)
    return total.mean(), total.std() / np.sqrt(paths)


def job(a):
    return indirect(*a)


def average(pool, p, n, scene, paths, parts=12):
    r = np.array(pool.map(job, [(p, n, scene, paths // parts, s) for s in range(parts)]))
    return r[:, 0].mean(), np.sqrt((r[:, 1] ** 2).sum()) / parts


def glare_sum(eye, view, scene, k=24):
    outline, height, screens, lights, size, _, _ = scene
    walls = walls_of(outline, height, screens)
    g = (np.arange(k) + 0.5) / k - 0.5
    total = 0
    for l in lights:
        q = np.array(l) + np.array([(a * size, b * size, 0) for a in g for b in g])
        r = q - eye
        d = np.linalg.norm(r, axis=1)
        cosl = r[:, 2] / d
        ahead, side = r @ view, np.abs(r[:, 0] * view[1] - r[:, 1] * view[0])
        up = r[:, 2]
        seen = (ahead > 0) & (up >= 0) & (up <= 2 * ahead) & (side <= 3 * ahead)
        seen &= ~(wall_hits(np.tile(eye, (len(q), 1)), r, walls) < 1 - 1e-6).any(0)
        lum = 1000 * cosl / (size * size * cosl)
        omega = size * size / k / k * cosl / d ** 2
        al = np.degrees(np.arctan2(side, up))
        be = np.degrees(np.arctan2(np.hypot(side, up), ahead))
        pos = np.exp((35.2 - 0.31889 * al - 1.22 * np.exp(-2 * al / 9)) / 1000 * be + (21 + 0.26667 * al - 0.002963 * al ** 2) / 1e5 * be ** 2)
        total += (lum ** 2 * omega / pos ** 2)[seen].sum()
    return total


if __name__ == "__main__":
    paths = int(sys.argv[1]) if len(sys.argv) > 1 else 600_000
    with Pool() as pool:
        for name, scene in SCENES.items():
            rng = np.random.default_rng(1)
            for x, y in scene[5]:
                p = np.array([x, y, scene[6]])
                d = direct(np.tile(p, (400_000, 1)), np.tile([0.0, 0, 1], (400_000, 1)), scene, rng).mean()
                i, err = average(pool, p, (0, 0, 1), scene, paths)
                eye, best = np.array([x, y, 1.2]), 10
                for v in ([1, 0, 0], [-1, 0, 0], [0, 1, 0], [0, -1, 0]):
                    s = glare_sum(eye, np.array(v, float), scene)
                    if s > 0:
                        lb = average(pool, eye, v, scene, paths // 3)[0] / np.pi
                        best = max(best, 8 * np.log10(0.25 / lb * s))
                print(f"{name:10} ({x}, {y})  direct {d:8.2f}  reflected {i:7.2f} +- {err:.2f}  total {d + i:8.2f}  UGR {best:5.2f}", flush=True)
