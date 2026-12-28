# GeoSharPlus core: rules for agents

Read this file before you change native code, bridge code or tests in a
repository that contains this `core/` directory. `core/SPEC.md` is the exact
contract for the binary format, the C ABI and the function signatures.

## The model

The plugin has one native library and one .NET assembly. The .NET assembly
calls the native library through one exported function, `gsp_call`. Each call
sends one bundle and receives one bundle. A bundle is a set of named numeric
arrays.

Each native function declares its inputs and its outputs. This declaration is
the signature of the function. The core validates each call against it before
your code runs, and it validates the result after your code returns.

You never write `extern "C"`, `DllImport`, marshalling code or code that
releases native memory. You write a C++ function with `GSP_FUNCTION`.
Grasshopper components call a generated method in `NativeApi`.

## Layout of a plugin repository

| Path                    | Owner    | Content                                          |
|-------------------------|----------|--------------------------------------------------|
| `core/`                 | Upstream | This directory. Do not edit it.                  |
| `gsp.lock`              | Tool     | Version and hashes of `core/`.                   |
| `INTERFACE.md`          | Tool     | The signatures of all native functions.          |
| `plugin/NativeApi.g.cs` | Tool     | Typed C# methods for the native functions.       |
| `Directory.Build.props` | Plugin   | `GspNativeName`: the name of the native library. |
| `native/`               | Plugin   | C++ functions and `CMakeLists.txt`.              |
| `plugin/`               | Plugin   | The Grasshopper plugin (C#).                     |
| `tests/`                | Plugin   | Tests (C#), case files in `tests/cases/`, and the Rhino test. |
| `artifacts/`            | Build    | Build output. Git ignores it.                    |

`python3 core/tools/gsp.py verify` fails if a file in `core/` is different
from `gsp.lock`. If the core has a defect, correct it in the upstream
repository and then run `gsp.py update`.

## Rules for native functions

1. Define each function with
   `GSP_FUNCTION("<plugin>.<name>", in, out, <parameters>)`. Use lowercase
   letters, digits and `_` in the name.
2. Declare each input and each output as a parameter. The core rejects an
   input array that is not declared, and it rejects an output array that is
   not declared.
3. Put each condition that a declaration can express into the declaration:
   the dtype, the column counts, `rows_of`, `index_of`, value ranges and the
   mesh kind. The core then rejects a bad input before your code runs.
4. Reject an input only if the function cannot give a correct result for any
   part of it, or if the input can crash native code. If only part of the
   result is undefined, compute the defined parts and mark each undefined
   value with NaN or infinity. Declare `.any_value()` on that output. Add a
   warning with the number of undefined values and the reason. Do not use 0
   or another valid-looking value for an undefined value. Add one warning for
   each cause, with the number of affected values. Do not add one warning for
   each value.
5. Do not catch exceptions to hide them. The dispatcher catches all
   exceptions and returns them to C# as an error.
6. Do not use global variables or static variables that a call can change.
   The one exception is a `gsp::Cache`. Two threads can run the same function
   at the same time.
7. Make each function deterministic: the same input gives the same output.
   If a function needs random numbers, declare a seed as an input and make a
   new generator from the seed in each call.
8. Do not keep a pointer or a view from `in` after the function returns.
9. Do not call `exit`, `abort` or `std::terminate`. Do not write to `stdout`.
10. Use the conventions in `core/SPEC.md` section 4 for scalars, strings,
    points, meshes and lists of integer lists.
11. Before you call a library function, read its source code and list its
    preconditions. Many libraries check them with `assert()`, which is off in
    Release builds. Put each precondition that the declaration can express in
    the declaration. Check the other preconditions in the function before the
    call. See Sanitizer steps for the assertion checks in this build.
12. If an output has one row for each input vertex, face, edge or query point,
    declare `.rows_of()`. If its layout prevents this declaration, change the
    layout. For triangle corner normals, use `corner0`, `corner1` and
    `corner2`, each with `.rows_of("F")`. If a function needs triangles,
    declare `.triangles()`. A face row has four indices. A triangle row has
    `c == d`. A quad row has `c != d`. If the mesh has a quad row, `AddMesh`
    converts a duplicate with `Faces.ConvertQuadsToTriangles()`. Rhino splits
    a quad (a, b, c, d) along its shorter diagonal. If the two diagonals have
    the same length within a tolerance, `AddMesh` splits the quad along a-c.
    The quads of a sphere, a cylinder or a regular grid have equal diagonals.
    For such a quad, rounding selects the diagonal that Rhino finds shorter,
    and the split changes when the mesh moves.
    The diagonal lengths `p` and `q` are equal if
    `abs(p - q) < max(1e-6 * max(p, q), 4 * step)`. `step` is `m * 2^-52` for
    double-precision vertices and `m * 2^-23` for single-precision vertices.
    `m` is the largest absolute coordinate of the four vertices. A diagonal
    with length 0 does not count as a tie: the quad keeps the rows of Rhino.
    A degenerate quad that Rhino converts to one triangle has no appended
    row. If Rhino leaves row `f` as a quad row, use the input face
    `(a, b, c, d)`. If it has exactly three different
    indices and an equal adjacent pair, use one triangle: `(b, c, d)` for
    `a == b`, `(c, d, a)` for `b == c`, or `(a, b, c)` for `d == a`. In all
    other cases, if `b == d` and `a != c`, use `(a, b, d)` and `(b, c, d)`.
    Otherwise, use `(a, b, c)` and `(a, c, d)`. Keep the first row of each
    input face at row `f`. Append all second rows after the first rows, in
    input face order. Merge Rhino's appended rows and the rows from this rule
    in that order. Apply the equal-diagonal rule only to a quad that Rhino
    split. Use `TriangleSourceFaces` to map each triangle row to its input
    face. An output with `.rows_of("F")` has one row for each triangle row
    that the function receives. With no quad row, `AddMesh` keeps the
    existing face rows and `TriangleSourceFaces` returns the identity map. In triangle mode,
    `AddMesh` reports one warning through `CallWarningContext.Report` if one
    or more quad rows stay unconverted. Let `N` be the total, `K` the count
    that gives one row, and `M` the count that gives two rows. Then `N = K + M`.
    Sentence 1 reports `N`. Add sentence 2 only when `K > 0`, and sentence 3
    only when `M > 0`. The warning text is:

    - For `N = 1`: `Rhino cannot split 1 quad face of the mesh into triangles: the face has a repeated vertex, or its opposite corners are at the same place.`
    - For `N > 1`: `Rhino cannot split {N} quad faces of the mesh into triangles: each face has a repeated vertex, or its opposite corners are at the same place.`
    - For `K = 1`: `1 face has three different vertices and is used as one triangle.`
    - For `K > 1`: `{K} faces have three different vertices, and each is used as one triangle.`
    - For `M = 1`: `1 face has no area, and its triangles have no area.`
    - For `M > 1`: `{M} faces have no area, and their triangles have no area.`
13. Add `.any_value()` to an input only if NaN or infinity has meaning for the
    function, such as a missing scalar. Do not add it to a mesh or to points to
    handle invalid geometry. The core rejects non-finite values with a message
    that names the array, row and column. Rhino gives finite coordinates.
14. Support the coordinate magnitudes that Rhino models use, up to about
    `1e15`. Translate and scale coordinates to keep precision, for example for
    a mesh far from the origin. Do not add arithmetic only for larger values.
    If a computed value is not finite, set it to NaN or infinity and add a
    warning.
15. Set `stable: false` only for a test of an exact degeneracy or a deliberate
    floating-point range limit. For example, test coordinates near the largest
    double only when a one-ULP change decides whether a result overflows. Give
    the reason in a comment beside the call.

### Parameters

| Declaration | Arrays | The core checks |
|---|---|---|
| `gsp::input("S", gsp::f64).cols(1)` | `S` | dtype, column count, finite values |
| `gsp::input("M", gsp::f64).shape(4, 4)` | `M` | dtype, exact shape, finite values |
| `gsp::input_points("P")` | `P` | `f64`, 3 columns, finite values |
| `gsp::output_points("P")` | `P` | `f64`, 3 columns, finite values |
| `gsp::input_vectors("N")` | `N` | `f64`, 3 columns, finite values |
| `gsp::output_vectors("N")` | `N` | `f64`, 3 columns, finite values |
| `gsp::input_transform("M")` | `M` | `f64`, 4 x 4, finite values |
| `gsp::output_transform("M")` | `M` | `f64`, 4 x 4, finite values |
| `gsp::input_scalar("count", gsp::i32)` | `count` | dtype, 1 x 1. An `i32` or `i64` input scalar also needs `.range(min, max)` or `.any_value()`. |
| `gsp::input_bool("flip")` | `flip` | `u8`, 1 x 1 |
| `gsp::input_string("label")` | `label` | `u8`, 1 column |
| `gsp::input_ragged("groups")` | `groups.values`, `groups.offsets` | `i32`, the rules for the offsets |
| `gsp::input_mesh()` | `V`, `F` | `V` is `f64` n x 3 and finite. `F` is `i32` with 3 or 4 columns. `.triangles()` requires 3 columns. `.quads()` requires 4 columns. Each index in `F` is a row of `V`. |

An output has the same declarations with `output` in place of `input`. The
core validates an output with the same rules as an input. If a function can
return NaN or an infinity, add `.any_value()` to that output. If not, the call
fails with the text "the function broke its signature".

Properties that you add to a declaration:

| Property | Meaning |
|---|---|
| `.cols(3)`, `.cols(3, 4)` | The permitted column counts. |
| `.rows(4)`, `.shape(4, 4)` | An exact row count, or an exact shape. |
| `.rows_of("V")` | An array has one row for each row of `V`. A list of integer lists has one list for each row of `V`. |
| `.index_of("V")` | Each value is a row index of `V`, or the declared `.or_none(value)` sentinel. For a list of integer lists, this applies to each list value. |
| `.or_none(value)` | With `.index_of()`, the negative integer value that means no index. It must fit the array dtype. |
| `.range(min, max)` | Each value is within the inclusive minimum and maximum. |
| `.greater_than(min)` | Each floating-point value is greater than the minimum. |
| `.optional()` | The parameter can be absent. Test it with the name of an array: `in.has("label")`, `in.has("groups.values")` for a list of integer lists, `in.has("V")` for a mesh. |
| `.any_value()` | For floating-point values, NaN and infinity are permitted. A range still checks each finite value. For an `i32` or `i64` input scalar, every value of the dtype is valid. Do not combine it with `.range()`. |
| `.triangles()` | For a mesh: `F` must have 3 columns. |
| `.quads()` | For a mesh: `F` must have 4 columns. A triangle row `(a, b, c, c)` is valid. Do not combine it with `.triangles()`. |

An index output that needs a no-index value uses `i32` or `i64`, `.index_of()`
and `.or_none(-1)`. Do not use `f64` and NaN for an index output.

### Value ranges

Declare a range for every input size, such as a count or an iteration count.
Each `i32` or `i64` scalar input needs `.range(min, max)` or `.any_value()`.
Use a range for a size or a count. Use `.any_value()` only if each value of
the dtype is valid, for example for a seed. Do not use both properties.
`input_bool`, integer arrays, and outputs do not need this rule. The core checks
each input before the function runs and checks each output value after it runs.
Input failures have status 3. Output failures have status 4. The message names
the array, the value, and the declared range.

Choose the maximum from the memory use and run time of the largest supported
call. Add a C++ comment beside each size range. State why its maximum is safe.
Keep a floating-point positive constraint in the declaration with
`.greater_than(0.0)`. Use integer bounds for integer dtypes and floating-point
bounds for `f32` and `f64`. Keep bounds within the dtype limits. An `f32` bound
must be finite and within the `f32` range. An `f64` bound must be finite. Do
not repeat a range check in the function body.

Example:

```cpp
#include <gsp/eigen.h>
#include <gsp/gsp.h>

// Scales the points of a mesh away from a set of fixed vertices.
GSP_FUNCTION("example.scale_free_vertices", in, out,
             gsp::input_mesh(),
             gsp::input("fixed", gsp::i32).cols(1).index_of("V"),
             gsp::input_scalar("factor", gsp::f64).greater_than(0.0),
             gsp::output_points("P").rows_of("V")) {
  const gsp::MeshView mesh = gsp::read_mesh(in);
  const auto fixed = in.i32("fixed");            // each index is valid
  const double factor = in.scalar<double>("factor");
  ...
  gsp::add(out, "P", result);
}
```

`native/src/` in the upstream repository has complete examples.

### A cache

If a function has an expensive step that depends on a part of its input, keep
the result of the step in a `gsp::Cache`. A cache does not change the output
of a function. It only makes a later call faster.

```cpp
#include <gsp/cache.h>

static gsp::Cache<Factorization> cache;                 // inside the function
const auto key = gsp::CacheKey().add(mesh.V).add(mesh.F);
const std::shared_ptr<const Factorization> factorization =
    cache.get_or_make(key, [&] { return factorize(mesh); });
```

- Put each input that the value depends on into the key. A key that does not
  have one of these inputs gives wrong results.
- Do not change a value after `get_or_make` returns it. Other threads use the
  same value.
- Do not pass a handle to a cached value to C#. C# sends the inputs again in
  each call, and the cache finds the value.
- Put validation that depends only on cached inputs inside the cache factory.
  A cache hit then skips that validation. Keep validation that depends on
  other inputs outside the factory.
- If the factory finds a defect that gives a warning, keep the warning text in
  the cached value, and add it with `out.warn` in each call. A call that uses
  the cache must give the same warnings as the first call. `Replay` compares
  them.
- A key keeps a copy of its inputs, and each call compares it. Use a cache
  only for a step that costs much more than a copy of its inputs.
- Do not call `get_or_make` with the same key from the code that makes the
  value. That call waits for itself.

`Replay` can find a missing key input only when two case files differ in that
input and have the same values for the other inputs. For each input in the key,
record at least two cases with the same other inputs and a different value for
that input. A key without `F` needs grids with the same vertices and different
faces. A key without `V` needs grids with the same faces and scaled vertices.

In the igMesh trial, a call with 100,000 vertices took 220 ms when validation
ran before the cache lookup. It took 46 ms when validation moved inside the
factory. Use the cache factory for checks that depend only on cached data.

## Rules for C# code

1. Call each native function through its generated method in `NativeApi`.
   Do not call `Native.Call` or `Native.CallRaw` in plugin code. The interface
   check rejects both calls.
2. Run `python3 core/tools/gsp.py interface` after you change a signature.
   The tool writes `INTERFACE.md` and `plugin/NativeApi.g.cs` from `gsp.describe`.
3. Use the type mapping table below. The generated method builds the bundle,
   calls the native function, and reads each declared output.
4. Convert Rhino geometry with the Rhino extension methods of `Bundle`:
   `AddMesh`, `GetMesh`, `AddPoint`, `GetPoint`, `AddPoints`, `GetPoints`,
   `AddVector`, `GetVector`, `AddVectors`, `GetVectors`, `AddTransform` and
   `GetTransform`.
5. Derive Grasshopper components from `GspComponent` and override `Solve`.
   `GspComponent` shows a `GspException` as a component error and each native
   warning as a component warning. Do not add warning-specific component code.
6. Keep `ExcludeAssets="runtime"` on the `RhinoCommon` and `Grasshopper`
   package references. Rhino supplies these assemblies at run time.
7. Do not change the accessibility of the `Gsp` types. Each plugin compiles
   its own copy of them.

The generated methods use these C# types and bundle operations:

| Signature | C# input and bundle call | C# output and bundle call |
|---|---|---|
| Mesh with 3 face columns | `Mesh`; `AddMesh(mesh, prefix, MeshFaces.Triangles)`. With quads, Rhino converts a duplicate, and a quad with equal diagonals (rule 12) is split along a-c. Use `TriangleSourceFaces` to map each triangle row to its input face. | `Mesh`; `GetMesh(prefix)` |
| Mesh with 4 face columns | `Mesh`; `AddMesh(mesh, prefix, MeshFaces.Quads)` | `Mesh`; `GetMesh(prefix)` |
| Mesh with 3 or 4 face columns | `Mesh`; `AddMesh(mesh, prefix, MeshFaces.Auto)`. Each input face keeps one row. | `Mesh`; `GetMesh(prefix)` |
| Points with one row | `Point3d`; `AddPoint` | `Point3d`; `GetPoint` |
| Points with any row count | `IReadOnlyList<Point3d>`; `AddPoints` | `Point3d[]`; `GetPoints` |
| Vectors with one row | `Vector3d`; `AddVector` | `Vector3d`; `GetVector` |
| Vectors with any row count | `IReadOnlyList<Vector3d>`; `AddVectors` | `Vector3d[]`; `GetVectors` |
| Transform | `Transform`; `AddTransform` | `Transform`; `GetTransform` |
| Scalar `f64`, `f32`, `i32`, `i64` | `double`, `float`, `int`, `long`; `Add` | same type; `GetDouble`, `GetFloat`, `GetInt`, `GetLong` |
| Boolean | `bool`; `Add` | `bool`; `GetBool` |
| String | `string`; `Add(name, text)` | `string`; `GetString` |
| List of integer lists | `IReadOnlyList<IReadOnlyList<int>>`; `AddRagged` | `int[][]`; `GetRaggedInts` |
| Other array with one column count | `T[]`; `Add(name, data, rows, columns)` | `T[]`; `Get<T>s(name, columns)` |
| Other array with several or any column counts | `T[]` and an `int` column count; `Add(name, data, rows, columns)` | `T[]` and an `int` column property; `Get<T>s(name)` and `Cols(name)` |

For `MeshFaces.Triangles`, a mesh with a quad row uses Rhino's
`ConvertQuadsToTriangles()` rows from a duplicate. A split quad whose
diagonals are equal within the tolerance of rule 12 gets the a-c rows. If a
row stays a quad row after conversion, apply rule 12 to that input face.
`TriangleSourceFaces` returns the input face index for each triangle row.
Keep the first row of each input face at its face index. Put second rows after
all first rows, in input face order. With no quad row, do not convert a
duplicate and return the identity source map.

For an array with one column count, the method infers rows from the array
length. It throws `ArgumentException` if the length is not a multiple of the
column count. For other arrays, the method takes an `int <parameter>Columns`
input. The result has an `int <Property>Columns` property. `T` is `double`,
`float`, `int`, `long` or `byte` for `f64`, `f32`, `i32`, `i64` or `u8`.
Optional inputs are nullable and follow required inputs. The method adds an
optional input only when it has a value. An optional output is nullable and
has a value only when its arrays are present.

Example:

```csharp
NativeApi.MeshCentroidResult result = NativeApi.MeshCentroid(mesh);
Point3d centroid = result.Centroid;
double area = result.Area;
```

## Procedure: add a native function

1. Write the function in a `.cpp` file in `native/src/`, with its signature.
   If the file is new, add it to `native/CMakeLists.txt`.
2. Build the native library. Use the preset `macos` or `windows`.
   `cd native && cmake --preset macos && cmake --build --preset macos`
3. Write the interface and typed C# methods, and read the entry of your function.
   `python3 core/tools/gsp.py interface`
4. Write a test in `tests/`. Call the function with a small input through
   `GspCase.Call(function, caseName, input)`.
5. Assert a result that you know from a different source: an analytic value,
   an invariant, or a second implementation.
6. Run the test until it passes. Then record the case files. A run that
   records skips the five generic tests.
   `GSP_RECORD_DIR="$PWD/tests/cases" dotnet test tests`
7. Run `dotnet test tests` again without the variable. The generic tests now
   use the new case files. Add `INTERFACE.md` and the new files in
   `tests/cases/<function name>/` to the commit.
8. Call the generated method from a component in `plugin/`.
9. Run the acceptance command. All steps must pass.
   `python3 core/tools/gsp.py check`

Keep the input of a case small: a few dozen vertices. A case file is in the
repository. For each input in a cache key, record at least two cases with the
same other inputs and a different value for that input. Assert each result in
its test. The second call of a recording run uses the cache.

## Tests that run for each function

`dotnet test tests` runs your tests and five generic tests. The generic tests
use the case files in `tests/cases/`.

| Test                       | What it proves                                           |
|----------------------------|----------------------------------------------------------|
| `Replay`                   | Each case file gives the recorded output on this platform. The test calls each case three times: with empty caches, then after the other cases in file order, then after the other cases in the opposite order. A result that depends on an earlier call fails. |
| `EachFunctionHasACase`     | Each registered function has one case file or more.      |
| `ThreadsGiveTheSameOutput` | Concurrent calls give the output of one call before them. The threads start with empty caches. |
| `BadInputDoesNotCrash`     | Changed inputs give a result or an error, not a crash and not a call that does not return. |
| `SmallInputChangesGiveSmallOutputChanges` | A one-ULP input change does not cause a large output change. The check skips a case with `__unstable`. |

CI runs the same case files on Windows x64 and macOS arm64. A difference
between the platforms fails `Replay`.

If an output is different on a second platform for a reason that you cannot
remove, name its array in the `loose` argument of `GspCase.Call`. `Replay`
then compares only the dtype and the column count of that array. Random
numbers from a library are such a reason. `ThreadsGiveTheSameOutput` always
compares all values, so each function must be deterministic on one platform.

`SmallInputChangesGiveSmallOutputChanges` changes every seventh value from
index 3 in each multi-row `f64` or `f32` input array by one ULP. It compares
the result with the recorded output and requires the warnings to match. A
failure on a normal input is a numerical defect. Correct the function.

Use `GspCase.Call(..., stable: false)` only to test an exact degeneracy or
a value at a deliberate floating-point range limit. Add a comment beside the
call that says why the case is unstable. The other generic tests still use the
case. A normal input that fails this check needs a function fix, not the
opt-out.

In the igMesh trial, `igmesh.planarize_quads` moved vertices by a large amount
after a one-ULP input change, and it gave different results on Windows and
macOS. Treat this as a numerical defect and correct the planarization function.

Each generic test writes a JSONL trace before and after each native call. A
start event names the test, function, case, pass and thread. If native code
stops the test process, `dotnet test` can print
`[FATAL ERROR] Xunit.Sdk.TestPipelineException` without the case name.
`gsp.py check` then prints every start event that has no matching end event.

Limits of these tests:

- A case file records what the function did. It does not prove that the
  result is correct. Record a case only after the test in step 5 passes.
- In the optimized build, `BadInputDoesNotCrash` finds a crash. It does not
  find a wrong result or a small read outside an array. Declare `index_of` for
  each array of indices. The core then rejects a bad index before your code
  reads it.
- The macOS sanitizer step finds small reads and writes outside arrays and
  undefined behavior that AddressSanitizer or UndefinedBehaviorSanitizer can
  report. It does not compare output values.
- These tests do not run the components. The Rhino test does that.

If you change a function and its output changes on purpose, delete the old
case files of that function and record them again. Say why in the commit
message.

## Sanitizer steps

On macOS, `gsp.py check` builds the native library a second time with
AddressSanitizer and UndefinedBehaviorSanitizer. The sanitizer build uses the
same case files as the optimized build. It sends each recorded input and the
changed inputs below through the C ABI.

The sanitizer build also turns on C++ assertions with `-UNDEBUG`. This enables
assertions in plugin code and in header-only libraries.

A replay run uses one worker for all calls until a call stops it or times out.
Successful calls share cache values while their worker runs. If a call reports
a sanitizer defect, fails an assertion, stops with a signal, or times out,
replay reports the call and starts a replacement worker with empty caches for
the next call. Thus a report can depend on the calls before the reported call.
The replay program sends the case files in sorted sequence, and for each case
file the recorded input first.

A failed assertion in a library means the function did not check a precondition
before the call. Check that precondition in the function before it calls the
library.

AddressSanitizer can find a read or write outside an array. UndefinedBehaviorSanitizer
can find operations such as signed integer overflow. The replay program does
not compare output values. It checks the recorded status and parses each
successful changed output as a bundle.

When a sanitizer reports a defect or an assertion fails, the replay output
names the function, the case file, and the input change. Read the report to
find the source line. Fix a defect in the plugin code.

Run only these steps on macOS with `python3 core/tools/gsp.py sanitize`.
Each native call has a 120 second limit. The replay program accepts
`--timeout-seconds N` when you run it directly.

The replay program sends these changed inputs. Each change replaces one input
entry. The other entries stay as recorded.

- Send no input bundle once for each case.
- For each entry, remove it and send an array with 0 rows.
- For each entry with two rows or more, send only the first half of its rows.
- For each entry, replace `f64` with `i32`, or replace any other type with
  `f64`. Keep the shape and set every value to 0.
- For each `i32` entry with more than one value, set all values to -1, -2, or
  2147483647. Also set the first or last value to -1 or 2147483647. Send one
  more input with each value increased by 1 with wrap.
- For each `i32` entry with one value, set it to -1, 0, and one value larger.
- For each `f64` or `f32` entry with one value or more, set all values to
  NaN, +Infinity, or 0. Also set the first value to NaN.

Put `sanitizer-ignorelist.txt` beside the plugin's `CMakeLists.txt` only for a
report in code from another party that the plugin cannot change. Fix plugin
defects in the plugin code. Put each ignore entry in a section for one check,
such as `[signed-integer-overflow]`. Do not disable AddressSanitizer for a
whole library. Add a comment above each entry that gives its reason.

## The Rhino test

`gsp.py check` does not start Rhino. A second command runs the plugin in
Rhino 8:

```
python3 core/tools/gsp_rhino.py
```

WARNING: Save the work in Rhino before you run this command. The test runs the
native code of the plugin in the Rhino that is open, and native code with a
defect can stop Rhino.

1. Run `python3 core/tools/gsp.py check`. The Rhino test uses the build in
   `artifacts/plugin/`.
2. Start Rhino 8.
3. Run `python3 core/tools/gsp_rhino.py`.
   The command asks Rhino to run `tests/rhino_smoke.py`, waits for the report
   and prints it. The exit code is 0 if all tests passed. The report is
   `artifacts/rhino-test/report.txt`.

`tests/rhino_smoke.py` is a Python 3 script of the plugin. It uses
`core/tools/rhino_harness.py`. The harness loads the plugin, makes its
components and solves a component in a Grasshopper document that is not
shown:

```python
solved = plugin.solve("MeshCentroidComponent", [mesh])
solved.expect_no_messages()
gsp.expect_close(solved.value(1), 6.0, "the area")
```

The first argument of `plugin.solve` is a class name or a component instance.
Give an instance to solve a component after it read saved data with `Read()`.
An input of `plugin.solve` is a value, a list of values, or `None` for an input
without data. A value is a `bool`, an `int`, a `float`, a `str`, a `Mesh`, a
`Point3d`, a `Vector3d`, a `Plane`, a `Line`, a `Rectangle3d`, an `Interval`,
a `Transform`, a `Curve`, a `Brep` or a `System.Drawing.Color`. Any other
object goes in a generic parameter, for example an object that an output of a
plugin component gave. The result has the outputs, and the
`errors`, `warnings` and `remarks` of the component. `solved.paths(i)` gives
the paths of the branches of output `i`.

Rules for `tests/rhino_smoke.py`:

1. Keep the four standard tests of the harness: `check_native_library`,
   `check_components`, `check_mesh_adapter` and `check_input_types`.
2. Add a test for each component. Compare each output with a value that you
   know from a different source.
3. Add one test that makes a native function fail. Assert that the message
   shows as an error on the component.
4. Use a mesh with double-precision vertices and with a quad in one test or
   more. Rhino stores a triangle of such a mesh as the face (a, b, c, c).
5. For a `.triangles()` function on a mesh with quads, compare with the
   result for `gsp.triangulated_mesh(mesh)`. This mesh has the triangle rows
   that the function receives. `gsp.triangle_source_faces(mesh)` gives the
   input face of each row. Do not compare with a duplicate after
   `Faces.ConvertQuadsToTriangles()`: its rows differ for a quad with equal
   diagonals.

The harness loads a copy of the plugin into its own load context. Thus you
can build the plugin again and run the test again without a restart of Rhino,
and the test adds nothing to the Grasshopper ribbon. The context also loads
the managed assemblies in `artifacts/plugin/`, for example the assemblies of
NuGet packages. `check_components` fails if one of them does not load.

Limits of the Rhino test:

- The test does not use the plugin loader of Grasshopper. To test the loader,
  put the files of `artifacts/plugin/` in a new folder in the Libraries folder
  of Grasshopper, start Rhino, and look for the components in Grasshopper.
- The test runs in the Rhino of one machine. Run it on Windows and on macOS.
- CI does not run the test, because the CI machines have no Rhino.

Use `--start-rhino` to start a Rhino for this run:

```
python3 core/tools/gsp_rhino.py --start-rhino
```

If any Rhino process is open, the tool exits with code 3. It starts no Rhino
and does not use the open process. It starts Rhino 8 with the script server,
waits up to 150 seconds for `rhinocode list`, and closes only the process that
it started. If the script stopped Rhino, the tool sends no close request.
After a close request, the tool waits 30 seconds. If Rhino stays open, the
tool reports the process number and exits with code 1. It does not stop Rhino
by force.

On macOS, the tool uses the application folder that contains
`Contents/Resources/bin/rhinocode`. It starts the application with
`open -a <application> --args -nosplash -runscript=_StartScriptServer`.
A Rhino process has `<application>/Contents/MacOS/Rhinoceros` in its command.
The tool sends an Eto quit script with `rhinocode -r <identifier> script
<file>`. Before the start and after the close, it removes
`CoreFxPipe_rhinocode_remotepipe_<process number>` from `TMPDIR` only if that
process does not exist.

On Windows, the tool starts `Rhino.exe /nosplash
/runscript="_StartScriptServer"`. A Rhino process has image name `Rhino.exe`.
The tool runs `rhinocode -r <identifier> command "_-Exit"` to close it.

## The install test

Run the install test before a release with the package from the CI run. Run it
after a release with the package from the package server. Install the package
with Yak before you run the test. The Yak program is
`/Applications/Rhino 8.app/Contents/Resources/bin/yak` on macOS and
`C:\Program Files\Rhino 8\System\Yak.exe` on Windows.

For a package on the server, run:

```
yak install <name> <version>
```

For a package that is not on the server, give Yak the folder with the `.yak`
file:

```
yak install --source=<folder with the .yak file> <name> <version>
```

Starting Rhino updates installed packages to the newest version on the
server. Use the source option for a package from CI when that version is not
on the server. The install test does not use the Package Manager window.

Run the test with these commands:

```
python3 core/tools/gsp_install_test.py run [--version X.Y.Z] [--record NAME]
python3 core/tools/gsp_install_test.py save --recipe NAME --file NAME.gh
python3 core/tools/gsp_install_test.py compare OLD.json NEW.json [--verbose]
```

Use `--root DIR` when the plugin repository is not the repository that has
this copy of `core/`. The `run` and `save` commands also accept
`--rhinocode`, `--instance`, `--timeout`, and `--start-rhino`.

The `run` command makes these checks:

1. Grasshopper loads with its own plugin loader, and no loading exception
   names the plugin.
2. Grasshopper loaded the plugin. With `--version`, the plugin has that
   version, and it comes from the Yak package folder of that version. If the
   plugin uses the core, the native library is in the folder of the plugin.
3. For each file: Grasshopper reads the file, no object is missing, and the
   archive gives no error.
4. For each file: each component of the plugin has the saved number of inputs
   and of outputs, and each input has the saved number of wires.
5. For each file: after the solution, no component of the plugin has a
   runtime error. Set `allow_errors` for a file that must give an error.
6. For each file with `editor`: the document server and the canvas of the
   Grasshopper editor take a document of the file, each object has its
   attributes, and the test removes the document again.

Check 6 does not use the open command of the editor, for two reasons. The
command adds the file to the list of recent files of the user. If an autosave
copy of the file exists, the command asks a question in a dialog, and a dialog
stops the script until a person answers.

If a run gives no report, the message of the tool names the test that was in
progress. Look at the Rhino window: a dialog that waits for an answer stops
the script.

The tool reads `tests/compat/install-test.json` from the plugin repository.
It needs no run configuration file. The file has a `plugin` object with the
Yak package name and the Grasshopper library ID. Its optional `files` list
names `.gh` files. Each path is relative to `tests/compat/`. Without this
list, the tool tests all `.gh` files there in sorted order. Each file can set
`editor` to `false` or `allow_errors` to `true`. Their defaults are `true`
and `false`. The tool exits with code 2 for invalid JSON, an unknown key, a
wrong value type, or a missing file.

For example:

```json
{
  "plugin": {"name": "igMesh", "id": "9adf88b1-427d-4ce4-b72b-288d09821271"},
  "files": [
    {"file": "igmesh-0.6.5-all.gh"},
    {"file": "../../scripts/IGM_examples.gh", "editor": false},
    {"file": "old-error-sample.gh", "allow_errors": true}
  ]
}
```

Run the built-in recipe to save one instance of each component:

```
python3 core/tools/gsp_install_test.py save --recipe all-components --file all-components.gh
```

For another recipe, add a function with that name to
`tests/compat/recipes.py`. The function gets a builder with `source`,
`component`, and `output(component, index)` methods. The tool writes the
sample to `tests/compat/<NAME>.gh` and does not replace a file that exists.

Each run writes a record to `artifacts/install-test/`. Its default name has
the plugin name, installed version, and platform. Compare records from two
versions with the `compare` command. A missing component, changed input or
output type, access or optional state, or missing document object gives exit
code 1. Value, message, and text changes print as differences. Explain those
changes in the plugin release notes. A file that is not a record gives exit
code 2.

The install test needs Rhino 8. CI does not run it. It uses the Grasshopper
plugin loader and does not use the Package Manager window.

## Definition of done

`python3 core/tools/gsp.py check` exits with code 0. The command runs these
steps and stops at the first step that fails. Windows runs steps 1 through 6.
macOS also runs steps 7 through 9.

1. `gsp.py verify`: `core/` is not modified.
2. Native build and `ctest`: the library exports only the three `gsp_`
   symbols. On macOS, the library is arm64 with a minimum OS of 12.4.
3. `gsp.py interface --check`: `INTERFACE.md` agrees with the signatures in
   the native library.
4. `dotnet test tests`.
5. `dotnet build plugin -c Release`. The build puts the package content in
   `artifacts/plugin/`.
6. `gsp.py check-package artifacts/plugin`: the package contains no assembly
   that Rhino supplies and no native library with a wrong name, a wrong
   architecture or more exports.
7. Sanitizer build: configure the native library in `artifacts/sanitize/build`.
8. Sanitizer build: build the native library with AddressSanitizer and
   UndefinedBehaviorSanitizer.
9. Sanitizer build: replay the case files and changed inputs.

The command does not start Rhino. Before a release, run the Rhino test on
Windows and on macOS: `python3 core/tools/gsp_rhino.py`.

The command does not start if `GSP_RECORD_DIR` is set, because a run that
records skips the generic tests.

`Directory.Build.props` can set `GspNativeSourceDir`, `GspTestsDir` and
`GspPluginDir` if the folders have other names.

## C++ dependencies

The core has no dependency. Add your own dependencies (for example libigl)
to `native/` with vcpkg manifest mode:

1. Create `native/vcpkg.json` with the dependencies and a `builtin-baseline`.
2. Add `"CMAKE_TOOLCHAIN_FILE": "$env{VCPKG_ROOT}/scripts/buildsystems/vcpkg.cmake"`
   to the configure presets.
3. Use the triplets `arm64-osx` and `x64-windows-static-md`. Static
   libraries keep the plugin to one native file.

## Supported platforms

- Rhino 8 with .NET 8 (`net8.0`).
- Windows x64 and macOS arm64. Intel Macs are not supported.
