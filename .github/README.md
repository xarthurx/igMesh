![igMesh for Grasshopper in Rhino 8.](../graphics/hero.png)

<p align="center">
  <a href="#installation">Install</a> ·
  <a href="#demo">Demo</a> ·
  <a href="#components">Components</a> ·
  <a href="#building-from-source">Build</a> ·
  <a href="#citation">Cite</a>
</p>

<p align="center">
  <a href="https://www.rhino3d.com/"><img alt="Rhino 8.21 or later in the Rhino 8 series" src="https://img.shields.io/badge/Rhino-8.21%2B-9cf?style=flat-square"></a>
  <a href="https://www.grasshopper3d.com/"><img alt="Grasshopper 1" src="https://img.shields.io/badge/Grasshopper-1.0-brightgreen?style=flat-square"></a>
  <a href="https://github.com/xarthurx/igMesh/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/xarthurx/igMesh?style=flat-square"></a>
  <a href="../LICENSE"><img alt="Free for noncommercial use. Commercial use requires prior written permission." src="https://img.shields.io/badge/license-noncommercial-blue?style=flat-square"></a>
</p>

**igMesh** (“I Get a Mesh…” or “Igl-Grasshopper Mesh”) is a Grasshopper plug-in for low-level and advanced mesh processing in Rhino. The name also refers to [libigl](https://libigl.github.io/), the geometry processing library behind many of its components.

igMesh gives you low-level mesh information, such as the adjacency of vertices, edges and faces. It also calculates high-level properties that many mesh processing plug-ins do not provide, such as curvature, geodesic distance, isolines and quad planarity.

igMesh is developed for the architecture, design and fabrication community. It aims to fill the gap in mesh operations in design-to-fabrication pipelines and to make interactive mesh processing easier in Rhino and Grasshopper.

## Demo

![Three igMesh definitions in Grasshopper for Rhino 8: geodesic distance and isolines on the Stanford bunny, blue-noise sampling of the bunny, and the planarization of a quad mesh shell.](../graphics/demo.gif)

The animation shows three definitions on the Grasshopper canvas, with the Rhino 8 viewport above them.

- **Heat geodesic distance and isolines.** HeatGeo Distance calculates the geodesic distance from a source vertex, which moves over the bunny. Isoline traces curves of equal distance.
- **Blue-noise sampling.** Blue Noise Points places evenly spaced points on the surface. The number of points increases from 100 to 3,000.
- **Quad mesh planarization.** Quad Mesh Planarize moves the vertices to make each quad face planar. The colors show the deviation that Quad Mesh Planarity measures for each face.

![Surface samples on a bust, geodesic distances on a bunny, an isoline on a curved surface and a quad mesh before and after planarization.](../graphics/mesh_examples.png)

## Installation

**Free for noncommercial use.** Commercial use requires [prior written permission](#license).

Use Rhino 8.21 or later in the Rhino 8 series on Windows x64 or an Apple silicon Mac.

1. Run `PackageManager` in Rhino.
2. Search for **igMesh** and select **Install**.
3. Restart Rhino. Run `Grasshopper` and open the **igMesh** tab.

If Grasshopper reports a file conflict, look for an older manual installation in its `Libraries` folder. Keep only one active copy of igMesh.

<details>
<summary>Install with the Yak command line or get the release package</summary>

Run the command for your platform. Restart Rhino after installation.

**Windows PowerShell**

```powershell
& "$env:ProgramFiles\Rhino 8\System\Yak.exe" install igMesh
```

**macOS**

```sh
"/Applications/Rhino 8.app/Contents/Resources/bin/yak" install igMesh
```

The [GitHub release](https://github.com/xarthurx/igMesh/releases/latest) includes the `.yak` file for both platforms. You can also find igMesh on [Food4Rhino](https://www.food4rhino.com/en/app/ig-mesh).

</details>

## Try it in Grasshopper

[Download Curvature.gh](../scripts/Curvature.gh?raw=true) and open it in Grasshopper. The example makes its own sphere, so an empty Rhino model is sufficient.

![Grasshopper in Rhino 8 with the igMesh tab open. Mesh Sphere feeds Gaussian Curvature and Remap Vertices To Faces. A Panel shows the face values.](../graphics/grasshopper_screenshot.png)

1. **Mesh Sphere** supplies the same mesh to both igMesh components.
2. **Gaussian Curvature** calculates the integrated Gaussian curvature at each vertex.
3. **Remap Vertices To Faces** averages the vertex values for each triangle. The panel shows the face values.

Change the `U` or `V` resolution of the sphere to see the values change. For more examples, [download the example collection](../scripts/IGM_examples.gh?raw=true).

## Components

The **igMesh** tab has seven panels. The overview groups the components by panel.

![igMesh components for information and file access, mesh properties, adjacency and boundaries, mapping, measurement and utilities.](../graphics/overview_img.png)

Most components call [libigl](https://libigl.github.io/) functions in a native C++ library. These components use other code:

- **Isoline** traces level sets with igMesh's own C++ code. It joins the segments into polylines along the mesh edges.
- **Load TriMesh** reads OBJ and PLY files with libigl. It reads OFF, STL, WRL and Medit `.mesh` files with igMesh's own parsers.
- **Mesh Colours ~ Face**, **Mesh Closest Point Normal** and **Plane Coordinate Display** use only RhinoCommon.
- **Random Points** and **Blue Noise Points** also accept Breps and planar closed curves. RhinoCommon converts them to meshes before the native library samples the points.

## Vertex precision

Rhino stores the vertices of many meshes in single precision, for example the meshes of **Mesh Brep**. igMesh computes with the stored coordinates. Far from the origin these coordinates are coarse: at a coordinate of 2000, their step is 0.00012. The results then contain the rounding of the vertices.

Example: a sphere of radius 1 with 64 by 32 quads has its centre at (1000, 2000, 0). A rotation of 30 degrees about the vertical axis through its centre changes **Principal Curvature** (radius 2) by up to 0.018 and **HeatGeo Distance** by up to 0.00011. For the same sphere at the origin, these changes are below 0.00001. With double-precision vertices, they are below 1e-9 at the two positions.

If a result is not smooth for a mesh far from the origin, move the mesh near the origin before the analysis.

## Faces without area in an invalid mesh

Rhino finds a mesh invalid if, for example, a face has a repeated vertex or two corners of a face are at the same place. Four components use only the faces of such a mesh that have area: **Random Points**, **Blue Noise Points**, **Mesh Closest Point Normal** and **Mesh Colours ~ Face**. They show a warning with the reason that Rhino gives.

These components decide in two ways which faces have area:

- **Random Points** and **Blue Noise Points** use the triangles that Rhino makes from the quads, as each component that needs triangles does. [Changes from 0.7.2](#changes-from-072) gives the rule for a quad that Rhino does not split.
- **Mesh Closest Point Normal** and **Mesh Colours ~ Face** use Rhino's test for a face without area.

The two ways give the same faces, with one exception: a quad with four different vertices that has two opposite corners at the same place and its other two corners apart. Rhino splits this quad into two triangles that have area and that are at the same place. Thus the sampling components put points on them. Rhino's test finds the same quad without area. Thus the other two components do not use it.

Example: a grid of 16 quads has one such quad. **Random Points** puts about 6 percent of its points on this quad. **Mesh Closest Point Normal** does not find a closest point on it.

## Changes from 0.6.5

- **Mesh Info** reports the volume of the mesh. 0.6.5 always reported 10. If the mesh is not closed, consistently oriented and manifold, the volume and the centroid are undefined, with a warning.
- **Signed Distance** keeps the closest-point distance magnitude and uses a winding-number sign to classify inside and outside points.
- **Edge Normal** directs each edge from its lower vertex index to its higher vertex index. The order of Edge Index is the same as in 0.6.5.
- **Random Points** and **Blue Noise Points** are separate components. Both have a Seed input. The first samples randomly. The second enforces a minimum distance between samples.
- The old **Random Points** component keeps its v1 identifier. It stays hidden and obsolete, and it keeps the Random and Uniform menu for old files. It uses the seed 0, so each solution gives the same points.
- Most components are faster. In Rhino 8 on macOS with a mesh of 100,000 vertices, Face Normal takes 62 ms instead of 157 ms, and Signed Distance with 200 query points takes 123 ms instead of 202 ms. A second solution with the same mesh uses cached data.
- Undefined scalar and curvature results use NaN with a warning. Unreachable heat-geodesic distances use infinity. Invalid indices and unsupported calls report errors.
- **HeatGeo Distance** keeps one precomputation for each mesh. In 0.6.5, all HeatGeo Distance components shared one precomputation. A source index outside the mesh gives an error.
- **Quad Mesh Planarity** gives 0 for a triangle face. 0.6.5 read outside the face data. **Quad Mesh Planarize** uses a new solver. With a mesh of 10,000 vertices, it takes 0.1 s instead of 9.5 s. Its result differs from 0.6.5, but both results meet the planarity threshold. It returns the input positions when the mesh is already planar.
- **Load TriMesh** gives an error with the file format and the byte position for a damaged file.
- **Remap Faces To Vertices** uses each quad as one face. 0.6.5 read outside the face data for a quad mesh.
- **Barycenter**, **Face Normal**, **Remap Vertices To Faces** and **Vertex-Vertex Adjacency** use each quad as one face, so their outputs agree with the faces of the input mesh. 0.6.5 split each quad first: these outputs had one item for each triangle, the second triangles came after the last face, and Vertex-Vertex Adjacency counted the diagonal of a quad as an edge.
- In 0.7.0, functions that need triangles split each quad along a-c. Rhino uses the shorter diagonal, so results can differ for a nonplanar quad.
- In 0.7.0, face index outputs on quad meshes name triangle rows. They do not name faces of the input mesh.
- Some names have spelling corrections, for example **igMesh Library Info** and the output **Remapped Scalar**. The nicknames do not change, and old files are not affected.

## Changes from 0.7.0

- Functions that need triangles now use the same quad split as Rhino's `ConvertQuadsToTriangles`: Rhino uses the shorter diagonal. The first triangle keeps the input face index. The second triangle rows follow after the last face.
- Face index outputs name faces of the input mesh.
- Results do not change for meshes with triangles only.

## Changes from 0.7.1

- **Quads with equal diagonals:** if the two diagonals of a quad have the same length within the precision of the vertices, the components that need triangles split the quad from its first corner to its third corner. Rhino's Triangulate selects the diagonal of such a quad from rounding errors. In 0.7.1, the results of **Vertex Normal**, **Principal Curvature** and **HeatGeo Distance** for a sphere thus changed when the mesh moved. All other quads keep the split of Rhino.
- **Principal Curvature** shows a warning if the neighbourhood of a vertex turns by more than 89 degrees, for example across an edge of 90 degrees. The values at these vertices are not reliable: they can change when the mesh rotates. The values are the same as in 0.7.1.
- **Principal Curvature:** the text of the input `radius` is correct now. The radius is the number of edge steps from the vertex, and a value below 2 counts as 2.
- **Signed Distance:** the first call with the sign type 1 or 2 is faster: 120 to 150 ms in place of 750 ms for a mesh with 200,000 triangles. A call with 512 query points or more uses all processor cores for each sign type: 10,000 points take about 90 ms in place of 600 ms with the sign type 1. The results do not change.

## Changes from 0.7.2

- **Quads that Rhino cannot split:** Rhino's Triangulate does not split a quad face that has a repeated vertex, or a quad face whose opposite corners are at the same place. In 0.7.2, a component that needs triangles then gave the error "MeshFaces.Triangles cannot split quad faces; the caller must give triangles." and no result. Now a quad with a repeated vertex and three different vertices is used as one triangle. Each other quad of this type has no area and gives two triangles without area. The components handle these triangles as they handle each triangle without area. The component shows a warning with the number of these faces.
- **Random Points** and **Blue Noise Points** do not change: they give an error for each mesh that Rhino finds invalid, and a mesh with such a quad is invalid for Rhino.
- The results do not change for a mesh that gave a result in 0.7.2.

## Changes from 0.7.3

- **Random Points** and **Blue Noise Points** give points for a mesh that Rhino finds invalid, for example a mesh with a face that has a repeated vertex. The points are on the faces that have area. The component shows a warning with the reason that Rhino gives, and a warning with the number of faces without area. In 0.7.3, these components gave an error and no points. A mesh without a face that has area gives an error, as before.
- The results do not change for a mesh that is valid for Rhino.
- **Harmonic Parametrization** is a hidden component that an old file can contain. Its native function no longer calls the libigl solver for a mesh part that has each vertex on the selected boundary loop, because libigl does not permit a system without unknowns. Such a part gets the circle positions of the loop, as before.
- igMesh uses the GeoSharPlus core 2.4.0. On macOS, the acceptance command also builds the native library with AddressSanitizer, UndefinedBehaviorSanitizer and assertions, and it replays the recorded calls with changed inputs. This check found the call above.

## Changes from 0.7.4

- **Mesh Closest Point Normal** and **Mesh Colours ~ Face** give a result for a mesh that Rhino finds invalid, for example a mesh with a face that has a repeated vertex. The components use the faces that have area: a quad with two adjacent corners at the same place counts as a triangle, and a face without area is not used. The component shows a warning with the reason that Rhino gives. In 0.7.4, these components showed the warning "Invalid Mesh." and gave no result.
- For these two components, a mesh without a face that has area gives an error. A mesh that has a face with a vertex index outside the mesh gives an error too.
- The results do not change for a mesh that is valid for Rhino.

## Building from source

Use the .NET 8 SDK, Python 3, CMake and a C++ compiler. Use vcpkg at the baseline in `native/vcpkg.json`.

The examples below put vcpkg beside the igMesh checkout. You can use another vcpkg folder if `VCPKG_ROOT` points to it.

### Prepare the source

Clone vcpkg at the baseline recorded in the manifest. Then bootstrap it for your platform.

**Windows PowerShell**

```powershell
git clone https://github.com/microsoft/vcpkg.git ..\vcpkg
git -C ..\vcpkg checkout 5dfa11cf88a8da8877b54fcbc5f6db78bc13f75a
..\vcpkg\bootstrap-vcpkg.bat
$env:VCPKG_ROOT = (Resolve-Path ..\vcpkg).Path
```

**macOS**

```sh
git clone https://github.com/microsoft/vcpkg.git ../vcpkg
git -C ../vcpkg checkout 5dfa11cf88a8da8877b54fcbc5f6db78bc13f75a
../vcpkg/bootstrap-vcpkg.sh
export VCPKG_ROOT="$(cd ../vcpkg && pwd)"
```

The manifest installs Eigen and libigl 2.6.0. The native build uses `x64-windows-static-md` on Windows and `arm64-osx` on Apple silicon.

### Build and check

Run the acceptance command from the repository root. It verifies the core, builds the native library, runs the C# tests, builds the plug-in and checks its files. On macOS, it then builds the native library a second time with sanitizers and replays the recorded calls with changed inputs.

```sh
python3 core/tools/gsp.py check
```

The build places `igm.gha` and the native library in `artifacts/plugin/`.

### Run the Rhino test

Build the plug-in first. Then start Rhino 8 and run the test from the repository root.

```sh
python3 core/tools/gsp_rhino.py
```

The test reads `tests/v1_components.json`, checks component compatibility and solves each component in a hidden Grasshopper document. It writes its report to `artifacts/rhino-test/report.txt`. With `--start-rhino`, the tool starts a Rhino for the run and closes it; use this option only if no Rhino is open.

### Run the install test

The install test uses the package that is installed in Rhino 8, not the build. Install the package with Yak first. Then run the test from the repository root.

```sh
python3 core/tools/gsp_install_test.py run --version X.Y.Z
```

`X.Y.Z` is the version that must be installed.

Grasshopper loads igMesh with its own plug-in loader. Then it opens and solves the files of [`tests/compat/`](../tests/compat), which earlier versions of igMesh saved, and the two example files. The test fails if a component is missing, if a component lost an input, an output or a wire, or if an igMesh component has a runtime error. Run it before a release with the package of the CI run, and after the release with the package from the package server.

### Build a Yak package

Install the Yak command-line tool that ships with Rhino 8. Build and prepare the package from the repository root.

```sh
python3 scripts/prepare_yak_pkg.py
python3 core/tools/gsp.py check-package artifacts/yak-package --require mac --native IgMeshNative
cd artifacts/yak-package
yak build --platform any
```

The package folder contains `igm.gha`, the Windows and macOS native libraries, `LICENSE.txt`, `THIRD-PARTY-NOTICES.txt`, `manifest.yml` and `pluginIcon.png`.

### Release a new version

Set the plug-in version, the citation version and the README version with one command. The release date is today unless you add `--date YYYY-MM-DD`.

```sh
python3 scripts/version.py set 0.6.5
```

The [release workflow](workflows/build-release.yml) checks version entries on a `v*` tag. It builds and checks both platforms, creates the Yak package and publishes the release.

### Component icons

Edit the [SVG files](../graphics/icons) and follow the [icon export guide](../scripts/icons/README.md). Run `uvx --with resvg-py==0.5.0 --with Pillow==11.3.0 python scripts/icons/generate.py --check` to compare the PNGs with their sources.

## Feedback and feature requests

[Open an issue](https://github.com/xarthurx/igMesh/issues/new/choose) to report a problem or request a component. Describe the input mesh and the result you need. For a bug report, include your Rhino and igMesh versions and a small example if possible.

The roadmap includes a half-edge data structure, vector fields on edges and mesh parameterization. Other areas of interest include finite element analysis and tetrahedral meshes. Version 0.2 introduced [Shape-Up](https://lgg.epfl.ch/publications/2012/shapeup/index.php) planarization and geodesic distance calculations with the heat method.

## Acknowledgments

Many igMesh components use [libigl](https://libigl.github.io/). The author thanks the libigl developers for the library and their helpful answers. igMesh also uses [Eigen](https://eigen.tuxfamily.org/) and the [GeoSharPlus 2 core](https://github.com/xarthurx/GeoSharPlus).

## License

igMesh is free for noncommercial use under the [igMesh Noncommercial License](../LICENSE). You can use, modify and share igMesh for noncommercial purposes at no cost.

Commercial use requires prior written permission. This includes internal business use, paid client work, and use in commercial products or services. [Request permission on GitHub](https://github.com/xarthurx/igMesh/issues/new?title=Commercial%20license%20request). Keep confidential details out of public issues.

Third-party components keep their own licenses. See the [third-party notices](../THIRD-PARTY-NOTICES.txt).

## Citation

igMesh is developed by [Zhao Ma](https://beyond-disciplines.com). If igMesh contributes to your work, please cite the version you used. On the [repository page](https://github.com/xarthurx/igMesh), select **Cite this repository** to copy an APA or BibTeX entry. GitHub reads the entry from [CITATION.cff](../CITATION.cff). Its version changes with each igMesh release.

```bibtex
@software{Ma_igMesh,
  author = {Ma, Zhao},
  title = {{igMesh}},
  url = {https://github.com/xarthurx/igMesh},
  version = {0.7.5},
  year = {2026}
}
```
