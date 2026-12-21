# GeoSharPlus core specification

Core version: 2.0.0. ABI version: 2. Bundle format version: 1.

This file is the contract between the C++ side and the C# side. The two
implementations in `core/cpp` and `core/cs` must agree with it. If the bundle
format changes, increase its version. If an exported function changes, increase
the ABI version.

## 1. Model

A plugin has one native library and one .NET assembly. The .NET assembly calls
the native library through one door: `gsp_call`. Each call sends one bundle
and receives one bundle. A bundle is a set of named numeric arrays.

```
C# (Rhino, Grasshopper)                      C++ (algorithms)
Bundle --ToBytes--> gsp_call(name, bytes) --> Reader -> function -> Writer
Bundle <--Parse---  bytes, then gsp_free  <-- bytes
```

The result of a call depends only on its input. It does not depend on an
earlier call. A native function can keep a cache, but a cache must not change
a result. You can call `gsp_call` from many threads at the same time.

Each native function declares its inputs and its outputs (section 6). The
dispatcher validates each call against this declaration.

A function can add a warning with `out.warn(message)`. A warning does not
change status `OK`. After it validates the function outputs, the dispatcher
adds warnings to the output bundle as the reserved array `__warnings`
(section 4). A function cannot write an array whose name starts with `__`.

Except for allocation failure, `out.warn` does not throw. It replaces NUL,
carriage return, and line feed with spaces. It replaces each malformed UTF-8
subsequence with U+FFFD. It ignores a message whose normalized text is empty.
If normalized text exceeds 1024 bytes, it keeps a character-boundary prefix
and appends `...`. The normalized message has at most 1024 bytes.

The writer replaces the longest prefix that could belong to one UTF-8
character when it finds malformed input. It stops before a non-continuation
byte or a second byte outside the valid range for `E0`, `ED`, `F0`, or `F4`.
An invalid leading byte is one malformed subsequence. The writer continues
at the first unconsumed byte.

A call keeps its first 15 nonempty normalized warnings. It keeps a real
sixteenth warning if no later warning arrives. If more warnings arrive, the
output has the first 15 warnings and a sixteenth summary. The summary is
`<n> more warnings are not shown.`, where `n` counts nonempty normalized
warnings after the fifteenth.

## 2. C ABI

The native library exports these three symbols and no other symbol.

```c
int32_t gsp_abi_version(void);

int32_t gsp_call(const char*     name,     /* UTF-8, NUL-terminated */
                 const uint8_t*  in,       /* input bundle, can be NULL if in_len is 0 */
                 uint64_t        in_len,
                 uint8_t**       out,      /* receives a buffer that the library owns */
                 uint64_t*       out_len);

void gsp_free(uint8_t* buffer);            /* accepts NULL */
```

- `gsp_abi_version` returns 2.
- The calling convention is the C default of the platform.
- `gsp_call` never lets a C++ exception leave the library.
- The caller must give each non-NULL `*out` to `gsp_free` exactly one time.
- If `gsp_call` cannot allocate the output, it sets `*out` to NULL and
  `*out_len` to 0.

### Status codes

| Code | Name             | `*out` contains                 |
|------|------------------|---------------------------------|
| 0    | `OK`             | The output bundle               |
| 1    | `FUNCTION_ERROR` | UTF-8 message, no NUL           |
| 2    | `UNKNOWN_FUNCTION` | UTF-8 message, no NUL         |
| 3    | `BAD_INPUT`      | UTF-8 message, no NUL           |
| 4    | `INTERNAL_ERROR` | UTF-8 message, no NUL           |

- `FUNCTION_ERROR`: the function threw `gsp::Error`. The message is for the
  user of the plugin.
- `UNKNOWN_FUNCTION`: no function has this name.
- `BAD_INPUT`: the input bundle is malformed, or it does not agree with the
  signature of the function (section 6).
- `INTERNAL_ERROR`: all other exceptions, a registry with a fault, and a
  function that does not agree with its own signature (section 6).
- If a function writes an array with a reserved name, the writer raises
  `WriterError` and the dispatcher returns `INTERNAL_ERROR`.

A registry has a fault if a function name is not valid, is reserved or is
registered two times, or if a signature has a declaration fault (section 6).
While the registry has a fault, each call returns `INTERNAL_ERROR` with a
message that names all faults.

### Function names

A function name matches `[a-z0-9_]+(\.[a-z0-9_]+)+`, for example
`example.mesh_centroid`. The prefix `gsp.` is reserved for the core.

### Built-in functions

| Name       | Input | Output |
|------------|-------|--------|
| `gsp.list` | none  | `names`: string. All function names, sorted, joined with `\n`. Built-ins are included. |
| `gsp.info` | none  | `core_version`: string. `abi`: i32 scalar. `bundle_format`: i32 scalar. |
| `gsp.echo` | any   | The input bundle, entry for entry. |
| `gsp.describe` | none | `json`: string. The signatures of all functions (section 6). |
| `gsp.clear_caches` | none | `caches`: i32 scalar. The number of caches of the library. The call removes each value from each cache. |

The built-in functions have no signature. `gsp.list`, `gsp.info`,
`gsp.describe` and `gsp.clear_caches` do not read their input.

After `gsp.clear_caches`, the next call of each function computes its result
only from its input. Tests use it to find a result that depends on an earlier
call.

## 3. Bundle format

All integers are little-endian. All offsets start at the first byte of the
bundle. The first byte of the bundle is at an address that is a multiple of 8,
or the reader copies the bundle to such an address.

```
offset  size  field
0       4     magic: the bytes 'G' 'S' 'P' 'B'
4       4     u32 format version = 1
8       4     u32 entry count N
12      4     u32 reserved = 0
16      40*N  entry table
...           name bytes (UTF-8, no terminators)
...           zero padding to a multiple of 8
...           data blocks
```

Entry (40 bytes):

```
offset  size  field
0       4     u32 name_off
4       4     u32 name_len   (1 to 255 bytes)
8       4     u32 dtype
12      4     u32 reserved = 0
16      8     u64 rows
24      8     u64 cols
32      8     u64 data_off   (multiple of 8)
```

| dtype | Name  | Element size |
|-------|-------|--------------|
| 1     | `f64` | 8            |
| 2     | `i32` | 4            |
| 3     | `u8`  | 1            |
| 4     | `i64` | 8            |
| 5     | `f32` | 4            |

- A data block has `rows * cols * element size` bytes.
- The element order is row-major: element `(r, c)` is at index `r * cols + c`.
- The writer puts the data blocks in entry order. Each block starts at a
  multiple of 8. The writer fills the gaps with zeros.
- The total length of a bundle is a multiple of 8.
- A bundle with no entries has 16 bytes.
- An array can have 0 rows or 0 columns. Its `data_off` is then a multiple
  of 8 that is not larger than the bundle length.

### Validation

A reader must reject a bundle (`BAD_INPUT`) if one of these conditions is true:

- The length is smaller than 16, or the magic or the format version is wrong.
- `16 + 40 * N` is larger than the length.
- A name is outside the bundle, is empty, or is longer than 255 bytes.
- Two entries have the same name.
- A dtype is not in the table.
- `rows * cols * element size` overflows 64 bits.
- `data_off` is not a multiple of 8, or the data block is outside the bundle.

A reader does not validate UTF-8.

The reserved array `__warnings` uses the entry layout above. It has dtype `u8`
and one column. Its bytes contain UTF-8 warning messages, with one line feed
between messages and no final line feed. The dispatcher omits this array if a
call has no warnings. It permits at most 16 warnings. Each warning is 1 to
1024 UTF-8 bytes. A warning has no NUL, carriage return or line feed. C# reads
the array as warnings and removes it from the bundle returned by `Native.Call`.
These rules use bundle format 1 without a layout change.

## 4. Conventions

These conventions are not part of the binary format. Both sides use them.

| Value          | Stored as                                              |
|----------------|--------------------------------------------------------|
| Scalar number  | 1 x 1 array of `f64`, `i32`, `i64` or `f32`            |
| Boolean        | 1 x 1 array of `u8`, value 0 or 1                      |
| String         | n x 1 array of `u8`, UTF-8, no terminator              |
| Points, vectors | n x 3 array of `f64`                                  |
| Transform      | 4 x 4 array of `f64`, in row-major order               |
| Triangle mesh  | `V`: n x 3 `f64`. `F`: m x 3 `i32`, zero-based         |
| Quad mesh      | `V`: n x 3 `f64`. `F`: m x 4 `i32`, zero-based. A triangle row is `(a, b, c, c)`. |
| List of integer lists | `<name>.values`: `i32`, all values end to end. `<name>.offsets`: `i32`, k + 1 values. List `i` is `values[offsets[i] .. offsets[i+1])`. |

A name written by a native function does not start with `__`. Names that start
with `__` are reserved for the core and case files. The core uses `__warnings`
for successful calls that have warnings.

## 5. Case files

A case file records one call. It is a bundle with the extension `.gspb`.

| Entry         | Meaning                                                    |
|---------------|------------------------------------------------------------|
| `__fn`        | String. The function name.                                 |
| `in/<name>`   | One entry of the input bundle.                             |
| `out/<name>`  | One entry of the expected output bundle.                   |
| `__error`     | String, optional. The call must fail, and the message must contain this text. Then there are no `out/` entries. |
| `__rtol`      | `f64` scalar, optional. Default 1e-9.                      |
| `__atol`      | `f64` scalar, optional. Default 1e-12.                     |
| `__loose`     | String, optional. Names of output arrays, with `\n` between the names. |
| `__unstable`  | True `u8` scalar, optional. The case opts out of `SmallInputChangesGiveSmallOutputChanges`. |
| `__warnings`  | String, optional. The warning messages of the expected successful call, with `\n` between messages. |

A replay calls the function with the `in/` entries and compares the result
with the `out/` entries:

- The two bundles must have the same names, dtypes and shapes.
- `f64` and `f32` values `a` (actual) and `e` (expected) are equal if one of
  these conditions is true:
  - The two values are finite, and `|a - e| <= atol + rtol * |e|`.
  - The two values are NaN.
  - The two values are the same infinity.
- A finite value is not equal to an infinity or to NaN, with each tolerance.
- All other values must be exactly equal.
- The expected warnings must match the warnings of the call exactly, in count,
  order and text. A missing `__warnings` entry means that the call has no
  warnings.
- `ThreadsGiveTheSameOutput` compares each warning list with the reference call
  exactly, in count, order and text.
- `SmallInputChangesGiveSmallOutputChanges` skips a successful case that has the
  entry `__unstable`. The other generic tests still use that case.
- For an output array whose name is in `__loose`, only the name, the dtype and
  the column count must be equal. The values and the row count can be
  different. Use `__loose` only for an output that is different on a second
  platform for a reason that you cannot remove, for example random numbers
  from a library. Each name in `__loose` is the name of an `out/` entry. An
  array whose name contains a line break cannot be in `__loose`.

A case file is at `tests/cases/<function name>/<case name>.gspb`.

## 6. Function signatures

Each native function declares its inputs and its outputs. This declaration is
the signature of the function. A function without declared parameters accepts
no input array and returns no output array.

### Parameters

A parameter is one input or one output. It has a kind.

| Kind   | Arrays in the bundle                          | Fixed properties |
|--------|-----------------------------------------------|------------------|
| array  | `<name>`                                      | A dtype. A set of 1 to 4 permitted column counts, or each column count. |
| scalar | `<name>`                                      | A dtype. 1 row and 1 column. |
| string | `<name>`                                      | `u8`. 1 column. |
| ragged | `<name>.values` and `<name>.offsets`          | `i32`. 1 column. The offsets start with 0, do not decrease, and end with the value count. |
| mesh   | `V` and `F`, or `<prefix>.V` and `<prefix>.F` | `V`: `f64`, 3 columns. `F`: `i32`, with 3 or 4 columns. `.triangles()` requires 3 columns. `.quads()` requires 4 columns. Each value of `F` is a row index of `V`. |

The C++ declarations `input_points` and `output_points` declare an `f64`
array with 3 columns. `input_vectors` and `output_vectors` use the same array
shape. `input_transform` and `output_transform` declare an `f64` array with
shape 4 x 4. Each declaration uses the array validation rules. All values must
be finite by default.

A parameter can have these properties.

| Property   | Applies to | Meaning |
|------------|------------|---------|
| optional   | each kind  | The arrays of the parameter can be absent. If the parameter has two arrays, the two are present or the two are absent. |
| rows       | array      | The array has exactly this row count. |
| `rows_of`  | array or ragged | An array has the row count of a second array. For a ragged parameter, the number of lists equals the row count of the second array. |
| `index_of` | `i32` or `i64` array, or ragged | Each value is a row index of a second array. For ragged, this rule applies to each value in `<name>.values`. |
| `or_none(value)` | `index_of` array or ragged | The negative integer value that means no index. It must fit the dtype. |
| `range`    | numeric array or scalar | Each value is at least `min` and at most `max`. Both bounds are inclusive. Bound types and limits depend on the array dtype, as listed below. |
| `greater_than` | floating-point array or scalar | Each value is larger than the minimum. This is an exclusive lower bound. It can be used with an inclusive maximum. |
| `.triangles()` | mesh | `F` has exactly 3 columns. Do not combine this property with `.quads()`. |
| `.quads()` | mesh | `F` has exactly 4 columns. A triangle row `(a, b, c, c)` is valid. Do not combine this property with `.triangles()`. |
| `any_value` | floating-point array or scalar, and the `V` of a mesh | NaN and infinity are permitted. If a range is also set, the range still checks each finite value. |
| `any_value` | input scalar with dtype `i32` or `i64` | Each value of the dtype is valid. A range cannot also be set. |
| finite     | array and scalar with the dtype `f64` or `f32`, and the `V` of a mesh | Each value is finite: it is not NaN and not an infinity. This property is on if the declaration does not remove it. |

Range bounds must match the dtype of the array:

| dtype | Valid bounds |
|---|---|
| `u8` | Integer bounds from 0 to 255. |
| `i32` | Integer bounds from -2147483648 to 2147483647. |
| `i64` | Integer bounds from -9223372036854775808 to 9223372036854775807. |
| `f32` | Floating-point bounds within the finite `f32` range. |
| `f64` | Finite floating-point bounds. |

Integer arrays and scalars need integer bounds. `f32` and `f64` arrays and
scalars need floating-point bounds. Do not convert a floating-point bound to
an integer. The core stores and reports integer bounds exactly.

The second array of `rows_of` and `index_of` is a required array of the same
function, and it is not the array of the parameter itself. For an input, the
name refers to an input array. For an output, the name refers to an input
array if the function has an input array with this name. If not, it refers to
an output array. For a ragged parameter, `rows_of` checks its list count and
`index_of` checks each value in `<name>.values`.

An `index_of` value must be a row index of the second array, or the value set
by `.or_none(value)`. The sentinel must be negative. It applies to each array
value or each value in `<name>.values`. Inputs with another value give
`BAD_INPUT`. Outputs with another value give `INTERNAL_ERROR`.

The core validates ranges before the function runs and after it returns. An
input value outside its range gives `BAD_INPUT`. An output value outside its
range gives `INTERNAL_ERROR`. The message names the array, the value and the
range. A scalar is a 1 x 1 array and follows the same rule.

If `any_value` and a range are both set on a floating-point parameter,
`any_value` permits only NaN and infinity to pass those checks. Each finite
value must still satisfy the range. Each `i32` or `i64` scalar input must have
exactly one of a range or `any_value`.
Use a range for a size or a count. Use `any_value` only if each value of the
dtype is valid, for example for a seed.

### Validation of a call

Before the function runs, the dispatcher examines the input bundle. A problem
gives the status `BAD_INPUT`.

1. Each array of the bundle belongs to a declared input.
2. Each required input is present.
3. Each input that is present has the dtype, the shape and the properties of
   its declaration.

The dispatcher reports the first problem that it finds. It applies rule 1 to
the arrays in entry order. Then it applies rules 2 and 3 to the inputs in
declaration order. The message names the function, the array and the problem.
For a value that is not permitted, the message gives the value, its row and
its column.

After the function returns, the dispatcher examines the output bundle with
the same three rules and the declared outputs. A problem gives the status
`INTERNAL_ERROR`, because the function did not obey its signature.

While the function runs, these events also give `INTERNAL_ERROR`:

- A read of an input fails. The input passed the validation, so the function
  and its signature disagree.
- The function asks if an array is present, and no declared input has an
  array with this name. The question uses the name of an array: `label` for a
  string, `groups.values` for a ragged parameter, `V` or `<prefix>.V` for a
  mesh.

### Declaration faults

A signature with one of these faults is a registry fault (section 2).

- Two inputs of one function, or two outputs of one function, have an array
  with the same name.
- An array name is empty, has more than 255 bytes, starts with `__`, or is
  not valid UTF-8.
- A parameter that is not a mesh has an empty name.
- A property is on a parameter to which it does not apply.
- `.triangles()` or `.quads()` is on a parameter that is not a mesh.
- A mesh declaration uses both `.triangles()` and `.quads()`.
- `.cols()` changes the exact column count set by `.triangles()` or `.quads()`.
- A set of column counts has no value, has more than 4 values, or contains 0.
- `rows_of` or `index_of` does not name a second array as specified above.
- `.or_none(value)` is used without `index_of`, on a dtype other than `i32` or
  `i64`, or with a nonnegative value.
- An `i32` `.or_none(value)` sentinel is below the `i32` minimum.
- A range is on a non-numeric parameter, has a bound that its dtype cannot
  hold, or has a minimum larger than its maximum.
- A range bound type does not match the dtype family. Use integer bounds for
  integer dtypes and floating-point bounds for `f32` or `f64`.
- An integer range bound is not an integer, or it is outside the exact range
  of the array dtype.
- An `f32` or `f64` range bound is nonfinite. An `f32` range bound is outside
  the representable `f32` range.
- `greater_than` is on an integer parameter.
- An `i32` or `i64` scalar input has neither a range nor `any_value`.
- An `i32` or `i64` scalar input has both a range and `any_value`.

### `gsp.describe`

The output has one string with the name `json`. It is a JSON document in
UTF-8.

```json
{
  "core_version": "2.0.0",
  "functions": [
    {
      "name": "example.sample_points",
      "inputs": [
        {"name": "", "kind": "mesh", "dtype": null, "cols": [3], "rows": null,
         "rows_of": null, "index_of": null, "index_none": null,
         "optional": false, "finite": true,
         "any_value": false,
         "range": null, "geometry": null},
        {"name": "count", "kind": "scalar", "dtype": "i32", "cols": [1], "rows": 1,
         "rows_of": null, "index_of": null, "index_none": null,
         "optional": false, "finite": false,
         "any_value": false,
         "range": {"min": 0, "max": 1000000, "min_exclusive": false},
         "geometry": null},
        {"name": "seed", "kind": "scalar", "dtype": "i64", "cols": [1], "rows": 1,
         "rows_of": null, "index_of": null, "index_none": null,
         "optional": false, "finite": false,
         "any_value": true,
         "range": null, "geometry": null}
      ],
      "outputs": [
        {"name": "P", "kind": "array", "dtype": "f64", "cols": [3], "rows": null,
         "rows_of": null, "index_of": null, "index_none": null,
         "optional": false, "finite": true,
         "any_value": false,
         "range": null, "geometry": "points"},
        {"name": "face", "kind": "array", "dtype": "i32", "cols": [1], "rows": null,
         "rows_of": "P", "index_of": "F", "index_none": -1,
         "optional": false, "finite": false,
         "any_value": false,
         "range": null, "geometry": null}
      ]
    }
  ]
}
```

- `functions` has each function that is not built in, sorted by name.
- `inputs` and `outputs` have the parameters in declaration order.
- Each parameter has the thirteen members of the example, in this sequence.

| Member     | Value |
|------------|-------|
| `name`     | String. The array name. For a mesh, the prefix. An empty prefix gives the arrays `V` and `F`. |
| `kind`     | `"array"`, `"scalar"`, `"string"`, `"ragged"` or `"mesh"`. |
| `dtype`    | `"f64"`, `"i32"`, `"u8"`, `"i64"` or `"f32"`. `"u8"` for a string. `"i32"` for a ragged parameter. `null` for a mesh. |
| `cols`     | Array of integers: the permitted column counts. An empty array permits each column count. For a mesh, the permitted column counts of `F`. `[1]` for a scalar, a string and a ragged parameter. |
| `rows`     | Integer or `null`. `1` for a scalar. |
| `rows_of`  | String or `null`. |
| `index_of` | String or `null`. |
| `index_none` | Integer or `null`. The value that means no index. |
| `optional` | Boolean. |
| `finite`   | Boolean. `false` if the property does not apply. |
| `any_value` | Boolean. `true` if the declaration has `.any_value()`. |
| `range`    | Object or `null`. The object has `min` and `max` fields, or `null` if that bound has no limit. Integer bounds are exact JSON integers. `min_exclusive` is true for an exclusive lower bound. `.greater_than(0.0)` gives `{"min":0,"max":null,"min_exclusive":true}`. |
| `geometry` | `null`, `"points"`, `"vectors"` or `"transform"`. Geometry declarations use `f64` arrays with 3 columns, or a 4 x 4 array for a transform. |
