"""Run with Blender 4.2 in background mode. See maps/PhysicsLab/README.md.

Collision geometry comes from the meshes in a collection named "Collision" (child collections
included). Meshes outside it are visual only and are not exported. A scene without that
collection exports every mesh, as older maps expect. Empties named Spawn_* and JumpPad_*
become optional "spawns" and "jumpPads" arrays; see features/map-generation/README.md.
"""
import argparse
import json
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector


def extract_object(obj, depsgraph, meters_per_unit):
    evaluated = obj.evaluated_get(depsgraph)
    matrix = evaluated.matrix_world
    determinant = matrix.to_3x3().determinant()
    if not math.isfinite(determinant) or determinant == 0:
        raise ValueError(f"{obj.name}: invalid world transform")

    mesh = evaluated.to_mesh()
    try:
        mesh.calc_loop_triangles()
        vertices = []
        for vertex in mesh.vertices:
            x, y, z = matrix @ vertex.co
            point = [value * meters_per_unit for value in (x, z, y)]
            if not all(math.isfinite(value) for value in point):
                raise ValueError(f"{obj.name}: non-finite vertex")
            vertices.append([value if value else 0.0 for value in point])

        triangles = []
        for triangle in mesh.loop_triangles:
            a, b, c = triangle.vertices
            # Swapping Y/Z already converts Blender CCW to clockwise; a mirrored object flips it again.
            triangles.append([a, c, b] if determinant < 0 else [a, b, c])
        if not triangles:
            raise ValueError(f"{obj.name}: no triangles")
        return {"name": obj.name, "vertices": vertices, "triangles": triangles}
    finally:
        evaluated.to_mesh_clear()


COLLISION_COLLECTION = "Collision"


def collision_meshes(scene):
    """Meshes in the scene's Collision collection, or every mesh when the scene has none."""
    collection = next((c for c in scene.collection.children_recursive if c.name == COLLISION_COLLECTION), None)
    if collection is None:
        return None
    meshes = {obj for obj in collection.all_objects if obj.type == "MESH"}
    if not meshes:
        raise ValueError(f"{COLLISION_COLLECTION} collection has no mesh objects")
    return meshes


def to_game(point, meters_per_unit):
    x, y, z = point
    return [round(value * meters_per_unit, 6) + 0.0 for value in (x, z, y)]


def extract_marker(obj, meters_per_unit):
    """Spawn_* and JumpPad_* empties become gameplay markers; other empties are ignored."""
    position = to_game(obj.matrix_world.translation, meters_per_unit)
    if obj.name.startswith("Spawn"):
        forward = obj.matrix_world.to_3x3() @ Vector((0, 1, 0))
        forward.z = 0
        if forward.length == 0:
            raise ValueError(f"{obj.name}: spawn must face a horizontal direction")
        return "spawns", {"name": obj.name, "position": position,
                          "forward": to_game(forward.normalized(), 1.0), "team": int(obj.get("team", 0))}
    if obj.name.startswith("JumpPad"):
        if "target" not in obj:
            raise ValueError(f"{obj.name}: jump pad needs a target landing point")
        return "jumpPads", {"name": obj.name, "position": position,
                            "target": to_game(obj["target"], meters_per_unit),
                            "apexHeight": float(obj.get("apex_height", 0)) * meters_per_unit,
                            "radius": float(obj.get("radius", 1.0)) * meters_per_unit}
    return None, None


def write_map(destination, objects, caution, markers=None):
    def rows(items):
        return ",\n".join("        " + json.dumps(row, allow_nan=False) for row in items)

    blocks = []
    for obj in objects:
        blocks.append(
            '    {\n      "name": ' + json.dumps(obj["name"], ensure_ascii=False)
            + ',\n      "vertices": [\n' + rows(obj["vertices"])
            + '\n      ],\n      "triangles": [\n' + rows(obj["triangles"]) + '\n      ]\n    }'
        )
    decoration = ',\n  "caution": ' + json.dumps(caution, allow_nan=False) if caution else ''
    # Optional gameplay markers; maps without them keep the original layout byte for byte.
    for key, items in (markers or {}).items():
        decoration += (',\n  "' + key + '": [\n'
                       + ",\n".join("    " + json.dumps(item, allow_nan=False) for item in items) + '\n  ]')
    content = ('{\n  "version": 1,\n  "units": "meters",\n  "upAxis": "Y",\n'
               '  "frontFace": "clockwise",\n  "objects": [\n'
               + ",\n".join(blocks) + '\n  ]' + decoration + '\n}\n')
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(content, encoding="utf-8", newline="\n")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
    if args.output.suffix.lower() != ".json":
        parser.error("output must be a JSON file")
    scene = bpy.context.scene
    depsgraph = bpy.context.evaluated_depsgraph_get()
    objects = []
    caution = None
    markers = {}
    colliders = collision_meshes(scene)
    skipped = []
    for obj in sorted(scene.objects, key=lambda item: item.name):
        if obj.type == "EMPTY":
            key, marker = extract_marker(obj, scene.unit_settings.scale_length)
            if key:
                markers.setdefault(key, []).append(marker)
            continue
        if obj.type != "MESH":
            continue
        is_caution = bool(obj.get("deathwish_caution"))
        if colliders is not None and not is_caution and obj not in colliders:
            skipped.append(obj.name)
            continue
        mesh = extract_object(obj, depsgraph, scene.unit_settings.scale_length)
        if is_caution:
            if caution is not None:
                raise ValueError("Expected one combined caution mesh")
            caution = mesh
        else:
            objects.append(mesh)
    if not objects:
        raise ValueError("scene has no collision mesh objects")
    if skipped:
        print(f"Skipped {len(skipped)} visual-only meshes outside the {COLLISION_COLLECTION} collection")
    write_map(args.output, objects, caution, markers)


main()
