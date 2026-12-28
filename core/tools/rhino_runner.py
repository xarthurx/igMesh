"""Start a script in Rhino and collect its report."""

from __future__ import annotations

import csv
import errno
import os
import subprocess
import sys
import tempfile
import time
from collections.abc import Sequence
from pathlib import Path
from typing import Optional

RHINOCODE_VARIABLE = "GSP_RHINOCODE"
REPORT_FOLDER = ("artifacts", "rhino-test")
MAC_EXIT = """#! python3
import traceback
import clr
import System

OUT = {output!r}
try:
    clr.AddReference("Eto")
    import Eto.Forms
    application = Eto.Forms.Application.Instance
    def quit_application():
        application.Quit()
    application.AsyncInvoke(System.Action(quit_application))
    text = "quit requested\\n"
except BaseException:
    text = traceback.format_exc()
with open(OUT, "w", encoding="utf-8") as stream:
    stream.write(text)
"""


class ToolError(Exception):
    """A usage or IO error."""


class RhinoBusyError(ToolError):
    """A Rhino process is open when the tool must start its own process."""


class RhinoStartError(ToolError):
    """Rhino started, but its script server did not become available."""

    def __init__(
        self, message: str, process: Optional[int] = None, running: bool = False  # noqa: UP045
    ) -> None:
        super().__init__(message)
        self.process = process
        self.running = running


def find_rhinocode(explicit: Optional[str]) -> Path:  # noqa: UP045
    """Return the rhinocode path from the option, environment, or default."""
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


def run_rhinocode(rhinocode: Path, arguments: Sequence[str], timeout: float = 120.0) -> str:
    """Run rhinocode and return its output."""
    program = (
        [sys.executable, str(rhinocode)]
        if rhinocode.suffix.lower() == ".py"
        else [str(rhinocode)]
    )
    environment = dict(os.environ)
    environment.setdefault("DOTNET_ROLL_FORWARD", "LatestMajor")
    try:
        done = subprocess.run(
            [*program, *arguments],
            capture_output=True,
            text=True,
            check=False,
            timeout=timeout,
            env=environment,
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise ToolError(f"cannot run {rhinocode}: {exc}") from None
    if done.returncode != 0:
        detail = (done.stderr or done.stdout).strip()
        raise ToolError(f"'rhinocode {' '.join(arguments)}' failed:\n{detail}")
    return done.stdout


def instances(rhinocode: Path, timeout: float = 120.0) -> list[tuple[int, str]]:
    """Return process numbers and script-server identifiers from rhinocode."""
    found = []
    for line in run_rhinocode(rhinocode, ["list"], timeout=timeout).splitlines():
        words = line.split()
        if len(words) >= 2 and words[0].isdigit():
            found.append((int(words[0]), words[1]))
    return found


def _mac_application(rhinocode: Path) -> Path:
    """Return the Rhino application folder that contains rhinocode."""
    app = rhinocode.parents[3]
    if not (app / "Contents" / "Resources" / "bin" / "rhinocode").is_file():
        raise ToolError(f"cannot find the Rhino 8 application for {rhinocode}")
    return app


def _mac_rhino_pids(rhinocode: Path, timeout: float = 10.0) -> list[int]:
    app = _mac_application(rhinocode)
    executable = app / "Contents" / "MacOS" / "Rhinoceros"
    try:
        done = subprocess.run(
            ["pgrep", "-f", str(executable)],
            capture_output=True,
            text=True,
            check=False,
            timeout=min(10.0, timeout),
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise ToolError(f"cannot check for Rhino processes: {exc}") from None
    if done.returncode == 1:
        return []
    if done.returncode != 0:
        raise ToolError(f"cannot check for Rhino processes: {done.stderr.strip()}")
    return [int(line) for line in done.stdout.splitlines() if line.isdigit()]


def _windows_rhino_pids(timeout: float = 10.0) -> list[int]:
    try:
        done = subprocess.run(
            ["tasklist", "/FO", "CSV", "/NH", "/FI", "IMAGENAME eq Rhino.exe"],
            capture_output=True,
            text=True,
            check=False,
            timeout=min(10.0, timeout),
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise ToolError(f"cannot check for Rhino processes: {exc}") from None
    if done.returncode != 0:
        raise ToolError(f"cannot check for Rhino processes: {done.stderr.strip()}")
    result = []
    for row in csv.reader(done.stdout.splitlines()):
        if len(row) >= 2 and row[0].lower() == "rhino.exe" and row[1].isdigit():
            result.append(int(row[1]))
    return result


def rhino_process_ids(rhinocode: Path, timeout: float = 10.0) -> list[int]:
    """Return the process numbers of open Rhino 8 applications."""
    if timeout <= 0:
        raise ToolError("the Rhino process query timed out")
    if sys.platform == "darwin":
        return _mac_rhino_pids(rhinocode, timeout)
    if sys.platform == "win32":
        return _windows_rhino_pids(timeout)
    raise ToolError("Rhino 8 runs on Windows and on macOS only")


def _pid_exists(pid: int) -> bool:
    """Return whether any process has this process number."""
    if sys.platform == "win32":
        try:
            done = subprocess.run(
                ["tasklist", "/FO", "CSV", "/NH", "/FI", f"PID eq {pid}"],
                capture_output=True,
                text=True,
                check=False,
                timeout=10,
            )
        except (OSError, subprocess.TimeoutExpired):
            return True
        if done.returncode != 0:
            return True
        for row in csv.reader(done.stdout.splitlines()):
            if len(row) >= 2 and row[1].isdigit() and int(row[1]) == pid:
                return True
        return False
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    except OSError as exc:
        return exc.errno != errno.ESRCH
    return True


def remove_stale_pipe_files() -> None:
    """Remove macOS remote-pipe files only when their process does not exist."""
    if sys.platform != "darwin":
        return
    folder = Path(os.environ.get("TMPDIR", tempfile.gettempdir()))
    prefix = "CoreFxPipe_rhinocode_remotepipe_"
    try:
        candidates = list(folder.glob(prefix + "*"))
    except OSError:
        return
    for path in candidates:
        suffix = path.name[len(prefix) :]
        if suffix.isdigit() and not _pid_exists(int(suffix)):
            try:
                path.unlink(missing_ok=True)
            except OSError:
                pass


def start_rhino_process(rhinocode: Path) -> Optional[int]:  # noqa: UP045
    """Start Rhino 8 and return its process number when the platform gives it."""
    if sys.platform == "darwin":
        app = _mac_application(rhinocode)
        command = [
            "open",
            "-a",
            str(app),
            "--args",
            "-nosplash",
            "-runscript=_StartScriptServer",
        ]
    elif sys.platform == "win32":
        executable = rhinocode.parent / "Rhino.exe"
        # One string: Python must not put escape characters before the quotes of /runscript.
        command = f'"{executable}" /nosplash /runscript="_StartScriptServer"'
    else:
        raise ToolError("Rhino 8 runs on Windows and on macOS only")
    try:
        process = subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError as exc:
        raise ToolError(f"cannot start Rhino: {exc}") from None
    return process.pid if sys.platform == "win32" else None


def close_rhino_process(
    rhinocode: Path, identifier: str, process: int, folder: Path
) -> None:
    """Ask one Rhino process to close."""
    if sys.platform == "darwin":
        script = folder / "mac-exit.py"
        output = folder / "mac-exit.txt"
        script.write_text(MAC_EXIT.format(output=str(output)), encoding="utf-8")
        run_rhinocode(rhinocode, ["-r", identifier, "script", str(script)], timeout=20.0)
    elif sys.platform == "win32":
        run_rhinocode(rhinocode, ["-r", identifier, "command", "_-Exit"], timeout=20.0)
    else:
        raise ToolError("Rhino 8 runs on Windows and on macOS only")


def _wait_for_new_instance(
    rhinocode: Path,
    timeout: float = 150.0,
    before_processes: Optional[set[int]] = None,  # noqa: UP045
    expected_process: Optional[int] = None,  # noqa: UP045
) -> tuple[int, str]:
    """Return only the script server for the Rhino process started by this tool."""
    deadline = time.monotonic() + timeout
    before = before_processes or set()
    owned = expected_process
    last_process_ids: set[int] = set()
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            break
        try:
            listed = instances(rhinocode, timeout=remaining)
        except ToolError as exc:
            if time.monotonic() >= deadline:
                break
            raise RhinoStartError(
                f"cannot check the Rhino script server: {exc}", owned, owned in last_process_ids
            ) from None
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            break
        try:
            process_ids = set(rhino_process_ids(rhinocode, timeout=remaining))
        except ToolError as exc:
            if time.monotonic() >= deadline:
                break
            raise RhinoStartError(
                f"cannot check Rhino processes: {exc}", owned, owned in last_process_ids
            ) from None
        if time.monotonic() > deadline:
            break
        last_process_ids = process_ids
        if owned is None:
            new_processes = process_ids - before
            if len(new_processes) > 1:
                numbers = ", ".join(str(pid) for pid in sorted(new_processes))
                raise RhinoStartError(
                    f"cannot identify the Rhino started by this tool; new process numbers: {numbers}"
                )
            if new_processes:
                owned = next(iter(new_processes))
        if owned is not None and owned in process_ids:
            for process, identifier in listed:
                if process == owned:
                    return process, identifier
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            break
        time.sleep(min(0.5, remaining))
    if expected_process is not None:
        message = f"Rhino process {expected_process} did not start its script server in {timeout:g} seconds"
    else:
        message = f"Rhino did not start its script server in {timeout:g} seconds"
    raise RhinoStartError(message, owned, owned in last_process_ids)


def _wait_for_close(rhinocode: Path, process: int, timeout: float = 30.0) -> bool:
    deadline = time.monotonic() + timeout
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return False
        try:
            process_ids = rhino_process_ids(rhinocode, timeout=remaining)
        except ToolError:
            if time.monotonic() >= deadline:
                return False
            raise
        if time.monotonic() > deadline:
            return False
        if process not in process_ids:
            return True
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return False
        time.sleep(min(0.25, remaining))


def read_text(path: Path) -> str:
    """Return file text or an empty string when the file does not exist."""
    try:
        return path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""


def no_report(reason: str, progress: Path) -> int:
    """Print why Rhino gave no report and the last test in progress."""
    print(f"FAILED: {reason}")
    last = read_text(progress).strip()
    if last and last != "finished":
        print(f"The progress file has this line: {last}")
    return 1


def _write_launcher(path: Path, script: Path, report: Path, script_args: Sequence[str]) -> None:
    launcher = f"""#! python3
import os
import runpy
import sys
import traceback

SCRIPT = {str(script)!r}
REPORT = {str(report)!r}
ARGS = {list(script_args)!r}
try:
    sys.argv = [SCRIPT] + ARGS
    runpy.run_path(SCRIPT, run_name="__main__")
    problem = None if os.path.isfile(REPORT) else "The script ended and wrote no report.\\n"
except SystemExit as error:
    if os.path.isfile(REPORT):
        problem = None
    elif error.code in (None, 0):
        problem = "The script ended and wrote no report.\\n"
    else:
        problem = traceback.format_exc()
except BaseException:
    problem = traceback.format_exc()
if problem is not None:
    with open(REPORT + ".tmp", "w", encoding="utf-8", newline="\\n") as stream:
        stream.write("The test script did not finish:\\n" + problem)
        stream.write("RESULT: FAIL (the test script did not finish)\\n")
    os.replace(REPORT + ".tmp", REPORT)
"""
    path.write_text(launcher, encoding="utf-8")


def _run_in_instance(
    rhinocode: Path,
    identifier: str,
    process: int,
    script: Path,
    folder: Path,
    timeout: float,
    script_args: Sequence[str],
) -> int:
    report, progress = folder / "report.txt", folder / "progress.txt"
    for old in (report, progress):
        old.unlink(missing_ok=True)
    launcher = folder / "launcher.py"
    _write_launcher(launcher, script, report, script_args)
    print(f"Rhino process {process} runs {script}", flush=True)
    run_rhinocode(rhinocode, ["-r", identifier, "script", str(launcher)])

    deadline = time.monotonic() + timeout
    next_look = time.monotonic() + 2.0
    while not report.is_file():
        if time.monotonic() >= deadline:
            print(
                f"Rhino process {process} gave no report. If Rhino shows a dialog that waits "
                "for an answer, the script cannot continue."
            )
            return no_report(f"Rhino gave no report in {timeout:g} seconds.", progress)
        if time.monotonic() >= next_look:
            next_look = time.monotonic() + 2.0
            if all(item[0] != process for item in instances(rhinocode)):
                if report.is_file():
                    break
                return no_report(f"Rhino process {process} stopped during the test.", progress)
        time.sleep(0.2)

    text = read_text(report)
    print(text, end="" if text.endswith("\n") else "\n")
    lines = text.strip().splitlines()
    return 0 if lines and lines[-1].startswith("RESULT: PASS") else 1


def run_script(
    root: Path,
    script: Path,
    *,
    report_folder: Sequence[str] = REPORT_FOLDER,
    timeout: float = 300.0,
    rhinocode: Optional[str] = None,  # noqa: UP045
    instance: Optional[str] = None,  # noqa: UP045
    start_rhino: bool = False,
    script_args: Sequence[str] = (),
) -> int:
    """Run one script in Rhino. Return its result code."""
    script = script.resolve()
    if not script.is_file():
        raise ToolError(f"the test script {script} was not found")
    code = find_rhinocode(rhinocode)
    folder = root.joinpath(*report_folder).resolve()
    folder.mkdir(parents=True, exist_ok=True)

    if start_rhino:
        if instance:
            raise ToolError("--instance cannot be used with --start-rhino")
        remove_stale_pipe_files()
        open_processes = rhino_process_ids(code)
        if open_processes:
            raise RhinoBusyError(
                "a Rhino process is open. Close it before you use --start-rhino."
            )
        expected_process = start_rhino_process(code)
        started = None
        try:
            try:
                started = _wait_for_new_instance(
                    code,
                    before_processes=set(open_processes),
                    expected_process=expected_process,
                )
            except RhinoStartError as exc:
                print(f"FAILED: {exc}")
                if exc.process is not None and exc.running:
                    print(
                        f"Rhino process {exc.process} remains open. The tool did not send a "
                        "close request because it did not get a script-server identifier."
                    )
                elif exc.process is not None:
                    print(f"Rhino process {exc.process} was not present at the last process check.")
                remove_stale_pipe_files()
                return 1
            process, identifier = started
            result = _run_in_instance(
                code, identifier, process, script, folder, timeout, script_args
            )
        finally:
            if started is not None:
                process, identifier = started
                try:
                    if process in rhino_process_ids(code):
                        # The close request can end with an error when Rhino exits before it
                        # answers. Thus the exit of the process is the result, not the request.
                        problem = None
                        try:
                            close_rhino_process(code, identifier, process, folder)
                        except ToolError as exc:
                            problem = str(exc)
                        if not _wait_for_close(code, process):
                            print(
                                f"FAILED: Rhino process {process} did not exit within "
                                "30 seconds after the close request."
                            )
                            if problem:
                                print(f"The close request gave this error: {problem}")
                            result = 1
                finally:
                    remove_stale_pipe_files()
        return result

    found = instances(code)
    if instance:
        found = [item for item in found if item[1] == instance]
    if not found:
        raise ToolError(
            "No Rhino accepts scripts. Start Rhino 8, then run this tool again. "
            "If Rhino is open, run the Rhino command StartScriptServer."
        )
    if len(found) > 1:
        listing = ", ".join(identifier for _, identifier in found)
        raise ToolError(f"More than one Rhino is open. Select one with --instance: {listing}")
    process, identifier = found[0]
    return _run_in_instance(
        code, identifier, process, script, folder, timeout, script_args
    )
