from __future__ import annotations

import html
import json
import os
import re
import sys
import unicodedata
from dataclasses import dataclass
from pathlib import Path

API_NAME = "NativeApi.g.cs"
INTERFACE_NAME = "INTERFACE.md"
WRITE_COMMAND = "python3 core/tools/gsp.py interface"
CALL_PATTERN = re.compile(r"\bNative\s*\.\s*Call(?:Raw)?\s*\(")
GEOMETRIES = {"points", "vectors", "transform"}
CSHARP_KEYWORDS = frozenset(
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
        "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false",
        "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit",
        "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private",
        "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw",
        "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while", "add", "alias", "and",
        "ascending", "async", "await", "by", "descending", "dynamic", "equals", "from",
        "get", "global", "group", "init", "into", "join", "let", "nameof", "nint",
        "not", "notnull", "nuint", "on", "or", "orderby", "partial", "record", "remove",
        "required", "scoped", "select", "set", "unmanaged", "value", "var", "when",
        "where", "with", "yield", "file", "allows",
    }
)
DTYPES = {
    "f64": ("double", "GetDoubles", "Double"),
    "f32": ("float", "GetFloats", "Float"),
    "i32": ("int", "GetInts", "Int"),
    "i64": ("long", "GetLongs", "Long"),
    "u8": ("byte", "GetBytes", "Byte"),
}


class GenerationError(ValueError):
    """The native description cannot produce valid C# identifiers or types."""


@dataclass(frozen=True)
class Parameter:
    name: str
    kind: str
    dtype: str | None
    cols: tuple[int, ...]
    rows: int | None
    rows_of: str | None
    index_of: str | None
    index_none: int | None
    optional: bool
    finite: bool
    any_value: bool
    value_range: dict[str, object] | None
    geometry: str | None


@dataclass(frozen=True)
class NativeFunction:
    name: str
    method: str
    inputs: tuple[Parameter, ...]
    outputs: tuple[Parameter, ...]


def _raise(function: str, name: str, reason: str) -> None:
    raise GenerationError(f"function {function!r}, name {name!r}: {reason}")


def _parse_parameter(function: str, raw: object) -> Parameter:
    if not isinstance(raw, dict):
        _raise(function, "<parameter>", "parameter is not an object")
    name = raw.get("name")
    kind = raw.get("kind")
    dtype = raw.get("dtype")
    cols = raw.get("cols")
    rows = raw.get("rows")
    geometry = raw.get("geometry")
    if not isinstance(name, str):
        _raise(function, "<parameter>", "name is not a string")
    if not isinstance(kind, str) or kind not in {"array", "scalar", "string", "ragged", "mesh"}:
        _raise(function, name, f"unknown kind {kind!r}")
    if dtype is not None and not isinstance(dtype, str):
        _raise(function, name, "dtype is not a string or null")
    if not isinstance(cols, list) or any(type(value) is not int for value in cols):
        _raise(function, name, "column counts are invalid")
    if rows is not None and type(rows) is not int:
        _raise(function, name, "row count is not an integer or null")
    for member in ("optional", "finite", "any_value"):
        if type(raw.get(member)) is not bool:
            _raise(function, name, f"{member} is not a boolean")
    for member in ("rows_of", "index_of"):
        value = raw.get(member)
        if value is not None and not isinstance(value, str):
            _raise(function, name, f"{member} is not a string or null")
    index_none = raw.get("index_none")
    if index_none is not None and type(index_none) is not int:
        _raise(function, name, "index_none is not an integer or null")
    value_range = raw.get("range")
    if value_range is not None and not isinstance(value_range, dict):
        _raise(function, name, "range is not an object or null")
    if geometry is not None and (not isinstance(geometry, str) or geometry not in GEOMETRIES):
        _raise(function, name, f"unknown geometry {geometry!r}")
    if not isinstance(dtype, str) and kind not in {"mesh", "ragged"}:
        _raise(function, name, "dtype is not a string")
    if isinstance(dtype, str) and dtype not in DTYPES and kind not in {"mesh", "ragged"}:
        _raise(function, name, f"unknown dtype {dtype!r}")
    if geometry is not None:
        if kind != "array":
            _raise(function, name, "geometry applies only to an array")
        expected_cols = (4,) if geometry == "transform" else (3,)
        expected_rows = 4 if geometry == "transform" else rows
        if dtype != "f64" or tuple(cols) != expected_cols or (geometry == "transform" and rows != expected_rows):
            _raise(function, name, f"{geometry} geometry requires f64 with shape 4 x 4" if geometry == "transform" else f"{geometry} geometry requires f64 with 3 columns")
    return Parameter(
        name=name,
        kind=kind,
        dtype=dtype,
        cols=tuple(cols),
        rows=rows,
        rows_of=raw.get("rows_of"),
        index_of=raw.get("index_of"),
        index_none=index_none,
        optional=raw["optional"],
        finite=raw["finite"],
        any_value=raw["any_value"],
        value_range=value_range,
        geometry=geometry,
    )


def _parts(name: str) -> list[str]:
    return [part for part in re.split(r"[_.]", name) if part]


def _pascal(name: str) -> str:
    return "".join(part[0].upper() + part[1:] for part in _parts(name))


def _camel(name: str) -> str:
    parts = _parts(name)
    if not parts:
        return ""
    return parts[0].lower() + "".join(part[0].upper() + part[1:] for part in parts[1:])


def _identifier_valid(name: str) -> bool:
    if not name:
        return False
    start_categories = {"Lu", "Ll", "Lt", "Lm", "Lo", "Nl"}
    part_categories = start_categories | {"Mn", "Mc", "Nd", "Pc", "Cf"}
    first = name[0]
    if first != "_" and unicodedata.category(first) not in start_categories:
        return False
    return all(
        char == "_" or unicodedata.category(char) in part_categories for char in name[1:]
    )


def _escaped(name: str) -> str:
    return "@" + name if name in CSHARP_KEYWORDS else name


def _property_name(function: str, parameter: Parameter) -> str:
    if parameter.kind == "mesh":
        value = _pascal(parameter.name) + "Mesh" if parameter.name else "Mesh"
    else:
        value = _pascal(parameter.name)
    if not _identifier_valid(value):
        _raise(function, parameter.name, f"property name {value!r} is not a valid C# identifier")
    return value


def _parameter_name(function: str, parameter: Parameter) -> str:
    value = (
        (_camel(parameter.name) + "Mesh")
        if parameter.kind == "mesh" and parameter.name
        else "mesh"
        if parameter.kind == "mesh"
        else _camel(parameter.name)
    )
    if not _identifier_valid(value):
        _raise(function, parameter.name, f"parameter name {value!r} is not a valid C# identifier")
    return value


def _array_name(parameter: Parameter, suffix: str) -> str:
    return f"{parameter.name}.{suffix}" if parameter.name else suffix


def _primary_output_name(parameter: Parameter) -> str:
    if parameter.kind == "mesh":
        return _array_name(parameter, "V")
    if parameter.kind == "ragged":
        return _array_name(parameter, "values")
    return parameter.name


def _optional_type(type_name: str, parameter: Parameter) -> str:
    return type_name + "?" if parameter.optional else type_name


def _parameter_type(parameter: Parameter, *, output: bool = False) -> str:
    if parameter.kind == "mesh":
        base = "Mesh"
    elif parameter.kind == "ragged":
        base = "int[][]" if output else "IReadOnlyList<IReadOnlyList<int>>"
    elif parameter.kind == "string":
        base = "string"
    elif parameter.kind == "scalar":
        base = "bool" if parameter.dtype == "u8" else DTYPES[parameter.dtype][0]
    elif parameter.geometry == "points":
        base = "Point3d" if parameter.rows == 1 else "Point3d[]" if output else "IReadOnlyList<Point3d>"
    elif parameter.geometry == "vectors":
        base = "Vector3d" if parameter.rows == 1 else "Vector3d[]" if output else "IReadOnlyList<Vector3d>"
    elif parameter.geometry == "transform":
        base = "Transform"
    else:
        base = DTYPES[parameter.dtype][0] + "[]"
    return _optional_type(base, parameter)


def _has_variable_columns(parameter: Parameter) -> bool:
    return parameter.kind == "array" and parameter.geometry is None and len(parameter.cols) != 1


def _column_parameter(function: str, parameter: Parameter) -> str:
    base = _parameter_name(function, parameter) + "Columns"
    if not _identifier_valid(base):
        _raise(function, parameter.name, f"column parameter name {base!r} is not valid")
    return base


def _add_input_parameters(function: NativeFunction) -> list[tuple[str, Parameter, bool]]:
    flattened: list[tuple[str, Parameter, bool]] = []
    for optional in (False, True):
        for parameter in function.inputs:
            if parameter.optional != optional:
                continue
            flattened.append((_parameter_name(function.name, parameter), parameter, False))
            if _has_variable_columns(parameter):
                flattened.append((_column_parameter(function.name, parameter), parameter, True))
    return flattened


def _check_scope(
    function: str,
    names: list[tuple[str, str]],
    *,
    reserved: dict[str, str] | None = None,
) -> None:
    seen = dict(reserved or {})
    for identifier, source in names:
        prior = seen.get(identifier)
        if prior is not None:
            _raise(function, source, f"name {prior!r} and {source!r} both produce identifier {identifier!r}")
        seen[identifier] = source


def _parse_functions(description: dict[str, object]) -> list[NativeFunction]:
    raw_functions = description.get("functions")
    if not isinstance(raw_functions, list):
        raise GenerationError("gsp.describe has no functions list")
    functions: list[NativeFunction] = []
    for raw in raw_functions:
        if not isinstance(raw, dict) or not isinstance(raw.get("name"), str):
            raise GenerationError("gsp.describe has a function without a string name")
        name = raw["name"]
        if name.startswith("gsp."):
            continue
        suffix = name.split(".", 1)[1] if "." in name else name
        method = _pascal(suffix)
        if not _identifier_valid(method):
            _raise(name, name, f"method name {method!r} is not a valid C# identifier")
        if method == "NativeApi":
            _raise(name, name, "method name cannot match the NativeApi class")
        inputs_raw, outputs_raw = raw.get("inputs"), raw.get("outputs")
        if not isinstance(inputs_raw, list) or not isinstance(outputs_raw, list):
            _raise(name, name, "inputs or outputs is not a list")
        inputs = tuple(_parse_parameter(name, parameter) for parameter in inputs_raw)
        outputs = tuple(_parse_parameter(name, parameter) for parameter in outputs_raw)
        functions.append(NativeFunction(name, method, inputs, outputs))
    functions.sort(key=lambda item: item.name)
    method_sources: dict[str, str] = {}
    for function in functions:
        prior = method_sources.get(function.method)
        if prior is not None:
            raise GenerationError(
                f"functions {prior!r} and {function.name!r} both produce method name {function.method!r}"
            )
        method_sources[function.method] = function.name
    names = [(function.method, function.name) for function in functions]
    names.extend((function.method + "Result", function.name) for function in functions)
    scope_sources: dict[str, str] = {}
    for identifier, source in names:
        prior = scope_sources.get(identifier)
        if prior is not None:
            raise GenerationError(
                f"functions {prior!r} and {source!r} produce colliding NativeApi members {identifier!r}"
            )
        scope_sources[identifier] = source
    for function in functions:
        inputs = _add_input_parameters(function)
        _check_scope(
            function.name,
            [
                (
                    _escaped(identifier),
                    f"{parameter.name} columns" if columns else parameter.name,
                )
                for identifier, parameter, columns in inputs
            ],
        )
        properties: list[tuple[str, str]] = []
        for parameter in function.outputs:
            properties.append((_property_name(function.name, parameter), parameter.name))
            if _has_variable_columns(parameter):
                properties.append((_property_name(function.name, parameter) + "Columns", parameter.name))
        _check_scope(
            function.name,
            [(_escaped(identifier), source) for identifier, source in properties],
            reserved={
                "Warnings": "Warnings",
                function.method + "Result": "result class name",
            },
        )
    return functions


def _literal(value: str) -> str:
    return json.dumps(value, ensure_ascii=True)


def _columns_text(cols: tuple[int, ...]) -> str:
    return " or ".join(str(value) for value in cols) if cols else "any positive count"


def _parameter_shape(parameter: Parameter) -> str:
    if parameter.kind == "mesh":
        face_columns = "3 only" if parameter.cols == (3,) else _columns_text(parameter.cols)
        prefix = f"{parameter.name}." if parameter.name else ""
        return f"V: any × 3; F: any × {face_columns} ({prefix}V and {prefix}F)"
    if parameter.kind == "ragged":
        offsets = f"rows of {parameter.rows_of} + 1" if parameter.rows_of else "any"
        return f"values: any × 1; offsets: {offsets} × 1"
    if parameter.kind == "string":
        return "any × 1"
    if parameter.kind == "scalar":
        return "1 × 1"
    rows = f"{parameter.rows}" if parameter.rows is not None else (
        f"rows of {parameter.rows_of}" if parameter.rows_of else "any"
    )
    return f"{rows} × {_columns_text(parameter.cols)}"


def _parameter_properties(parameter: Parameter) -> str:
    values: list[str] = []
    if parameter.optional:
        values.append("optional")
    if parameter.rows is not None and parameter.kind == "array":
        values.append(f"rows={parameter.rows}")
    if parameter.rows_of:
        values.append(f"rows_of={parameter.rows_of}")
    if parameter.index_of:
        index_text = f"index_of={parameter.index_of}"
        if parameter.index_none is not None:
            index_text += f" or {parameter.index_none}"
        values.append(index_text)
    if parameter.value_range is not None:
        lower = parameter.value_range.get("min")
        upper = parameter.value_range.get("max")
        left = "(" if parameter.value_range.get("min_exclusive") else "["
        values.append(f"range={left}{lower if lower is not None else 'any'}, {upper if upper is not None else 'any'}]")
    if parameter.kind == "mesh" or parameter.dtype in {"f64", "f32"}:
        values.append("finite" if parameter.finite else "any_value")
    if parameter.kind == "scalar" and parameter.dtype in {"i32", "i64"} and parameter.any_value:
        values.append("any value")
    return ", ".join(values) if values else "none"


def _parameter_dtype(parameter: Parameter) -> str:
    if parameter.kind == "mesh":
        return "V: f64; F: i32"
    if parameter.kind == "ragged":
        return "i32"
    return parameter.dtype or "unknown"


def _doc_text(parameter: Parameter) -> str:
    return html.escape(
        f"{_parameter_dtype(parameter)}, {_parameter_shape(parameter)}, properties: {_parameter_properties(parameter)}",
        quote=True,
    )


def _method_docs(function: NativeFunction, flattened: list[tuple[str, Parameter, bool]]) -> list[str]:
    output_docs = "; ".join(
        f"{parameter.name} ({_parameter_dtype(parameter)}, {_parameter_shape(parameter)}, properties: {_parameter_properties(parameter)})"
        for parameter in function.outputs
    ) or "no output arrays"
    lines = [
        "  /// <summary>",
        f"  /// Calls native function <c>{html.escape(function.name)}</c>. Outputs: {html.escape(output_docs)}.",
        "  /// </summary>",
    ]
    for identifier, parameter, columns in flattened:
        if columns:
            text = f"Column count for {parameter.name} ({_parameter_dtype(parameter)}; permitted: {_columns_text(parameter.cols)})."
        else:
            name = parameter.name or ("mesh" if parameter.kind == "mesh" else "")
            text = f"Native input {name}: {_doc_text(parameter)}."
        lines.append(f"  /// <param name=\"{identifier.removeprefix('@')}\">{text}</param>")
    lines.append("  /// <returns>The typed outputs and native warnings.</returns>")
    return lines


def _fresh_local(base: str, used: set[str]) -> str:
    candidate = base
    index = 2
    while candidate in used:
        candidate = f"{base}{index}"
        index += 1
    used.add(candidate)
    return candidate


def _stored_parameter(identifier: str, parameter: Parameter) -> str:
    if not parameter.optional:
        return identifier
    if parameter.kind == "scalar" or parameter.geometry == "transform" or (
        parameter.geometry in {"points", "vectors"} and parameter.rows == 1
    ):
        return f"{identifier}.Value"
    return identifier


def _is_reference_input(parameter: Parameter) -> bool:
    """Return True if the C# parameter of a required input can be null."""
    if parameter.kind == "scalar" or parameter.geometry == "transform":
        return False
    return not (parameter.geometry in {"points", "vectors"} and parameter.rows == 1)


def _add_expression(
    parameter: Parameter,
    identifier: str,
    columns: str | None = None,
    bundle: str = "bundle",
) -> list[str]:
    name = _literal(parameter.name)
    value = _stored_parameter(identifier, parameter)
    if parameter.kind == "mesh":
        faces = {(3,): "Triangles", (4,): "Quads"}.get(parameter.cols, "Auto")
        return [f"{bundle}.AddMesh({value}, {_literal(parameter.name)}, MeshFaces.{faces});"]
    if parameter.kind == "ragged":
        return [f"{bundle}.AddRagged({name}, {value});"]
    if parameter.kind == "string":
        return [f"{bundle}.Add({name}, {value});"]
    if parameter.kind == "scalar":
        return [f"{bundle}.Add({name}, {value});"]
    if parameter.geometry == "points":
        method = "AddPoint" if parameter.rows == 1 else "AddPoints"
        return [f"{bundle}.{method}({name}, {value});"]
    if parameter.geometry == "vectors":
        method = "AddVector" if parameter.rows == 1 else "AddVectors"
        return [f"{bundle}.{method}({name}, {value});"]
    if parameter.geometry == "transform":
        return [f"{bundle}.AddTransform({name}, {value});"]
    if len(parameter.cols) == 1:
        count = parameter.cols[0]
        if count == 1:
            return [f"{bundle}.Add({name}, {value}, {value}.Length, 1);"]
        return [
            f"if ({value}.Length % {count} != 0)",
            f"  throw new ArgumentException(\"Input {parameter.name} length must be a multiple of {count}.\", nameof({identifier}));",
            f"{bundle}.Add({name}, {value}, {value}.Length / {count}, {count});",
        ]
    assert columns is not None
    column_name = columns.removesuffix(".Value")
    return [
        f"if ({columns} <= 0)",
        f"  throw new ArgumentOutOfRangeException(nameof({column_name}), \"Column count must be positive.\");",
        f"if ({value}.Length % {columns} != 0)",
        f"  throw new ArgumentException(\"Input {parameter.name} length must be a multiple of its column count.\", nameof({identifier}));",
        f"{bundle}.Add({name}, {value}, {value}.Length / {columns}, {columns});",
    ]


def _render_method(function: NativeFunction) -> list[str]:
    flattened = _add_input_parameters(function)
    used_names = {identifier.removeprefix("@") for identifier, _parameter, _columns in flattened}
    bundle_local = _fresh_local("bundle", used_names)
    output_local = _fresh_local("gspOutput", used_names)
    lines = _method_docs(function, flattened)
    parameters: list[str] = []
    for identifier, parameter, columns in flattened:
        if columns:
            nullable = "?" if parameter.optional else ""
            default = " = null" if parameter.optional else ""
            parameters.append(f"int{nullable} {_escaped(identifier)}{default}")
        else:
            type_name = _parameter_type(parameter)
            default = " = null" if parameter.optional else ""
            parameters.append(f"{type_name} {_escaped(identifier)}{default}")
    return_type = f"{function.method}Result"
    lines.append(
        f"  internal static {return_type} {_escaped(function.method)}({', '.join(parameters)}) {{"
    )
    lines.append(f"    var {bundle_local} = new Bundle();")
    for identifier, parameter, columns in flattened:
        if columns:
            continue
        column_identifier = _escaped(_column_parameter(function.name, parameter)) if _has_variable_columns(parameter) else None
        value = _escaped(identifier)
        if parameter.optional:
            if _has_variable_columns(parameter):
                assert column_identifier is not None
                lines.append(f"    if ({value} is null) {{")
                lines.append(f"      if ({column_identifier}.HasValue) throw new ArgumentException(\"Column count was set without array data.\", nameof({column_identifier.removeprefix('@')}));")
                lines.append("    } else {")
                lines.append(f"      if (!{column_identifier}.HasValue) throw new ArgumentException(\"Column count is required with array data.\", nameof({value.removeprefix('@')}));")
                expressions = _add_expression(
                    parameter, value, f"{column_identifier}.Value", bundle_local
                )
                for expression in expressions:
                    lines.append(f"      {expression}")
                lines.append("    }")
                continue
            value_check = f"{value}.HasValue" if parameter.kind == "scalar" else f"{value} is not null"
            lines.append(f"    if ({value_check}) {{")
            expressions = _add_expression(parameter, value, column_identifier, bundle_local)
            for expression in expressions:
                lines.append(f"      {expression}")
            lines.append("    }")
        else:
            if _is_reference_input(parameter):
                lines.append(f"    ArgumentNullException.ThrowIfNull({value});")
            for expression in _add_expression(
                parameter, value, column_identifier, bundle_local
            ):
                lines.append(f"    {expression}")
    lines.append(f"    var {output_local} = Native.Call({_literal(function.name)}, {bundle_local});")
    constructor_args: list[str] = []
    result_locals = set(used_names)
    for index, parameter in enumerate(function.outputs):
        value_local = _fresh_local(f"value{index}", result_locals)
        type_name = _parameter_type(parameter, output=True)
        primary = _literal(_primary_output_name(parameter))
        getter = _getter(parameter)
        if parameter.optional:
            lines.append(f"    {type_name} {value_local} = {output_local}.Has({primary}) ? {output_local}.{getter} : null;")
        else:
            lines.append(f"    {type_name} {value_local} = {output_local}.{getter};")
        constructor_args.append(value_local)
        if _has_variable_columns(parameter):
            cols_local = _fresh_local(f"columns{index}", result_locals)
            cols_type = "int?" if parameter.optional else "int"
            if parameter.optional:
                lines.append(f"    {cols_type} {cols_local} = {output_local}.Has({primary}) ? checked((int){output_local}.Cols({primary})) : null;")
            else:
                lines.append(f"    {cols_type} {cols_local} = checked((int){output_local}.Cols({primary}));")
            constructor_args.append(cols_local)
    constructor_args.append(f"{output_local}.Warnings")
    lines.append(f"    return new {return_type}({', '.join(constructor_args)});")
    lines.append("  }")
    return lines


def _getter(parameter: Parameter) -> str:
    name = _literal(parameter.name)
    if parameter.kind == "mesh":
        return f"GetMesh({name})"
    if parameter.kind == "ragged":
        return f"GetRaggedInts({name})"
    if parameter.kind == "string":
        return f"GetString({name})"
    if parameter.kind == "scalar":
        method = "GetBool" if parameter.dtype == "u8" else "Get" + DTYPES[parameter.dtype][2]
        return f"{method}({name})"
    if parameter.geometry == "points":
        method = "GetPoint" if parameter.rows == 1 else "GetPoints"
        return f"{method}({name})"
    if parameter.geometry == "vectors":
        method = "GetVector" if parameter.rows == 1 else "GetVectors"
        return f"{method}({name})"
    if parameter.geometry == "transform":
        return f"GetTransform({name})"
    _, getter, _ = DTYPES[parameter.dtype]
    cols = f", {parameter.cols[0]}" if len(parameter.cols) == 1 else ""
    return f"{getter}({name}{cols})"


def _render_result(function: NativeFunction) -> list[str]:
    lines = [f"  internal sealed class {function.method}Result {{"]
    properties: list[tuple[str, Parameter, bool]] = []
    for parameter in function.outputs:
        properties.append((_property_name(function.name, parameter), parameter, False))
        if _has_variable_columns(parameter):
            properties.append((_property_name(function.name, parameter) + "Columns", parameter, True))
    for prop, parameter, columns in properties:
        type_name = "int" if columns else _parameter_type(parameter, output=True)
        if columns and parameter.optional:
            type_name += "?"
        lines.append(f"    public {type_name} {prop} {{ get; }}")
    lines.append("    public IReadOnlyList<string> Warnings { get; }")
    constructor_parameters: list[str] = []
    assignments: list[str] = []
    for index, (prop, parameter, columns) in enumerate(properties):
        type_name = "int" if columns else _parameter_type(parameter, output=True)
        if columns and parameter.optional:
            type_name += "?"
        constructor_parameters.append(f"{type_name} value{index}")
        assignments.append(f"      {prop} = value{index};")
    constructor_parameters.append("IReadOnlyList<string> warnings")
    lines.append(f"    internal {function.method}Result({', '.join(constructor_parameters)}) {{")
    lines.extend(assignments)
    lines.append("      Warnings = warnings;")
    lines.append("    }")
    lines.append("  }")
    return lines


def render_native_api(description: dict[str, object]) -> str:
    """Return the deterministic C# API source for a native description."""
    functions = _parse_functions(description)
    lines = [
        "// Written by `python3 core/tools/gsp.py interface`.",
        "// Do not edit this file by hand.",
        "#nullable enable",
        "",
        "using System;",
        "using System.Collections.Generic;",
        "using Rhino.Geometry;",
        "",
        "namespace Gsp;",
        "",
        "internal static partial class NativeApi {",
    ]
    for index, function in enumerate(functions):
        if index:
            lines.append("")
        lines.extend(_render_method(function))
        lines.append("")
        lines.extend(_render_result(function))
    lines.append("}")
    return "\n".join(lines) + "\n"


def _plugin_dir(root: Path) -> Path:
    props = root / "Directory.Build.props"
    if not props.is_file():
        return root / "plugin"
    text = props.read_text(encoding="utf-8")
    match = re.search(r"<GspPluginDir>\s*([^<]*?)\s*</GspPluginDir>", text)
    value = match.group(1) if match and match.group(1) else "plugin"
    path = Path(value)
    return path if path.is_absolute() else root / path


def _normalize(data: bytes) -> str:
    return data.decode("utf-8", "replace").replace("\r\n", "\n").replace("\r", "\n")


def _first_difference(expected: str, actual: str) -> int | None:
    expected_lines = expected.splitlines()
    actual_lines = actual.splitlines()
    for index in range(max(len(expected_lines), len(actual_lines))):
        if index >= len(expected_lines) or index >= len(actual_lines):
            return index + 1
        if expected_lines[index] != actual_lines[index]:
            return index + 1
    return None


def _scan_native_calls(plugin_dir: Path, root: Path) -> list[str]:
    hits: list[str] = []
    for folder, dirnames, filenames in os.walk(plugin_dir):
        dirnames[:] = sorted(name for name in dirnames if name.lower() not in {"bin", "obj"})
        for filename in sorted(filenames):
            path = Path(folder) / filename
            if path.suffix.lower() != ".cs" or path.name == API_NAME:
                continue
            try:
                text = path.read_text(encoding="utf-8", errors="replace")
            except OSError:
                continue
            for match in CALL_PATTERN.finditer(text):
                line_number = text.count("\n", 0, match.start()) + 1
                try:
                    display = path.relative_to(root).as_posix()
                except ValueError:
                    display = str(path)
                hits.append(
                    f"FAILED: {display}:{line_number}: call Native.Call or Native.CallRaw found; use NativeApi."
                )
    return hits


def run_interface(
    root: Path,
    description: dict[str, object],
    interface_text: str,
    *,
    check: bool,
    stdout: bool,
) -> int:
    api_text = render_native_api(description)
    plugin_dir = _plugin_dir(root)
    interface_path = root / INTERFACE_NAME
    api_path = plugin_dir / API_NAME
    api_label = (
        api_path.relative_to(root).as_posix()
        if api_path.is_relative_to(root)
        else str(api_path)
    )
    if stdout:
        # Write UTF-8 bytes on each platform. On Windows, the text layer of a pipe uses the
        # code page of the system (for example cp1252), and the listing contains "×".
        buffer = getattr(sys.stdout, "buffer", None)
        if buffer is None:
            sys.stdout.write(interface_text)
        else:
            sys.stdout.flush()
            buffer.write(interface_text.encode("utf-8"))
            buffer.flush()
        return 0
    if check:
        failures: list[str] = []
        for path, expected, label in (
            (interface_path, interface_text, INTERFACE_NAME),
            (api_path, api_text, api_label),
        ):
            try:
                actual = _normalize(path.read_bytes())
            except FileNotFoundError:
                failures.append(f"FAILED: {label} is missing; first difference is line 1.")
                continue
            line = _first_difference(expected, actual)
            if line is not None:
                failures.append(f"FAILED: {label} differs at line {line}.")
        failures.extend(_scan_native_calls(plugin_dir, root))
        if failures:
            for failure in failures:
                print(failure)
            print(f"Run {WRITE_COMMAND} to write {INTERFACE_NAME} and {API_NAME}.")
            return 1
        print(f"OK: {INTERFACE_NAME} and {api_label} are current; plugin calls use NativeApi")
        return 0
    plugin_dir.mkdir(parents=True, exist_ok=True)
    interface_path.write_bytes(interface_text.encode("utf-8"))
    api_path.write_bytes(api_text.encode("utf-8"))
    print(f"wrote {INTERFACE_NAME}")
    print(f"wrote {api_path.relative_to(root).as_posix() if api_path.is_relative_to(root) else api_path}")
    return 0
