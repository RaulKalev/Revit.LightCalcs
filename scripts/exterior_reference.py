#!/usr/bin/env python3
"""Reference values for the harness scenario exterior_car_park (LightCalcs.Harness/ExteriorScenarios.cs); shares no code with the plugin.

Needs numpy. Prints the horizontal illuminance (lx, maintenance factor 0.8) and the glare rating RG at points, and the average over the grid.
Luminaire: flat square of 0.6 m, 1000 cd x cos(angle to its axis), divided into 20 x 20 parts. A building 4 m high keeps off light.
"""
import numpy as np

FACTOR, RHO, EYE, N = 0.8, 0.15, 1.5, 20
AREA, HOUSE, HOUSE_M = (0, 0, 40, 30), (15, 12, 25, 18), 4.0
# x, y, z, direction the front points in (degrees), tilt up from straight down (degrees)
LIGHTS = [(x, y + s * 0.3, 6.0, 90 * s, 20) for x in (8, 32) for y in (9, 21) for s in (-1, 1)] + [(20, 18.4, 3.5, 90, 45)]
POINTS = [(4.5, 4.5), (8.5, 8.5), (18.5, 6.5), (18.5, 20.5), (30.5, 14.5), (38.5, 28.5)]


def parts(light):
    x, y, z, front, tilt = light
    f, t = np.radians(front), np.radians(tilt)
    axis = np.array([np.cos(f) * np.sin(t), np.sin(f) * np.sin(t), -np.cos(t)])
    side = np.array([-np.sin(f), np.cos(f), 0])
    up = np.cross(axis, side)
    k = ((np.arange(N) + 0.5) / N - 0.5) * 0.6
    a, b = np.meshgrid(k, k)
    return np.array([x, y, z]) + a.reshape(-1, 1) * side + b.reshape(-1, 1) * up, axis


def hidden(q, p):
    """Whether the building stands between points q (n, 3) and p: the line's part inside its box, height included."""
    d = p - q
    lo, hi = np.zeros(len(q)), np.ones(len(q))
    for i, (a, b) in enumerate(((HOUSE[0], HOUSE[2]), (HOUSE[1], HOUSE[3]), (-1.0, HOUSE_M))):
        with np.errstate(divide="ignore", invalid="ignore"):
            s, e = (a - q[:, i]) / d[:, i], (b - q[:, i]) / d[:, i]
        flat = np.abs(d[:, i]) < 1e-12
        inside = (q[:, i] > a) & (q[:, i] < b)
        s, e = np.where(flat, np.where(inside, -9, 9), s), np.where(flat, 9, e)
        lo, hi = np.maximum(lo, np.minimum(s, e)), np.minimum(hi, np.maximum(s, e))
    return hi - lo > 1e-6


def rays(p):
    """For every part of every luminaire: illuminance at p on a plane facing it, and the direction to it."""
    for light in LIGHTS:
        q, axis = parts(light)
        r = p - q
        d = np.linalg.norm(r, axis=1)
        cd = np.maximum(0, 1000 * (r @ axis) / d) / N ** 2
        yield np.where(hidden(q, p), 0, cd / d ** 2), -r / d[:, None]


def lux(x, y):
    p = np.array([x, y, 0.0])
    return sum((e * np.maximum(0, u[:, 2])).sum() for e, u in rays(p))


def rg(x, y, average):
    p = np.array([x, y, EYE])
    lve = 0.035 * average * RHO / np.pi
    worst = 0
    found = list(rays(p))
    for k in range(8):
        a, down = np.radians(45 * k), np.radians(2)
        view = np.array([np.cos(a) * np.cos(down), np.sin(a) * np.cos(down), -np.sin(down)])
        lvl = 0
        for e, u in found:
            c = u @ view
            angle = np.maximum(1.5, np.degrees(np.arccos(np.minimum(1, c))))
            lvl += np.where(c > 0, 10 * e * c / angle ** 2, 0).sum()
        worst = max(worst, lvl)
    return max(10, 27 + 24 * np.log10(worst / lve ** 0.9))


if __name__ == "__main__":
    grid = [(x, y) for x in np.arange(0.5, 40, 2.0) for y in np.arange(0.5, 30, 2.0) if not (HOUSE[0] < x < HOUSE[2] and HOUSE[1] < y < HOUSE[3])]
    average = np.mean([lux(x, y) for x, y in grid])
    print(f"average {FACTOR * average:.3f} lx over {len(grid)} points")
    for x, y in POINTS:
        print(f"({x}, {y})  {FACTOR * lux(x, y):.3f} lx  RG {rg(x, y, average):.2f}")
