#!/usr/bin/env python3
"""Expected values of the harness' stairs scenarios, by a script that shares no code with the plugin.

A stair with two flights and a landing in the corner of a hall: every step is a closed box one riser high, and a point gets the light of a
luminaire (31.831 cd x cos(gamma), LC-TEST-A) unless the straight way to it goes through one of the boxes.

Usage: scripts/stairs_reference.py
"""
RISE, GOING, STEPS = 0.17, 0.28, 9
I0 = 31.831


def boxes():
    b = []
    for i in range(STEPS):
        y = 0.98 + i * GOING
        b.append((0.0, 1.2, y, y + GOING, (i + 1) * RISE))
    b.append((0.0, 2.6, 3.5, 5.0, 10 * RISE))
    for i in range(STEPS):
        y = 3.5 - i * GOING
        b.append((1.4, 2.6, y - GOING, y, (11 + i) * RISE))
    return b


def blocked(light, p, solid):
    """Slab test of the segment against each box, shrunk a little so that what lies on a box is not in it."""
    e = 1e-6
    for x1, x2, y1, y2, z in solid:
        t0, t1 = 0.0, 1.0
        for a, d, lo, hi in ((p[0], light[0] - p[0], x1, x2), (p[1], light[1] - p[1], y1, y2), (p[2], light[2] - p[2], z - RISE, z)):
            lo, hi = lo + e, hi - e
            if abs(d) < 1e-12:
                if not lo < a < hi:
                    t0, t1 = 1.0, 0.0
                continue
            u, v = sorted(((lo - a) / d, (hi - a) / d))
            t0, t1 = max(t0, u), min(t1, v)
        if t0 < t1:
            return True
    return False


def lux(p, lights, solid):
    out = []
    for l in lights:
        h = l[2] - p[2]
        d2 = sum((l[k] - p[k]) ** 2 for k in range(3))
        out.append(0.0 if h <= 0 or blocked(l, p, solid) else I0 * h * h / d2 ** 2)
    return out


def spread(a, b, n):
    return [a + (b - a) * i / n for i in range(n + 1)]


def main():
    solid = boxes()
    lights = [(1.3, 4.25, 4.5), (2.0, 2.0, 6.2), (2.0, 1.5, 2.7), (6.0, 3.5, 2.8)]
    rows = []                                   # (point, on the middle line)
    for n, (x1, x2, y1, y2, z) in enumerate(solid):
        if n == STEPS:                          # the landing in 6 cells of 0.25 m along its depth, without its border of a quarter
            nx, ny = 11, 6
            for i in range(nx):
                for k in range(ny):
                    x, y = x1 + (x2 - x1) * (i + 0.5) / nx, y1 + (y2 - y1) * (k + 0.5) / ny
                    if min(x - x1, x2 - x, y - y1, y2 - y) >= 0.375 - 1e-6:
                        rows.append(((x, y, z), False))
            continue
        front = y1 + 0.01 if n < STEPS else y2 - 0.01
        for y in (front, (y1 + y2) / 2):
            for x in spread(x1 + 0.3, x2 - 0.3, 4):
                rows.append(((x, y, z), abs(x - (x1 + x2) / 2) < 1e-9))
    values = [(p, mid, lux(p, lights, solid)) for p, mid in rows]
    total = [sum(v) for _, _, v in values]
    line = [sum(v) for _, mid, v in values if mid]
    second = [sum(v) - max(v) for _, _, v in values]
    low = min(values, key=lambda r: sum(r[2]))
    print(f'emergency: {len(values)} points, lowest {min(total):.4f} at {tuple(round(c, 3) for c in low[0])}, highest {max(total):.4f}, '
          f'middle line {min(line):.4f} to {max(line):.4f}, without the strongest {min(second):.4f}, dark {sum(s < 0.01 for s in second)}')
    bare = [sum(lux(p, lights, [])) for p, _, _ in values]
    print(f'without the shade of the steps: lowest {min(bare):.4f}, highest {max(bare):.4f}')
    # Normal lighting: the direct light at the middles of the treads and of cells of 0.25 m on the landing, average and lowest
    direct = []
    for n, (x1, x2, y1, y2, z) in enumerate(solid):
        nx, ny = (11, 6) if n == STEPS else (5, 1)
        direct += [sum(lux((x1 + (x2 - x1) * (i + 0.5) / nx, y1 + (y2 - y1) * (k + 0.5) / ny, z), lights, solid)) for i in range(nx) for k in range(ny)]
    print(f'direct light at {len(direct)} points: average {sum(direct) / len(direct):.4f}, lowest {min(direct):.4f}')


if __name__ == '__main__':
    main()
