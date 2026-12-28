"""The Rhino test for the igMesh v2 plugin. Rhino 8 runs this script with Python 3.

Run it from a terminal, with Rhino 8 open:

    python3 core/tools/gsp_rhino.py

The script loads the plugin from artifacts/plugin/ and solves each component in a hidden
Grasshopper document. It writes the report to artifacts/rhino-test/report.txt.

Build the plugin first: python3 core/tools/gsp.py check
"""

import json
import math
import os
import random
import shutil
import sys
import tempfile

import clr

clr.AddReference("GH_IO")
from GH_IO.Serialization import GH_Archive, GH_LooseChunk

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TOOLS = os.path.join(ROOT, "core", "tools")
if TOOLS not in sys.path:
    sys.path.insert(0, TOOLS)
sys.modules.pop("rhino_harness", None)

import Rhino
import rhino_harness as gsp

OCTAHEDRON_VERTICES = [
    (1, 0, 0),
    (-1, 0, 0),
    (0, 1, 0),
    (0, -1, 0),
    (0, 0, 1),
    (0, 0, -1),
]
OCTAHEDRON_FACES = [
    (4, 0, 2), (4, 2, 1), (4, 1, 3), (4, 3, 0),
    (5, 2, 0), (5, 1, 2), (5, 3, 1), (5, 0, 3),
]  # fmt: skip
OCTAHEDRON_NEIGHBORS = [
    [2, 3, 4, 5],
    [2, 3, 4, 5],
    [0, 1, 4, 5],
    [0, 1, 4, 5],
    [0, 1, 2, 3],
    [0, 1, 2, 3],
]
WARPED_QUAD_VERTICES = [
    (0, 0, 0), (1, 0, 0), (2, 0, 0),
    (0, 1, 0), (1, 1, 0.8), (2, 1, 0),
    (0, 2, 0), (1, 2, 0), (2, 2, 0),
]  # fmt: skip
WARPED_QUAD_FACES = [(0, 1, 4, 3), (1, 2, 5, 4), (3, 4, 7, 6), (4, 5, 8, 7)]


def octahedron():
    return gsp.make_mesh(OCTAHEDRON_VERTICES, OCTAHEDRON_FACES)


def triangle_grid(cells=3, height=None):
    side = cells + 1
    vertices = []
    for y in range(side):
        for x in range(side):
            z = 0.0 if height is None else height(x, y)
            vertices.append((float(x), float(y), float(z)))

    faces = []
    for y in range(cells):
        for x in range(cells):
            a = y * side + x
            b = a + 1
            d = a + side
            c = d + 1
            faces.extend([(a, b, c), (a, c, d)])
    return gsp.make_mesh(vertices, faces)


def welded_cube(cells, angle=0.0):
    vertex_indices = {}
    vertices = []
    faces = []

    def vertex(face, x, y):
        point = (
            (x, y, cells),
            (x, cells - y, 0),
            (cells, x, y),
            (0, x, cells - y),
            (cells - x, cells, y),
            (x, 0, y),
        )[face]
        if point not in vertex_indices:
            vertex_indices[point] = len(vertices)
            vertices.append(tuple(coordinate / float(cells) for coordinate in point))
        return vertex_indices[point]

    for face in range(6):
        for y in range(cells):
            for x in range(cells):
                a = vertex(face, x, y)
                b = vertex(face, x + 1, y)
                c = vertex(face, x + 1, y + 1)
                d = vertex(face, x, y + 1)
                faces.extend([(a, b, c), (a, c, d)])

    if angle != 0.0:
        inverse_length = 1.0 / math.sqrt(14.0)
        axis_x, axis_y, axis_z = (
            inverse_length,
            2.0 * inverse_length,
            3.0 * inverse_length,
        )
        cosine = math.cos(angle)
        sine = math.sin(angle)
        rotated = []
        for x, y, z in vertices:
            dot = axis_x * x + axis_y * y + axis_z * z
            rotated.append((
                x * cosine + (axis_y * z - axis_z * y) * sine + axis_x * dot * (1.0 - cosine),
                y * cosine + (axis_z * x - axis_x * z) * sine + axis_y * dot * (1.0 - cosine),
                z * cosine + (axis_x * y - axis_y * x) * sine + axis_z * dot * (1.0 - cosine),
            ))
        vertices = rotated
    return gsp.make_mesh(vertices, faces)


def large_turn_vertex_count(mesh, radius, solution):
    minimum_dot = 0.01745240643728351
    points = list(mesh.Vertices.ToPoint3dArray())
    first_values = solution.values(2)
    second_values = solution.values(3)
    normals = [[0.0, 0.0, 0.0] for _ in points]
    neighbors = [set() for _ in points]

    for face_index in range(mesh.Faces.Count):
        face = mesh.Faces[face_index]
        a, b, c = face.A, face.B, face.C
        first = tuple(
            getattr(points[b], axis) - getattr(points[a], axis) for axis in "XYZ"
        )
        second = tuple(
            getattr(points[c], axis) - getattr(points[a], axis) for axis in "XYZ"
        )
        cross = (
            first[1] * second[2] - first[2] * second[1],
            first[2] * second[0] - first[0] * second[2],
            first[0] * second[1] - first[1] * second[0],
        )
        area_length = math.sqrt(sum(value * value for value in cross))
        if not math.isfinite(area_length) or area_length == 0.0:
            continue
        for vertex_index in (a, b, c):
            for axis in range(3):
                normals[vertex_index][axis] += cross[axis]
        neighbors[a].update((b, c))
        neighbors[b].update((a, c))
        neighbors[c].update((a, b))

    for normal in normals:
        length = math.sqrt(sum(value * value for value in normal))
        if math.isfinite(length) and length > 0.0:
            for axis in range(3):
                normal[axis] /= length

    effective_radius = max(radius, 2)
    count = 0
    for source in range(len(points)):
        if not math.isfinite(float(first_values[source])) or not math.isfinite(
            float(second_values[source])
        ):
            continue
        queue = [source]
        depths = {source: 0}
        found = False
        for vertex in queue:
            depth = depths[vertex]
            if depth >= effective_radius:
                continue
            for neighbor in neighbors[vertex]:
                if neighbor in depths:
                    continue
                depths[neighbor] = depth + 1
                dot = sum(
                    normals[source][axis] * normals[neighbor][axis]
                    for axis in range(3)
                )
                if math.isfinite(dot) and dot < minimum_dot:
                    found = True
                    break
                queue.append(neighbor)
            if found:
                break
        count += 1 if found else 0
    return count


def large_turn_warning(count):
    noun = "vertex" if count == 1 else "vertices"
    verb = "has" if count == 1 else "have"
    pronoun = "its" if count == 1 else "their"
    return (
        f"principal_curvature: {count} {noun} {verb} a neighbor within the radius whose normal "
        f"is more than 89 degrees from the vertex normal; {pronoun} PD1, PD2, PV1, and PV2 values "
        "are not reliable and can change when the mesh rotates. A smaller radius or a finer mesh "
        "reduces their number."
    )


def quad_grid():
    cells = 4
    vertices = [
        (float(i), float(j), 0.15 * i * j)
        for j in range(cells + 1)
        for i in range(cells + 1)
    ]
    faces = []
    side = cells + 1
    for j in range(cells):
        for i in range(cells):
            a = j * side + i
            b = a + 1
            d = a + side
            c = d + 1
            faces.append((a, b, c, d))
    return gsp.make_mesh(vertices, faces)


def unconverted_quad_warning(one_triangle, no_area):
    """Return the warning of the mesh adapter for the quads that Rhino does not convert."""
    count = one_triangle + no_area
    if count == 1:
        text = (
            "Rhino cannot split 1 quad face of the mesh into triangles: the face has a repeated "
            "vertex, or its opposite corners are at the same place."
        )
    else:
        text = (
            f"Rhino cannot split {count} quad faces of the mesh into triangles: each face has a "
            "repeated vertex, or its opposite corners are at the same place."
        )
    if one_triangle == 1:
        text += " 1 face has three different vertices and is used as one triangle."
    elif one_triangle > 1:
        text += (
            f" {one_triangle} faces have three different vertices, and each is used as one triangle."
        )
    if no_area == 1:
        text += " 1 face has no area, and its triangles have no area."
    elif no_area > 1:
        text += f" {no_area} faces have no area, and their triangles have no area."
    return text


def invalid_mesh_warning(mesh, use="The component samples the faces that have area."):
    """Return the warning of a component for a mesh that Rhino finds invalid, or None.

    `use` is the sentence of the component that says what it does with the mesh.
    """
    valid, log = mesh.IsValidWithLog()
    if valid:
        return None
    reason = ""
    for line in str(log or "").split("\n"):
        reason = " ".join(line.split())
        if reason:
            break
    reason = reason[:200]
    if not reason:
        return "Rhino finds the mesh not valid. " + use
    return f"Rhino finds the mesh not valid ({reason}). {use}"


def unconverted_quad_meshes():
    """Return quad_grid() meshes in which Rhino does not convert one face to triangles.

    Each item is (label, mesh, quads that count as one triangle, quads without area).
    """
    cells = 4
    side = cells + 1
    vertices = [
        (float(i), float(j), 0.15 * i * j)
        for j in range(side)
        for i in range(side)
    ]
    faces = []
    for j in range(cells):
        for i in range(cells):
            a = j * side + i
            faces.append((a, a + 1, a + side + 1, a + side))
    target = 5
    a, b, c, d = faces[target]
    patterns = [
        ('a a c d', (a, a, c, d), 1, 0),
        ('a b b d', (a, b, b, d), 1, 0),
        ('a b c a', (a, b, c, a), 1, 0),
        ('a b a d', (a, b, a, d), 0, 1),
        ('a b c b', (a, b, c, b), 0, 1),
        ('a a a d', (a, a, a, d), 0, 1),
        ('a b b a', (a, b, b, a), 0, 1),
        ('a b a b', (a, b, a, b), 0, 1),
    ]
    meshes = []
    for name, face, one_triangle, no_area in patterns:
        changed = list(faces)
        changed[target] = face
        meshes.append(
            ('quad grid with the face ' + name, gsp.make_mesh(vertices, changed), one_triangle, no_area)
        )
    # Four different indices: a and c are at one place, and b and d are at one other place.
    moved = list(vertices)
    moved[c] = vertices[a]
    moved[d] = vertices[b]
    meshes.append(
        ('quad grid with a face whose opposite corners are at one place', gsp.make_mesh(moved, faces), 0, 1)
    )
    # The four corners of one face are at one place. Rhino converts each of its four
    # neighbours to one triangle, because each of them then has an edge of length 0.
    moved = list(vertices)
    moved[b] = moved[c] = moved[d] = vertices[a]
    meshes.append(
        ('quad grid with a face whose four corners are at one place', gsp.make_mesh(moved, faces), 0, 1)
    )
    return meshes


def canonical_number(value):
    number = float(value)
    return ("float", "nan") if math.isnan(number) else number


def canonical_output_value(value):
    if value is None or isinstance(value, (bool, int, str, bytes)):
        return value
    if isinstance(value, float):
        return canonical_number(value)
    if all(hasattr(value, axis) for axis in "XYZ"):
        return (
            "xyz",
            canonical_number(value.X),
            canonical_number(value.Y),
            canonical_number(value.Z),
        )
    if hasattr(value, "From") and hasattr(value, "To"):
        return ("line", canonical_output_value(value.From), canonical_output_value(value.To))
    type_name = str(value.GetType().FullName) if hasattr(value, "GetType") else ""
    if type_name in ("System.Int32", "System.Int64"):
        return int(value)
    if type_name in ("System.Double", "System.Single"):
        return canonical_number(value)
    if isinstance(value, (list, tuple)):
        return [canonical_output_value(item) for item in value]
    return value


def expect_solution_output_equal(actual, expected, output_index, label, source_faces=None):
    gsp.expect_equal(
        actual.paths(output_index), expected.paths(output_index), label + " branch paths"
    )
    expected_branches = expected.branches(output_index)
    if source_faces is not None:
        expected_branches = [
            [
                source_faces[int(value)] if int(value) >= 0 else int(value)
                for value in branch
            ]
            for branch in expected_branches
        ]
    gsp.expect_equal(
        canonical_output_value(actual.branches(output_index)),
        canonical_output_value(expected_branches),
        label,
    )


def parabolic_cylinder():
    cells = 4
    side = cells + 1
    vertices = []
    for y in range(side):
        for x in range(side):
            u = x - 2
            vertices.append((float(u), float(y - 2), float(u * u)))

    faces = []
    for y in range(cells):
        for x in range(cells):
            a = y * side + x
            b = a + 1
            d = a + side
            c = d + 1
            faces.extend([(a, b, c), (a, c, d)])
    return gsp.make_mesh(vertices, faces)


def sphere_patch(radius):
    phi = (1.0 + math.sqrt(5.0)) / 2.0
    vertices = [
        [-1.0, phi, 0.0], [1.0, phi, 0.0], [-1.0, -phi, 0.0], [1.0, -phi, 0.0],
        [0.0, -1.0, phi], [0.0, 1.0, phi], [0.0, -1.0, -phi], [0.0, 1.0, -phi],
        [phi, 0.0, -1.0], [phi, 0.0, 1.0], [-phi, 0.0, -1.0], [-phi, 0.0, 1.0],
    ]
    faces = [
        (0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11),
        (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8),
        (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9),
        (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1),
    ]

    def project_to_sphere(point):
        length = math.sqrt(sum(value * value for value in point))
        return [radius * value / length for value in point]

    vertices = [project_to_sphere(point) for point in vertices]
    for _ in range(2):
        midpoints = {}
        refined = []

        def midpoint(first, second, midpoints=midpoints):
            key = tuple(sorted((first, second)))
            if key not in midpoints:
                point = [vertices[first][axis] + vertices[second][axis] for axis in range(3)]
                midpoints[key] = len(vertices)
                vertices.append(project_to_sphere(point))
            return midpoints[key]

        for first, second, third in faces:
            first_second = midpoint(first, second)
            second_third = midpoint(second, third)
            third_first = midpoint(third, first)
            refined.extend(
                [
                    (first, first_second, third_first),
                    (first_second, second, second_third),
                    (third_first, second_third, third),
                    (first_second, second_third, third_first),
                ]
            )
        faces = refined

    neighbors = [set() for _ in vertices]
    for face in faces:
        for index, first in enumerate(face):
            second = face[(index + 1) % 3]
            neighbors[first].add(second)
            neighbors[second].add(first)

    distances = [-1] * len(vertices)
    distances[0] = 0
    queue = [0]
    for current in queue:
        if distances[current] == 3:
            continue
        for neighbor in neighbors[current]:
            if distances[neighbor] < 0:
                distances[neighbor] = distances[current] + 1
                queue.append(neighbor)

    patch_vertices = [index for index, value in enumerate(distances) if 0 <= value <= 3]
    remap = {vertex: index for index, vertex in enumerate(patch_vertices)}
    patch_faces = [
        tuple(remap[vertex] for vertex in face)
        for face in faces
        if all(vertex in remap for vertex in face)
    ]
    return gsp.make_mesh([vertices[index] for index in patch_vertices], patch_faces)


def mesh_points(mesh):
    return [mesh.Vertices.Point3dAt(index) for index in range(mesh.Vertices.Count)]


def quad_planarity(vertices, face):
    a, b, c, d = (vertices[index] for index in face)
    diagonal_13 = tuple(c[i] - a[i] for i in range(3))
    diagonal_24 = tuple(d[i] - b[i] for i in range(3))
    cross = (
        diagonal_13[1] * diagonal_24[2] - diagonal_13[2] * diagonal_24[1],
        diagonal_13[2] * diagonal_24[0] - diagonal_13[0] * diagonal_24[2],
        diagonal_13[0] * diagonal_24[1] - diagonal_13[1] * diagonal_24[0],
    )
    norm = lambda vector: math.sqrt(sum(value * value for value in vector))
    denominator = norm(cross) * (norm(diagonal_13) + norm(diagonal_24)) / 2.0
    if abs(denominator) < 1e-8:
        return 0.0
    return sum(cross[i] * (b[i] - a[i]) for i in range(3)) / denominator


def distance(first, second):
    return math.sqrt(
        (first.X - second.X) ** 2
        + (first.Y - second.Y) ** 2
        + (first.Z - second.Z) ** 2
    )


def canonical_direction(vector, what):
    values = [vector.X, vector.Y, vector.Z]
    gsp.expect(all(math.isfinite(value) for value in values), what + " is not finite")
    gsp.expect_close(math.sqrt(sum(value * value for value in values)), 1.0, what + " length", 1e-8)
    root_two = math.sqrt(2.0)
    root_three = math.sqrt(3.0)
    root_six = math.sqrt(6.0)
    first_dot = (values[0] + root_two * values[1] + root_three * values[2]) / root_six
    if abs(first_dot) >= 1e-3:
        gsp.expect(first_dot > 0.0, what + " has a negative first reference dot product")
        return
    second_dot = (root_three * values[0] - values[1] + root_two * values[2]) / root_six
    if abs(second_dot) >= 1e-3:
        gsp.expect(second_dot > 0.0, what + " has a negative second reference dot product")
        return
    axis = next((index for index, value in enumerate(values) if abs(value) >= 0.5), None)
    gsp.expect(axis is not None, what + " has no component of magnitude at least 0.5")
    gsp.expect(values[axis] > 0.0, what + " has a negative canonical component")


def main():
    report = gsp.Report(ROOT)
    try:
        plugin = gsp.Plugin(ROOT, report)
    except Exception as error:  # noqa: BLE001
        failure = error

        def plugin_load():
            raise failure

        report.run("the plugin loads in Rhino", plugin_load)
        report.finish()
        return

    report.run(
        "the native library loads in Rhino", lambda: plugin.check_native_library(report)
    )
    report.run(
        "Grasshopper can make each component", lambda: plugin.check_components(report)
    )
    report.run(
        "a mesh keeps its data in the Rhino adapter",
        lambda: plugin.check_mesh_adapter(report),
    )
    report.run(
        "each input type of the harness keeps its value",
        lambda: plugin.check_input_types(report),
    )

    def check_v1_component_contract():
        with open(os.path.join(ROOT, "tests", "v1_components.json"), encoding="utf-8") as stream:
            expected_components = json.load(stream)["components"]
        by_guid = {}
        for component_type in plugin.component_types():
            instance = gsp.System.Activator.CreateInstance(component_type)
            by_guid.setdefault(str(instance.ComponentGuid).lower(), []).append(
                (component_type, instance)
            )

        problems = []
        legacy_guid = "5819dc11-ccff-41eb-b126-96c34911ddc1"
        for expected in expected_components:
            guid = expected["guid"].lower()
            matches = by_guid.get(guid, [])
            if len(matches) != 1:
                problems.append(f"{guid} has {len(matches)} component classes")
                continue
            component_type, instance = matches[0]
            if component_type.Name != expected["class"]:
                problems.append(
                    f"{guid} has class {component_type.Name}, expected {expected['class']}"
                )
            expected_name = expected["name"]
            if guid == "97a612f9-3fb9-4eb4-a4ed-ec988ac8dab6":
                expected_name = "igMesh Library Info"
            elif guid == "bc1ad1ab-be4f-4b3e-9beb-b15729db8b53":
                expected_name = "Harmonic Parametrization"
            if instance.Name != expected_name:
                problems.append(f"{guid} has component name {instance.Name!r}")
            if instance.NickName != expected["nickname"]:
                problems.append(f"{guid} has component nickname {instance.NickName!r}")
            if instance.Category != "igMesh":
                problems.append(f"{guid} has category {instance.Category!r}")
            if guid == legacy_guid:
                if not bool(instance.Obsolete):
                    problems.append("the old Random Points component is not obsolete")
                if str(instance.Exposure).lower() != "hidden":
                    problems.append("the old Random Points component is not hidden")
            else:
                if instance.SubCategory != expected["subcategory"]:
                    problems.append(f"{guid} has subcategory {instance.SubCategory!r}")
                if str(instance.Exposure).lower() != expected["exposure"].lower():
                    problems.append(f"{guid} has exposure {instance.Exposure}")

            for side in ("inputs", "outputs"):
                actual_parameters = list(
                    instance.Params.Input if side == "inputs" else instance.Params.Output
                )
                expected_parameters = expected[side]
                if len(actual_parameters) != len(expected_parameters):
                    problems.append(
                        f"{guid} has {len(actual_parameters)} {side}, "
                        f"expected {len(expected_parameters)}"
                    )
                    continue
                for index, (actual, wanted) in enumerate(
                    zip(actual_parameters, expected_parameters)
                ):
                    label = f"{guid} {side}[{index}]"
                    if actual.GetType().Name != wanted["type"]:
                        problems.append(f"{label} has type {actual.GetType().Name}")
                    if str(actual.Access).lower() != wanted["access"].lower():
                        problems.append(f"{label} has access {actual.Access}")
                    if bool(actual.Optional) != wanted["optional"]:
                        problems.append(f"{label} has optional={bool(actual.Optional)}")
                    expected_name = wanted["name"]
                    if (guid, side, index) == (
                        "911ef079-7033-43b6-ad57-1d385c5b8406", "outputs", 0
                    ):
                        expected_name = "Adjacency Indices"
                    elif guid in {
                        "a0ee589c-082d-4ca1-bdfe-f5e3a3ddd6c8",
                        "b2743097-03cb-4897-968f-bdcc3e0f95fc",
                    } and side == "outputs" and index == 0:
                        expected_name = "Remapped Scalar"
                    if actual.Name != expected_name:
                        problems.append(f"{label} has name {actual.Name!r}")
                    if actual.NickName != wanted["nickname"]:
                        problems.append(f"{label} has nickname {actual.NickName!r}")
        gsp.expect(not problems, "; ".join(problems))

    def check_v1_example_files():
        # Grasshopper opens a .gh file with Read() on the "Container" chunk of each object.
        # Each igMesh component of the v1 example files must read with this plugin and have
        # the input and output count that the file saved.
        legacy_guid = "5819dc11-ccff-41eb-b126-96c34911ddc1"
        by_guid = {}
        for component_type in plugin.component_types():
            instance = gsp.System.Activator.CreateInstance(component_type)
            by_guid[str(instance.ComponentGuid).lower()] = component_type
        problems = []
        found = 0
        for name in ("IGM_examples.gh", "Curvature.gh"):
            path = os.path.join(ROOT, "scripts", name)
            archive = GH_Archive()
            gsp.expect(archive.ReadFromFile(path), f"cannot read {path}")
            objects = archive.GetRootNode.FindChunk("Definition").FindChunk("DefinitionObjects")
            for index in range(objects.GetInt32("ObjectCount")):
                chunk = objects.FindChunk("Object", index)
                guid = str(chunk.GetGuid("GUID")).lower()
                component_type = by_guid.get(guid)
                if component_type is None:
                    continue
                found += 1
                label = f"{name}: {chunk.GetString('Name')}"
                instance = gsp.System.Activator.CreateInstance(component_type)
                container = chunk.FindChunk("Container")
                if not instance.Read(container):
                    problems.append(label + " did not read")
                    continue
                saved = [str(item.Name) for item in container.Chunks]
                for side, key, parameters in (
                    ("inputs", "param_input", instance.Params.Input),
                    ("outputs", "param_output", instance.Params.Output),
                ):
                    if saved.count(key) != parameters.Count:
                        problems.append(
                            f"{label} saved {saved.count(key)} {side}, "
                            f"but the component has {parameters.Count}"
                        )
                if guid == legacy_guid and instance.Message != "UNIFORM":
                    problems.append(f"{label} has the mode {instance.Message!r}, not UNIFORM")
        # IGM_examples.gh has 22 igMesh objects and Curvature.gh has 2.
        gsp.expect_equal(found, 24, "the igMesh objects in the v1 example files")
        gsp.expect(not problems, "; ".join(problems))

    def check_component_categories_and_icons():
        problems = []
        for component_type in plugin.component_types():
            instance = gsp.System.Activator.CreateInstance(component_type)
            if instance.Category != "igMesh":
                problems.append(f"{component_type.Name} has category {instance.Category!r}")
            icon = instance.Icon_24x24
            if icon is None:
                problems.append(f"{component_type.Name} has no icon")
            elif (int(icon.Width), int(icon.Height)) != (24, 24):
                problems.append(
                    f"{component_type.Name} has a {icon.Width} by {icon.Height} icon"
                )
        gsp.expect(not problems, "; ".join(problems))

    def points_as_tuples(solution):
        return [
            (point.X, point.Y, point.Z)
            for point in solution.values(0)
        ]

    def test_legacy_random_default_mode():
        mesh = triangle_grid(3)
        expected = plugin.solve("RandomPointsComponent", [mesh, 24, 0])
        expected.expect_no_messages()
        component = gsp.System.Activator.CreateInstance(plugin.find_type("IGM_random_points"))
        solved = plugin.solve(component, [mesh, 24])
        solved.expect_no_messages()
        gsp.expect_equal(component.Message, "RANDOM", "the default legacy mode message")
        gsp.expect_equal(points_as_tuples(solved), points_as_tuples(expected), "default random points")
        gsp.expect_equal(solved.values(1), expected.values(1), "default random face indices")

        chunk = GH_LooseChunk("LegacyRandomPoints")
        gsp.expect(component.Write(chunk), "the legacy Random Points component did not write")
        gsp.expect(chunk.ItemExists("mode"), "the legacy mode item was not written")
        gsp.expect_equal(chunk.GetString("mode"), "random", "the default saved mode")

    def test_legacy_uniform_mode_from_chunk():
        mesh = triangle_grid(3)
        expected = plugin.solve("BlueNoisePointsComponent", [mesh, 24, 0])
        expected.expect_no_messages()
        component = gsp.System.Activator.CreateInstance(plugin.find_type("IGM_random_points"))
        chunk = GH_LooseChunk("LegacyRandomPoints")
        chunk.SetString("mode", "uniform")
        gsp.expect(component.Read(chunk), "the legacy Random Points component did not read")
        gsp.expect_equal(component.Message, "UNIFORM", "the saved uniform mode message")
        solved = plugin.solve(component, [mesh, 24])
        solved.expect_no_messages()
        gsp.expect_equal(points_as_tuples(solved), points_as_tuples(expected), "legacy uniform points")
        gsp.expect_equal(solved.values(1), expected.values(1), "legacy uniform face indices")

        saved = GH_LooseChunk("LegacyRandomPoints")
        gsp.expect(component.Write(saved), "the legacy uniform mode was not written")
        gsp.expect_equal(saved.GetString("mode"), "uniform", "the saved uniform mode")

    def test_legacy_random_reads_chunk_without_mode():
        mesh = triangle_grid(3)
        expected = plugin.solve("RandomPointsComponent", [mesh, 24, 0])
        expected.expect_no_messages()
        component_type = plugin.find_type("IGM_random_points")
        writer = gsp.System.Activator.CreateInstance(component_type)
        chunk = GH_LooseChunk("LegacyRandomPoints")
        gsp.expect(writer.Write(chunk), "the legacy Random Points component did not write")
        gsp.expect(chunk.RemoveItem("mode"), "the mode item was not removed")
        gsp.expect(not chunk.ItemExists("mode"), "the chunk still has a mode item")
        component = gsp.System.Activator.CreateInstance(component_type)
        gsp.expect(component.Read(chunk), "the legacy Random Points component did not read a chunk without mode")
        solved = plugin.solve(component, [mesh, 24])
        solved.expect_no_messages()
        gsp.expect_equal(component.Message, "RANDOM", "the missing mode fallback")
        gsp.expect_equal(points_as_tuples(solved), points_as_tuples(expected), "missing mode random points")
        gsp.expect_equal(solved.values(1), expected.values(1), "missing mode random face indices")

    def heat_geodesic_matches_flat_grid_distances():
        cells = 5
        mesh = triangle_grid(cells)
        solved = plugin.solve("IGM_heat_geodesic_dist", [mesh, [0], False])
        solved.expect_no_messages()
        distances = solved.values(0)
        gsp.expect_equal(len(distances), (cells + 1) ** 2, "the distance count")
        gsp.expect_close(distances[0], 0.0, "the source distance")
        for index, actual in enumerate(distances):
            x = index % (cells + 1)
            y = index // (cells + 1)
            exact = math.sqrt(x * x + y * y)
            gsp.expect(abs(actual - exact) <= 0.8, f"distance {index} is {actual!r}, expected near {exact!r}")

    def quad_planarity_matches_the_diagonal_formula():
        vertices = [
            (0, 0, 0),
            (1, 0, 0),
            (1, 1, 1),
            (0, 1, 0),
        ]
        mesh = gsp.make_mesh(vertices, [(0, 1, 2, 3)])
        solved = plugin.solve("IGM_quad_planarity", [mesh])
        solved.expect_no_messages()
        expected = quad_planarity(vertices, (0, 1, 2, 3))
        gsp.expect_close(solved.value(0), expected, "quad planarity", 1e-12)
        gsp.expect(abs(expected) > 0.1, "the test quad is not warped")

    def planarize_quads_reduces_error_and_keeps_centroid():
        mesh = gsp.make_mesh(WARPED_QUAD_VERTICES, WARPED_QUAD_FACES)
        solved = plugin.solve("IGM_quad_planarize", [mesh, 100, 0.005])
        solved.expect_no_messages()
        result = solved.value(0)
        before = WARPED_QUAD_VERTICES
        after = [(point.X, point.Y, point.Z) for point in mesh_points(result)]
        gsp.expect_equal(len(after), len(before), "the planarized vertex count")

        decreased = False
        for face_index, face in enumerate(WARPED_QUAD_FACES):
            old_value = abs(quad_planarity(before, face))
            new_value = abs(quad_planarity(after, face))
            gsp.expect(new_value <= old_value + 1e-9, f"quad {face_index} planarity grew")
            if old_value > 0.005:
                gsp.expect(new_value < old_value - 1e-5, f"quad {face_index} did not improve")
                decreased = True
        gsp.expect(decreased, "no warped quad became more planar")
        for axis in range(3):
            old_centroid = sum(vertex[axis] for vertex in before) / len(before)
            new_centroid = sum(vertex[axis] for vertex in after) / len(after)
            gsp.expect_close(new_centroid, old_centroid, f"vertex centroid axis {axis}", 1e-9)

    def principal_curvature_matches_sphere_and_direction_invariants():
        radius = 2.0
        sphere = sphere_patch(radius)
        sphere_result = plugin.solve("IGM_principal_curvature", [sphere, 2])
        sphere_result.expect_no_messages()
        sphere_first = sphere_result.values(2)
        sphere_second = sphere_result.values(3)
        gsp.expect_equal(len(sphere_result.values(0)), len(mesh_points(sphere)), "sphere PD1 count")
        gsp.expect(math.isfinite(sphere_first[0]), "sphere PV1 is not finite")
        gsp.expect(math.isfinite(sphere_second[0]), "sphere PV2 is not finite")
        gsp.expect(abs(abs(sphere_first[0]) - 1.0 / radius) <= 0.1, "sphere PV1 differs from reciprocal radius")
        gsp.expect(abs(abs(sphere_second[0]) - 1.0 / radius) <= 0.1, "sphere PV2 differs from reciprocal radius")

        parabolic = parabolic_cylinder()
        solved = plugin.solve("IGM_principal_curvature", [parabolic, 5])
        gsp.expect_equal(solved.errors, [], "parabolic curvature errors")
        count = large_turn_vertex_count(parabolic, 5, solved)
        gsp.expect_equal(
            solved.warnings,
            [large_turn_warning(count)],
            "parabolic curvature warning",
        )
        first_directions = solved.values(0)
        second_directions = solved.values(1)
        first_values = solved.values(2)
        second_values = solved.values(3)
        gsp.expect_equal(len(first_directions), 25, "the PD1 count")
        gsp.expect_equal(len(second_directions), 25, "the PD2 count")
        center = 12
        gsp.expect(math.isfinite(first_values[center]), "the first center curvature is not finite")
        gsp.expect(math.isfinite(second_values[center]), "the second center curvature is not finite")
        gsp.expect(first_values[center] != second_values[center], "the center curvatures are equal")
        for index, (first, second) in enumerate(zip(first_directions, second_directions)):
            canonical_direction(first, f"PD1 at vertex {index}")
            canonical_direction(second, f"PD2 at vertex {index}")
            dot = first.X * second.X + first.Y * second.Y + first.Z * second.Z
            gsp.expect(abs(dot) <= 1e-8, f"the directions at vertex {index} are not perpendicular")

    def equal_diagonal_results_do_not_depend_on_mesh_position():
        geometry = Rhino.Geometry
        sphere = geometry.Mesh.CreateFromSphere(
            geometry.Sphere(geometry.Point3d.Origin, 1.0), 32, 16
        )
        translated = sphere.DuplicateMesh()
        translated.Transform(geometry.Transform.Translation(10.0, 0.0, 0.0))
        rotated = sphere.DuplicateMesh()
        rotated.Transform(
            geometry.Transform.Rotation(
                math.radians(30.0), geometry.Vector3d.ZAxis, geometry.Point3d.Origin
            )
        )
        meshes = [("origin", sphere), ("translated", translated), ("rotated", rotated)]
        principal = {}
        gaussian = {}
        heat = {}
        vertex_normals = {}
        for label, mesh in meshes:
            principal[label] = plugin.solve("IGM_principal_curvature", [mesh, 2])
            gaussian[label] = plugin.solve("IGM_gaussian_curvature", [mesh])
            heat[label] = plugin.solve("IGM_heat_geodesic_dist", [mesh, [0], False])
            vertex_normals[label] = plugin.solve("IGM_normals_vert", [mesh])
            for result in (
                principal[label], gaussian[label], heat[label], vertex_normals[label]
            ):
                result.expect_no_messages()

        def compare_values(actual, expected, tolerance, label):
            gsp.expect_equal(len(actual), len(expected), label + " count")
            for index, (value, reference) in enumerate(zip(actual, expected)):
                difference = abs(float(value) - float(reference))
                gsp.expect(
                    difference <= tolerance,
                    f"{label} at vertex {index} changed by {difference}",
                )

        for label in ("translated", "rotated"):
            compare_values(
                principal[label].values(2), principal["origin"].values(2), 1e-7,
                label + " Principal Curvature PV1",
            )
            compare_values(
                principal[label].values(3), principal["origin"].values(3), 1e-7,
                label + " Principal Curvature PV2",
            )
            compare_values(
                gaussian[label].values(0), gaussian["origin"].values(0), 1e-7,
                label + " Gaussian Curvature",
            )
            compare_values(
                heat[label].values(0), heat["origin"].values(0), 1e-6,
                label + " HeatGeo Distance from vertex 0",
            )

        translated_normals = vertex_normals["translated"].values(0)
        origin_normals = vertex_normals["origin"].values(0)
        gsp.expect_equal(len(translated_normals), len(origin_normals), "Vertex Normal count")
        for index, (actual, expected) in enumerate(zip(translated_normals, origin_normals)):
            for axis in "XYZ":
                gsp.expect_close(
                    getattr(actual, axis), getattr(expected, axis),
                    f"translated Vertex Normal {index}.{axis}", 1e-9,
                )

    def principal_curvature_warns_for_large_normal_turns():
        counts = {}
        for radius in (2, 5):
            counts[radius] = []
            for label, angle in (("axis-aligned", 0.0), ("rotated", 0.7)):
                mesh = welded_cube(6, angle)
                gsp.expect_equal(mesh.Vertices.Count, 218, label + " cube vertex count")
                solved = plugin.solve("IGM_principal_curvature", [mesh, radius])
                gsp.expect_equal(solved.errors, [], label + " cube curvature errors")
                count = large_turn_vertex_count(mesh, radius, solved)
                gsp.expect_equal(
                    solved.warnings,
                    [large_turn_warning(count)],
                    f"{label} cube radius {radius} warning",
                )
                counts[radius].append(count)
            gsp.expect_equal(
                counts[radius][0], counts[radius][1],
                f"the radius {radius} warning count after rotation",
            )

        sphere_result = plugin.solve("IGM_principal_curvature", [sphere_patch(2.0), 2])
        gsp.expect_equal(sphere_result.errors, [], "sphere patch curvature errors")
        gsp.expect_equal(sphere_result.warnings, [], "sphere patch curvature warnings")

    def random_points_lie_on_the_grid_and_repeat_for_a_seed():
        mesh = triangle_grid(3)
        solved = plugin.solve("RandomPointsComponent", [mesh, 40, 42])
        solved.expect_no_messages()
        points, face_indices = solved.values(0), solved.values(1)
        gsp.expect_equal(len(points), 40, "the random point count")
        gsp.expect_equal(len(face_indices), 40, "the random face index count")
        for index, sample in enumerate(points):
            coordinates = (sample.X, sample.Y, sample.Z)
            gsp.expect_close(coordinates[2], 0.0, f"random point {index} height", 1e-10)
            gsp.expect(-1e-10 <= coordinates[0] <= 3 + 1e-10, f"random point {index} x is out of range")
            gsp.expect(-1e-10 <= coordinates[1] <= 3 + 1e-10, f"random point {index} y is out of range")
        gsp.expect(all(0 <= face < 18 for face in face_indices), "a random face index is out of range")

        repeated = plugin.solve("RandomPointsComponent", [mesh, 40, 42])
        repeated.expect_no_messages()
        gsp.expect_equal(
            [(p.X, p.Y, p.Z) for p in repeated.values(0)],
            [(p.X, p.Y, p.Z) for p in points],
            "random points from the same seed",
        )
        gsp.expect_equal(repeated.values(1), face_indices, "face indices from the same seed")

    def blue_noise_points_keep_the_minimum_distance():
        solved = plugin.solve("BlueNoisePointsComponent", [triangle_grid(3), 32, 42])
        solved.expect_no_messages()
        points, face_indices = solved.values(0), solved.values(1)
        gsp.expect(len(points) > 0, "blue noise returned no points")
        gsp.expect_equal(len(points), len(face_indices), "the blue noise face index count")
        gsp.expect(all(0 <= face < 18 for face in face_indices), "a blue noise face index is out of range")
        for index, sample in enumerate(points):
            gsp.expect_close(sample.Z, 0.0, f"blue noise point {index} height", 1e-10)
            gsp.expect(-1e-10 <= sample.X <= 3 + 1e-10, f"blue noise point {index} x is out of range")
            gsp.expect(-1e-10 <= sample.Y <= 3 + 1e-10, f"blue noise point {index} y is out of range")

        minimum_distance = math.sqrt(9.0 / (32 * 0.6162910373 * math.pi))
        for first in range(len(points)):
            for second in range(first + 1, len(points)):
                gsp.expect(
                    distance(points[first], points[second]) >= minimum_distance - 1e-10,
                    f"blue noise points {first} and {second} are too close",
                )

    def vertex_adjacency_matches_the_octahedron():
        solved = plugin.solve("IGM_vert_vert_adjacency", [octahedron()])
        solved.expect_no_messages()
        gsp.expect_equal(solved.branches(0), OCTAHEDRON_NEIGHBORS, "vertex neighbors")
        expected_points = [
            [OCTAHEDRON_VERTICES[neighbor] for neighbor in neighbors]
            for neighbors in OCTAHEDRON_NEIGHBORS
        ]
        actual_points = [
            [(point.X, point.Y, point.Z) for point in branch]
            for branch in solved.branches(1)
        ]
        gsp.expect_equal(actual_points, expected_points, "neighbor points")

    def a_native_error_shows_on_the_random_points_component():
        solved = plugin.solve("RandomPointsComponent", [triangle_grid(), 2147483647, 42])
        gsp.expect_equal(len(solved.errors), 1, "the component error count")
        gsp.expect("count" in solved.errors[0], "the component error is " + solved.errors[0])
        gsp.expect_equal(solved.values(0), [], "the point output after a native error")

    def an_unreferenced_vertex_shows_a_curvature_warning():
        mesh = triangle_grid(3)
        vertices = mesh_points(mesh)
        faces = []
        for face in mesh.Faces:
            if face.IsTriangle:
                faces.append((face.A, face.B, face.C))
            else:
                faces.extend([(face.A, face.B, face.C), (face.A, face.C, face.D)])
        vertices.append(Rhino.Geometry.Point3d(10.0, 10.0, 10.0))
        unreferenced = gsp.make_mesh(
            [(point.X, point.Y, point.Z) for point in vertices], faces
        )
        solved = plugin.solve("IGM_principal_curvature", [unreferenced, 5])
        gsp.expect_equal(
            solved.warnings,
            ["principal_curvature: 1 vertex has no incident face; its PD1, PD2, PV1, and PV2 values are undefined."],
            "the warning for the unreferenced vertex",
        )
        gsp.expect(math.isnan(solved.values(2)[-1]), "the unreferenced PV1 is not NaN")
        gsp.expect(math.isnan(solved.values(3)[-1]), "the unreferenced PV2 is not NaN")

    def planarization_keeps_a_double_precision_quad():
        vertices = [
            (0.1, 0.2, 0.3),
            (1.1, 0.2, 0.3),
            (1.1, 1.2, 0.3),
            (0.1, 1.2, 0.3),
        ]
        mesh = gsp.make_mesh(vertices, [(0, 1, 2, 3)])
        solved = plugin.solve("IGM_quad_planarize", [mesh, 100, 0.005])
        solved.expect_no_messages()
        result = solved.value(0)
        actual = mesh_points(result)
        gsp.expect_equal(len(actual), 4, "the output quad vertex count")
        for index, expected in enumerate(vertices):
            gsp.expect_point(actual[index], expected, f"double precision vertex {index}", 1e-12)
        gsp.expect_equal(result.Faces.Count, 1, "the output quad face count")
        gsp.expect(result.Faces[0].IsQuad, "the output face is not a quad")

    report.run("v1 component IDs and parameter contracts", check_v1_component_contract)
    report.run("component categories and 24 by 24 icons", check_component_categories_and_icons)
    report.run("v1 example files: each igMesh component reads its saved data", check_v1_example_files)
    report.run("legacy Random Points default mode", test_legacy_random_default_mode)
    report.run("legacy Random Points uniform mode from a chunk", test_legacy_uniform_mode_from_chunk)
    report.run("legacy Random Points reads a chunk without mode", test_legacy_random_reads_chunk_without_mode)
    report.run(
        "Heat Geodesic: flat grid distances", heat_geodesic_matches_flat_grid_distances
    )
    report.run(
        "Quad Planarity: the normalized diagonal formula",
        quad_planarity_matches_the_diagonal_formula,
    )
    report.run(
        "Planarize Quads: reduced error and a stable centroid",
        planarize_quads_reduces_error_and_keeps_centroid,
    )
    report.run(
        "Principal Curvature: sphere curvature and fixed direction signs",
        principal_curvature_matches_sphere_and_direction_invariants,
    )
    report.run(
        "Equal diagonals: results do not depend on the position of the mesh",
        equal_diagonal_results_do_not_depend_on_mesh_position,
    )
    report.run(
        "Principal Curvature: warning for a neighbourhood that turns by more than 89 degrees",
        principal_curvature_warns_for_large_normal_turns,
    )
    report.run(
        "Random Points: grid surface points and seed repeatability",
        random_points_lie_on_the_grid_and_repeat_for_a_seed,
    )
    report.run(
        "Blue Noise Points: minimum separation", blue_noise_points_keep_the_minimum_distance
    )
    report.run("Vertex Adjacency: a regular octahedron", vertex_adjacency_matches_the_octahedron)
    report.run(
        "Random Points: a native input error shows on the component",
        a_native_error_shows_on_the_random_points_component,
    )
    report.run(
        "Principal Curvature: warning for an unreferenced vertex",
        an_unreferenced_vertex_shows_a_curvature_warning,
    )
    report.run(
        "Planarize Quads: double-precision vertices and a quad",
        planarization_keeps_a_double_precision_quad,
    )

    def tetrahedron():
        v = [(0, 0, 0), (1, 0, 0), (0, 1, 0), (0, 0, 1)]
        f = [(1, 2, 3), (0, 3, 2), (0, 1, 3), (0, 2, 1)]
        return gsp.make_mesh(v, f), v, f

    def square(unused=False):
        v = [(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)]
        if unused:
            v.append((2, 2, 0))
        return gsp.make_mesh(v, [(0, 1, 2), (0, 2, 3)])

    def pyramid():
        v = [(-1, -1, 0), (1, -1, 0), (1, 1, 0), (-1, 1, 0), (0, 0, 1)]
        f = [(0, 3, 2, 1), (0, 1, 4), (1, 2, 4), (2, 3, 4), (3, 0, 4)]
        return gsp.make_mesh(v, f)

    def expect_points(actual, expected, what, tolerance=1e-12):
        gsp.expect_equal(len(actual), len(expected), what + ' count')
        for index, point in enumerate(expected):
            gsp.expect_point(actual[index], point, f'{what} {index}', tolerance)

    def test_mesh_info():
        mesh, vertices, faces = tetrahedron()
        solved = plugin.solve('IGM_mesh_info', [mesh])
        solved.expect_no_messages()
        expect_points(solved.values(0), vertices, 'mesh vertex')
        gsp.expect_equal(solved.branches(1), [list(face) for face in faces], 'mesh faces')
        gsp.expect_point(solved.value(2), (0.25, 0.25, 0.25), 'volume centroid')
        gsp.expect_close(solved.value(3), 1.0 / 6.0, 'tetrahedron volume', 1e-12)

    def test_library_info():
        solved = plugin.solve('igmInfoExporter', [])
        solved.expect_no_messages()
        text = solved.value(0)
        with open(os.path.join(ROOT, 'core', 'VERSION'), encoding='utf-8') as stream:
            core_version = stream.read().strip()
        info = gsp.System.Activator.CreateInstance(plugin.find_type('igmInfo'))
        gsp.expect(core_version in text, 'library info omits core/VERSION')
        gsp.expect(str(info.Version) in text, 'library info omits the plugin version')

    def test_mesh_round_trip():
        vertices = [(0.1, 0.2, 0.3), (1.1, 0.2, 0.3), (0.1, 1.2, 0.3)]
        folder = tempfile.mkdtemp(prefix='igmesh-v2-rhino-')
        path = os.path.join(folder, 'triangle.obj')
        try:
            mesh = gsp.make_mesh(vertices, [(0, 1, 2)])
            saved = plugin.solve('IGM_write_triangle_mesh', [mesh, path, True])
            saved.expect_no_messages()
            gsp.expect_equal(saved.value(0), 'Success.', 'save result')
            gsp.expect(os.path.isfile(path), 'Save TriMesh did not write the file')

            loaded = plugin.solve('IGM_read_triangle_mesh', [path])
            loaded.expect_no_messages()
            result = loaded.value(0)
            expect_points(mesh_points(result), vertices, 'loaded vertex', 1e-12)
            gsp.expect_equal(result.Faces.Count, 1, 'loaded face count')
            face = result.Faces[0]
            gsp.expect(face.IsTriangle, 'loaded face is not a triangle')
            gsp.expect_equal((face.A, face.B, face.C), (0, 1, 2), 'loaded face indices')
        finally:
            shutil.rmtree(folder, ignore_errors=True)

    def test_barycenters():
        solved = plugin.solve('IGM_barycenter', [pyramid()])
        solved.expect_no_messages()
        expected = [(0, 0, 0), (0, -2/3, 1/3), (2/3, 0, 1/3), (0, 2/3, 1/3), (-2/3, 0, 1/3)]
        expect_points(solved.values(0), expected, 'face barycenter')

    def test_vertex_normals():
        solved = plugin.solve('IGM_normals_vert', [square()])
        solved.expect_no_messages()
        expect_points(solved.values(0), [(0, 0, 1)] * 4, 'vertex normal')

    def test_face_normals():
        solved = plugin.solve('IGM_normals_face', [square()])
        solved.expect_no_messages()
        expect_points(solved.values(0), [(0, 0, 1)] * 2, 'face normal')

    def test_corner_normals():
        solved = plugin.solve('IGM_normals_corner', [square(), 10.0])
        solved.expect_no_messages()
        branches = solved.branches(0)
        gsp.expect_equal(len(branches), 2, 'corner normal branches')
        for face, branch in enumerate(branches):
            expect_points(branch, [(0, 0, 1)] * 3, f'corner normals on face {face}')

    def test_edge_normals():
        solved = plugin.solve('IGL_normals_edge', [square(), 1])
        solved.expect_no_messages()
        edges = [tuple(branch) for branch in solved.branches(1)]
        expected_edges = {(0, 1), (0, 2), (0, 3), (1, 2), (2, 3)}
        gsp.expect_equal(set(edges), expected_edges, 'square edges')
        gsp.expect(all(a < b for a, b in edges), 'an edge does not start at its smaller vertex index')
        expect_points(solved.values(0), [(0, 0, 1)] * 5, 'edge normal')
        edge_ids = {edge: index for index, edge in enumerate(edges)}
        triangles = [(0, 1, 2), (0, 2, 3)]
        # The v1 order: the edge opposite corner c of face f is item c * face count + f.
        expected_map = [edge_ids[tuple(sorted((tri[(c+1)%3], tri[(c+2)%3])))] for c in range(3) for tri in triangles]
        gsp.expect_equal(solved.values(2), expected_map, 'opposite-corner edge map')

    def test_vertex_triangle_adjacency():
        solved = plugin.solve('IGM_vert_tri_adjacency', [square(unused=True)])
        solved.expect_no_messages()
        gsp.expect_equal(solved.branches(0), [[0, 1], [0], [0, 1], [1], []], 'incident faces')
        gsp.expect_equal(solved.branches(1), [[0, 0], [1], [2, 1], [2], []], 'incident local corners')

    def test_triangle_adjacency():
        solved = plugin.solve('IGM_tri_tri_adjacency', [square()])
        solved.expect_no_messages()
        gsp.expect_equal(solved.branches(0), [[-1, -1, 1], [0, -1, -1]], 'triangle adjacency')
        gsp.expect_equal(solved.branches(1), [[-1, -1, 0], [2, -1, -1]], 'adjacent edge indices')

    def test_boundary_loops():
        solved = plugin.solve('IGM_BoundLoop', [square()])
        solved.expect_no_messages()
        gsp.expect_equal(solved.branches(0), [[0, 1, 2, 3]], 'boundary indices')
        expect_points(solved.branches(1)[0], [(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)], 'boundary point')

    def test_boundary_edges():
        solved = plugin.solve('IGM_BoundEdge', [square()])
        solved.expect_no_messages()
        expected = {(0, 1), (1, 2), (2, 3), (0, 3)}
        gsp.expect_equal({tuple(sorted(branch)) for branch in solved.branches(1)}, expected, 'boundary vertex pairs')
        gsp.expect_equal(sorted(solved.values(2)), [0, 0, 1, 1], 'boundary incident faces')
        coords = [(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)]
        by_point = {point: index for index, point in enumerate(coords)}
        lines = solved.values(0)
        actual = set()
        for line in lines:
            first = (line.From.X, line.From.Y, line.From.Z)
            second = (line.To.X, line.To.Y, line.To.Z)
            actual.add(tuple(sorted((by_point[first], by_point[second]))))
        gsp.expect_equal(actual, expected, 'boundary line geometry')

    def test_mesh_colours_face():
        colours = [gsp.Color.FromArgb(255, 200, 30, 30), gsp.Color.FromArgb(255, 30, 30, 200)]
        solved = plugin.solve('IGM_mapColorFace', [square(), colours])
        solved.expect_no_messages()
        gsp.expect_equal(len(solved.outputs), 0, 'render-only outputs')
        # One colour for two faces is an error.
        mismatch = plugin.solve('IGM_mapColorFace', [square(), colours[:1]])
        gsp.expect_equal(len(mismatch.errors), 1, 'error count for one colour and two faces')

    def test_vertex_to_face():
        solved = plugin.solve('IGM_remap_VtoF', [pyramid(), [0.0, 1.0, 2.0, 3.0, 4.0]])
        solved.expect_no_messages()
        expected = [1.5, 5/3, 7/3, 3.0, 7/3]
        actual = solved.values(0)
        gsp.expect_equal(len(actual), 5, 'remapped face value count')
        for index, value in enumerate(expected):
            gsp.expect_close(actual[index], value, f'face scalar {index}', 1e-12)

    def test_face_to_vertex():
        solved = plugin.solve(
            'IGM_remap_FtoV', [pyramid(), [10.0, 20.0, 30.0, 40.0, 50.0]]
        )
        solved.expect_no_messages()
        expected = [80.0 / 3.0, 20.0, 80.0 / 3.0, 100.0 / 3.0, 35.0]
        actual = solved.values(0)
        gsp.expect_equal(len(actual), len(expected), 'vertex scalar count')
        for index, value in enumerate(expected):
            gsp.expect_close(actual[index], value, f'vertex scalar {index}', 1e-12)

    def test_gaussian_curvature():
        solved = plugin.solve('IGM_gaussian_curvature', [octahedron()])
        solved.expect_no_messages()
        values = solved.values(0)
        gsp.expect_equal(len(values), 6, 'curvature count')
        for index, value in enumerate(values):
            gsp.expect_close(value, 2 * math.pi / 3, f'octahedron curvature {index}', 1e-10)

    def test_winding_number():
        p = [Rhino.Geometry.Point3d(0, 0, 0), Rhino.Geometry.Point3d(1.5, 0, 0)]
        solved = plugin.solve('IGM_winding_number', [octahedron(), p])
        solved.expect_no_messages()
        gsp.expect_equal(len(solved.values(0)), 2, 'winding number count')
        gsp.expect_close(solved.values(0)[0], 1.0, 'inside winding number', 0.02)
        gsp.expect_close(solved.values(0)[1], 0.0, 'outside winding number', 0.02)

    def scalar_constraints():
        mesh = triangle_grid(2)
        indices = [0, 1, 2, 3, 5, 6, 7, 8]
        values = [(i % 3 + i // 3) / 4.0 for i in indices]
        return mesh, indices, values

    def test_signed_distance():
        p = [Rhino.Geometry.Point3d(0, 0, 0), Rhino.Geometry.Point3d(1.5, 0, 0)]
        solved = plugin.solve('IGM_signed_distance', [octahedron(), p])
        solved.expect_no_messages()
        gsp.expect_close(solved.values(0)[0], -1/math.sqrt(3), 'inside distance', 1e-10)
        gsp.expect_close(solved.values(0)[1], 0.5, 'outside distance', 1e-10)
        gsp.expect(all(0 <= face < 8 for face in solved.values(1)), 'closest face index out of range')
        closest = solved.values(2)
        gsp.expect_point(closest[1], (1, 0, 0), 'outside closest point', 1e-10)
        gsp.expect(all(abs(abs(getattr(closest[0], axis)) - 1/3) < 1e-10 for axis in 'XYZ'), 'inside closest point is not on an octahedron face')

    def test_signed_distance_winding_sign_for_welded_and_unwelded_sphere():
        geometry = Rhino.Geometry
        welded = geometry.Mesh.CreateFromSphere(
            geometry.Sphere(geometry.Point3d.Origin, 2.0), 40, 20
        )
        unwelded = welded.DuplicateMesh()
        unwelded.Unweld(0.0, True)

        points = [
            geometry.Point3d(0.0, 0.0, 0.0),
            geometry.Point3d(1.9, 0.0, 0.0),
            geometry.Point3d(2.5, 0.0, 0.0),
            geometry.Point3d(0.0, 0.0, 30.0),
        ]
        generator = random.Random(1729)
        while len(points) < 44:
            point = geometry.Point3d(
                generator.uniform(-3.0, 3.0),
                generator.uniform(-3.0, 3.0),
                generator.uniform(-3.0, 3.0),
            )
            radius = math.sqrt(point.X * point.X + point.Y * point.Y + point.Z * point.Z)
            if 1.95 <= radius <= 2.0:
                continue
            points.append(point)

        unsigned = {}
        for label, mesh in (('welded', welded), ('unwelded', unwelded)):
            solved = plugin.solve('IGM_signed_distance', [mesh, points, 3])
            solved.expect_no_messages()
            unsigned[label] = solved.values(0)

        for sign_type in (1, 2):
            results = {}
            for label, mesh in (('welded', welded), ('unwelded', unwelded)):
                solved = plugin.solve('IGM_signed_distance', [mesh, points, sign_type])
                solved.expect_no_messages()
                results[label] = solved.values(0)

            for index, point in enumerate(points):
                radius = math.sqrt(point.X * point.X + point.Y * point.Y + point.Z * point.Z)
                if radius < 1.95:
                    expected_sign = -1.0
                else:
                    gsp.expect(radius > 2.0, f'query {index} is in the excluded radius band')
                    expected_sign = 1.0

                welded_distance = results['welded'][index]
                unwelded_distance = results['unwelded'][index]
                gsp.expect(
                    welded_distance * expected_sign > 0.0,
                    f'sign type {sign_type} gave the wrong sign at query {index}',
                )
                gsp.expect(
                    abs(welded_distance - unwelded_distance) <= 1e-12,
                    f'sign type {sign_type} changed after unwelding at query {index}',
                )
                gsp.expect(
                    abs(abs(welded_distance) - unsigned['welded'][index]) <= 1e-12,
                    f'sign type {sign_type} changed the distance magnitude at query {index}',
                )
                gsp.expect(
                    abs(abs(unwelded_distance) - unsigned['unwelded'][index]) <= 1e-12,
                    f'sign type {sign_type} changed the unwelded distance magnitude at query {index}',
                )

    def test_harmonic_parametrization():
        solved = plugin.solve('IGM_paramHarmonic', [triangle_grid(2), 1])
        solved.expect_no_messages()
        uv = solved.values(0)
        gsp.expect_equal(len(uv), 9, 'UV count')
        gsp.expect_point(uv[4], (0, 0, 0), 'center UV', 1e-10)
        for index in [0, 1, 2, 3, 5, 6, 7, 8]:
            gsp.expect_close(math.hypot(uv[index].X, uv[index].Y), 1.0, f'boundary UV radius {index}', 1e-10)
            gsp.expect_close(uv[index].Z, 0.0, f'boundary UV height {index}', 1e-10)

    def test_closest_point_normal():
        mesh = square()
        mesh.Normals.ComputeNormals()
        query = Rhino.Geometry.Point3d(0.25, 0.25, 1.0)
        solved = plugin.solve('IGM_meshClosestPtNorm', [mesh, query])
        solved.expect_no_messages()
        gsp.expect_point(solved.value(0), (0.25, 0.25, 0), 'closest point', 1e-12)
        gsp.expect_point(solved.value(1), (0, 0, 1), 'closest normal', 1e-12)

    def test_constrained_scalar():
        solved = plugin.solve('IGM_constrained_scalar', list(scalar_constraints()))
        solved.expect_no_messages()
        actual = solved.values(0)
        gsp.expect_equal(len(actual), 9, 'constrained scalar count')
        for i, value in enumerate(actual):
            gsp.expect_close(value, (i % 3 + i // 3) / 4.0, f'constrained scalar {i}', 1e-10)

    def test_isoline():
        mesh = triangle_grid(2)
        scalar = [float(i % 3) for i in range(9)]
        solved = plugin.solve('IGM_isoline_scalar', [mesh, scalar, [0.25, 0.75]])
        solved.expect_no_messages()
        gsp.expect_equal(solved.remarks, [], 'isoline remarks')
        gsp.expect_equal(solved.paths(0), [(0, 0), (1, 0)], 'isoline branch paths')
        gsp.expect_equal(len(solved.branches(0)), 2, 'isoline branch count')
        for index, (points, level) in enumerate(zip(solved.branches(0), (0.5, 1.5))):
            gsp.expect(len(points) >= 2, f'isoline {index} has fewer than two points')
            gsp.expect_close(min(p.X for p in points), level, f'isoline {index} x minimum', 1e-12)
            gsp.expect_close(max(p.X for p in points), level, f'isoline {index} x maximum', 1e-12)
            gsp.expect_close(min(p.Y for p in points), 0.0, f'isoline {index} y minimum', 1e-12)
            gsp.expect_close(max(p.Y for p in points), 2.0, f'isoline {index} y maximum', 1e-12)

    def test_plane_display():
        solved = plugin.solve('IGM_planeDisplay', [Rhino.Geometry.Plane.WorldXY, 2.0])
        solved.expect_no_messages()
        gsp.expect_equal(len(solved.outputs), 0, 'plane display data outputs')

    def test_quad_split_remark():
        mesh = gsp.make_mesh([(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)], [(0, 1, 2, 3)])
        solved = plugin.solve('IGM_tri_tri_adjacency', [mesh])
        remarks = solved.remarks
        solved.expect_no_messages()
        gsp.expect_equal(len(solved.branches(0)), 2, 'split triangle adjacency rows')
        gsp.expect_equal(len(solved.branches(1)), 2, 'split triangle edge rows')
        gsp.expect_equal(len(remarks), 1, 'quad remark count')
        text = remarks[0].lower()
        gsp.expect('1 quad' in text, 'quad remark omits the quad count: ' + remarks[0])
        gsp.expect('0 triangles' in text, 'quad remark omits the input triangle count: ' + remarks[0])
        gsp.expect('2 triangles' in text, 'quad remark omits the split triangle count: ' + remarks[0])
        gsp.expect('rhino triangulate' in text, 'quad remark omits Rhino Triangulate: ' + remarks[0])
        gsp.expect('convertquadstotriangles' in text, 'quad remark omits ConvertQuadsToTriangles: ' + remarks[0])
        gsp.expect('shorter diagonal' in text, 'quad remark omits the shorter diagonal: ' + remarks[0])
        gsp.expect(
            'if the two diagonals of a quad have the same length within the precision of the '
            'vertices, igmesh splits the quad from its first corner to its third corner.' in text,
            'quad remark omits the equal-diagonal rule: ' + remarks[0],
        )
        gsp.expect('first triangle keeps' in text, 'quad remark omits the first triangle index rule: ' + remarks[0])
        gsp.expect('second triangles follow after the last face' in text, 'quad remark omits appended triangle rows: ' + remarks[0])

    def check_triangle_source_map(mesh, triangles, sources, label):
        gsp.expect_equal(len(sources), triangles.Faces.Count, label + ' source map count')
        for row, source_face in enumerate(sources):
            face = mesh.Faces[source_face]
            source_vertices = {face.A, face.B, face.C, face.D}
            triangle = triangles.Faces[row]
            row_vertices = {triangle.A, triangle.B, triangle.C}
            gsp.expect(
                row_vertices <= source_vertices,
                f'{label} triangle row {row} is not in input face {source_face}',
            )

    def input_face_rows(mesh):
        rows = []
        for index in range(mesh.Faces.Count):
            face = mesh.Faces[index]
            row = [face.A, face.B, face.C]
            if face.IsQuad:
                row.append(face.D)
            rows.append(row)
        return rows

    def test_triangle_mode_quad_parity():
        geometry = Rhino.Geometry
        # Each item is (label, mesh, the warning for the quads that Rhino does not convert).
        meshes = [
            ('warped 4 by 4 quad grid', quad_grid(), None),
            (
                'Rhino sphere mesh',
                geometry.Mesh.CreateFromSphere(
                    geometry.Sphere(geometry.Point3d.Origin, 1.0), 8, 4
                ),
                None,
            ),
        ]
        for mesh_label, mesh, one_triangle, no_area in unconverted_quad_meshes():
            meshes.append((mesh_label, mesh, unconverted_quad_warning(one_triangle, no_area)))
        queries = [geometry.Point3d(0.2, 0.3, 1.0), geometry.Point3d(2.0, 2.0, 2.0)]

        # The sampling components give a warning for each mesh that Rhino finds invalid. A mesh
        # with a quad that Rhino does not convert is invalid for Rhino, and its triangle rows
        # can be invalid too.
        samplers = {'RandomPointsComponent', 'BlueNoisePointsComponent', 'IGM_random_points'}

        def native_warnings(solved, adapter_warning, label, validity_warning=None):
            """Return the warnings without the given warnings of the C# code, which must be there."""
            warnings = list(solved.warnings)
            for text in (adapter_warning, validity_warning):
                if text is None:
                    continue
                gsp.expect(text in warnings, label + ' omits the warning ' + repr(text) + ': ' + repr(warnings))
                warnings.remove(text)
            return warnings

        def scalar_values(mesh):
            return [
                float(point.X + 0.25 * point.Y + 0.07 * point.Z)
                for point in mesh_points(mesh)
            ]

        specs = [
            ('Boundary Edge', 'IGM_BoundEdge', lambda m: [m], (), True),
            ('Boundary Loop Points', 'IGM_BoundLoop', lambda m: [m], (), False),
            ('Constrained Scalar', 'IGM_constrained_scalar',
             lambda m: [m, [0, m.Vertices.Count - 1], [0.0, 1.0]], (), False),
            ('Corner Normal', 'IGM_normals_corner', lambda m: [m, 15.0], (), True),
            ('Edge Normal', 'IGL_normals_edge', lambda m: [m, 1], (), True),
            ('Winding Number', 'IGM_winding_number', lambda m: [m, queries], (), False),
            ('Gaussian Curvature', 'IGM_gaussian_curvature', lambda m: [m], (), False),
            ('Harmonic Parametrization', 'IGM_paramHarmonic', lambda m: [m, 1], (), False),
            ('HeatGeo Distance', 'IGM_heat_geodesic_dist', lambda m: [m, [0], False], (), False),
            ('Isoline', 'IGM_isoline_scalar',
             lambda m: [m, scalar_values(m), [0.25, 0.5, 0.75]], (), False),
            ('Principal Curvature', 'IGM_principal_curvature', lambda m: [m, 5], (), False),
            ('Random Points', 'RandomPointsComponent', lambda m: [m, 12, 271], (1,), True),
            ('Blue Noise Points', 'BlueNoisePointsComponent', lambda m: [m, 8, 271], (1,), True),
            ('Legacy Random Points', 'IGM_random_points', lambda m: [m, 12], (1,), True),
            ('Signed Distance', 'IGM_signed_distance', lambda m: [m, queries, 3], (1,), True),
            ('Triangle Adjacency', 'IGM_tri_tri_adjacency', lambda m: [m], (), True),
            ('Vertex Normal', 'IGM_normals_vert', lambda m: [m], (), False),
            ('Vertex-Triangle Adjacency', 'IGM_vert_tri_adjacency', lambda m: [m], (), True),
        ]

        for mesh_label, mesh, adapter_warning in meshes:
            face_count = mesh.Faces.Count
            quad_count = mesh.Faces.QuadCount
            triangles = gsp.triangulated_mesh(mesh)
            sources = gsp.triangle_source_faces(mesh)
            check_triangle_source_map(mesh, triangles, sources, mesh_label)
            gsp.expect_equal(
                sources[:face_count], list(range(face_count)),
                mesh_label + ' source map input-face prefix',
            )

            for component_label, component_type, make_inputs, face_outputs, has_remark in specs:
                actual = plugin.solve(component_type, make_inputs(mesh))
                label = mesh_label + ' ' + component_label
                expected = plugin.solve(component_type, make_inputs(triangles))
                gsp.expect_equal(actual.errors, expected.errors, label + ' errors')
                sampler = component_type in samplers
                gsp.expect_equal(
                    native_warnings(
                        actual, adapter_warning, label, invalid_mesh_warning(mesh) if sampler else None
                    ),
                    native_warnings(
                        expected, None, label + ' (triangle rows)',
                        invalid_mesh_warning(triangles) if sampler else None,
                    ),
                    label + ' warnings',
                )
                gsp.expect_equal(len(actual.outputs), len(expected.outputs), label + ' output count')
                for output_index in range(len(actual.outputs)):
                    source_map = sources if output_index in face_outputs else None
                    expect_solution_output_equal(
                        actual, expected, output_index, label + ' output ' + str(output_index), source_map
                    )
                if has_remark:
                    gsp.expect_equal(len(actual.remarks), 1, label + ' quad remark count')
                    gsp.expect_equal(expected.remarks, [], label + ' triangle-only remarks')
                    remark = actual.remarks[0].lower()
                    gsp.expect('convertquadstotriangles' in remark, label + ' remark omits Rhino conversion')
                    gsp.expect('shorter diagonal' in remark, label + ' remark omits the shorter diagonal')
                    gsp.expect(
                        'if the two diagonals of a quad have the same length within the precision of the '
                        'vertices, igmesh splits the quad from its first corner to its third corner.' in remark,
                        label + ' remark omits the equal-diagonal rule',
                    )
                    gsp.expect('first triangle keeps' in remark, label + ' remark omits the first triangle rule')
                    gsp.expect('second triangles follow after the last face' in remark, label + ' remark omits appended rows')
                    gsp.expect(f'{quad_count} quad' in remark, label + ' remark omits the quad count')
                    gsp.expect(f'{mesh.Faces.TriangleCount} triangle' in remark, label + ' remark omits the input triangle count')
                    gsp.expect(f'{triangles.Faces.Count} triangle' in remark, label + ' remark omits the output triangle count')
                gsp.expect_equal(mesh.Faces.Count, face_count, label + ' input face count after solve')
                gsp.expect_equal(mesh.Faces.QuadCount, quad_count, label + ' input quad count after solve')

            actual_info = plugin.solve('IGM_mesh_info', [mesh])
            expected_info = plugin.solve('IGM_mesh_info', [triangles])
            gsp.expect_equal(actual_info.errors, expected_info.errors, mesh_label + ' Mesh Info errors')
            gsp.expect_equal(
                native_warnings(actual_info, adapter_warning, mesh_label + ' Mesh Info'),
                expected_info.warnings,
                mesh_label + ' Mesh Info warnings',
            )
            expect_solution_output_equal(actual_info, expected_info, 0, mesh_label + ' Mesh Info vertices')
            expect_solution_output_equal(actual_info, expected_info, 2, mesh_label + ' Mesh Info centroid')
            expect_solution_output_equal(actual_info, expected_info, 3, mesh_label + ' Mesh Info volume')
            actual_faces = [[int(value) for value in branch] for branch in actual_info.branches(1)]
            gsp.expect_equal(actual_faces, input_face_rows(mesh), mesh_label + ' Mesh Info input topology')
            gsp.expect_equal(len(actual_faces), face_count, mesh_label + ' Mesh Info input face count')

        with tempfile.TemporaryDirectory(prefix='igmesh-quad-write-') as folder:
            for mesh_label, mesh, adapter_warning in meshes:
                triangles = gsp.triangulated_mesh(mesh)
                mesh_path = os.path.join(folder, mesh_label.replace(' ', '-') + '-mesh.obj')
                triangle_path = os.path.join(folder, mesh_label.replace(' ', '-') + '-triangles.obj')
                actual = plugin.solve('IGM_write_triangle_mesh', [mesh, mesh_path, True])
                expected = plugin.solve('IGM_write_triangle_mesh', [triangles, triangle_path, True])
                gsp.expect_equal(actual.errors, [], mesh_label + ' Save TriMesh errors')
                gsp.expect_equal(expected.errors, [], mesh_label + ' Save TriMesh errors for triangles')
                gsp.expect_equal(
                    native_warnings(actual, adapter_warning, mesh_label + ' Save TriMesh'),
                    expected.warnings,
                    mesh_label + ' Save TriMesh warnings',
                )
                if adapter_warning is None:
                    actual.expect_no_messages()
                    expected.expect_no_messages()
                expect_solution_output_equal(actual, expected, 0, mesh_label + ' Save TriMesh output')
                with open(mesh_path, 'rb') as stream:
                    mesh_bytes = stream.read()
                with open(triangle_path, 'rb') as stream:
                    triangle_bytes = stream.read()
                gsp.expect_equal(mesh_bytes, triangle_bytes, mesh_label + ' Save TriMesh bytes')

    def test_sampling_uses_a_mesh_that_rhino_finds_invalid():
        cases = [
            ('Random Points', 'RandomPointsComponent', lambda m: [m, 40, 5], 40),
            ('Blue Noise Points', 'BlueNoisePointsComponent', lambda m: [m, 12, 5], None),
            ('Legacy Random Points', 'IGM_random_points', lambda m: [m, 40], 40),
        ]
        for mesh_label, mesh, one_triangle, no_area in unconverted_quad_meshes():
            gsp.expect(not mesh.IsValid, mesh_label + ' is valid for Rhino')
            box = mesh.GetBoundingBox(True)
            box.Inflate(1e-9)
            for component_label, component_type, make_inputs, count in cases:
                label = mesh_label + ' ' + component_label
                solved = plugin.solve(component_type, make_inputs(mesh))
                gsp.expect_equal(solved.errors, [], label + ' errors')
                gsp.expect(
                    invalid_mesh_warning(mesh) in solved.warnings,
                    label + ' omits the warning for the invalid mesh: ' + repr(solved.warnings),
                )
                gsp.expect(
                    unconverted_quad_warning(one_triangle, no_area) in solved.warnings,
                    label + ' omits the warning for the quad that Rhino does not convert: '
                    + repr(solved.warnings),
                )
                points = solved.values(0)
                faces = [int(value) for value in solved.values(1)]
                if count is None:
                    gsp.expect(len(points) > 0, label + ' gives no point')
                else:
                    gsp.expect_equal(len(points), count, label + ' point count')
                gsp.expect_equal(len(faces), len(points), label + ' face index count')
                for point, face in zip(points, faces):
                    gsp.expect(box.Contains(point), f'{label}: the point {point} is outside the mesh box')
                    gsp.expect(0 <= face < mesh.Faces.Count, f'{label}: face index {face}')
                    # Face 5 is the face that Rhino does not convert. Without area it gets no point.
                    gsp.expect(no_area == 0 or face != 5, f'{label}: a point on the face without area')

        # A mesh without a face that has area has no meaningful result: the native function
        # gives an error, and the component shows it.
        flat = gsp.make_mesh([(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)], [(0, 1, 0, 3)])
        for component_label, component_type, make_inputs, _ in cases:
            solved = plugin.solve(component_type, make_inputs(flat))
            gsp.expect_equal(len(solved.errors), 1, component_label + ' error count for a mesh without area')
            gsp.expect(
                'area' in solved.errors[0],
                component_label + ' error for a mesh without area: ' + repr(solved.errors),
            )
            gsp.expect(
                invalid_mesh_warning(flat) in solved.warnings,
                component_label + ' omits the warning for the invalid mesh: ' + repr(solved.warnings),
            )

    def test_rhino_mesh_functions_use_a_mesh_that_rhino_finds_invalid():
        uses = 'The component uses the faces that have area.'
        colours_use = 'The component colours the faces that have area.'
        queries = [(1.5, 1.5, 2.0), (1.05, 1.1, 0.6), (0.4, 0.6, 1.0), (3.4, 2.7, -1.0)]
        colour_type = plugin.find_type('IGM_mapColorFace')
        render_field = colour_type.GetField('renderMesh', gsp.ALL_MEMBERS)
        compared = 0
        for mesh_label, mesh, one_triangle, no_area in unconverted_quad_meshes():
            mesh.Normals.ComputeNormals()
            gsp.expect(not mesh.IsValid, mesh_label + ' is valid for Rhino')
            # The reference is the mesh with face 5 as igMesh uses it: the triangle of its three
            # different vertices, or no face. It keeps the vertex normals of the mesh.
            reference = mesh.DuplicateMesh()
            if one_triangle:
                face = mesh.Faces[5]
                corners = list(dict.fromkeys((face.A, face.B, face.C, face.D)))
                reference.Faces.SetFace(5, corners[0], corners[1], corners[2])
            else:
                reference.Faces.RemoveAt(5)
            compared += 1 if reference.IsValid else 0
            box = mesh.GetBoundingBox(True)
            box.Inflate(1e-9)
            for x, y, z in queries:
                query = Rhino.Geometry.Point3d(x, y, z)
                label = f'{mesh_label} Mesh Closest Point Normal at ({x}, {y}, {z})'
                solved = plugin.solve('IGM_meshClosestPtNorm', [mesh, query])
                gsp.expect_equal(solved.errors, [], label + ' errors')
                gsp.expect_equal(solved.warnings, [invalid_mesh_warning(mesh, uses)], label + ' warnings')
                point, normal = solved.value(0), solved.value(1)
                if reference.IsValid:
                    expected = plugin.solve('IGM_meshClosestPtNorm', [reference, query])
                    expected.expect_no_messages()
                    want = expected.value(0)
                    gsp.expect_point(point, (want.X, want.Y, want.Z), label + ' point', 1e-12)
                    want = expected.value(1)
                    gsp.expect_point(normal, (want.X, want.Y, want.Z), label + ' normal', 1e-12)
                else:
                    # Four corners at one place: each neighbour of face 5 is invalid too.
                    gsp.expect(box.Contains(point), f'{label}: the point {point} is outside the mesh box')
                    gsp.expect_close(normal.Length, 1.0, label + ' normal length', 1e-6)

            colours = [
                gsp.Color.FromArgb(255, 15 * index, 40, 255 - 15 * index)
                for index in range(mesh.Faces.Count)
            ]
            instance = gsp.System.Activator.CreateInstance(colour_type)
            solved = plugin.solve(instance, [mesh, colours])
            label = mesh_label + ' Mesh Colours ~ Face'
            gsp.expect_equal(solved.errors, [], label + ' errors')
            gsp.expect_equal(solved.warnings, [invalid_mesh_warning(mesh, colours_use)], label + ' warnings')
            # The component has no output. It keeps the mesh that it draws.
            render = render_field.GetValue(instance)
            drawn = mesh.Faces.Count - no_area
            shown = {colour.ToArgb() for colour in render.VertexColors}
            gsp.expect_equal(render.Faces.Count, drawn, label + ' drawn face count')
            gsp.expect_equal(len(shown), drawn, label + ' drawn colour count')
            gsp.expect_equal(colours[5].ToArgb() in shown, no_area == 0, label + ': face 5 is drawn')
        gsp.expect_equal(compared, 9, 'the number of meshes with a valid reference mesh')

        # A vertex index outside the mesh can make a mesh function of Rhino read outside the
        # vertex array. A mesh without a face that has area has no meaningful result.
        corners = [(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)]
        two = [gsp.Color.FromArgb(255, 200, 30, 30), gsp.Color.FromArgb(255, 30, 30, 200)]
        rejected = [
            (
                gsp.make_mesh(corners, [(0, 1, 2), (0, 2, 9)]),
                two,
                'A face of the mesh has a vertex index that is not in the mesh.',
            ),
            (gsp.make_mesh(corners, [(0, 1, 0, 3)]), two[:1], 'The mesh has no face that has area.'),
        ]
        for mesh, colours, error in rejected:
            for label, component, inputs, use in (
                ('Mesh Closest Point Normal', 'IGM_meshClosestPtNorm',
                 [mesh, Rhino.Geometry.Point3d(0.2, 0.3, 1.0)], uses),
                ('Mesh Colours ~ Face', 'IGM_mapColorFace', [mesh, colours], colours_use),
            ):
                solved = plugin.solve(component, inputs)
                gsp.expect_equal(solved.errors, [error], label + ' errors')
                gsp.expect_equal(solved.warnings, [invalid_mesh_warning(mesh, use)], label + ' warnings')
                # Grasshopper gives an output without a result one item without a value.
                values = [value for index in range(len(solved.outputs)) for value in solved.values(index)]
                gsp.expect(all(value is None for value in values), f'{label} outputs: {values}')

    def test_auto_face_outputs_match_rhino():
        meshes = [
            ('warped 4 by 4 quad grid', quad_grid()),
            (
                'Rhino sphere mesh',
                Rhino.Geometry.Mesh.CreateFromSphere(
                    Rhino.Geometry.Sphere(Rhino.Geometry.Point3d.Origin, 1.0), 8, 4
                ),
            ),
        ]
        for label, mesh in meshes:
            face_count = mesh.Faces.Count
            mesh.FaceNormals.ComputeFaceNormals()
            rhino_normals = list(mesh.FaceNormals)
            solved_normals = plugin.solve('IGM_normals_face', [mesh])
            solved_normals.expect_no_messages()
            normals = solved_normals.values(0)
            gsp.expect_equal(len(normals), face_count, label + ' Face Normal count')
            for face, (actual, expected) in enumerate(zip(normals, rhino_normals)):
                for axis in 'XYZ':
                    gsp.expect_close(
                        getattr(actual, axis), getattr(expected, axis),
                        f'{label} Face Normal {face}.{axis}', 1e-6,
                    )

            solved_centers = plugin.solve('IGM_barycenter', [mesh])
            solved_centers.expect_no_messages()
            centers = solved_centers.values(0)
            gsp.expect_equal(len(centers), face_count, label + ' Barycenter count')
            for face, center in enumerate(centers):
                # The center is the mean of the corners, from the double-precision vertices.
                corners = mesh.Faces[face]
                indices = [corners.A, corners.B, corners.C]
                if corners.IsQuad:
                    indices.append(corners.D)
                points = [mesh.Vertices.Point3dAt(index) for index in indices]
                mean = tuple(
                    sum(getattr(point, axis) for point in points) / len(points)
                    for axis in 'XYZ'
                )
                gsp.expect_point(center, mean, f'{label} Barycenter {face}', 1e-12)
                # Rhino computes its face center from single-precision vertices.
                expected = mesh.Faces.GetFaceCenter(face)
                gsp.expect_point(
                    center, (expected.X, expected.Y, expected.Z),
                    f'{label} Barycenter {face} against Rhino', 1e-6,
                )

            scalar = [float(index) for index in range(mesh.Vertices.Count)]
            remapped = plugin.solve('IGM_remap_VtoF', [mesh, scalar])
            remapped.expect_no_messages()
            gsp.expect_equal(
                len(remapped.values(0)), face_count, label + ' Remap Vertices To Faces count'
            )

    def test_quad_signed_distance_uses_rhino_closest_point():
        mesh = gsp.make_mesh(
            [(0, 0, 0), (1, 0, 0), (1, 1, 0.5), (0, 1, 0)], [(0, 1, 2, 3)]
        )
        query = Rhino.Geometry.Point3d(0.6, 0.3, 0.4)
        solved = plugin.solve('IGM_signed_distance', [mesh, [query], 3])
        gsp.expect(not solved.errors, 'Signed Distance returned an error: ' + '; '.join(solved.errors))
        gsp.expect(not solved.warnings, 'Signed Distance returned a warning: ' + '; '.join(solved.warnings))
        closest = solved.value(2)
        gsp.expect_point(closest, (0.75, 0.45, 0.1), 'quad closest point', 1e-9)
        rhino_closest = mesh.ClosestPoint(query)
        gsp.expect_point(
            closest,
            (rhino_closest.X, rhino_closest.Y, rhino_closest.Z),
            'Signed Distance Rhino closest point', 1e-9,
        )

    report.run('Mesh Info: tetrahedron data and volume', test_mesh_info)
    report.run('igMesh Library Info: core and plugin versions', test_library_info)
    report.run('Save/Load TriMesh: temporary OBJ round trip', test_mesh_round_trip)
    report.run('Barycenter: mixed pyramid face means', test_barycenters)
    report.run('Vertex Normal: flat square normals', test_vertex_normals)
    report.run('Face Normal: flat square normals', test_face_normals)
    report.run('Corner Normal: flat triangle corners', test_corner_normals)
    report.run('Edge Normal: edge values and map', test_edge_normals)
    report.run('Vertex-Triangle Adjacency: face and corner pairs', test_vertex_triangle_adjacency)
    report.run('Triangle-Triangle Adjacency: shared diagonal', test_triangle_adjacency)
    report.run('Boundary Loop: square perimeter', test_boundary_loops)
    report.run('Boundary Edge: square sides', test_boundary_edges)
    report.run('Mesh Colours ~ Face: one colour for each face, and too few colours', test_mesh_colours_face)
    report.run('Remap Vertices To Faces: face averages', test_vertex_to_face)
    report.run('Remap Faces To Vertices: constant triangle field', test_face_to_vertex)
    report.run('Gaussian Curvature: octahedron angle defect', test_gaussian_curvature)
    report.run('Winding Number: inside and outside queries', test_winding_number)
    report.run('Signed Distance: octahedron center and exterior', test_signed_distance)
    report.run(
        'Signed Distance: the winding number sign for a welded and an unwelded sphere',
        test_signed_distance_winding_sign_for_welded_and_unwelded_sphere,
    )
    report.run('Harmonic Parametrization: disk boundary circle', test_harmonic_parametrization)
    report.run('Mesh Closest Point Normal: flat mesh query', test_closest_point_normal)
    report.run('Constrained Scalar: linear field', test_constrained_scalar)
    report.run('Isoline: relative levels and v1 tree paths', test_isoline)
    report.run('Plane Coordinate Display: the world XY plane', test_plane_display)
    report.run('Triangle Adjacency: quad split remark', test_quad_split_remark)
    report.run('Triangle wrappers: quad and sphere parity', test_triangle_mode_quad_parity)
    report.run(
        'Random Points and Blue Noise Points: a mesh that Rhino finds invalid',
        test_sampling_uses_a_mesh_that_rhino_finds_invalid,
    )
    report.run(
        'Mesh Closest Point Normal and Mesh Colours ~ Face: a mesh that Rhino finds invalid',
        test_rhino_mesh_functions_use_a_mesh_that_rhino_finds_invalid,
    )
    report.run('Auto face rows: Rhino normal and center parity', test_auto_face_outputs_match_rhino)
    report.run('Signed Distance: Rhino quad closest point', test_quad_signed_distance_uses_rhino_closest_point)

    report.finish()


main()
