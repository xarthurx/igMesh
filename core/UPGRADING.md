# Upgrade notes

`gsp.py update` prints the sections of this file for each version between the
old core and the new core. Each section is a procedure. Do the steps in the
given sequence.

## 2.4.0

### Sanitizer steps

After `gsp.py update` copies core 2.4.0, follow these steps.

1. On macOS, run `python3 core/tools/gsp.py check`.
2. If a sanitizer reports a defect, read the call name and the source line in
   the report. Fix a defect in the plugin code. A failed assertion in a
   library means the function did not check a precondition before the call.
   Add that check in the function.
3. If the report names code from a dependency that the plugin cannot change,
   add a narrow entry to `native/sanitizer-ignorelist.txt`. Follow the rule in
   `core/AGENTS.md`.
4. Expect the macOS job in CI to take longer. It builds the native library a
   second time and replays the recorded and changed inputs.
5. The core update needs no plugin file change. Do not change
   `native/CMakeLists.txt` to enable the sanitizer steps.

The sanitizer build uses AddressSanitizer and UndefinedBehaviorSanitizer. It
also enables assertions with `-UNDEBUG`.

A replay run uses one worker for all calls until a call stops it or times out.
Successful calls share cache values while their worker runs. If a call stops
the worker or times out, replay reports the call and starts a replacement
worker with empty caches for the next call.

### Install test

`core/tools/gsp_install_test.py` is new. It runs the install test of a plugin:
Grasshopper loads the installed package, and it opens and solves the `.gh`
files that earlier versions of the plugin saved. The test needs Rhino 8.

1. Add `tests/compat/install-test.json` with the Yak package name and the
   Grasshopper library ID of the plugin. `core/AGENTS.md` gives the format.
2. Put `.gh` files that earlier versions of the plugin saved in
   `tests/compat/`.
3. Before the next release, install the package of the CI run. Then run
   `python3 core/tools/gsp_install_test.py run --version X.Y.Z`.
4. After the release, install the package from the package server. Then run
   the command again.

### Start Rhino for one run

`gsp_rhino.py` and `gsp_install_test.py` have the new option `--start-rhino`.
With this option, the tool starts a Rhino for the run and closes it at the
end. If a Rhino is open, the tool starts no Rhino and stops with exit code 3.
Without the option, the tools use the Rhino that is open, as before.

## 2.3.1

`AddMesh(mesh, prefix, MeshFaces.Triangles)` now gives triangle rows when Rhino
does not convert a quad. Core 2.3.0 gave the error text
`MeshFaces.Triangles cannot split quad faces; the caller must give triangles.`
A mesh that worked with core 2.3.0 keeps its rows.

If input face `f` stays a quad row `(a, b, c, d)` after Rhino conversion, use
one triangle `(b, c, d)` when `a == b`, `(c, d, a)` when `b == c`, or
`(a, b, c)` when `d == a`, if the face has exactly three different indices.
For any other unconverted quad, if `b == d` and `a != c`, use `(a, b, d)` and
`(b, c, d)`. In all other cases, use `(a, b, c)` and `(a, c, d)`. Keep the
first row at the input face index. Append second rows after all first rows, in
input face order. The equal-diagonal rule from core 2.3.0 applies only to quads
that Rhino split.

In triangle mode, `AddMesh` reports one warning when Rhino leaves one or more
quad rows unconverted. Let `N` be the number of unconverted quads, `K` the
number that gives one row, and `M` the number that gives two rows. `N = K + M`.
The warning uses one to three sentences. Its first sentence is:

- `Rhino cannot split 1 quad face of the mesh into triangles: the face has a repeated vertex, or its opposite corners are at the same place.` when `N = 1`.
- `Rhino cannot split {N} quad faces of the mesh into triangles: each face has a repeated vertex, or its opposite corners are at the same place.` when `N > 1`.

Add this sentence only when `K > 0`:

- `1 face has three different vertices and is used as one triangle.` when `K = 1`.
- `{K} faces have three different vertices, and each is used as one triangle.` when `K > 1`.

Add this sentence only when `M > 0`:

- `1 face has no area, and its triangles have no area.` when `M = 1`.
- `{M} faces have no area, and their triangles have no area.` when `M > 1`.

After `gsp.py update` copies core 2.3.1, follow these steps.

1. Find each function that declares `.triangles()`. A function can now receive
   a row with a repeated index from a quad. It could already receive a repeated
   index from a triangle face, such as `(a, a, c)`. Replace any test that
   expects the old error with row and source-map expectations.
2. Call `mesh.TriangleSourceFaces()` without a `mesh.Faces.QuadCount`
   condition. This method returns the identity map when the mesh has no quad
   row.
3. Compare triangle rows with `gsp.triangulated_mesh(mesh)`. Compare source
   face indices with `gsp.triangle_source_faces(mesh)`.
4. If a test compares the warnings from the original quad mesh with the
   warnings from `gsp.triangulated_mesh(mesh)`, add the `AddMesh` warning to
   the expected warnings when Rhino leaves one or more quad rows unconverted.
   The harness helper does not report this warning.
5. Run `python3 core/tools/gsp.py check`. Then run the Rhino test.

## 2.3.0

`AddMesh(mesh, prefix, MeshFaces.Triangles)` splits a quad along a-c if its
two diagonals have the same length within a tolerance. All other quads keep
the split of Rhino. The quads of a sphere, a cylinder or a regular grid have
equal diagonals. In core 2.2.0, rounding selected the diagonal of such a
quad, and the results changed when the mesh moved. The native code, the
bundle format and the case files do not change.

The diagonal lengths `p` and `q` are equal if
`abs(p - q) < max(1e-6 * max(p, q), 4 * step)`. `step` is `m * 2^-52` for
double-precision vertices and `m * 2^-23` for single-precision vertices. `m`
is the largest absolute coordinate of the four vertices. A quad with a
diagonal of length 0 keeps the rows of Rhino.

`TriangleSourceFaces` maps an appended row to a quad (a, b, c, d) only if the
two rows are (a, b, c) and (a, c, d), or (a, b, d) and (b, c, d). Core 2.2.0
compared the vertex sets only. It could give an appended row to a degenerate
quad that shares three vertices with the next split quad.

After `gsp.py update` copies core 2.3.0, follow these steps.

1. Find each function that declares `.triangles()`. Its results can change
   for a mesh that has a quad with equal diagonals. The results for a
   triangle mesh and for all other quads do not change.
2. If `tests/rhino_smoke.py` compares with a duplicate after
   `Faces.ConvertQuadsToTriangles()`, use `gsp.triangulated_mesh(mesh)` as
   the reference. Use `gsp.triangle_source_faces(mesh)` as the reference for
   the source-face map.
3. Update the expected arrays in `tests/rhino_smoke.py` for meshes that have
   a quad with equal diagonals.
4. If the plugin tells its users how it splits a quad, add the rule to that
   text and to the change notes.
5. Run `python3 core/tools/gsp.py check`. Then run the Rhino test.

## 2.2.0

After `gsp.py update` copies core 2.2.0, follow these steps.

1. Find each function that declares `.triangles()`. Results can change for a
   mesh with quads. Triangle mesh results do not change.
2. Check each quad result against a duplicate after
   `Faces.ConvertQuadsToTriangles()`. Rhino splits each quad along its shorter
   diagonal. If both diagonals have equal length, Rhino uses a-c. The first
   triangle keeps the input face index. Rhino appends the second triangle
   after the last face. A degenerate quad can keep one triangle and have no
   appended row.
3. If an output index names a face of the input mesh, map each triangle row
   with `mesh.TriangleSourceFaces()` when `mesh.Faces.QuadCount > 0`. Keep an
   index that names a row of a triangle list as a triangle row index.
4. Update the expected arrays in `tests/rhino_smoke.py` for meshes with quads.
   The triangle rows can change order.
5. Run `python3 core/tools/gsp.py check`. Then run the Rhino test.

## 2.1.0

The Rhino test harness accepts more input types, and it loads the managed
assemblies of the plugin package, for example the assemblies of NuGet
packages. The native code, the C# code and the bundle format do not change.

1. Find each place in `tests/rhino_smoke.py` that builds its own Grasshopper
   parameter for a `Rectangle3d`, an `Interval` or an object of the plugin.
   Give the value to `plugin.solve()` instead. A value of a type that
   `core/AGENTS.md` does not list goes in a generic parameter
   (`Param_GenericObject`).
2. Run `python3 core/tools/gsp.py check`. Then run the Rhino test.
   `check_components` reports each managed assembly of `artifacts/plugin/`
   and fails if one does not load.

## 2.0.0

Version 2 is a new design. It is not compatible with version 1. A plugin moves
to version 2 with the procedure in this section. The last version 1 release is
the tag `v1.1.0`.

### What changed

| Version 1 | Version 2 |
|-----------|-----------|
| One `DllImport` pair for each function and platform | One exported function, `gsp_call`. `gsp.py interface` writes typed methods in `NativeApi`. |
| FlatBuffers schemas, `flatc` and generated code | Bundles: named numeric arrays. Each function declares its inputs and its outputs in its signature. No schema compiler. |
| A function validates its input, or it does not | The core validates each call against the signature: types, shapes, indices, value ranges, finite values, and the list count and values of a list of integer lists. |
| A function gives a result or fails | A function can also add warnings with `out.warn`. A value that it cannot compute is NaN or infinity. `GspComponent` shows each warning on the component. |
| `GeoSharPlusNET.dll`, `GeoSharPlusCPP.dll` and `Google.FlatBuffers.dll` in each plugin | The C# core is compiled into the plugin assembly. The native library has a name that the plugin selects. |
| A function returns `bool`. It gives no message. | A call returns a status and a message. A C++ exception does not leave the library. |
| C# releases native buffers with `Marshal.FreeCoTaskMem` | The native library releases its buffers. C# code does not see them. |
| The plugin edits its copy of the core files | `core/` is read-only. `gsp.lock` records its hashes. |
| `scripts/sync-upstream.ps1` | `python3 core/tools/gsp.py update` |
| The core needs vcpkg, Eigen, libigl and FlatBuffers | The core has no dependency. The plugin adds its own dependencies. |
| No test of the functions of a plugin | Case files replay each function on Windows and macOS. Generic tests check threads and bad input. |
| No list of the native functions | The tool writes `INTERFACE.md` and `plugin/NativeApi.g.cs` from the signatures. |

### Procedure: move a version 1 plugin to version 2

Do the work on a branch. Keep the version 1 folders until the first `check`
passes. Delete them only after that check.

1. Get a checkout of GeoSharPlus at the tag `v2.0.0`. This procedure calls its
   path `<gsp>`.
2. Install the core. Run this command in the root of the plugin repository:
   `python3 <gsp>/core/tools/gsp.py --root . update --from <gsp>`
   The command creates `core/` and `gsp.lock`.
3. Create `Directory.Build.props` in the root. Set `GspNativeName` to a name
   that no other plugin uses, for example `IgMeshNative`.
4. Copy `<gsp>/native/CMakeLists.txt`,
   `<gsp>/native/CMakePresets.json` and
   `<gsp>/native/cmake/FindOrFetchEigen.cmake` to the matching paths in
   `native/`. `CMakeLists.txt` includes this CMake file. Change the target name
   to the value of `GspNativeName`. Move the C++ sources of the plugin to
   `native/src/`.
   If the plugin uses vcpkg:
   - Set the environment variable `VCPKG_ROOT` to the vcpkg checkout.
   - Put `native/vcpkg.json` in manifest mode. Include a `builtin-baseline`.
     Remove `flatbuffers` from the dependencies.
   - In each configure preset, set
     `CMAKE_TOOLCHAIN_FILE` to
     `$env{VCPKG_ROOT}/scripts/buildsystems/vcpkg.cmake`.
   - Set `VCPKG_TARGET_TRIPLET` to `arm64-osx` for macOS or
     `x64-windows-static-md` for Windows.
   - Remove the `FindOrFetchEigen.cmake` include from
     `native/CMakeLists.txt`. Add `find_package(Eigen3 CONFIG REQUIRED)` and
     `find_package(libigl CONFIG REQUIRED)`. Link `Eigen3::Eigen` and
     `igl::igl_core` to the native target.
   For a plugin without vcpkg, keep the copied `FindOrFetchEigen.cmake` include.
   This helper finds Eigen 3 or downloads it if it is not installed.
5. Convert each exported C++ function. Use the first table below. Declare
   each input and each output in the signature. `core/AGENTS.md` has the table
   of the declarations. Build the native library with the platform preset.
   Run `python3 core/tools/gsp.py interface`. It writes `INTERFACE.md` and
   `plugin/NativeApi.g.cs`.
6. Convert the C# code. Use the second table below and call the generated
   method in `NativeApi` from each component. Delete the classes that
   contain `DllImport` declarations. If a version 1 component keeps a native
   handle or a mesh in a `static` field, remove the field. All instances of
   the component share a `static` field, so two instances on one canvas can
   use the data of each other. The core cache replaces the field: the
   component sends its inputs in each call.
7. Change the plugin project file:
   - Remove the reference to `GeoSharPlusNET` and to `Google.FlatBuffers`.
   - Set `GspRhino` and `GspGrasshopper` to `true`.
   - Set `GspPackageDir` to `artifacts/plugin/` in the repository root.
   - Add `<Import Project="../core/cs/Gsp.targets" />` as the last element.
   - Remove the build steps and the scripts that copy the native library.
8. Create the test project in `tests/` from `<gsp>/tests/`. Delete the example
   tests and the example case files that the copy brings. Write a test for
   each function and record its case file. `core/AGENTS.md` gives the
   procedure.
9. Run `python3 core/tools/gsp.py check`. Do not delete the version 1 files
   until this first check passes.
10. Delete the version 1 folders and files: `GeoSharPlusCPP/`,
   `GeoSharPlusNET/`, `generated/`, `cppPrebuild/`,
   `scripts/sync-upstream.ps1` and `UPSTREAM_FILES.md`.
11. Run `python3 core/tools/gsp.py check` again. All steps must pass after the
    version 1 files are gone.
12. Write `tests/rhino_smoke.py` from `<gsp>/tests/rhino_smoke.py`, with one
    test for each component. Start Rhino 8 and run
    `python3 core/tools/gsp_rhino.py`. Do this on Windows and on macOS.
    `core/AGENTS.md` has the rules.

#### C++ changes

| Version 1 | Version 2 |
|-----------|-----------|
| `GSP_API bool GSP_CALL name(const uint8_t* inBuffer, int inSize, uint8_t** outBuffer, int* outSize)` | `GSP_FUNCTION("<plugin>.<name>", in, out, <parameters>)` |
| `GS::deserializeMesh(buffer, size, mesh)` | Declare `gsp::input_mesh()`. Read with `gsp::read_mesh(in)`. Use `gsp::map(mesh.V)` for a view or `gsp::to_eigen<Eigen::MatrixXd>(mesh.V)` for a copy. |
| `GS::deserializePointArray(...)` | Declare `gsp::input_points("P")`. Read with `in.f64("P", 3)`. |
| `GS::deserializeNumberArray(...)` | Declare `gsp::input("values", gsp::f64).cols(1)`. Read with `in.f64("values")`. |
| An array of vertex indices | Declare `gsp::input("indices", gsp::i32).cols(1).index_of("V")`. Read with `in.i32("indices")`. |
| `GS::deserializeNestedIntArray(...)` | Declare `gsp::input_ragged("lists")`. Read with `in.ragged_i32("lists")`. |
| An added parameter such as `double threshold` | Declare `gsp::input_scalar("threshold", gsp::f64)`. Read with `in.scalar<double>("threshold")`. |
| An added integer size or count such as `count` | Declare `gsp::input_scalar("count", gsp::i32).range(min, max)`. Use `.any_value()` only if every value of the dtype is valid. |
| A parameter `const char* filename` | Declare `gsp::input_string("path")`. Read with `in.str("path")`. |
| `GS::serializeMesh(mesh, *outBuffer, *outSize)` | Declare `gsp::output_mesh()`. Write with `gsp::add_mesh(out, V, F)`. |
| Two or more output buffers | Two or more declared outputs in `out` |
| `return false;` | `throw gsp::Error("<what is wrong, with the values>")` |
| A global cache and a handle that C# keeps | A `gsp::Cache` in the function. C# sends the inputs again in each call. |
| Random numbers without a seed | Declare `gsp::input_scalar("seed", gsp::i64).any_value()`. Make a new generator from the seed in each call. |

Version 1 functions did not validate the vertex indices of the faces. In
version 2, `gsp::input_mesh()` and `index_of` make the core validate them
before the function runs. The examples in `native/src/` show the declarations.

#### C# changes

| Version 1 | Version 2 |
|-----------|-----------|
| `Bridge.Function(buffer, buffer.Length, out IntPtr p, out int n)` | `NativeApi.MeshCentroid(mesh)`; the generated method builds the bundle and calls native code. |
| `Wrapper.ToMeshBuffer(mesh)`, `Wrapper.ToPointArrayBuffer(points)`, `Wrapper.ToDoubleArrayBuffer(values)` | Pass the typed inputs to `NativeApi.<Method>(...)`. |
| `Wrapper.FromMeshBuffer(bytes)`, `Wrapper.FromPointArrayBuffer(bytes)` | Read typed properties from the result, such as `result.Mesh` or `result.Centroid`. |
| `Marshal.Copy`, `Marshal.FreeCoTaskMem`, `MarshalHelper.CopyAndFree` | Delete these calls. The generated method reads the output. |
| `if (!success) ...` | The generated method throws `GspException`. `GspComponent` shows it as a component error. |

### Differences in behaviour

Examine each of these differences when you compare results with version 1.

- **Vertex precision.** Version 1 read mesh vertices as single-precision
  values (`mesh.Vertices[i]`). Version 2 reads double-precision values. Results
  can be different after the seventh digit.
- **Quads.** `AddMesh` writes 3 columns when all faces are triangles. It writes
  4 columns when a mesh has a quad. A triangle in 4 columns is the row
  (a, b, c, c). Generated methods use `MeshFaces.Quads` for `.quads()` and
  `MeshFaces.Triangles` for `.triangles()`.
- **Vertex order.** `Wrapper.FromMeshBuffer` called `Mesh.Compact()`, which
  can remove vertices. `GetMesh` keeps each vertex and its index.
- **Errors.** A version 1 function that failed returned `false`. A version 2
  function gives a message. Change the code that tested for `null` results.
- **Values that are not finite.** The core rejects NaN and infinity in each
  `f64` and `f32` input and output. Add `.any_value()` to the declaration of
  an output that can have these values, for example a curvature at a
  degenerate vertex. Add `.any_value()` to the declaration of an input
  that permits them.
- **Inputs that are not declared.** The core rejects an input array that the
  signature does not have. Send only the declared arrays.
- **State between calls.** A version 2 function gives the same output for the
  same input. A function that kept a handle or used random numbers without a
  seed must change. The table of the C++ changes has the two replacements.
- **Package content.** `gsp.py check-package` fails if the package contains an
  assembly that Rhino supplies, for example `Ed.Eto.dll`, or a version 1 file.
