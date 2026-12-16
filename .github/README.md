<!-- hero img and links -->

![](../graphics/hero.png)

<h1 align="center">igMesh</h1>
<div align="center">
	<a href="https://github.com/xarthurx/igMesh/">Home</a>
  <span> • </span>
	<a href="#installation">Install</a>
  <span> • </span>
	<a href="#building-from-source">Build</a>
  <span> • </span>
	<a href="#feedback-and-feature-requests">Contribute</a>
  <p></p>
</div>

<!-- shields.io stuff -->
<div align="center">

<a href="https://www.rhino3d.com/" >
<img alt="Rhino" src="https://img.shields.io/badge/Rhino-8.21%2B-9cf?style=flat-square"> </a>

<a href="https://www.grasshopper3d.com" >
<img alt="Grasshopper" src="https://img.shields.io/badge/Grasshopper-1.0-brightgreen?style=flat-square"> </a>

<a href="https://github.com/xarthurx/igMesh/releases/latest">
<img alt="Latest release" src="https://img.shields.io/github/v/release/xarthurx/igMesh?style=flat-square"> </a>

<a href="LICENSE">
<img alt="License" src="https://img.shields.io/github/license/xarthurx/igMesh?style=flat-square"> </a>

</div>

## A mesh processing library for Grasshopper & Rhino

[**igMesh**](https://github.com/xarthurx/igMesh/) (standing for "I Get a Mesh..." or "Igl-Grasshopper Mesh") is a Grasshopper plugin for both low-level and advanced mesh processing.

The library features tools for extracting both low-level information (e.g. vertex, edge, face relationship) and high-level properties (e.g. isolines, quad-planarization) that many mesh processing plugins do not provide.

**igMesh** is developed for the general architecture, design, and fabrication community, hoping to fill the gap of mesh operations in any design-to-fabrication pipelines. The goal is to resolve the long-lasting pain of interactive mesh processing on the [Rhino](https://www.rhino3d.com) & [Grasshopper](https://www.grasshopper3d.com) platform.

### igMesh in Grasshopper

![The igMesh ribbon in Grasshopper above a small mesh-sampling definition](../graphics/grasshopper_screenshot.png)

All components live in their own **igMesh** ribbon, grouped in seven panels: `00:Info`, `01:Info+IO`, `02:Properties`, `03:Adjacency+Bound`, `04:Mapping`, `06:Measure`, and `09:Utils`.

### Components Overview

![igMesh component icons by Grasshopper category](../graphics/overview_img.png)

### Highlighted Components

#### <u>universal random points (blue noise)</u>:

![Universal Random Distribution](../graphics/showcase_randomPts.png)

<details><summary> More (Click to expand!)... </summary>

#### <u>fast geodesic distance</u>:

![Heat Geodesics](../graphics/showcase_heatGeodesics.png)

#### <u>mesh isoline</u>:

![Mesh Isoline](../graphics/showcase_isoline.png)

#### <u>quad-mesh planarization</u>:

![Quad Planarization](../graphics/showcase_planarization.png)

</details>

## Installation

### Install with **PackageManager** (Rhino 8)

1. Open Rhino and run command `PackageManager`.
2. Search for "**igMesh**".
3. Install the plugin and restart Rhino.

### Yak CLI

The Yak CLI that ships with Rhino 8 can install the package directly:

```
"C:\Program Files\Rhino 8\System\Yak.exe" install igMesh
```

On macOS, use `/Applications/Rhino 8.app/Contents/Resources/bin/yak install igMesh`.

### Pre-compiled release

Every [GitHub release](https://github.com/xarthurx/igMesh/releases/latest) attaches the all-platform package, for example `igmesh-0.6.3-rh8_21-any.yak`. This is the same package that is published to the Yak server.

### Food4Rhino

The [Project Page](https://www.food4rhino.com/en/app/ig-mesh) on Food4Rhino also holds major release versions of this library.

## Building from source

### Requirements

- Rhino 8 with Grasshopper (the plugin references Grasshopper 8.21 and targets .NET 8)
- Windows: Visual Studio 2022+ with the *Desktop development with C++* workload; macOS: Xcode Command Line Tools
- CMake 3.15+ with Ninja, and [vcpkg](https://github.com/microsoft/vcpkg)
- .NET 8 SDK

### 1. C++ library (`GeoSharPlusCPP`)

The native library is built with the CMake presets. vcpkg installs Eigen, libigl and FlatBuffers from the manifest in `GeoSharPlusCPP/vcpkg.json`. The presets expect vcpkg in `vcpkg/` at the repository root:

```
git clone https://github.com/microsoft/vcpkg vcpkg
.\vcpkg\bootstrap-vcpkg.bat            # macOS: ./vcpkg/bootstrap-vcpkg.sh

cd GeoSharPlusCPP
cmake --preset windows-default          # macOS: cmake --preset macos-default
cmake --build --preset windows-release  # macOS: cmake --build --preset macos-release
```

This also compiles the FlatBuffers schemas and produces `GeoSharPlusCPP/build/GeoSharPlusCPP.dll` on Windows, or `GeoSharPlusCPP/build/libGeoSharPlusCPP.dylib` on macOS.

### 2. Managed plugin (`igm.gha`)

Open `igMesh.slnx` in Visual Studio, select the `Release` configuration, and build. From a developer prompt, the same is done with:

```
MSBuild igMesh.slnx /restore /p:Configuration=Release /p:Platform=x64
```

The pre-build script copies the native library next to the plugin; the post-build script collects `igm.gha` and its dependencies into `bin/Release/net8.0/`.

### 3. Yak package (optional)

In `bin/Release/net8.0/`, run `yak spec` once to create the package manifest and `yak build` to produce the `.yak` package:

```
cd bin\Release\net8.0
yak spec
yak build
```

### Continuous release

Pushing a `v*` tag starts the [build-and-release workflow](workflows/build-release.yml): it compiles `GeoSharPlusCPP` for Windows and macOS, builds the plugin, pushes the package to the Yak server, and creates a GitHub release.

### Component icons

The icons are vector-first: edit an SVG in `graphics/icons/`, then export the PNGs that are embedded in the plugin and verify them:

```
python scripts/icons/generate.py
python scripts/icons/generate.py --check
```

The export needs Python 3 with Pillow and resvg-py, but the plugin itself has no Python dependency at build or run time. See the [icon design and export guide](../scripts/icons/README.md) for the design rules.

## Feedback and feature requests

**igMesh is under active development. To further improve it, your contribution is needed.**

Please submit an issue and describe what your mesh processing task requires and what type of functions are missing.

I will add the corresponding functions to the library after evaluation, ASAP.

## Planned Feature

### TODO

Below are the current planned features to be added in the next release:

- ~~planarization using [_Shape-Up_](https://lgg.epfl.ch/publications/2012/shapeup/index.php)~~ (done in v0.2)
- ~~Fast geodesic distance based on the "Heat-kernel" method~~ (done in v0.2)
- Half-Edge structure

### Future Plan (Non-Goal TODO)

Below is an incomplete list of functions that `igMesh` plans to provide. The list is constantly adjusted based on feedback:

- edge-related functions for vector fields operation
- Various approaches for unrolling mesh (parametrization)
- FEM-related functions (need evaluation on speed and computational efficiency)
- voxel (tet-based) processing functionality

## Acknowledgement and License

Many of the base functions are converted from the geometry processing library [libigl](https://libigl.github.io), and ported into C# environment through the [PInvoke](https://www.grasshopper3d.com/forum/topics/link-use-c-code-or-c-lib-with-new-gh-plugin) methods and [openNURBS](https://github.com/mcneel/opennurbs).

The author would like to pay his deepest gratitude to the developers for this library and the responsive Q\&A during the past years[^1].

[^1]: _The name of this library is also partially inspired by the [libigl](https://libigl.github.io) library._

**The library is released under the [GPL licence](LICENSE).**

---

## Credit & Citation

Author: [Zhao Ma](https://beyond-disciplines.com)

If `igMesh` contributes to an academic publication, please cite it as:

```bib
@software{ig-mesh,
  title = {IG-Mesh},
  author = {Zhao Ma},
  url = {https://github.com/xarthurx/igMesh},
  doi = {10.5281/zenodo.6499203},
  version = {0.6.3},
  year = {2026}
}
```

You can also find the reference information on [Zenodo.org](https://zenodo.org/record/6499203).
