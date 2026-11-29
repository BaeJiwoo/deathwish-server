"""Draw a top-down plan of a DeathWish map JSON: surface heights, spawns and jump pads.

Usage: python plot_map.py MAP.json OUTPUT.png [--title TEXT]
Game X runs right and game Z runs up the page. Requires numpy and matplotlib.
"""
import argparse
import json

import matplotlib
import numpy as np

matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402
from matplotlib.collections import PolyCollection  # noqa: E402
from matplotlib.colors import Normalize  # noqa: E402
from matplotlib.lines import Line2D  # noqa: E402

SPAWN_COLOR = "#2f80ed"
PAD_COLOR = "#f2994a"
UNLABELED = ("Wall", "Floor", "CrownPillar", "CrownCover")


def walkable_faces(data):
    """Upward-facing triangles projected onto X/Z, with their mean height and owner."""
    faces = []
    for obj in data["objects"]:
        vertices = np.asarray(obj["vertices"])
        for triangle in obj["triangles"]:
            points = vertices[triangle]
            normal = np.cross(points[1] - points[0], points[2] - points[0])
            length = np.linalg.norm(normal)
            if length and abs(normal[1] / length) > 0.6:
                faces.append((points[:, [0, 2]], points[:, 1].mean(), obj["name"]))
    return sorted(faces, key=lambda face: face[1])  # higher surfaces drawn last


def short_label(name):
    for prefix, short in (("CoverLow_", "Low·"), ("CoverTall_", "Tall·"), ("Balcony_", "Balcony "),
                          ("Ramp_", "Ramp ")):
        name = name.replace(prefix, short)
    return name


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("map")
    parser.add_argument("output")
    parser.add_argument("--title", default="")
    args = parser.parse_args()
    data = json.loads(open(args.map, encoding="utf-8").read())

    fig, ax = plt.subplots(figsize=(9, 9), dpi=130)
    norm = Normalize(0, 6)
    cmap = plt.get_cmap("Greys")
    faces = walkable_faces(data)
    colors = [(0.25, 0.27, 0.3, 1) if name.startswith("Wall") else cmap(0.12 + 0.62 * norm(height))
              for _points, height, name in faces]
    ax.add_collection(PolyCollection([points for points, _h, _n in faces], facecolors=colors,
                                     edgecolors=colors, linewidths=0.3))

    for obj in data["objects"]:
        if obj["name"].startswith(UNLABELED):
            continue
        vertices = np.asarray(obj["vertices"])
        ax.text(vertices[:, 0].mean(), vertices[:, 2].mean(),
                f"{short_label(obj['name'])}\n{vertices[:, 1].max():.1f} m",
                ha="center", va="center", fontsize=6.2, color="#222")

    for spawn in data.get("spawns", []):
        x, _y, z = spawn["position"]
        fx, _fy, fz = spawn["forward"]
        ax.plot(x, z, "o", ms=7, mfc=SPAWN_COLOR, mec="white", mew=1.2, zorder=5)
        ax.annotate("", (x + fx * 2.2, z + fz * 2.2), (x, z), zorder=5,
                    arrowprops=dict(arrowstyle="-|>", color=SPAWN_COLOR, lw=1.2))
        ax.text(x, z - 1.3, spawn["name"].split("_")[1], fontsize=6.5, color="#1b4f9c",
                ha="center", va="top", zorder=6, weight="bold")

    for pad in data.get("jumpPads", []):
        origin, target = pad["position"], pad["target"]
        ax.add_patch(plt.Circle((origin[0], origin[2]), pad["radius"], color=PAD_COLOR, zorder=4))
        ax.annotate("", (target[0], target[2]), (origin[0], origin[2]), zorder=4,
                    arrowprops=dict(arrowstyle="-|>", color=PAD_COLOR, lw=1.6, ls="--",
                                    connectionstyle="arc3,rad=0.15"))

    ax.plot(0, 0, "x", color="#c0392b", ms=8, mew=2, zorder=6)
    bounds = np.concatenate([np.asarray(obj["vertices"])[:, [0, 2]] for obj in data["objects"]])
    ax.set_xlim(bounds[:, 0].min() - 0.5, bounds[:, 0].max() + 0.5)
    ax.set_ylim(bounds[:, 1].min() - 0.5, bounds[:, 1].max() + 0.5)
    ax.set_aspect("equal")
    ax.set_xlabel("X (m)")
    ax.set_ylabel("Z (m)")
    ax.set_title(args.title, fontsize=11)
    ax.grid(alpha=0.15)
    ax.legend(handles=[
        Line2D([], [], marker="o", ls="", mfc=SPAWN_COLOR, mec="white", label="Spawn (facing)"),
        Line2D([], [], marker="o", ls="", color=PAD_COLOR, label="Jump pad → landing"),
        Line2D([], [], marker="x", ls="", color="#c0392b", label="Origin (current respawn point)"),
    ], loc="upper center", bbox_to_anchor=(0.5, -0.06), ncol=3, fontsize=8, frameon=False)
    scale = plt.cm.ScalarMappable(norm=norm, cmap=cmap)
    scale.set_array([])
    fig.colorbar(scale, ax=ax, fraction=0.035, pad=0.02, label="Surface height (m)")
    fig.tight_layout()
    fig.savefig(args.output)


if __name__ == "__main__":
    main()
