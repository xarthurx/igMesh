"""Run a plugin install test inside Rhino 8."""

from __future__ import annotations

import hashlib
import json
import math
import os
import runpy
import sys
import time
import uuid
from pathlib import Path
from types import SimpleNamespace
from typing import Any

TOOL_FOLDER = Path(__file__).resolve().parent
if str(TOOL_FOLDER) not in sys.path:
    sys.path.insert(0, str(TOOL_FOLDER))


class SettingsError(ValueError):
    """The terminal tool wrote invalid settings for this script."""


def _unknown_keys(value: dict[str, Any], allowed: set[str], where: str) -> None:
    unknown = sorted(set(value) - allowed)
    if unknown:
        raise SettingsError(f"unknown key {unknown[0]!r} in {where}")


def _text(value: Any, where: str) -> str:
    if not isinstance(value, str) or not value.strip():
        raise SettingsError(f"{where} must be a non-empty string")
    return value.strip()


def load_settings(path: Path) -> dict[str, Any]:
    """Read and validate the settings file from the terminal tool."""
    try:
        with path.open(encoding="utf-8") as stream:
            value = json.load(stream)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise SettingsError(f"cannot read install-test settings: {exc}") from None
    if not isinstance(value, dict):
        raise SettingsError("install-test settings must be a JSON object")
    mode = value.get("mode")
    if mode not in ("run", "save"):
        raise SettingsError("mode must be 'run' or 'save'")
    allowed = {"mode", "root", "plugin", "version", "record", "files"} if mode == "run" else {
        "mode", "root", "plugin", "recipe", "file", "path"
    }
    _unknown_keys(value, allowed, "settings")
    root = _text(value.get("root"), "root")
    plugin = value.get("plugin")
    if not isinstance(plugin, dict):
        raise SettingsError("plugin must be an object")
    _unknown_keys(plugin, {"name", "id"}, "plugin")
    name = _text(plugin.get("name"), "plugin.name")
    plugin_id = _text(plugin.get("id"), "plugin.id")
    try:
        plugin_id = str(uuid.UUID(plugin_id)).lower()
    except ValueError:
        raise SettingsError("plugin.id must be a UUID") from None
    result = {"mode": mode, "root": root, "plugin": {"name": name, "id": plugin_id}}
    if mode == "run":
        version = value.get("version")
        if version is not None:
            version = _text(version, "version")
        record = value.get("record")
        if record is not None:
            record = _text(record, "record")
            if Path(record).name != record or "/" in record or "\\" in record:
                raise SettingsError("record must be one file name")
        files = value.get("files")
        if not isinstance(files, list):
            raise SettingsError("files must be a list")
        jobs = []
        for index, item in enumerate(files):
            where = f"files[{index}]"
            if not isinstance(item, dict):
                raise SettingsError(f"{where} must be an object")
            _unknown_keys(item, {"file", "path", "editor", "allow_errors"}, where)
            file_name = _text(item.get("file"), f"{where}.file")
            file_path = _text(item.get("path"), f"{where}.path")
            editor = item.get("editor")
            allow_errors = item.get("allow_errors")
            if type(editor) is not bool:
                raise SettingsError(f"{where}.editor must be a boolean")
            if type(allow_errors) is not bool:
                raise SettingsError(f"{where}.allow_errors must be a boolean")
            jobs.append(
                {"file": file_name, "path": file_path, "editor": editor, "allow_errors": allow_errors}
            )
        result.update({"version": version, "record": record, "files": jobs})
    else:
        recipe = _text(value.get("recipe"), "recipe")
        file_name = _text(value.get("file"), "file")
        file_path = _text(value.get("path"), "path")
        if Path(file_name).name != file_name or "/" in file_name or "\\" in file_name:
            raise SettingsError("file must be one file name")
        if Path(file_name).suffix.lower() != ".gh":
            raise SettingsError("file must have the .gh extension")
        result.update({"recipe": recipe, "file": file_name, "path": file_path})
    return result


def saved_structure_errors(
    saved: list[dict[str, Any]], loaded: list[dict[str, Any]], plugin_id: str
) -> list[str]:
    """Compare saved component parameters with loaded plain data."""
    target = plugin_id.lower()
    loaded_by_instance = {
        item.get("instance", "").lower(): item
        for item in loaded
        if isinstance(item.get("instance"), str)
    }
    errors = []
    for item in saved:
        if str(item.get("library_id", "")).lower() != target:
            continue
        inputs, outputs = item.get("inputs"), item.get("outputs")
        if inputs is None and outputs is None:
            continue
        instance = str(item.get("instance", "")).lower()
        component = loaded_by_instance.get(instance)
        label = item.get("name", item.get("guid", instance))
        if component is None:
            errors.append(f"{label}: loaded component instance {instance} was not found")
            continue
        for side, saved_parameters in (("inputs", inputs), ("outputs", outputs)):
            if saved_parameters is None:
                continue
            loaded_parameters = component.get(side, [])
            if len(saved_parameters) != len(loaded_parameters):
                errors.append(
                    f"{label}: {side} count {len(saved_parameters)} -> {len(loaded_parameters)}"
                )
                continue
            if side == "inputs":
                for index, (before, after) in enumerate(zip(saved_parameters, loaded_parameters)):
                    if before != after.get("sources"):
                        errors.append(
                            f"{label}: input {index} source count {before} -> {after.get('sources')}"
                        )
    return errors


def record_name(plugin_name: str, version: str, platform_name: str) -> str:
    """Return a safe default record name without its JSON suffix."""
    parts = []
    for value in (plugin_name, version, platform_name):
        part = "".join(char if char.isalnum() or char in "._-" else "_" for char in value)
        part = part.strip("._-")
        parts.append(part or "unknown")
    return "-".join(parts)


def has_runtime_error(level: str, messages: list[str]) -> bool:
    """Return whether a component has an error level or error messages."""
    return level.rsplit(".", 1)[-1].lower() == "error" or bool(messages)


def find_recipe(namespace: dict[str, Any], name: str) -> Any:
    """Return one recipe function from a loaded recipes namespace."""
    function = namespace.get(name)
    if not callable(function):
        raise SettingsError(f"recipe {name!r} is not a function in recipes.py")
    return function


def _load_api() -> SimpleNamespace:
    """Load the Rhino and Grasshopper modules after the script starts in Rhino."""
    import clr
    import Rhino
    import System

    sys.modules.pop("rhino_harness", None)
    import rhino_harness as gsp

    clr.AddReference("GH_IO")
    import Grasshopper
    from GH_IO.Serialization import GH_Archive
    from Grasshopper.Kernel import GH_Document, GH_RuntimeMessageLevel, GH_SolutionMode
    from System.Drawing import Color, PointF
    from System.Reflection import BindingFlags

    return SimpleNamespace(
        clr=clr,
        Rhino=Rhino,
        System=System,
        Grasshopper=Grasshopper,
        GH_Archive=GH_Archive,
        GH_Document=GH_Document,
        GH_RuntimeMessageLevel=GH_RuntimeMessageLevel,
        GH_SolutionMode=GH_SolutionMode,
        Color=Color,
        PointF=PointF,
        BindingFlags=BindingFlags,
        gsp=gsp,
    )


def _all_members(api: SimpleNamespace) -> Any:
    return (
        api.BindingFlags.Public
        | api.BindingFlags.NonPublic
        | api.BindingFlags.Static
        | api.BindingFlags.Instance
    )


def concrete(value: Any) -> Any:
    """Return a concrete .NET implementation when Python.NET gives an interface."""
    return getattr(value, "__implementation__", value)


def _missing_objects(saved: list[dict[str, Any]], loaded: list[Any]) -> list[dict[str, str]]:
    available: dict[str, int] = {}
    for item in loaded:
        identifier = str(concrete(item).ComponentGuid).lower()
        available[identifier] = available.get(identifier, 0) + 1
    missing = []
    for entry in saved:
        identifier = entry["guid"]
        count = available.get(identifier, 0)
        if count:
            available[identifier] = count - 1
        else:
            missing.append({"guid": identifier, "name": entry.get("name", "")})
    return missing


def load_grasshopper(api: SimpleNamespace) -> Any:
    """Load Grasshopper as the Grasshopper command does, without the window."""
    identifier = api.System.Guid("b45a29b1-4343-4035-989e-044e8580d9cf")
    api.Rhino.PlugIns.PlugIn.LoadPlugIn(identifier)
    interface = api.Rhino.RhinoApp.GetPlugInObject("Grasshopper")
    api.gsp.expect(interface is not None, "Rhino gave no Grasshopper script interface")
    if not interface.IsEditorLoaded():
        interface.DisableBanner()
        interface.LoadEditor()
    api.gsp.expect(interface.IsEditorLoaded(), "the Grasshopper editor did not load")
    return interface


def loading_exceptions(api: SimpleNamespace, server: Any) -> list[str]:
    """Return a line for each plugin loading exception that Grasshopper recorded."""
    lines = []
    owner = server.GetType()
    members = list(owner.GetProperties(_all_members(api))) + list(owner.GetFields(_all_members(api)))
    for member in members:
        name = str(member.Name)
        if "xception" not in name:
            continue
        try:
            value = member.GetValue(server)
        except Exception as error:  # noqa: BLE001
            lines.append(f"{name}: cannot read ({api.gsp._message(error)})")
            continue
        if value is None:
            continue
        try:
            items = list(value)
        except TypeError:
            items = [value]
        for item in items:
            item = concrete(item)
            fields = [str(getattr(item, key, "")) for key in ("Type", "Name", "Message")]
            lines.append(f"{name}: " + " | ".join(" ".join(field.split()) for field in fields))
    return lines


def history_lines(api: SimpleNamespace, words: list[str]) -> list[str]:
    """Return command-history lines that contain one of the words."""
    text = str(api.Rhino.RhinoApp.CommandHistoryWindowText or "")
    lowered = [word.lower() for word in words]
    return [
        " ".join(line.split())
        for line in text.splitlines()
        if any(word in line.lower() for word in lowered)
    ]


def native_state(api: SimpleNamespace, library: Any) -> Any:
    """Return native facts for a plugin that has the GeoSharPlus core."""
    native = library.Assembly.GetType("Gsp.Native")
    if native is None:
        return None

    no_arguments = api.System.Array[api.System.Object]([])

    def call(name: str) -> Any:
        for method in native.GetMethods(_all_members(api)):
            if method.Name == name and method.IsStatic and method.GetParameters().Length == 0:
                return method.Invoke(None, no_arguments)
        raise RuntimeError("Gsp.Native has no static method " + name)

    path = str(native.GetProperty("LibraryPath", _all_members(api)).GetValue(None))
    return {
        "library_path": path,
        "core_version": str(call("CoreVersion")),
        "functions": sorted(str(name) for name in call("Functions")),
    }


def describe_parameters(collection: Any) -> list[dict[str, Any]]:
    result = []
    for parameter in collection:
        parameter = concrete(parameter)
        result.append(
            {
                "name": str(parameter.Name),
                "nickname": str(parameter.NickName),
                "type": str(parameter.GetType().Name),
                "access": str(parameter.Access),
                "optional": bool(parameter.Optional),
            }
        )
    return result


def inventory(api: SimpleNamespace, server: Any, plugin_id: Any) -> list[dict[str, Any]]:
    """Return the component descriptions that Grasshopper has for one plugin."""
    result = []
    for proxy in server.ObjectProxies:
        library = server.FindAssemblyByObject(proxy.Guid)
        if library is None or library.Id != plugin_id:
            continue
        made = concrete(proxy.CreateInstance())
        entry = {
            "guid": str(made.ComponentGuid).lower(),
            "class": str(made.GetType().FullName),
            "name": str(made.Name),
            "nickname": str(made.NickName),
            "category": str(made.Category),
            "subcategory": str(made.SubCategory),
            "exposure": str(made.Exposure),
            "obsolete": bool(made.Obsolete),
            "has_icon": made.Icon_24x24 is not None,
        }
        if hasattr(made, "Params") and hasattr(made.Params, "Input"):
            entry["inputs"] = describe_parameters(made.Params.Input)
            entry["outputs"] = describe_parameters(made.Params.Output)
        result.append(entry)
    return sorted(result, key=lambda entry: entry["guid"])


def place(api: SimpleNamespace, item: Any, x: float, y: float) -> None:
    if item.Attributes is None:
        item.CreateAttributes()
    item.Attributes.Pivot = api.PointF(float(x), float(y))
    item.Attributes.ExpireLayout()


def save_document(api: SimpleNamespace, document: Any, path: str) -> None:
    """Write one document to a Grasshopper archive."""
    archive = api.GH_Archive()
    api.gsp.expect(archive.AppendObject(document, "Definition"), "the document did not go in an archive")
    archive.WriteToFile(path, True, False)
    api.gsp.expect(os.path.isfile(path), f"{path} was not written")


def build_all_components(api: SimpleNamespace, server: Any, components: list[dict[str, Any]], path: str) -> int:
    """Save one instance of each component of the plugin."""
    document = api.GH_Document()
    try:
        for index, entry in enumerate(components):
            item = concrete(server.EmitObject(api.System.Guid(entry["guid"])))
            api.gsp.expect(item is not None, f"Grasshopper cannot make {entry['class']}")
            document.AddObject(item, False)
            place(api, item, 150 + 340 * (index % 6), 120 + 300 * (index // 6))
        save_document(api, document, path)
        return int(document.ObjectCount)
    finally:
        document.Dispose()


class Output:
    """One output parameter of a component in a recipe document."""

    def __init__(self, component: Any, index: int):
        self.component = component
        self.index = index


class Builder:
    """Make a document with component instances, sources, and wires."""

    def __init__(self, api: SimpleNamespace, server: Any, components: list[dict[str, Any]]):
        self.api = api
        self.server = server
        self.guids = {entry["class"].split(".")[-1]: entry["guid"] for entry in components}
        self.document = api.GH_Document()
        self.depths: dict[str, int] = {}
        self.heights: dict[int, float] = {}

    def _place(self, item: Any, depth: int, size: int) -> None:
        y = self.heights.get(depth, 60.0)
        place(self.api, item, 140.0 + 300.0 * depth, y + 11.0 * size)
        self.heights[depth] = y + 22.0 * size + 40.0
        self.depths[str(item.InstanceGuid)] = depth

    def source(self, values: Any) -> Any:
        parameter = self.api.gsp._source_parameter(values)
        self.document.AddObject(parameter, False)
        self._place(parameter, 0, 1)
        return parameter

    def output(self, component: Any, index: int) -> Output:
        if index < 0 or index >= int(component.Params.Output.Count):
            raise ValueError(f"output index {index} is out of range")
        return Output(component, index)

    def component(self, class_name: str, inputs: list[Any]) -> Any:
        self.api.gsp.expect(class_name in self.guids, f"the plugin has no component class {class_name}")
        item = concrete(self.server.EmitObject(self.api.System.Guid(self.guids[class_name])))
        self.api.gsp.expect(item is not None, f"Grasshopper cannot make {class_name}")
        self.document.AddObject(item, False)
        targets = item.Params.Input
        self.api.gsp.expect(
            len(inputs) <= targets.Count,
            f"{class_name} has {targets.Count} inputs, but the recipe gives {len(inputs)}",
        )
        depth = 1
        for index, value in enumerate(inputs):
            if value is None:
                continue
            if isinstance(value, Output):
                parameter = value.component.Params.Output[value.index]
                depth = max(depth, self.depths[str(value.component.InstanceGuid)] + 1)
            elif hasattr(value, "AddSource"):
                parameter = value
            else:
                parameter = self.source(value)
            targets[index].AddSource(parameter)
        self._place(item, depth, max(targets.Count, item.Params.Output.Count, 1))
        return item


def archive_messages(api: SimpleNamespace, archive: Any) -> list[str]:
    try:
        return [f"{message.Type}: {' '.join(str(message.Message).split())}" for message in archive.Messages]
    except Exception as error:  # noqa: BLE001
        return [f"(the archive messages cannot be read: {api.gsp._message(error)})"]


def _parameter_chunks(container: Any, name: str) -> list[Any]:
    result = []
    index = 0
    while True:
        chunk = container.FindChunk(name, index)
        if chunk is None:
            return result
        result.append(chunk)
        index += 1


def _saved_object(chunk: Any) -> dict[str, Any]:
    container = chunk.FindChunk("Container")
    if container is None:
        return {"guid": str(chunk.GetGuid("GUID")).lower(), "library_id": None}
    try:
        library_id = str(chunk.GetGuid("Lib")).lower()
    except Exception:  # noqa: BLE001
        library_id = None
    inputs = [int(item.GetInt32("SourceCount")) for item in _parameter_chunks(container, "param_input")]
    outputs = [int(item.GetInt32("SourceCount")) for item in _parameter_chunks(container, "param_output")]
    has_params = bool(inputs or outputs)
    return {
        "guid": str(chunk.GetGuid("GUID")).lower(),
        "library_id": library_id,
        "instance": str(container.GetGuid("InstanceGuid")).lower(),
        "name": str(container.GetString("Name")),
        "inputs": inputs if has_params else None,
        "outputs": outputs if has_params else None,
    }


def read_document(api: SimpleNamespace, path: str) -> tuple[Any, list[dict[str, Any]], bool, list[str]]:
    """Read a `.gh` file and return its saved object data."""
    archive = api.GH_Archive()
    api.gsp.expect(archive.ReadFromFile(path), f"cannot read {path}")
    objects = archive.GetRootNode.FindChunk("Definition").FindChunk("DefinitionObjects")
    saved = []
    for index in range(objects.GetInt32("ObjectCount")):
        saved.append(_saved_object(objects.FindChunk("Object", index)))
    document = api.GH_Document()
    extracted = bool(archive.ExtractObject(document, "Definition"))
    return document, saved, extracted, archive_messages(api, archive)


def count_kind(kinds: dict[str, int], name: str) -> None:
    kinds[name] = kinds.get(name, 0) + 1


def flatten(api: SimpleNamespace, value: Any, kinds: dict[str, int], numbers: list[float], texts: list[str]) -> None:
    """Add the numbers and text of one output value to summary lists."""
    geometry = api.Rhino.Geometry
    if value is None:
        count_kind(kinds, "None")
    elif isinstance(value, bool):
        count_kind(kinds, "bool")
        numbers.append(1.0 if value else 0.0)
    elif isinstance(value, (int, float)):
        count_kind(kinds, "number")
        numbers.append(float(value))
    elif isinstance(value, str):
        count_kind(kinds, "text")
        texts.append(value)
    else:
        name = str(value.GetType().Name) if hasattr(value, "GetType") else type(value).__name__
        count_kind(kinds, name)
        try:
            if isinstance(value, (geometry.Point3d, geometry.Vector3d)):
                numbers.extend((value.X, value.Y, value.Z))
            elif isinstance(value, geometry.Plane):
                origin, axis = value.Origin, value.ZAxis
                numbers.extend((origin.X, origin.Y, origin.Z, axis.X, axis.Y, axis.Z))
            elif isinstance(value, geometry.Line):
                start, end = value.From, value.To
                numbers.extend((start.X, start.Y, start.Z, end.X, end.Y, end.Z))
            elif isinstance(value, geometry.Interval):
                numbers.extend((value.T0, value.T1))
            elif isinstance(value, geometry.Mesh):
                points = list(value.Vertices.ToPoint3dArray())
                numbers.extend((float(len(points)), float(value.Faces.Count)))
                numbers.extend((math.fsum(point.X for point in points), math.fsum(point.Y for point in points)))
                numbers.append(math.fsum(point.Z for point in points))
                colors = value.VertexColors
                numbers.append(float(colors.Count))
                if colors.Count:
                    numbers.append(float(sum(color.ToArgb() & 0xFFFFFF for color in colors)))
            elif isinstance(value, geometry.Curve):
                start, end = value.PointAtStart, value.PointAtEnd
                numbers.append(float(value.GetLength()))
                numbers.extend((start.X, start.Y, start.Z, end.X, end.Y, end.Z))
            elif isinstance(value, geometry.Brep):
                box = value.GetBoundingBox(True)
                numbers.append(float(value.Faces.Count))
                numbers.extend((box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z))
            elif isinstance(value, api.Color):
                numbers.append(float(value.ToArgb()))
            elif isinstance(value, geometry.Rectangle3d):
                center = value.Center
                numbers.extend((value.Width, value.Height, center.X, center.Y, center.Z))
            elif isinstance(value, geometry.Transform):
                numbers.extend(value[row, column] for row in range(4) for column in range(4))
        except Exception:  # noqa: BLE001
            count_kind(kinds, name + " (no summary)")


def summarize(api: SimpleNamespace, values: list[Any]) -> dict[str, Any]:
    """Return a small summary of parameter values."""
    kinds: dict[str, int] = {}
    numbers: list[float] = []
    texts: list[str] = []
    for value in values:
        flatten(api, value, kinds, numbers, texts)
    result: dict[str, Any] = {"count": len(values), "kinds": kinds}
    if numbers:
        numbers = [float(number) for number in numbers]
        finite = [number for number in numbers if math.isfinite(number)]
        result["numbers"] = len(numbers)
        result["nonfinite"] = len(numbers) - len(finite)
        if finite:
            result["sum"] = math.fsum(finite)
            result["abs"] = math.fsum(abs(number) for number in finite)
            result["min"] = min(finite)
            result["max"] = max(finite)
        joined = ",".join(f"{number:.9g}" for number in numbers)
        result["sequence"] = hashlib.sha1(joined.encode("ascii")).hexdigest()[:16]
    if texts:
        result["texts"] = len(texts)
        result["text_sha"] = hashlib.sha1("\n".join(texts).encode("utf-8")).hexdigest()[:16]
        result["text_head"] = texts[0][:160]
    return result


def record_parameter(api: SimpleNamespace, parameter: Any) -> dict[str, Any]:
    data = parameter.VolatileData
    branches = api.gsp._branches(data)
    return {
        "name": str(parameter.Name),
        "nickname": str(parameter.NickName),
        "type": str(concrete(parameter).GetType().Name),
        "sources": int(parameter.SourceCount),
        "recipients": int(parameter.Recipients.Count),
        "paths": [list(path) for path in api.gsp._paths(data)],
        "counts": [len(branch) for branch in branches],
        "summary": summarize(api, [value for branch in branches for value in branch]),
    }


def record_object(api: SimpleNamespace, server: Any, item: Any) -> dict[str, Any]:
    """Return the state of one document object after its solution."""
    item = concrete(item)
    library = server.FindAssemblyByObject(item.ComponentGuid)
    entry = {
        "guid": str(item.ComponentGuid).lower(),
        "instance": str(item.InstanceGuid).lower(),
        "name": str(item.Name),
        "nickname": str(item.NickName),
        "type": str(item.GetType().FullName),
        "library": None if library is None else f"{library.Name} {library.Version}",
        "library_id": None if library is None else str(library.Id).lower(),
    }
    try:
        if hasattr(item, "Params") and hasattr(item.Params, "Input"):
            entry["kind"] = "component"
            entry["obsolete"] = bool(item.Obsolete)
            entry["message"] = str(item.Message or "")
            entry["level"] = str(item.RuntimeMessageLevel)
            for key, level in (
                ("errors", api.GH_RuntimeMessageLevel.Error),
                ("warnings", api.GH_RuntimeMessageLevel.Warning),
                ("remarks", api.GH_RuntimeMessageLevel.Remark),
            ):
                entry[key] = [" ".join(str(text).split()) for text in item.RuntimeMessages(level)]
            entry["inputs"] = [record_parameter(api, parameter) for parameter in item.Params.Input]
            entry["outputs"] = [record_parameter(api, parameter) for parameter in item.Params.Output]
        elif hasattr(item, "VolatileData"):
            entry["kind"] = "parameter"
            entry["level"] = str(item.RuntimeMessageLevel)
            entry["data"] = record_parameter(api, item)
        else:
            entry["kind"] = "other"
    except Exception as error:  # noqa: BLE001
        entry["record_error"] = api.gsp._message(error)
    return entry


def _loaded_structure(api: SimpleNamespace, server: Any, item: Any) -> dict[str, Any]:
    item = concrete(item)
    library = server.FindAssemblyByObject(item.ComponentGuid)
    if not hasattr(item, "Params") or not hasattr(item.Params, "Input"):
        return {"instance": str(item.InstanceGuid).lower(), "library_id": None}
    return {
        "instance": str(item.InstanceGuid).lower(),
        "library_id": None if library is None else str(library.Id).lower(),
        "inputs": [{"sources": int(parameter.SourceCount)} for parameter in item.Params.Input],
        "outputs": [{"sources": int(parameter.SourceCount)} for parameter in item.Params.Output],
    }


def show_in_editor(api: SimpleNamespace, path: str) -> dict[str, Any]:
    """Give a new document of a file to the Grasshopper editor and remove it again.

    The function does not use the open command of the editor, for two reasons. The command
    adds the file to the list of recent files of the user. If an autosave copy of the file
    exists, the command asks a question in a dialog, and the script stops until a person
    answers.
    """
    documents = api.Grasshopper.Instances.DocumentServer
    canvas = api.Grasshopper.Instances.ActiveCanvas
    api.gsp.expect(canvas is not None, "the Grasshopper editor has no canvas")
    same = api.System.Object.ReferenceEquals
    before = int(documents.DocumentCount)
    previous = canvas.Document
    start = time.time()
    document, _, extracted, _ = read_document(api, path)
    result: dict[str, Any] = {"extracted": extracted, "documents_before": before}
    added = False
    try:
        documents.AddDocument(document)
        added = True
        canvas.Document = document
        result["documents_after"] = int(documents.DocumentCount)
        result["active"] = bool(same(canvas.Document, document))
        result["objects"] = int(document.ObjectCount)
        result["without_attributes"] = sum(
            1 for item in document.Objects if concrete(item).Attributes is None
        )
    finally:
        if added:
            documents.RemoveDocument(document)
        if same(canvas.Document, document):
            canvas.Document = None
        if previous is not None and not same(canvas.Document, previous):
            canvas.Document = previous
        result["documents_end"] = int(documents.DocumentCount)
        result["removed"] = not bool(same(canvas.Document, document))
        document.Dispose()
    result["seconds"] = round(time.time() - start, 3)
    return result


def _package_folder(location: str, name: str, version: str) -> bool:
    parts = [part.lower() for part in location.replace("\\", "/").split("/") if part]
    for index, part in enumerate(parts[:-3]):
        if part == "packages" and parts[index + 2] == name.lower() and parts[index + 3] == version.lower():
            return True
    return False


def _write_record(path: Path, record: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    with temporary.open("w", encoding="utf-8", newline="\n") as stream:
        json.dump(record, stream, indent=1, sort_keys=True)
        stream.write("\n")
    os.replace(str(temporary), str(path))


def _write_run_record(settings: dict[str, Any], record: dict[str, Any], folder: Path) -> Path:
    plugin = settings["plugin"]
    actual = record["plugins"].get(plugin["name"], {})
    version = actual.get("version") or "not-installed"
    platform_name = "windows" if sys.platform == "win32" else "macos"
    name = settings["record"] or record_name(plugin["name"], version, platform_name)
    if name.lower().endswith(".json"):
        path = folder / name
    else:
        path = folder / (name + ".json")
    _write_record(path, record)
    return path


def _run_install_test(api: SimpleNamespace, settings: dict[str, Any], report: Any) -> None:
    root = settings["root"]
    plugin = settings["plugin"]
    name = plugin["name"]
    plugin_guid = api.System.Guid(plugin["id"])
    runtime = api.System.Runtime.InteropServices.RuntimeInformation
    record: dict[str, Any] = {
        "mode": "run",
        "rhino": str(api.Rhino.RhinoApp.Version),
        "runtime": str(runtime.FrameworkDescription),
        "system": f"{runtime.OSDescription}, {runtime.ProcessArchitecture}",
        "plugins": {},
        "documents": {},
        "editor": {},
    }
    state: dict[str, Any] = {}
    try:
        def step_load() -> None:
            start = time.time()
            state["interface"] = load_grasshopper(api)
            state["server"] = api.Grasshopper.Instances.ComponentServer
            report.info(f"Grasshopper loaded in {time.time() - start:.1f} s")
            report.info("Grasshopper: " + str(api.Grasshopper.Versioning.Version))
            errors = loading_exceptions(api, state["server"])
            record["loading_exceptions"] = errors
            for line in errors:
                report.info("loading exception: " + line[:300])
            record["history"] = history_lines(api, [name, "unable to load", "failed to load", "error loading"])
            for line in record["history"]:
                report.info("command history: " + line[:300])
            bad = [line for line in errors if name.lower() in line.lower()]
            api.gsp.expect(not bad, "Grasshopper recorded a loading exception: " + "; ".join(bad))

        report.run("Grasshopper loads with its own plugin loader", step_load)
        if "server" not in state:
            return
        server = state["server"]
        requested = settings["version"]
        entry: dict[str, Any] = {
            "id": plugin["id"],
            "expected_version": requested,
            "present": False,
            "version": None,
            "components": [],
        }
        record["plugins"][name] = entry

        def step_plugin() -> None:
            library = server.FindAssembly(plugin_guid)
            api.gsp.expect(library is not None, f"Grasshopper did not load {name}")
            entry["present"] = True
            entry["name"] = str(library.Name)
            entry["version"] = str(library.Version)
            entry["location"] = str(library.Location or "")
            entry["assembly"] = str(library.Assembly.FullName)
            report.info(f"{name}: version {entry['version']} from {entry['location']}")
            entry["components"] = inventory(api, server, library.Id)
            report.info(f"{name}: {len(entry['components'])} components")
            entry["native"] = native_state(api, library)
            if entry["native"] is not None:
                native = entry["native"]
                report.info(
                    f"{name}: native library {native['library_path']}, core "
                    f"{native['core_version']}, {len(native['functions'])} functions"
                )
                api.gsp.expect(
                    os.path.normcase(os.path.realpath(os.path.dirname(native["library_path"])))
                    == os.path.normcase(os.path.realpath(os.path.dirname(entry["location"]))),
                    f"the native library of {name} is not in the plugin folder",
                )
            if requested is not None:
                api.gsp.expect_equal(entry["version"], requested, f"the version of {name}")
                api.gsp.expect(
                    _package_folder(entry["location"], name, requested),
                    f"{name} was not loaded from its package folder: {entry['location']}",
                )

        report.run(f"plugin {name}: Grasshopper loaded", step_plugin)
        if not entry.get("present"):
            return

        for job in settings["files"]:
            state_for_file: dict[str, Any] = {}
            file_name, path = job["file"], job["path"]
            document_record: dict[str, Any] = {"file": file_name}
            record["documents"][file_name] = document_record

            def step_read(
                path: str = path,
                state_for_file: dict[str, Any] = state_for_file,
                document_record: dict[str, Any] = document_record,
            ) -> None:
                started = time.time()
                document, saved, extracted, messages = read_document(api, path)
                state_for_file.update(
                    {"document": document, "saved": saved, "extracted": extracted, "messages": messages}
                )
                loaded = list(document.Objects)
                missing = _missing_objects(saved, loaded)
                document_record.update(
                    {
                        "saved_objects": len(saved),
                        "loaded_objects": len(loaded),
                        "extracted": extracted,
                        "missing": missing,
                        "archive_messages": messages,
                        "read_seconds": round(time.time() - started, 3),
                    }
                )
                api.gsp.expect(extracted, "Grasshopper did not make the document")
                api.gsp.expect(
                    not missing,
                    "objects of the file are missing: "
                    + ", ".join(f"{item['name']} {item['guid']}" for item in missing),
                )
                problems = [line for line in messages if line.lower().startswith("error")]
                api.gsp.expect(not problems, "the file gave errors: " + "; ".join(problems))
                state_for_file["read_passed"] = True

            report.run(f"read {file_name}", step_read)

            def step_structure(
                state_for_file: dict[str, Any] = state_for_file,
                document_record: dict[str, Any] = document_record,
            ) -> None:
                if "document" not in state_for_file:
                    raise AssertionError("the file did not load")
                saved = state_for_file["saved"]
                loaded = [
                    _loaded_structure(api, server, item)
                    for item in state_for_file["document"].Objects
                ]
                errors = saved_structure_errors(saved, loaded, plugin["id"])
                document_record["structure_errors"] = errors
                api.gsp.expect(not errors, "; ".join(errors))

            report.run(f"saved parameters and wires of {file_name}", step_structure)

            def step_solve(
                state_for_file: dict[str, Any] = state_for_file,
                document_record: dict[str, Any] = document_record,
                file_name: str = file_name,
                job: dict[str, Any] = job,
            ) -> None:
                if "document" not in state_for_file:
                    raise AssertionError("the file did not load")
                document = state_for_file["document"]
                started = time.time()
                document.Enabled = True
                document.NewSolution(True, api.GH_SolutionMode.Silent)
                document_record["solve_seconds"] = round(time.time() - started, 3)
                objects = [record_object(api, server, item) for item in document.Objects]
                document_record["objects"] = objects
                levels: dict[str, int] = {}
                plugin_errors = []
                plugin_error_components = 0
                for item in objects:
                    if item.get("kind") == "component":
                        level = item.get("level", "")
                        levels[level] = levels.get(level, 0) + 1
                        if str(item.get("library_id") or "").lower() == plugin["id"].lower():
                            errors = item.get("errors", [])
                            if has_runtime_error(level, errors):
                                plugin_error_components += 1
                                if errors:
                                    plugin_errors.extend(errors)
                                else:
                                    plugin_errors.append(
                                        f"{item.get('name', item.get('guid', 'component'))}: "
                                        "RuntimeMessageLevel.Error with no message"
                                    )
                document_record["levels"] = levels
                report.info(
                    f"{file_name}: {document_record.get('loaded_objects', 0)} of "
                    f"{document_record.get('saved_objects', 0)} objects, solved in "
                    f"{document_record['solve_seconds']} s, component levels {levels}"
                )
                if plugin_error_components:
                    api.gsp.expect(
                        job["allow_errors"],
                        "plugin components have runtime errors: " + "; ".join(plugin_errors),
                    )
                    report.info(
                        f"{file_name}: {plugin_error_components} plugin components with runtime errors allowed"
                    )

            report.run(f"solve {file_name}", step_solve)
            for line in state_for_file.get("messages", []):
                report.info(f"{file_name}: archive message: {line[:300]}")
            document = state_for_file.get("document")
            if document is not None:
                document.Dispose()

            if job["editor"]:
                def step_editor(
                    path: str = path,
                    file_name: str = file_name,
                    document_record: dict[str, Any] = document_record,
                    state_for_file: dict[str, Any] = state_for_file,
                ) -> None:
                    api.gsp.expect(
                        state_for_file.get("read_passed", False),
                        "the editor did not get the file, because the read test failed",
                    )
                    result = show_in_editor(api, path)
                    record["editor"][file_name] = result
                    report.info(f"{file_name}: editor result {result}")
                    api.gsp.expect(result["extracted"], "Grasshopper did not make the document")
                    api.gsp.expect(
                        result.get("active", False), "the canvas of the editor did not take the document"
                    )
                    api.gsp.expect_equal(
                        result.get("objects"), document_record.get("saved_objects"),
                        "the object count in the editor",
                    )
                    api.gsp.expect_equal(
                        result.get("without_attributes"), 0, "the number of objects without attributes"
                    )
                    api.gsp.expect_equal(
                        result.get("documents_end"), result.get("documents_before"),
                        "the number of documents in the editor after the test",
                    )
                    api.gsp.expect(result.get("removed", False), "the canvas keeps the document")

                report.run(f"show {file_name} in the Grasshopper editor", step_editor)
    finally:
        folder = Path(root) / "artifacts" / "install-test"
        path = _write_run_record(settings, record, folder)
        report.info("record: " + str(path))


def _run_save(api: SimpleNamespace, settings: dict[str, Any], report: Any) -> None:
    plugin = settings["plugin"]
    server_state: dict[str, Any] = {}
    target = Path(settings["path"])

    def step_load() -> None:
        load_grasshopper(api)
        server = api.Grasshopper.Instances.ComponentServer
        library = server.FindAssembly(api.System.Guid(plugin["id"]))
        api.gsp.expect(library is not None, f"Grasshopper did not load {plugin['name']}")
        server_state["server"] = server
        server_state["components"] = inventory(api, server, library.Id)
        api.gsp.expect(server_state["components"], f"{plugin['name']} has no components in this Rhino")

    report.run("Grasshopper loads the plugin", step_load)
    if "server" not in server_state:
        return

    def step_save() -> None:
        api.gsp.expect(not target.exists(), f"refusing to replace existing file: {target}")
        components = server_state["components"]
        if settings["recipe"] == "all-components":
            count = build_all_components(api, server_state["server"], components, str(target))
        else:
            namespace = runpy.run_path(str(Path(settings["root"]) / "tests" / "compat" / "recipes.py"))
            recipe = find_recipe(namespace, settings["recipe"])
            builder = Builder(api, server_state["server"], components)
            try:
                recipe(builder)
                save_document(api, builder.document, str(target))
                count = int(builder.document.ObjectCount)
            finally:
                builder.document.Dispose()
        report.info(f"{settings['file']}: {count} objects, {target.stat().st_size} bytes")

    report.run(f"save {settings['file']} with {settings['recipe']}", step_save)


def main(settings_path: Path) -> int:
    """Run a settings file inside Rhino and write its report."""
    settings = load_settings(settings_path)
    api = _load_api()
    report = api.gsp.Report(settings["root"], "install-test")
    try:
        if settings["mode"] == "run":
            _run_install_test(api, settings, report)
        else:
            _run_save(api, settings, report)
    except Exception as error:  # noqa: BLE001
        message = api.gsp._message(error)
        report.info(f"install test failed: {message}")
        report.run("install test script", lambda: api.gsp.expect(False, message))
    finally:
        report.finish()
    return 0 if report.failures == 0 and report.tests > 0 else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("usage: rhino_install_test.py SETTINGS.json")
    raise SystemExit(main(Path(sys.argv[1])))
