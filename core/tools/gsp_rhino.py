"""GeoSharPlus core: run the Rhino test of a plugin from a terminal.

    python3 core/tools/gsp_rhino.py

Rhino 8 must be open. The tool asks Rhino to run the test script of the plugin, which is
tests/rhino_smoke.py. It waits for the report, prints it, and gives the result as its exit
code. The program rhinocode of Rhino sends the script to Rhino.

Build the plugin before the test: python3 core/tools/gsp.py check

The test loads the plugin and its native library into the Rhino that is open. Native code
with a defect can stop Rhino. Save your work in Rhino before you run the test.

Exit codes: 0 = all tests passed, 1 = a test failed or Rhino gave no report,
2 = usage or IO error.
The tool needs Python 3.9 or later. It uses the standard library only.
"""

from __future__ import annotations

import argparse
import os
import subprocess
import sys
import time
from collections.abc import Sequence
from pathlib import Path

REPORT_FOLDER = ("artifacts", "rhino-test")
RHINOCODE_VARIABLE = "GSP_RHINOCODE"

LAUNCHER = """#! python3
# core/tools/gsp_rhino.py writes this file. Rhino runs it.
import os
import runpy
import traceback

SCRIPT = {script!r}
REPORT = {report!r}
try:
    runpy.run_path(SCRIPT, run_name="__main__")
    problem = None if os.path.isfile(REPORT) else "The script ended and wrote no report.\\n"
except BaseException:
    problem = traceback.format_exc()
if problem is not None:
    with open(REPORT + ".tmp", "w", encoding="utf-8", newline="\\n") as stream:
        stream.write("The test script did not finish:\\n" + problem)
        stream.write("RESULT: FAIL (the test script did not finish)\\n")
    os.replace(REPORT + ".tmp", REPORT)
"""


class ToolError(Exception):
    """A usage or IO error. The tool prints the message and exits with 2."""


def find_rhinocode(explicit: str | None) -> Path:
    """Return the path of rhinocode: the argument, the environment variable or the default."""
    chosen = explicit or os.environ.get(RHINOCODE_VARIABLE)
    if chosen:
        path = Path(chosen)
    elif sys.platform == "darwin":
        path = Path("/Applications/Rhino 8.app/Contents/Resources/bin/rhinocode")
    elif sys.platform == "win32":
        program_files = os.environ.get("ProgramFiles", r"C:\Program Files")
        path = Path(program_files) / "Rhino 8" / "System" / "rhinocode.exe"
    else:
        raise ToolError("Rhino 8 runs on Windows and on macOS only")
    if not path.is_file():
        raise ToolError(
            f"rhinocode was not found at {path}. Install Rhino 8, or give the path "
            f"with --rhinocode or with the variable {RHINOCODE_VARIABLE}."
        )
    return path


def run_rhinocode(rhinocode: Path, arguments: Sequence[str]) -> str:
    """Run rhinocode and return its output. Raise ToolError if it fails."""
    # A test gives a Python file in place of the program.
    program = (
        [sys.executable, str(rhinocode)]
        if rhinocode.suffix == ".py"
        else [str(rhinocode)]
    )
    environment = dict(os.environ)
    # rhinocode of some Rhino versions asks for a .NET version that Rhino does not have.
    environment.setdefault("DOTNET_ROLL_FORWARD", "LatestMajor")
    try:
        done = subprocess.run(
            [*program, *arguments],
            capture_output=True,
            text=True,
            check=False,
            timeout=120,
            env=environment,
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise ToolError(f"cannot run {rhinocode}: {exc}") from None
    if done.returncode != 0:
        detail = (done.stderr or done.stdout).strip()
        raise ToolError(f"'rhinocode {' '.join(arguments)}' failed:\n{detail}")
    return done.stdout


def instances(rhinocode: Path) -> list[tuple[int, str]]:
    """Return the process number and the identifier of each Rhino that accepts scripts."""
    found = []
    for line in run_rhinocode(rhinocode, ["list"]).splitlines():
        words = line.split()
        if len(words) >= 2 and words[0].isdigit():
            found.append((int(words[0]), words[1]))
    return found


def read_text(path: Path) -> str:
    """Return the text of a file, or an empty text if the file does not exist."""
    try:
        return path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""


def no_report(reason: str, progress: Path) -> int:
    """Print why Rhino gave no report, and the last test that was in progress."""
    print(f"FAILED: {reason}")
    last = read_text(progress).strip()
    if last and last != "finished":
        print(f"The progress file has this line: {last}")
    return 1


def build_parser() -> argparse.ArgumentParser:
    """Return the command line parser."""
    parser = argparse.ArgumentParser(
        prog="gsp_rhino.py",
        description="Run the Rhino test of a plugin in the Rhino 8 that is open, "
        "and print its report.",
        epilog="Exit codes: 0 = all tests passed, 1 = a test failed or Rhino gave "
        "no report, 2 = usage or IO error.",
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
    return parser


def run(args: argparse.Namespace) -> int:
    """Run the test script in Rhino. Return the exit code."""
    root = Path(args.root) if args.root else Path(__file__).resolve().parents[2]
    script = Path(args.script) if args.script else root / "tests" / "rhino_smoke.py"
    script = script.resolve()
    if not script.is_file():
        raise ToolError(f"the test script {script} was not found")
    rhinocode = find_rhinocode(args.rhinocode)

    found = instances(rhinocode)
    if args.instance:
        found = [item for item in found if item[1] == args.instance]
    if not found:
        raise ToolError(
            "No Rhino accepts scripts. Start Rhino 8, then run this tool again. "
            "If Rhino is open, run the Rhino command StartScriptServer."
        )
    if len(found) > 1:
        listing = ", ".join(identifier for _, identifier in found)
        raise ToolError(
            f"More than one Rhino is open. Select one with --instance: {listing}"
        )
    process, identifier = found[0]

    folder = root.joinpath(*REPORT_FOLDER).resolve()
    folder.mkdir(parents=True, exist_ok=True)
    report, progress = folder / "report.txt", folder / "progress.txt"
    for old in (report, progress):
        old.unlink(missing_ok=True)
    launcher = folder / "launcher.py"
    launcher.write_text(
        LAUNCHER.format(script=str(script), report=str(report)),
        encoding="utf-8",
        newline="\n",
    )

    print(f"Rhino process {process} runs {script}", flush=True)
    run_rhinocode(rhinocode, ["-r", identifier, "script", str(launcher)])

    # rhinocode returns before the script ends, and it does not give the output of the
    # script. The report file is the result.
    deadline = time.monotonic() + args.timeout
    next_look = time.monotonic() + 2.0
    while not report.is_file():
        if time.monotonic() >= deadline:
            return no_report(
                f"Rhino gave no report in {args.timeout:g} seconds.", progress
            )
        if time.monotonic() >= next_look:
            next_look = time.monotonic() + 2.0
            if all(item[0] != process for item in instances(rhinocode)):
                # The script can end between the two looks.
                if report.is_file():
                    break
                return no_report(
                    f"Rhino process {process} stopped during the test.", progress
                )
        time.sleep(0.2)

    text = read_text(report)
    print(text, end="" if text.endswith("\n") else "\n")
    lines = text.strip().splitlines()
    return 0 if lines and lines[-1].startswith("RESULT: PASS") else 1


def main(argv: Sequence[str] | None = None) -> int:
    """Run the tool. Return the exit code."""
    args = build_parser().parse_args(argv)
    try:
        return run(args)
    except ToolError as exc:
        print(f"error: {exc}", file=sys.stderr)
    except OSError as exc:
        where = f": {exc.filename}" if exc.filename else ""
        print(f"error: {exc.strerror or exc}{where}", file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
