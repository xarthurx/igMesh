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

        solved = plugin.solve("IGM_principal_curvature", [parabolic_cylinder(), 5])
        solved.expect_no_messages()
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
        gsp.expect('2 triangle' in text, 'quad remark omits the split triangle count: ' + remarks[0])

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
    report.run('Harmonic Parametrization: disk boundary circle', test_harmonic_parametrization)
    report.run('Mesh Closest Point Normal: flat mesh query', test_closest_point_normal)
    report.run('Constrained Scalar: linear field', test_constrained_scalar)
    report.run('Isoline: relative levels and v1 tree paths', test_isoline)
    report.run('Plane Coordinate Display: the world XY plane', test_plane_display)
    report.run('Triangle Adjacency: quad split remark', test_quad_split_remark)

    report.finish()


main()
