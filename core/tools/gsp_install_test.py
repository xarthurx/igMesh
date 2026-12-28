"""Run and compare a plugin's Grasshopper install test."""

from __future__ import annotations

import argparse
import ast
import json
import sys
import tempfile
import uuid
from collections.abc import Callable, Sequence
from importlib import import_module
from pathlib import Path
from typing import Any, Optional

# In the isolated mode of Python (-I), the folder of this file is not on the module path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
rhino_runner = import_module("rhino_runner")
RhinoBusyError = rhino_runner.RhinoBusyError
ToolError = rhino_runner.ToolError
run_script = rhino_runner.run_script

INSTALL_FOLDER = ("artifacts", "install-test")
INSTALL_SCRIPT = Path(__file__).with_name("rhino_install_test.py")
RECORD_KEYS = ("plugins", "documents")
SAME, SINGLE = 1e-12, 1e-5


def _unknown_keys(value: dict[str, Any], allowed: set[str], where: str) -> None:
    for key in sorted(set(value) - allowed):
        raise ToolError(f"unknown key {key!r} in {where}")


def _required_text(value: Any, where: str) -> str:
    if not isinstance(value, str) or not value.strip():
        raise ToolError(f"{where} must be a non-empty string")
    return value.strip()


def load_config(root: Path) -> dict[str, Any]:
    """Read and validate the plugin install-test configuration."""
    compat = root / "tests" / "compat"
    path = compat / "install-test.json"
    try:
        with path.open(encoding="utf-8") as stream:
            raw = json.load(stream)
    except FileNotFoundError:
        raise ToolError(f"install-test configuration was not found: {path}") from None
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ToolError(f"cannot read install-test configuration {path}: {exc}") from None
    if not isinstance(raw, dict):
        raise ToolError("install-test configuration must be a JSON object")
    _unknown_keys(raw, {"plugin", "files"}, "install-test configuration")

    plugin = raw.get("plugin")
    if not isinstance(plugin, dict):
        raise ToolError("plugin must be an object")
    _unknown_keys(plugin, {"name", "id"}, "plugin")
    name = _required_text(plugin.get("name"), "plugin.name")
    plugin_id = _required_text(plugin.get("id"), "plugin.id")
    try:
        plugin_id = str(uuid.UUID(plugin_id)).lower()
    except ValueError:
        raise ToolError("plugin.id must be a UUID") from None

    raw_files = raw.get("files")
    jobs = []
    if "files" not in raw:
        for file_path in sorted(compat.glob("*.gh"), key=lambda item: item.name):
            jobs.append(
                {"file": file_path.name, "path": str(file_path.resolve()), "editor": True, "allow_errors": False}
            )
    else:
        if not isinstance(raw_files, list):
            raise ToolError("files must be a list")
        for index, entry in enumerate(raw_files):
            where = f"files[{index}]"
            if not isinstance(entry, dict):
                raise ToolError(f"{where} must be an object")
            _unknown_keys(entry, {"file", "editor", "allow_errors"}, where)
            file_name = _required_text(entry.get("file"), f"{where}.file")
            editor = entry.get("editor", True)
            allow_errors = entry.get("allow_errors", False)
            if type(editor) is not bool:
                raise ToolError(f"{where}.editor must be a boolean")
            if type(allow_errors) is not bool:
                raise ToolError(f"{where}.allow_errors must be a boolean")
            file_path = (compat / file_name).resolve()
            if Path(file_name).is_absolute():
                raise ToolError(f"{where}.file must be relative to tests/compat")
            if not file_path.is_file():
                raise ToolError(f"compatibility file was not found: {file_path}")
            jobs.append(
                {
                    "file": file_name,
                    "path": str(file_path),
                    "editor": editor,
                    "allow_errors": allow_errors,
                }
            )
    return {"plugin": {"name": name, "id": plugin_id}, "files": jobs}


def recipe_exists(compat: Path, name: str) -> bool:
    """Return whether a recipe is built in or defined in recipes.py."""
    if name == "all-components":
        return True
    path = compat / "recipes.py"
    if not path.is_file():
        return False
    try:
        tree = ast.parse(path.read_text(encoding="utf-8"), filename=str(path))
    except (OSError, UnicodeError, SyntaxError):
        return False
    return any(
        isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)) and node.name == name
        for node in tree.body
    )


def validate_save(root: Path, recipe: str, file_name: str) -> Path:
    """Validate a save request and return its target path."""
    recipe = _required_text(recipe, "recipe")
    file_name = _required_text(file_name, "file")
    if Path(file_name).name != file_name or "/" in file_name or "\\" in file_name:
        raise ToolError("file must be a name in tests/compat")
    if Path(file_name).suffix.lower() != ".gh":
        raise ToolError("file must have the .gh extension")
    compat = root / "tests" / "compat"
    if not recipe_exists(compat, recipe):
        raise ToolError(f"recipe {recipe!r} was not found in {compat / 'recipes.py'}")
    target = compat / file_name
    if target.exists():
        raise ToolError(f"refusing to replace existing file: {target}")
    return target


def make_settings(root: Path, command: str, config: dict[str, Any], args: argparse.Namespace) -> dict[str, Any]:
    """Return the settings object that the Rhino script reads."""
    settings = {
        "mode": command,
        "root": str(root.resolve()),
        "plugin": config["plugin"],
    }
    if command == "run":
        if args.record:
            record_path(root.joinpath(*INSTALL_FOLDER), args.record)
        settings["version"] = args.version
        settings["record"] = args.record
        settings["files"] = config["files"]
    else:
        target = validate_save(root, args.recipe, args.file)
        settings["recipe"] = args.recipe
        settings["file"] = args.file
        settings["path"] = str(target.resolve())
    return settings


def write_settings(folder: Path, settings: dict[str, Any]) -> Path:
    """Write a unique settings file below the install-test folder."""
    folder.mkdir(parents=True, exist_ok=True)
    path: Optional[Path] = None  # noqa: UP045
    try:
        with tempfile.NamedTemporaryFile(
            mode="w",
            encoding="utf-8",
            newline="\n",
            prefix="settings-",
            suffix=".json",
            dir=folder,
            delete=False,
        ) as handle:
            path = Path(handle.name)
            json.dump(settings, handle, indent=2, sort_keys=True)
            handle.write("\n")
    except OSError:
        if path is not None:
            path.unlink(missing_ok=True)
        raise
    if path is None:
        raise ToolError("the settings file was not written")
    return path


def record_path(folder: Path, name: str) -> Path:
    """Return a safe record path for an explicit record name."""
    name = _required_text(name, "record name")
    if Path(name).name != name or "/" in name or "\\" in name:
        raise ToolError("record name must be one file name")
    if name in (".", ".."):
        raise ToolError("record name must be one file name")
    return folder / (name if name.lower().endswith(".json") else name + ".json")


def _check_record(data: Any, path: Path) -> dict[str, Any]:
    """Check the fields that compare uses and return the record."""
    def fail(detail: str) -> None:
        raise ToolError(f"not an install-test record: {path} ({detail})")

    def check_text(value: Any, detail: str, allow_none: bool = False) -> None:
        if allow_none and value is None:
            return
        if not isinstance(value, str):
            fail(detail)

    def check_count(value: Any, detail: str) -> None:
        if type(value) is not int or value < 0:
            fail(detail)

    def check_summary(value: Any) -> None:
        if not isinstance(value, dict):
            fail("bad parameter summary")
        for key in ("count", "numbers", "nonfinite", "texts"):
            if key in value:
                check_count(value[key], f"bad summary {key}")
        kinds = value.get("kinds", {})
        if not isinstance(kinds, dict) or any(
            not isinstance(key, str) or type(count) is not int or count < 0
            for key, count in kinds.items()
        ):
            fail("bad summary kinds")
        for key in ("sum", "abs", "min", "max"):
            if key in value and (type(value[key]) not in (int, float)):
                fail(f"bad summary {key}")
        for key in ("sequence", "text_sha", "text_head"):
            if key in value and not isinstance(value[key], str):
                fail(f"bad summary {key}")

    def check_live_parameter(parameter: Any) -> None:
        if not isinstance(parameter, dict):
            fail("bad document parameter")
        for key in ("name", "nickname"):
            if key in parameter:
                check_text(parameter[key], f"bad parameter {key}")
        if "sources" in parameter:
            check_count(parameter["sources"], "bad parameter sources")
        if "recipients" in parameter:
            check_count(parameter["recipients"], "bad parameter recipients")
        if "counts" in parameter:
            counts = parameter["counts"]
            if not isinstance(counts, list):
                fail("bad parameter branch counts")
            for count in counts:
                check_count(count, "bad parameter branch count")
        if "summary" in parameter:
            check_summary(parameter["summary"])

    if not isinstance(data, dict):
        fail("top-level value is not an object")
    for key in RECORD_KEYS:
        if not isinstance(data.get(key), dict):
            fail(f"missing object {key}")
    for name, plugin in data["plugins"].items():
        if not isinstance(name, str) or not isinstance(plugin, dict):
            fail("bad plugin entry")
        check_text(plugin.get("id"), "bad plugin identifier")
        present = plugin.get("present", True)
        if type(present) is not bool:
            fail("bad plugin present state")
        if not present:
            plugin.setdefault("version", None)
            plugin.setdefault("components", [])
        version = plugin.get("version")
        if present:
            check_text(version, "bad plugin version")
        elif version is not None and not isinstance(version, str):
            fail("bad plugin version")
        components = plugin.get("components")
        if not isinstance(components, list):
            fail("bad components")
        for component in components:
            if not isinstance(component, dict) or not isinstance(component.get("guid"), str):
                fail("bad component")
            for side in ("inputs", "outputs"):
                parameters = component.get(side, [])
                if not isinstance(parameters, list):
                    fail(f"bad component {side}")
                for parameter in parameters:
                    if not isinstance(parameter, dict):
                        fail("bad component parameter")
                    if not isinstance(parameter.get("type"), str):
                        fail("bad component parameter type")
                    if not isinstance(parameter.get("access"), str):
                        fail("bad component parameter access")
                    if type(parameter.get("optional")) is not bool:
                        fail("bad component parameter optional state")
    for name, document in data["documents"].items():
        if not isinstance(name, str) or not isinstance(document, dict):
            fail("bad document entry")
        objects = document.get("objects")
        if not isinstance(objects, list):
            fail("bad document objects")
        for key in ("saved_objects", "loaded_objects"):
            if key in document:
                check_count(document[key], f"bad document {key}")
        for key in ("solve_seconds", "read_seconds"):
            if key in document and type(document[key]) not in (int, float):
                fail(f"bad document {key}")
        if "missing" in document and not isinstance(document["missing"], list):
            fail("bad missing-object list")
        for item in objects:
            if not isinstance(item, dict) or not isinstance(item.get("instance"), str):
                fail("bad document object")
            for key in ("guid", "name", "nickname", "kind", "level", "message", "record_error"):
                if key in item:
                    check_text(item[key], f"bad document object {key}", allow_none=key == "record_error")
            check_text(item.get("library_id"), "bad document object library identifier", allow_none=True)
            for key in ("errors", "warnings", "remarks"):
                if key in item and (
                    not isinstance(item[key], list)
                    or any(not isinstance(message, str) for message in item[key])
                ):
                    fail(f"bad document object {key}")
            for side in ("inputs", "outputs"):
                if side in item:
                    if not isinstance(item[side], list):
                        fail(f"bad document object {side}")
                    for parameter in item[side]:
                        check_live_parameter(parameter)
            if item.get("kind") == "parameter" and "data" in item:
                check_live_parameter(item["data"])
    return data


def load_record(path: Path) -> dict[str, Any]:
    """Read and validate one install-test record."""
    try:
        with path.open(encoding="utf-8") as stream:
            return _check_record(json.load(stream), path)
    except ToolError:
        raise
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ToolError(f"cannot read install-test record {path}: {exc}") from None


def parameter_signature(parameter: dict[str, Any]) -> tuple[str, str, bool]:
    """Return the compatibility fields for one parameter."""
    return parameter["type"], parameter["access"].lower(), parameter["optional"]


def classify(old: dict[str, Any], new: dict[str, Any]) -> tuple[str, str]:
    """Classify the value summaries of one parameter."""
    if old == new:
        return "same", ""
    for key in ("count", "kinds", "numbers", "nonfinite", "texts"):
        if old.get(key) != new.get(key):
            return "structure", f"{key} {old.get(key)} -> {new.get(key)}"
    if old.get("text_sha") != new.get("text_sha"):
        return "different", f"text {old.get('text_head')!r} -> {new.get('text_head')!r}"
    scale = max(abs(old.get("abs", 0.0)), abs(new.get("abs", 0.0)), 1e-300)
    span = max(abs(old.get("min", 0.0)), abs(old.get("max", 0.0)), 1e-300)
    worst = 0.0
    for key, unit in (("sum", scale), ("abs", scale), ("min", span), ("max", span)):
        if key in old or key in new:
            worst = max(worst, abs(old.get(key, 0.0) - new.get(key, 0.0)) / unit)
    detail = (
        f"relative difference {worst:.2e}; sum {old.get('sum')!r} -> {new.get('sum')!r}; "
        f"min {old.get('min')!r} -> {new.get('min')!r}; max {old.get('max')!r} -> {new.get('max')!r}"
    )
    if worst <= SAME:
        return "same values", detail
    if worst <= SINGLE:
        return "single precision", detail
    return "different", detail


def _component_map(plugin: dict[str, Any]) -> dict[str, dict[str, Any]]:
    return {item["guid"].lower(): item for item in plugin.get("components", [])}


def _parameter_map(item: dict[str, Any]) -> dict[Any, dict[str, Any]]:
    result = {}
    if item.get("kind") == "component":
        for side in ("inputs", "outputs"):
            for index, parameter in enumerate(item.get(side, [])):
                result[(side[:-1], index)] = parameter
    elif item.get("kind") == "parameter" and isinstance(item.get("data"), dict):
        result[("data", 0)] = item["data"]
    return result


def _parameter_label(key: Any, parameter: dict[str, Any]) -> str:
    return f"{key[0]} {key[1]} [{parameter.get('nickname', '')}]"


def _compare_plugins(old: dict[str, Any], new: dict[str, Any], out: Callable[[str], None]) -> bool:
    breaking = False
    old_by_id = {
        plugin["id"].lower(): (name, plugin)
        for name, plugin in old["plugins"].items()
        if plugin.get("present", True)
    }
    new_by_id = {
        plugin["id"].lower(): (name, plugin)
        for name, plugin in new["plugins"].items()
        if plugin.get("present", True)
    }
    for plugin_id in sorted(set(old_by_id) | set(new_by_id)):
        old_pair, new_pair = old_by_id.get(plugin_id), new_by_id.get(plugin_id)
        name = (old_pair or new_pair)[0]
        if old_pair is None:
            out(f"PLUGIN {name}: only in the new record, version {new_pair[1].get('version')}")
            continue
        a = old_pair[1]
        if new_pair is None:
            breaking = True
            out(f"PLUGIN {name}: missing in the new record")
            for component in a.get("components", []):
                out(f"  MISSING {component['guid']} {component.get('class', '')}")
            continue
        b = new_pair[1]
        out(f"PLUGIN {name}: {a['version']} -> {b['version']}")
        old_components, new_components = _component_map(a), _component_map(b)
        missing = sorted(set(old_components) - set(new_components))
        added = sorted(set(new_components) - set(old_components))
        if missing:
            breaking = True
        out(
            f"  components: {len(old_components)} -> {len(new_components)}; "
            f"old GUIDs missing in the new version: {len(missing)}"
        )
        for guid in missing:
            out(f"  MISSING {guid} {old_components[guid].get('class', '')}")
        for guid in added:
            component = new_components[guid]
            out(f"  new {guid} {component.get('class', '')} ({component.get('name', '')})")
        structure = texts = 0
        for guid in sorted(set(old_components) & set(new_components)):
            x, y = old_components[guid], new_components[guid]
            for side in ("inputs", "outputs"):
                p, q = x.get(side, []), y.get(side, [])
                if [parameter_signature(item) for item in p] != [parameter_signature(item) for item in q]:
                    structure += 1
                    breaking = True
                    out(
                        f"  STRUCTURE {x.get('class', guid)} {side}: "
                        f"{[item.get('nickname') for item in p]} -> {[item.get('nickname') for item in q]}"
                    )
                for i, j in zip(p, q):
                    for key in ("name", "nickname"):
                        if i.get(key) != j.get(key):
                            texts += 1
                            out(f"  text {x.get('class', guid)} {side} {key}: {i.get(key)!r} -> {j.get(key)!r}")
            for key in ("name", "nickname", "category", "subcategory", "exposure", "obsolete", "has_icon"):
                if x.get(key) != y.get(key):
                    texts += 1
                    out(f"  text {x.get('class', guid)} {key}: {x.get(key)!r} -> {y.get(key)!r}")
        out(f"  components with changed input or output structure: {structure}; changed texts or flags: {texts}")
    return breaking


def _compare_documents(
    old: dict[str, Any], new: dict[str, Any], plugin_ids: set[str], out: Callable[[str], None], verbose: bool
) -> bool:
    breaking = False
    for name in sorted(set(old["documents"]) | set(new["documents"])):
        a, b = old["documents"].get(name), new["documents"].get(name)
        if a is None:
            out(f"DOCUMENT {name}: only in the new record")
            continue
        if b is None:
            out(f"DOCUMENT {name}: missing in the new record")
            breaking = bool(a.get("objects")) or breaking
            continue
        out(
            f"DOCUMENT {name}: objects {a.get('loaded_objects')} -> {b.get('loaded_objects')} of "
            f"{b.get('saved_objects')} saved; missing {len(b.get('missing', []))}; "
            f"solve {a.get('solve_seconds')} s -> {b.get('solve_seconds')} s"
        )
        new_by = {item["instance"].lower(): item for item in b["objects"]}
        tally: dict[str, int] = {}
        for item in a["objects"]:
            other = new_by.get(item["instance"].lower())
            label = f"{item.get('name', '')} [{item.get('nickname', '')}]"
            own = str(item.get("library_id", "")).lower() in plugin_ids
            if other is None:
                out(f"  MISSING OBJECT {label}")
                breaking = True
                continue
            if item.get("record_error") or other.get("record_error"):
                out(f"  RECORD ERROR {label}: {item.get('record_error')} / {other.get('record_error')}")
            if own and item.get("library") != other.get("library"):
                tally["plugin objects"] = tally.get("plugin objects", 0) + 1
            if item.get("level") != other.get("level") or item.get("errors") != other.get("errors"):
                out(f"  LEVEL {label}: {item.get('level')} -> {other.get('level')}")
                for key in ("errors", "warnings", "remarks"):
                    if item.get(key) != other.get(key):
                        out(f"    {key}: {item.get(key)} -> {other.get(key)}")
            elif item.get("warnings") != other.get("warnings") or item.get("remarks") != other.get("remarks"):
                out(f"  messages {label}: {item.get('warnings')} {item.get('remarks')} -> {other.get('warnings')} {other.get('remarks')}")
            if item.get("message") != other.get("message"):
                out(f"  label {label}: {item.get('message')!r} -> {other.get('message')!r}")
            old_parameters, new_parameters = _parameter_map(item), _parameter_map(other)
            if list(old_parameters) != list(new_parameters):
                old_labels = [_parameter_label(key, value) for key, value in old_parameters.items()]
                new_labels = [_parameter_label(key, value) for key, value in new_parameters.items()]
                out(f"  PARAMETERS {label}: {old_labels} -> {new_labels}")
            for key, p in old_parameters.items():
                q = new_parameters.get(key)
                if q is None:
                    continue
                parameter_label = _parameter_label(key, p)
                if p.get("nickname") != q.get("nickname"):
                    parameter_label += f" -> [{q.get('nickname', '')}]"
                if (p.get("sources"), p.get("recipients")) != (q.get("sources"), q.get("recipients")):
                    out(
                        f"  WIRES {label} {parameter_label}: sources {p.get('sources')} -> {q.get('sources')}, "
                        f"recipients {p.get('recipients')} -> {q.get('recipients')}"
                    )
                kind, detail = classify(p.get("summary", {}), q.get("summary", {}))
                if kind == "same" and p.get("counts") != q.get("counts"):
                    kind, detail = "structure", f"branch sizes {p.get('counts')} -> {q.get('counts')}"
                group = ("plugin " if own else "other ") + kind
                tally[group] = tally.get(group, 0) + 1
                if kind != "same":
                    out(f"  {kind.upper()} {label} {parameter_label}: {detail}")
                elif verbose:
                    out(f"  SAME {label} {parameter_label}: {p.get('summary', {})}")
        out("  parameter comparison: " + ", ".join(f"{key}: {value}" for key, value in sorted(tally.items())))
    return breaking


def compare_records(
    old: dict[str, Any], new: dict[str, Any], *, verbose: bool = False, out: Callable[[str], None] = print
) -> int:
    """Print record differences and return 1 for a breaking change."""
    breaking = _compare_plugins(old, new, out)
    plugin_ids = {
        plugin["id"].lower()
        for record in (old, new)
        for plugin in record["plugins"].values()
    }
    breaking = _compare_documents(old, new, plugin_ids, out, verbose) or breaking
    return 1 if breaking else 0


def _add_rhino_options(parser: argparse.ArgumentParser) -> None:
    parser.add_argument(
        "--timeout",
        type=float,
        default=300.0,
        metavar="SECONDS",
        help="how long the tool waits for the report (default: 300)",
    )
    parser.add_argument("--rhinocode", metavar="FILE", help="the path of rhinocode")
    parser.add_argument(
        "--instance",
        metavar="ID",
        help="the identifier of the Rhino to use, from 'rhinocode list'",
    )
    parser.add_argument(
        "--start-rhino",
        action="store_true",
        help="start and close Rhino for this run",
    )


def build_parser() -> argparse.ArgumentParser:
    """Return the terminal command parser."""
    parser = argparse.ArgumentParser(
        prog="gsp_install_test.py",
        description=(
            "Test the plugin package that is installed in Rhino 8 with the .gh files "
            "of tests/compat, which earlier versions of the plugin saved."
        ),
        epilog=(
            "Exit codes: 0 = all tests passed, or compare found no breaking "
            "difference; 1 = a test failed, Rhino gave no report, or compare found a "
            "breaking difference; 2 = usage or IO error; 3 = a Rhino process is open "
            "and --start-rhino was given."
        ),
    )
    parser.add_argument(
        "--root",
        metavar="DIR",
        help="plugin repository root (default: the directory that has the core/ of this script)",
    )
    commands = parser.add_subparsers(dest="command", required=True)

    text = "load the installed plugin, then open and solve the files of tests/compat"
    run = commands.add_parser("run", help=text, description=text)
    run.add_argument(
        "--version",
        metavar="X.Y.Z",
        help="the version that must be installed (default: the tool reports the version)",
    )
    run.add_argument(
        "--record",
        metavar="NAME",
        help=(
            "the name of the record in artifacts/install-test "
            "(default: the plugin name, the version and the platform)"
        ),
    )
    _add_rhino_options(run)

    text = "make a sample file with the installed plugin and write it to tests/compat"
    save = commands.add_parser("save", help=text, description=text)
    save.add_argument(
        "--recipe",
        required=True,
        metavar="NAME",
        help="all-components, or the name of a function in tests/compat/recipes.py",
    )
    save.add_argument(
        "--file",
        required=True,
        metavar="NAME.gh",
        help="the file name of the sample. The tool does not replace a file.",
    )
    _add_rhino_options(save)

    text = "compare the records of two runs. This command needs no Rhino."
    compare = commands.add_parser("compare", help=text, description=text)
    compare.add_argument("old", type=Path, help="the record of the earlier version")
    compare.add_argument("new", type=Path, help="the record of the new version")
    compare.add_argument(
        "--verbose",
        action="store_true",
        help="also print the parameters that are the same",
    )
    return parser


def _default_root() -> Path:
    return Path(__file__).resolve().parents[2]


def _run_rhino_command(args: argparse.Namespace, root: Path) -> int:
    config = load_config(root)
    settings = make_settings(root, args.command, config, args)
    folder = root.joinpath(*INSTALL_FOLDER).resolve()
    settings_path = write_settings(folder, settings)
    try:
        return run_script(
            root,
            INSTALL_SCRIPT,
            report_folder=INSTALL_FOLDER,
            timeout=args.timeout,
            rhinocode=args.rhinocode,
            instance=args.instance,
            start_rhino=args.start_rhino,
            script_args=[str(settings_path)],
        )
    finally:
        settings_path.unlink(missing_ok=True)


def run(args: argparse.Namespace) -> int:
    """Run one terminal command."""
    root = Path(args.root).resolve() if args.root else _default_root()
    if args.command == "compare":
        old = load_record(args.old)
        new = load_record(args.new)
        return compare_records(old, new, verbose=args.verbose)
    return _run_rhino_command(args, root)


def main(argv: Optional[Sequence[str]] = None) -> int:  # noqa: UP045
    """Run the tool. Return the process exit code."""
    args = build_parser().parse_args(argv)
    try:
        return run(args)
    except RhinoBusyError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 3
    except ToolError as exc:
        print(f"error: {exc}", file=sys.stderr)
    except OSError as exc:
        where = f": {exc.filename}" if exc.filename else ""
        print(f"error: {exc.strerror or exc}{where}", file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
