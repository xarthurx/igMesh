"""Recipes for sample files of the install test.

`python3 core/tools/gsp_install_test.py save --recipe NAME --file NAME.gh` runs one recipe
with the installed plugin and writes the document to this folder. A recipe gets a builder.
`builder.source(values)` makes a parameter that keeps its values in the file.
`builder.component(class_name, inputs)` makes a component. An input is None, a value, a list
of values, a source parameter, or `builder.output(component, index)`.
"""

import math

import Rhino
import rhino_harness as gsp
from System.Drawing import Color

G = Rhino.Geometry


def finish(mesh):
    mesh.Normals.ComputeNormals()
    mesh.Compact()
    return mesh


def bumpy_grid(n=6):
    """A triangle mesh on an n by n grid with a height that is not constant."""
    vertices = []
    for j in range(n + 1):
        for i in range(n + 1):
            x, y = float(i), float(j)
            vertices.append((x, y, 0.4 * math.sin(0.9 * x) * math.cos(0.7 * y)))
    faces = []
    for j in range(n):
        for i in range(n):
            a = j * (n + 1) + i
            b, c, d = a + 1, a + n + 2, a + n + 1
            faces.append((a, b, c))
            faces.append((a, c, d))
    return finish(gsp.make_mesh(vertices, faces))


def quad_grid(n=4):
    """A quad mesh on an n by n grid whose quads are not planar."""
    vertices = [
        (float(i), float(j), 0.15 * i * j) for j in range(n + 1) for i in range(n + 1)
    ]
    faces = []
    for j in range(n):
        for i in range(n):
            a = j * (n + 1) + i
            faces.append((a, a + 1, a + n + 2, a + n + 1))
    return finish(gsp.make_mesh(vertices, faces))


def octahedron():
    """A closed mesh with outward faces."""
    vertices = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)]
    faces = [
        (0, 2, 4),
        (2, 1, 4),
        (1, 3, 4),
        (3, 0, 4),
        (2, 0, 5),
        (1, 2, 5),
        (3, 1, 5),
        (0, 3, 5),
    ]
    return finish(gsp.make_mesh(vertices, faces))


def mixed_sphere():
    """A closed mesh with 16 quads and 16 triangles, as the Mesh Sphere component makes."""
    return finish(G.Mesh.CreateFromSphere(G.Sphere(G.Point3d.Origin, 1.0), 8, 4))


def wired(b):
    """igMesh: each component that needs only a mesh and numbers, on small meshes."""
    grid = bumpy_grid(6)  # 49 vertices, 72 triangles
    mesh = b.source(grid)
    closed = b.source(octahedron())
    quads = b.source(quad_grid(4))
    for name in (
        "IGM_mesh_info",
        "IGM_barycenter",
        "IGM_normals_vert",
        "IGM_normals_face",
        "IGM_BoundEdge",
        "IGM_BoundLoop",
        "IGM_tri_tri_adjacency",
        "IGM_vert_tri_adjacency",
        "IGM_vert_vert_adjacency",
        "IGM_gaussian_curvature",
    ):
        b.component(name, [mesh])
    b.component("IGM_mesh_info", [closed])
    b.component("IGM_gaussian_curvature", [closed])
    b.component("IGM_normals_corner", [mesh, 10.0])
    b.component("IGL_normals_edge", [mesh, 1])
    b.component("IGM_principal_curvature", [mesh, 2])
    b.component("IGM_heat_geodesic_dist", [mesh, [0], False])
    b.component("IGM_remap_VtoF", [mesh, [float(index) for index in range(49)]])
    b.component("IGM_remap_FtoV", [mesh, [float(index) for index in range(72)]])
    points = [
        G.Point3d(0.2, 0.1, 0.05),
        G.Point3d(3.0, 3.0, 2.0),
        G.Point3d(0.1, -0.4, 0.3),
    ]
    b.component("IGM_winding_number", [closed, points])
    b.component("IGM_signed_distance", [closed, points, None])
    b.component("IGM_signed_distance", [closed, points, 3])
    b.component("IGM_meshClosestPtNorm", [mesh, G.Point3d(2.2, 3.1, 1.0)])
    b.component("IGM_constrained_scalar", [mesh, [0, 48], [0.0, 1.0]])
    scalar = [float(index % 7) / 6.0 for index in range(49)]
    b.component("IGM_isoline_scalar", [mesh, scalar, [0.25, 0.75]])
    b.component("IGM_paramHarmonic", [mesh, 1])
    b.component("IGM_random_points", [mesh, 24])
    b.component("IGM_quad_planarity", [quads])
    b.component("IGM_quad_planarize", [quads, 20, 0.005])
    colours = [Color.FromArgb(255, (index * 3) % 256, 80, 200) for index in range(72)]
    b.component("IGM_mapColorFace", [mesh, colours])
    b.component("IGM_planeDisplay", [G.Plane.WorldXY, 2.0])
    b.component("igmInfoExporter", [])


def quads(b):
    """igMesh: the components that take a mesh, on two meshes that have quad faces."""
    points = [
        G.Point3d(0.2, 0.1, 0.05),
        G.Point3d(3.0, 3.0, 2.0),
        G.Point3d(0.1, -0.4, 0.3),
    ]
    for raw in (mixed_sphere(), quad_grid(4)):
        mesh = b.source(raw)
        count = raw.Vertices.Count
        for name in (
            "IGM_mesh_info",
            "IGM_barycenter",
            "IGM_normals_vert",
            "IGM_normals_face",
            "IGM_BoundEdge",
            "IGM_BoundLoop",
            "IGM_tri_tri_adjacency",
            "IGM_vert_tri_adjacency",
            "IGM_vert_vert_adjacency",
            "IGM_gaussian_curvature",
        ):
            b.component(name, [mesh])
        b.component("IGM_normals_corner", [mesh, 10.0])
        b.component("IGL_normals_edge", [mesh, 1])
        b.component("IGM_principal_curvature", [mesh, 2])
        b.component("IGM_heat_geodesic_dist", [mesh, [0], False])
        b.component("IGM_remap_VtoF", [mesh, [float(index) for index in range(count)]])
        colours = [
            Color.FromArgb(255, (index * 7) % 256, 80, 200)
            for index in range(raw.Faces.Count)
        ]
        b.component("IGM_mapColorFace", [mesh, colours])
        b.component("IGM_meshClosestPtNorm", [mesh, G.Point3d(0.3, 0.2, 2.0)])
        scalar = [index / (count - 1.0) for index in range(count)]
        b.component("IGM_isoline_scalar", [mesh, scalar, [0.25, 0.75]])
        b.component("IGM_winding_number", [mesh, points])
        b.component("IGM_signed_distance", [mesh, points, None])
