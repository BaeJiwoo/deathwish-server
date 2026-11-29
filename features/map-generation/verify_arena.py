"""Check a DeathWish map JSON against the current player movement rules.

Usage: python verify_arena.py MAP.json [--report report.json]

Movement assumptions come from the server: 0.65 x 1.8 x 0.65 m player box, 5 m/s walk,
jump apex 1.8 m, no step-up (only ramps or jumps climb), support normals with Y >= 0.6.
The check samples walkable surfaces on a 0.5 m grid and connects neighbours that a player
can walk, jump up or drop between. Jump pads are treated as optional shortcuts.
"""
import argparse
import heapq
import json
import math
import sys
from collections import defaultdict

import numpy as np

GRID_STEP = 0.5
WALK_RISE = 0.2          # per 0.5 m sample, ~22 degrees
JUMP_RISE = 1.3          # comfortably below the 1.8 m apex
PLAYER_HEIGHT = 1.85     # with a small margin
WALK_SPEED = 5.0
JUMP_COST_SECONDS = 0.4
EYE_HEIGHT = 1.6
GRAVITY = 9.81
MIN_SUPPORT_NORMAL_Y = 0.6
MIN_SPAWN_SPACING = 6.0
MAX_RAMP_DEGREES = 20.0


OWNERS = []


def load(path):
    data = json.loads(open(path, encoding="utf-8").read())
    assert data["version"] == 1 and data["upAxis"] == "Y" and data["units"] == "meters"
    tris, owners = [], []
    for obj in data["objects"]:
        v = np.asarray(obj["vertices"], dtype=float)
        for t in obj["triangles"]:
            tris.append(v[t])
            owners.append(obj["name"])
    tris = np.asarray(tris)
    normals = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0])
    normals /= np.linalg.norm(normals, axis=1, keepdims=True)
    # Clockwise front faces in a Y-up right-handed frame: the outward normal is the negated cross product.
    normals = -normals
    top = tris[:, :, 1].max()
    upper = np.isclose(tris[:, :, 1], top).all(1)
    if upper.any() and normals[upper, 1].mean() < 0:
        normals = -normals  # the highest flat faces must point up
    OWNERS[:] = owners
    return data, tris, normals, owners


def raycast(tris, origins, dirs, max_dist=np.inf, chunk=4096):
    """Nearest hit distance and triangle index per ray (Moller-Trumbore, two-sided)."""
    origins = np.atleast_2d(origins).astype(float)
    dirs = np.atleast_2d(dirs).astype(float)
    if len(dirs) == 1 and len(origins) > 1:
        dirs = np.repeat(dirs, len(origins), axis=0)
    v0, e1, e2 = tris[:, 0], tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0]
    best_t = np.full(len(origins), np.inf)
    best_i = np.full(len(origins), -1)
    for s in range(0, len(origins), chunk):
        o, d = origins[s:s + chunk, None, :], dirs[s:s + chunk, None, :]
        p = np.cross(d, e2)
        det = np.einsum("rtk,tk->rt", p, e1)
        ok = np.abs(det) > 1e-12
        inv = np.where(ok, 1.0 / np.where(ok, det, 1), 0)
        tv = o - v0
        u = np.einsum("rtk,rtk->rt", tv, p) * inv
        q = np.cross(tv, e1)
        v = np.einsum("rtk,rtk->rt", d, q) * inv
        t = np.einsum("tk,rtk->rt", e2, q) * inv
        hit = ok & (u >= -1e-9) & (v >= -1e-9) & (u + v <= 1 + 1e-9) & (t > 1e-6) & (t < max_dist)
        t = np.where(hit, t, np.inf)
        idx = np.argmin(t, axis=1)
        best_t[s:s + chunk] = t[np.arange(len(idx)), idx]
        best_i[s:s + chunk] = np.where(np.isfinite(best_t[s:s + chunk]), idx, -1)
    return best_t, best_i


def inside_solid(tris, points, owners=None):
    """Parity test per closed object: inside if an upward ray crosses one object's faces an odd
    number of times. Per-object counting keeps touching solids (cover on a floor) independent."""
    points = np.atleast_2d(points).astype(float)
    owners = OWNERS if owners is None else owners
    inside = np.zeros(len(points), dtype=bool)
    names = np.asarray(owners)
    for name in dict.fromkeys(owners):
        part = tris[names == name]
        count = np.zeros(len(points), dtype=int)
        start = points.copy()
        active = np.arange(len(points))
        for _ in range(8):
            t, _i = raycast(part, start[active], np.array([[0.0, 1.0, 0.0]]))
            hit = np.isfinite(t)
            active, t = active[hit], t[hit]
            if not len(active):
                break
            count[active] += 1
            # Step past the face so a ray through a shared triangle edge counts it once.
            start[active, 1] += t + 1e-4
        inside |= count % 2 == 1
    return inside


def sample_surfaces(tris, normals, owners):
    """Every walkable top with standing room, found by casting down through stacked layers."""
    lo, hi = tris.reshape(-1, 3).min(0), tris.reshape(-1, 3).max(0)
    xs = np.arange(math.floor(lo[0]) + GRID_STEP / 2, hi[0], GRID_STEP)
    zs = np.arange(math.floor(lo[2]) + GRID_STEP / 2, hi[2], GRID_STEP)
    gx, gz = np.meshgrid(xs, zs, indexing="ij")
    cols = np.stack([gx.ravel(), gz.ravel()], 1)
    heights = np.full(len(cols), hi[1] + 1)
    hits = defaultdict(list)
    active = np.arange(len(cols))
    for _ in range(12):
        o = np.column_stack([cols[active, 0], heights[active], cols[active, 1]])
        t, i = raycast(tris, o, np.array([[0, -1, 0]]))
        keep = np.isfinite(t)
        active, t, i = active[keep], t[keep], i[keep]
        if not len(active):
            break
        y = heights[active] - t
        for col, yy, tri in zip(active, y, i):
            hits[col].append((yy, tri))
        heights[active] = y - 1e-3
    samples = []  # (col, x, y, z, owner, normal_y)
    for col, column in hits.items():
        for n, (yy, tri) in enumerate(column):
            ny = normals[tri][1]
            # The surface directly above is the underside of whatever covers this spot.
            room = column[n - 1][0] - yy if n else math.inf
            if ny >= MIN_SUPPORT_NORMAL_Y and room >= PLAYER_HEIGHT and yy > lo[1] + 0.5:
                samples.append((col, cols[col, 0], yy, cols[col, 1], owners[tri], ny))
    # Drop "floor" found inside a solid that merely sits on that floor (cover, pillars, walls).
    probe = np.asarray([(x, y + 0.05, z) for _c, x, y, z, *_r in samples])
    samples = [s for s, inside in zip(samples, inside_solid(tris, probe)) if not inside]
    return xs, zs, samples


def build_graph(xs, zs, samples):
    nz = len(zs)
    by_col = defaultdict(list)
    for k, s in enumerate(samples):
        by_col[s[0]].append(k)
    edges = defaultdict(list)
    for k, (col, x, y, z, *_rest) in enumerate(samples):
        ix, iz = divmod(col, nz)
        for dx, dz in ((1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)):
            jx, jz = ix + dx, iz + dz
            if not (0 <= jx < len(xs) and 0 <= jz < nz):
                continue
            step = GRID_STEP * math.hypot(dx, dz)
            for m in by_col[jx * nz + jz]:
                rise = samples[m][2] - y
                if abs(rise) <= WALK_RISE * math.hypot(dx, dz):
                    edges[k].append((m, step / WALK_SPEED, "walk"))
                elif 0 < rise <= JUMP_RISE:
                    edges[k].append((m, step / WALK_SPEED + JUMP_COST_SECONDS, "jump"))
                elif rise < 0:
                    edges[k].append((m, step / WALK_SPEED + math.sqrt(-2 * rise / GRAVITY), "drop"))
    return edges


def nearest_sample(samples, point, max_dy=0.3):
    best, best_d = None, 1e9
    for k, (_c, x, y, z, *_r) in enumerate(samples):
        if abs(y - point[1]) > max_dy:
            continue
        d = math.hypot(x - point[0], z - point[2])
        if d < best_d:
            best, best_d = k, d
    return best if best_d <= GRID_STEP else None


def dijkstra(edges, source, extra=None):
    dist = {source: 0.0}
    heap = [(0.0, source)]
    while heap:
        d, k = heapq.heappop(heap)
        if d > dist[k]:
            continue
        for m, w, _kind in edges[k] + (extra or {}).get(k, []):
            nd = d + w
            if nd < dist.get(m, math.inf):
                dist[m] = nd
                heapq.heappush(heap, (nd, m))
    return dist


def spawn_is_clear(tris, p, radius=0.45):
    """No geometry within `radius` of the player's column, checked by rays and by inside tests."""
    dirs = np.asarray([(math.cos(a), 0, math.sin(a)) for a in np.linspace(0, 2 * math.pi, 8, endpoint=False)])
    for h in (0.3, 1.0, 1.7):
        centre = np.repeat([p + (0, h, 0)], 8, 0)
        t, _ = raycast(tris, centre, dirs, radius)
        if np.isfinite(t).any() or inside_solid(tris, centre + dirs * radius).any():
            return False
    return True


def pad_arc(origin, target, apex):
    """Ballistic arc that peaks at absolute height `apex`; returns flight data and points."""
    o, t = np.asarray(origin, float), np.asarray(target, float)
    up = math.sqrt(2 * GRAVITY * (apex - o[1]))
    t_up, t_down = up / GRAVITY, math.sqrt(2 * (apex - t[1]) / GRAVITY)
    flight = t_up + t_down
    horizontal = (t - o)[[0, 2]] / flight
    times = np.linspace(0, flight, 60)
    pts = np.column_stack([o[0] + horizontal[0] * times, o[1] + up * times - GRAVITY * times ** 2 / 2,
                           o[2] + horizontal[1] * times])
    return {"flightSeconds": flight, "launchUp": up, "horizontalSpeed": float(np.linalg.norm(horizontal))}, pts


def segment_blocked(tris, a, b):
    d = b - a
    length = np.linalg.norm(d, axis=-1)
    t, _ = raycast(tris, a, d / length[:, None])
    return t < length - 1e-3


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("map")
    parser.add_argument("--report")
    args = parser.parse_args()
    data, tris, normals, owners = load(args.map)
    failures, report = [], {}

    def check(ok, message):
        print(("PASS " if ok else "FAIL ") + message)
        if not ok:
            failures.append(message)

    # Walkable slopes stay gentle enough to run without sliding.
    walk = normals[:, 1] >= MIN_SUPPORT_NORMAL_Y
    steepest = math.degrees(math.acos(normals[walk, 1].min()))
    check(steepest <= MAX_RAMP_DEGREES, f"steepest walkable surface {steepest:.1f} deg <= {MAX_RAMP_DEGREES}")

    xs, zs, samples = sample_surfaces(tris, normals, owners)
    edges = build_graph(xs, zs, samples)
    spawns = data.get("spawns", [])
    pads = data.get("jumpPads", [])
    check(len(spawns) >= 8, f"{len(spawns)} spawn markers")

    origin = nearest_sample(samples, (0, 0, 0))
    check(origin is not None, "origin fallback spawn stands on clear floor")
    reach = dijkstra(edges, origin)

    # Every walkable top a player can stand on is reachable on foot from the origin.
    per_owner = defaultdict(lambda: [0, 0])
    for k, s in enumerate(samples):
        per_owner[s[4]][0] += 1
        per_owner[s[4]][1] += k in reach
    unreachable = {name: f"{r}/{n}" for name, (n, r) in per_owner.items() if r < n}
    intended = ("Cover", "Pillar_", "Screen", "Wall_", "Crate_", "Stub_", "Pinwheel", "LedgeCrate")  # tops of sight blockers are not play space
    play = {n: v for n, v in unreachable.items() if not n.startswith(intended)}
    check(not play, "all play surfaces reachable on foot" + (f": {play}" if play else ""))
    report["surfaceReach"] = {n: f"{r}/{c}" for n, (c, r) in sorted(per_owner.items())}

    # Spawns: supported, unobstructed, spread apart, and reachable.
    spawn_nodes = []
    for s in spawns:
        p = np.asarray(s["position"], float)
        node = nearest_sample(samples, p, 0.05)
        spawn_nodes.append(node)
        clear = spawn_is_clear(tris, p)
        check(node is not None and node in reach and clear, f"{s['name']} supported, clear, reachable")
    pos = np.asarray([s["position"] for s in spawns], float)
    gaps = np.linalg.norm(pos[:, None, [0, 2]] - pos[None, :, [0, 2]], axis=-1) + np.eye(len(pos)) * 1e9
    check(gaps.min() >= MIN_SPAWN_SPACING, f"closest spawns {gaps.min():.1f} m apart (>= {MIN_SPAWN_SPACING})")

    eyes = pos + (0, EYE_HEIGHT, 0)
    i, j = np.triu_indices(len(pos), 1)
    visible = ~segment_blocked(tris, eyes[i], eyes[j])
    pairs = [(spawns[a]["name"], spawns[b]["name"], round(float(gaps[a, b]), 1))
             for a, b, v in zip(i, j, visible) if v]
    per_spawn = defaultdict(int)
    for a, b, v in zip(i, j, visible):
        per_spawn[a] += v
        per_spawn[b] += v
    worst = max(per_spawn.values()) if per_spawn else 0
    close_pairs = [p for p in pairs if p[2] < 12]
    check(not close_pairs, f"no spawn sees another spawn within 12 m ({len(pairs)} visible pairs in total)"
          + (f": {close_pairs}" if close_pairs else ""))
    report["spawnVisiblePairs"] = pairs

    # Exposure: share of standing spots (eye height) that can see each spawn's eye point.
    viewers = np.asarray([(x, y + EYE_HEIGHT, z) for k, (_c, x, y, z, *_r) in enumerate(samples)
                          if k in reach][::3])
    exposure = {}
    for k, s in enumerate(spawns):
        target = np.repeat(eyes[k:k + 1], len(viewers), 0)
        exposure[s["name"]] = round(float(np.mean(~segment_blocked(tris, viewers, target))), 3)
    report["spawnExposure"] = exposure
    worst_exposed = max(exposure, key=exposure.get)
    check(exposure[worst_exposed] <= 0.35,
          f"every spawn hidden from >= 65% of standing spots (worst {worst_exposed} {exposure[worst_exposed]:.0%})")
    print("INFO exposure " + ", ".join(f"{n.split('_', 1)[1]} {e:.0%}" for n, e in exposure.items()))
    report["spawnSightCount"] = {spawns[k]["name"]: int(v) for k, v in sorted(per_spawn.items())}
    print(f"INFO each spawn sees at most {worst} other spawns at eye height")

    # Travel times between spawns on foot (no pads), and with pads as shortcuts.
    pad_edges = defaultdict(list)
    report["jumpPads"] = {}
    for pad in pads:
        info, arc = pad_arc(pad["position"], pad["target"], pad["apexHeight"])
        src = nearest_sample(samples, pad["position"], 0.05)
        dst = nearest_sample(samples, pad["target"], 0.05)
        feet = arc[1:-1] + (0, 0.15, 0)
        head = arc[1:-1] + (0, PLAYER_HEIGHT - 0.1, 0)
        blocked = segment_blocked(tris, feet[:-1], feet[1:]).any() or segment_blocked(tris, head[:-1], head[1:]).any()
        check(src is not None and dst is not None and not blocked,
              f"{pad['name']} lands on {samples[dst][4] if dst is not None else '?'} with a clear arc")
        if src is not None and dst is not None:
            pad_edges[src].append((dst, info["flightSeconds"], "pad"))
        report["jumpPads"][pad["name"]] = {k: round(v, 2) for k, v in info.items()}

    walk_times, pad_times = [], []
    for a, na in enumerate(spawn_nodes):
        if na is None:
            continue
        d_walk, d_pad = dijkstra(edges, na), dijkstra(edges, na, pad_edges)
        for b, nb in enumerate(spawn_nodes):
            if b > a and nb is not None:
                walk_times.append(d_walk.get(nb, math.inf))
                pad_times.append(d_pad.get(nb, math.inf))
    far = max(walk_times)
    report["travelSeconds"] = {"spawnToSpawnMedian": round(float(np.median(walk_times)), 1),
                               "spawnToSpawnMax": round(far, 1),
                               "withPadsMedian": round(float(np.median(pad_times)), 1),
                               "withPadsMax": round(max(pad_times), 1)}
    check(far <= 20, f"longest spawn-to-spawn walk {far:.1f} s <= 20 s")
    crown = [k for k, s in enumerate(samples) if s[4] == "Crown"]
    if crown:
        to_crown = [min(dijkstra(edges, n).get(c, math.inf) for c in crown[::8]) for n in spawn_nodes if n is not None]
        report["travelSeconds"]["spawnToCrownWalkMax"] = round(max(to_crown), 1)

    print(f"INFO {len(data['objects'])} objects, {len(tris)} triangles, {len(samples)} walkable samples")
    print("INFO travel " + json.dumps(report["travelSeconds"]))
    if args.report:
        with open(args.report, "w", encoding="utf-8") as out:
            json.dump(report, out, indent=2, ensure_ascii=False)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
