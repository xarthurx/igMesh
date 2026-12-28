"""Run the plugin smoke test in Rhino 8."""

from __future__ import annotations

import argparse
import sys
from collections.abc import Sequence
from importlib import import_module
from pathlib import Path
from typing import Optional

# In the isolated mode of Python (-I), the folder of this file is not on the module path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
rhino_runner = import_module("rhino_runner")
RhinoBusyError = rhino_runner.RhinoBusyError
ToolError = rhino_runner.ToolError
run_script = rhino_runner.run_script


def build_parser() -> argparse.ArgumentParser:
    """Return the command line parser."""
    parser = argparse.ArgumentParser(
        prog="gsp_rhino.py",
        description="Run the Rhino test of a plugin and print its report.",
        epilog=(
            "Exit codes: 0 = all tests passed, 1 = a test failed or Rhino gave "
            "no report, 2 = usage or IO error, 3 = a Rhino process is open."
        ),
    )
    parser.add_argument(
        "--root",
        metavar="DIR",
        help="repository root (default: the directory that has the core/ of this script)",
    )
    parser.add_argument(
        "--script",
        metavar="FILE",
        help="the test script that Rhino runs (default: tests/rhino_smoke.py)",
    )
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
    return parser


def run(args: argparse.Namespace) -> int:
    """Run the test script in Rhino."""
    root = Path(args.root) if args.root else Path(__file__).resolve().parents[2]
    script = Path(args.script) if args.script else root / "tests" / "rhino_smoke.py"
    return run_script(
        root,
        script,
        timeout=args.timeout,
        rhinocode=args.rhinocode,
        instance=args.instance,
        start_rhino=args.start_rhino,
    )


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
