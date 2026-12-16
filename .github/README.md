![igMesh for Grasshopper in Rhino 8. The grid shows all 28 mesh processing icons.](../graphics/hero.png)

<p align="center">
  <a href="#installation">Install</a> ·
  <a href="#try-it-in-grasshopper">Try the example</a> ·
  <a href="#components">Components</a> ·
  <a href="#building-from-source">Build</a> ·
  <a href="#credit-and-citation">Cite</a>
</p>

<p align="center">
  <a href="https://www.rhino3d.com/"><img alt="Rhino 8.21 or later in the Rhino 8 series" src="https://img.shields.io/badge/Rhino-8.21%2B-9cf?style=flat-square"></a>
  <a href="https://www.grasshopper3d.com/"><img alt="Grasshopper 1" src="https://img.shields.io/badge/Grasshopper-1.0-brightgreen?style=flat-square"></a>
  <a href="https://github.com/xarthurx/igMesh/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/xarthurx/igMesh?style=flat-square"></a>
  <a href="../LICENSE"><img alt="Free for noncommercial use. Commercial use requires prior written permission." src="https://img.shields.io/badge/license-noncommercial-blue?style=flat-square"></a>
</p>

**igMesh** brings [libigl](https://libigl.github.io/) mesh processing tools to Grasshopper. You can inspect mesh connectivity, calculate curvature and extract isolines directly on the canvas. For fabrication, you can measure how far each quad deviates from a plane and adjust its vertices to improve planarity.

![Surface samples on a bust, geodesic distances on a bunny, an isoline on a curved surface and a quad mesh before and after planarization.](../graphics/mesh_examples.png)

## Installation

**Free for noncommercial use.** Commercial use requires [prior written permission](#acknowledgments-and-license).

Use Rhino 8.21 or later in the Rhino 8 series on Windows x64 or an Apple silicon Mac.

1. Run `PackageManager` in Rhino.
2. Search for **igMesh** and select **Install**.
3. Restart Rhino. Run `Grasshopper` and open the **igMesh** tab.

If Grasshopper reports a file conflict, check for an older manual installation in its `Libraries` folder. Keep only one active copy of igMesh.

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

[Download Curvature.gh](../scripts/Curvature.gh?raw=true) and open it in Grasshopper. The example creates its own sphere, so you can start with an empty Rhino model.

![Grasshopper in Rhino 8 with the igMesh tab open. Mesh Sphere feeds Gaussian Curvature and Remap Vertices To Faces. A Panel shows the face values.](../graphics/grasshopper_screenshot.png)

1. **Mesh Sphere** supplies the same mesh to both igMesh components.
2. **Gaussian Curvature** calculates the integrated Gaussian curvature at each vertex. Its `GK` output goes to the scalar input `S`.
3. **Remap Vertices To Faces** averages the vertex values for each triangle. The panel shows the first values from `SF`.

With the saved settings, the first value is `0.046383`. Change the sphere's `U` or `V` resolution to see how the values change.

[Open the full collection of Grasshopper examples](../scripts/IGM_examples.gh?raw=true)

## Components

The **igMesh** tab has seven panels. The overview groups the components by their location on the tab.

![igMesh components for information and file access, mesh properties, adjacency and boundaries, mapping, measurement and utilities.](../graphics/overview_img.png)

## Building from source

Use Visual Studio on Windows or Ninja and the .NET 8 SDK on Apple silicon Macs.

### Prepare the source

Install Git and CMake. Start with a fresh checkout. The [presets](../GeoSharPlusCPP/CMakePresets.json) expect a `vcpkg` directory at the repository root.

```sh
git clone https://github.com/xarthurx/igMesh.git
cd igMesh
git clone https://github.com/microsoft/vcpkg.git vcpkg
git -C vcpkg checkout 5dfa11cf88a8da8877b54fcbc5f6db78bc13f75a
```

This revision matches the [vcpkg manifest](../GeoSharPlusCPP/vcpkg.json). During configuration, vcpkg installs Eigen, libigl and FlatBuffers. CMake uses `flatc` to generate the C++ and C# files in `generated/GSP_FB/`.

### Windows x64 · Complete plug-in

Use Visual Studio 2026 with **Desktop development with C++**, the .NET 8 SDK and [CMake 4.2 or later](https://cmake.org/cmake/help/latest/generator/Visual%20Studio%2018%202026.html). Open Developer PowerShell for Visual Studio in the repository root.

```powershell
.\vcpkg\bootstrap-vcpkg.bat
$env:VCPKG_ROOT = (Resolve-Path .\vcpkg).Path
$build = Join-Path $PWD 'GeoSharPlusCPP\build'
$flatc = Join-Path $build 'vcpkg_installed\x64-windows\tools\flatbuffers\flatc.exe'
cmake -S GeoSharPlusCPP -B $build -G 'Visual Studio 18 2026' -A x64 `
  -DVCPKG_TARGET_TRIPLET=x64-windows "-Dflatbuffers_FLATC_EXECUTABLE=$flatc"
cmake --build $build --config Release --target GeoSharPlusCPP
MSBuild igMesh.slnx /restore /p:Configuration=Release /p:Platform=x64
```

The Visual Studio generator creates `GeoSharPlusCPP/build/GeoSharPlusCPP.vcxproj`, which `igMesh.slnx` references. The [pre-build script](../scripts/prebuild.ps1) copies the native DLL. The [post-build script](../scripts/postbuild.ps1) collects `igm.gha` and its dependencies in `bin/Release/net8.0/`.

### macOS on Apple silicon · Complete plug-in

Install the Xcode Command Line Tools, Ninja, CMake 3.31 or later and the .NET 8 SDK. Start in the repository root.

```sh
./vcpkg/bootstrap-vcpkg.sh
cd GeoSharPlusCPP
cmake --preset macos-default
cmake --build --preset macos-release
cd ..
dotnet build igm/igm.csproj -c Release -f net8.0
```

CMake builds `GeoSharPlusCPP/build/libGeoSharPlusCPP.dylib` and copies it into `cppPrebuild/`. MSBuild copies the library beside `igm.gha` in `igm/bin/Release/net8.0/`. If MSBuild warns that the native library is missing, build the C++ project first.

After you install or update the plug-in, restart Rhino. Open `igLibInfo` in Grasshopper to check the version and the library path. Keep only one installation active.

### Windows x64 · Native library only

Install Ninja and CMake 3.31 or later. Use a separate checkout if you already configured `GeoSharPlusCPP/build` with Visual Studio. Ninja does not create the `.vcxproj` file for the solution.

**Windows x64** requires the Visual C++ tools. Start in the repository root in an x64 developer shell.

```powershell
.\vcpkg\bootstrap-vcpkg.bat
cd GeoSharPlusCPP
cmake --preset windows-default
cmake --build --preset windows-release
```

The output is `GeoSharPlusCPP/build/GeoSharPlusCPP.dll`.

### Package a local Windows build

Start in the repository root after the complete Windows build. Use a fresh output directory with `igm.gha`, its DLLs, `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`. Run `spec` once to create `manifest.yml`. Check the package name and version before you run `build`.

```powershell
$yak = "$env:ProgramFiles\Rhino 8\System\Yak.exe"
Set-Location .\bin\Release\net8.0
& $yak spec
Get-Content .\manifest.yml
& $yak build --platform win
```

A `v*` tag starts the [release workflow](workflows/build-release.yml). It combines the Windows DLL and macOS library with the managed plug-in. It publishes the resulting `any` package to Yak and GitHub Releases.

### Component icons

Edit the [SVG files](../graphics/icons) and follow the [icon export guide](../scripts/icons/README.md). Run `python scripts/icons/generate.py --check` to compare the PNGs with their sources. Only the icon tools require Python.

## Feedback and feature requests

[Open an issue](https://github.com/xarthurx/igMesh/issues/new/choose) to report a problem or request a component. Describe the input mesh and the result you need. For a bug report, include your Rhino and igMesh versions and a small example if possible.

The roadmap includes a half-edge data structure, vector fields on edges and mesh parameterization. Other areas of interest include finite element analysis and tetrahedral meshes. Version 0.2 introduced [Shape-Up](https://lgg.epfl.ch/publications/2012/shapeup/index.php) planarization and geodesic distance calculations with the heat method.

## Acknowledgments and license

The name igMesh comes from “I Get a Mesh…” and “Igl-Grasshopper Mesh.” Many components use [libigl](https://libigl.github.io/) through a C# interface to native C++ code. Thanks to the libigl developers for their help and to the [openNURBS](https://github.com/mcneel/opennurbs) contributors.

Version 0.6.4 introduces the [igMesh Noncommercial License](../LICENSE). You can use, modify and share igMesh for noncommercial purposes at no cost.

Commercial use requires prior written permission. This includes internal business use, paid client work, and use in commercial products or services. [Request permission on GitHub](https://github.com/xarthurx/igMesh/issues/new?title=Commercial%20license%20request). Keep confidential details out of public issues.

Earlier releases retain their original terms, including [GPLv3 for 0.6.3](https://github.com/xarthurx/igMesh/blob/v0.6.3/.github/LICENSE). See the [third-party notices](../THIRD-PARTY-NOTICES.txt) for dependencies.

## Credit and citation

If you use igMesh in a publication, please cite [Zhao Ma](https://beyond-disciplines.com) and the version you used. See the [Zenodo record](https://doi.org/10.5281/zenodo.6499203) for citation details.

```bibtex
@software{ig-mesh,
  title = {IG-Mesh},
  author = {Zhao Ma},
  url = {https://github.com/xarthurx/igMesh},
  doi = {10.5281/zenodo.6499203},
  version = {0.6.4},
  year = {2026}
}
```
