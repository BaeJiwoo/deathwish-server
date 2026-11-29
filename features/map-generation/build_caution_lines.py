"""Rebuild the visual-only boundary paint in the open PhysicsLab Blender file."""
from collections import defaultdict
from math import cos, radians

import bpy
from mathutils import Vector


NAME = "CautionLines"
INSET_METERS = 0.06
WIDTH_METERS = 0.36
LIFT_METERS = 0.008


def add_ribbons(obj, vertices, quads):
    mesh = obj.data
    matrix = obj.matrix_world
    points = [matrix @ v.co for v in mesh.vertices]
    normal_matrix = matrix.to_3x3().inverted().transposed()
    winding = -1 if matrix.to_3x3().determinant() < 0 else 1
    normals = [(normal_matrix @ face.normal).normalized() for face in mesh.polygons]
    adjacent = defaultdict(list)
    for face in mesh.polygons:
        for key in face.edge_keys:
            adjacent[key].append(face.index)

    # Mark open wall panels and exposed walkable edges, including interior holes.
    # Coplanar joins, gentle ramp transitions and a smooth torus are continuous.
    offsets = defaultdict(list)
    edges = []
    for face in mesh.polygons:
        normal = normals[face.index]
        for i, key in enumerate(face.edge_keys):
            neighbors = adjacent[key]
            if len(neighbors) > 1 and (normal.z < 0.65 or any(
                    normal.dot(normals[j]) > cos(radians(35)) for j in neighbors if j != face.index)):
                continue
            a, b = face.vertices[i], face.vertices[(i + 1) % len(face.vertices)]
            inward = normal.cross(points[b] - points[a]).normalized() * winding
            for index in (a, b):
                offsets[index].append(inward)
            edges.append((a, b, normal, inward) if winding > 0 else (b, a, normal, inward))

    for a, b, normal, inward in edges:
        start = len(vertices)
        for index, distance in ((a, INSET_METERS), (b, INSET_METERS),
                                (b, INSET_METERS + WIDTH_METERS), (a, INSET_METERS + WIDTH_METERS)):
            # Intersect the two inset lines at each corner so the band closes.
            bisector = sum(offsets[index], Vector()).normalized()
            shift = bisector * (distance / max(0.1, bisector.dot(inward)))
            vertices.append(points[index] + shift + normal * LIFT_METERS)
        quads.append(tuple(range(start, start + 4)))


def stripe_material():
    mat = bpy.data.materials.get(NAME) or bpy.data.materials.new(NAME)
    mat.diffuse_color = (1, 0.74, 0.025, 1)
    mat.use_nodes = True
    nodes, link = mat.node_tree.nodes, mat.node_tree.links.new
    nodes.clear()
    geometry = nodes.new("ShaderNodeNewGeometry")
    phase = nodes.new("ShaderNodeVectorMath")
    phase.operation = "DOT_PRODUCT"
    phase.inputs[1].default_value = (1.4, 1.4, 1.4)
    link(geometry.outputs["Position"], phase.inputs[0])
    repeat = nodes.new("ShaderNodeMath")
    repeat.operation = "FRACT"
    link(phase.outputs["Value"], repeat.inputs[0])
    colors = nodes.new("ShaderNodeValToRGB")
    colors.color_ramp.interpolation = "CONSTANT"
    colors.color_ramp.elements[0].color = (0.018, 0.024, 0.03, 1)
    colors.color_ramp.elements[1].position = 0.5
    colors.color_ramp.elements[1].color = mat.diffuse_color
    link(repeat.outputs[0], colors.inputs[0])
    paint = nodes.new("ShaderNodeBsdfPrincipled")
    link(colors.outputs["Color"], paint.inputs["Base Color"])
    link(paint.outputs[0], nodes.new("ShaderNodeOutputMaterial").inputs["Surface"])
    return mat


def rebuild():
    scene = bpy.context.scene
    old = scene.objects.get(NAME)
    if old is not None and not old.get("deathwish_caution"):
        raise ValueError(f"{NAME} is already used by another object")
    vertices, quads = [], []
    # Paint only collision meshes when the scene separates them into a Collision collection.
    collision = next((c for c in scene.collection.children_recursive if c.name == "Collision"), None)
    for obj in sorted(scene.objects, key=lambda item: item.name):
        is_collider = collision is None or obj.name in collision.all_objects
        if obj.type == "MESH" and obj != old and is_collider:
            add_ribbons(obj, vertices, quads)
    if not quads:
        raise ValueError("No exposed map edges found")
    if old is not None:
        old_mesh = old.data
        bpy.data.objects.remove(old, do_unlink=True)
        if old_mesh.users == 0:
            bpy.data.meshes.remove(old_mesh)
    mesh = bpy.data.meshes.new(NAME)
    mesh.from_pydata(vertices, [], quads)
    mesh.update()
    lines = bpy.data.objects.new(NAME, mesh)
    scene.collection.objects.link(lines)
    lines["deathwish_caution"] = True
    mesh.materials.append(stripe_material())
    print(f"{len(quads)} caution strips")


if __name__ == "__main__":
    rebuild()
