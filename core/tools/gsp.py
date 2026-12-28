"""GeoSharPlus core tool.

A plugin repository keeps a copy of the GeoSharPlus core in the directory core/.
  check          Run the acceptance steps: verify, native build, tests, plugin
                 build and check-package. On macOS, add sanitizer configure, build
                 with assertions on and replay. This is the definition of done.
  sanitize       Run the sanitizer steps. This command is not available on Windows.
  lock           Write gsp.lock, which records the hash of each core file.
  verify         Check that core/ agrees with gsp.lock.
  update         Replace core/ with the core of an upstream checkout.
  check-package  Check a built plugin package for known mistakes.
  inspect        Print the entries of a bundle file (core/SPEC.md, section 3).
  interface      Write or check INTERFACE.md from the native library.

Exit codes: 0 = OK, 1 = a check failed, 2 = usage or IO error.
The tool needs Python 3.9 or later. It uses the standard library only.
"""

from __future__ import annotations

import argparse
import ctypes
import hashlib
import io
import json
import os
import re
import shlex
import shutil
import struct
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile
from collections.abc import Iterable, Sequence
from importlib import import_module
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
gsp_csharp = import_module("gsp_csharp")

LOCK_NAME = "gsp.lock"
SKIP_DIRS = frozenset({"__pycache__", "bin", "obj", "build"})
SKIP_FILES = frozenset({".DS_Store"})
NOT_REGULAR = "not a regular file"
CONTROL = re.compile(r"[\x00-\x1f\x7f-\x9f]")


class ToolError(Exception):
    """A usage or IO error. The tool prints the message and exits with 2."""


class ParseError(Exception):
    """A binary file is corrupt, is truncated or has a format that the tool cannot read."""


class BundleError(Exception):
    """A bundle breaks a validation rule of core/SPEC.md, section 3."""


def plural(count: int, word: str) -> str:
    """Return the count and the word, for example '1 file' or '3 files'."""
    return f"{count} {word}" if count == 1 else f"{count} {word}s"


def version_key(text: str) -> tuple[int, ...]:
    """Return the dotted integer parts of a version. Zeros at the end do not count."""
    match = re.match(r"\s*v?(\d+(?:\.\d+)*)", text)
    if not match:
        raise ValueError(f"'{text.strip()}' is not a dotted version number")
    parts = [int(part) for part in match.group(1).split(".")]
    while parts and parts[-1] == 0:
        parts.pop()
    return tuple(parts)


# --------------------------------------------------------------------------- core files


def file_hash(path: Path) -> str:
    """Return the SHA-256 of a file. A text file is hashed with LF line ends.

    A file is text if it is valid UTF-8 and has no NUL byte. Thus a Windows
    checkout with CRLF line ends gives the same hash.
    """
    data = path.read_bytes()
    if b"\r\n" in data and b"\0" not in data:
        try:
            data.decode("utf-8")
        except UnicodeDecodeError:
            pass
        else:
            data = data.replace(b"\r\n", b"\n")
    return hashlib.sha256(data).hexdigest()


def scan_core(core: Path) -> dict[str, str]:
    """Return {path relative to core/: SHA-256} for each file that the lock covers.

    A symbolic link or a special file gets the value NOT_REGULAR.
    """
    hashes: dict[str, str] = {}
    for folder, dirnames, filenames in os.walk(core):
        here = Path(folder)
        dirnames[:] = [name for name in dirnames if name not in SKIP_DIRS]
        links = [name for name in dirnames if (here / name).is_symlink()]
        for name in links + filenames:
            if name in SKIP_FILES or name.endswith(".pyc"):
                continue
            path = here / name
            regular = path.is_file() and not path.is_symlink()
            relative = path.relative_to(core).as_posix()
            hashes[relative] = file_hash(path) if regular else NOT_REGULAR
    return hashes


def irregular_files(hashes: dict[str, str]) -> list[str]:
    """Return the paths that are not regular files."""
    return sorted(path for path, value in hashes.items() if value == NOT_REGULAR)


def read_version(core: Path) -> str | None:
    """Return the stripped content of core/VERSION, or None if there is no such file."""
    try:
        text = (core / "VERSION").read_text(encoding="utf-8", errors="replace")
    except FileNotFoundError:
        return None
    return text.strip()


def lock_text(version: str, hashes: dict[str, str]) -> str:
    """Return the content of gsp.lock."""
    lock = {"core_version": version, "files": hashes}
    return json.dumps(lock, indent=2, sort_keys=True) + "\n"


def write_lock(root: Path, version: str, hashes: dict[str, str]) -> None:
    """Write gsp.lock. The tool replaces the file in one step."""
    path = root / LOCK_NAME
    temporary = root / (LOCK_NAME + ".tmp")
    temporary.write_bytes(lock_text(version, hashes).encode("utf-8"))
    os.replace(temporary, path)


def read_lock(root: Path) -> tuple[str, dict[str, str]] | None:
    """Return (core_version, files) from gsp.lock, or None if there is no such file."""
    path = root / LOCK_NAME
    try:
        lock = json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return None
    except ValueError as exc:
        raise ToolError(f"{path} is not valid JSON: {exc}") from None
    version = lock.get("core_version") if isinstance(lock, dict) else None
    files = lock.get("files") if isinstance(lock, dict) else None
    if not isinstance(version, str) or not isinstance(files, dict):
        raise ToolError(f"{path} does not have the fields core_version and files")
    if not all(isinstance(value, str) for value in files.values()):
        raise ToolError(f"{path} has a file entry that is not a hash")
    return version, files


def lock_problems(locked: dict[str, str], current: dict[str, str]) -> list[str]:
    """Return one line for each core file that does not agree with the lock."""

    def shown(path: str) -> str:
        return f"{path} ({NOT_REGULAR})" if current[path] == NOT_REGULAR else path

    both = [path for path in sorted(locked) if path in current]
    lines = [f"modified: {shown(p)}" for p in both if current[p] != locked[p]]
    lines += [f"missing: {p}" for p in sorted(locked) if p not in current]
    lines += [f"extra: {shown(p)}" for p in sorted(current) if p not in locked]
    return lines


def repo_root(args: argparse.Namespace) -> Path:
    """Return the repository root: --root, or the parent of this script's core/."""
    root = Path(args.root) if args.root else Path(__file__).resolve().parents[2]
    if not root.is_dir():
        raise ToolError(f"{root} is not a directory")
    return root


def core_dir(root: Path) -> Path:
    """Return root/core. Raise ToolError if it is not a directory."""
    core = root / "core"
    if not core.is_dir():
        raise ToolError(f"{core} is not a directory. Give the repository with --root.")
    return core


def cmd_lock(args: argparse.Namespace) -> int:
    """Write gsp.lock from the files in core/."""
    root = repo_root(args)
    core = core_dir(root)
    version = read_version(core)
    if not version:
        raise ToolError(f"{core / 'VERSION'} is missing or empty")
    hashes = scan_core(core)
    if irregular_files(hashes):
        names = ", ".join(irregular_files(hashes))
        raise ToolError(f"core/ must contain regular files only. Remove: {names}")
    write_lock(root, version, hashes)
    print(f"wrote {LOCK_NAME}: core {version}, {plural(len(hashes), 'file')}")
    return 0


def cmd_verify(args: argparse.Namespace) -> int:
    """Compare core/ with gsp.lock."""
    root = repo_root(args)
    lock = read_lock(root)
    if lock is None:
        raise ToolError(
            f"{LOCK_NAME} was not found in {root}.\n"
            "In a plugin repository, run 'gsp.py update --from <source>'.\n"
            "Run 'gsp.py lock' only in the upstream GeoSharPlus repository."
        )
    locked_version, locked = lock
    core = core_dir(root)
    current = scan_core(core)
    problems = lock_problems(locked, current)
    version = read_version(core)
    if version is None and "VERSION" not in locked:
        problems.append("missing: VERSION")
    elif version is not None and version != locked_version:
        problems.append(
            f"version: core/VERSION is {version}, "
            f"but {LOCK_NAME} records core_version {locked_version}"
        )
    for line in problems:
        print(line)
    if problems:
        count = plural(len(problems), "problem")
        print(f"FAILED: core/ does not agree with {LOCK_NAME} ({count})")
        return 1
    print(f"OK: core {version}, {len(current)} files match {LOCK_NAME}")
    return 0


# --------------------------------------------------------------------------- update


def run_git(arguments: list[str]) -> bytes:
    """Run git and return its standard output. Raise ToolError if git fails."""
    try:
        done = subprocess.run(["git", *arguments], capture_output=True, check=False)
    except FileNotFoundError:
        raise ToolError("git was not found. Install git, then try again.") from None
    if done.returncode != 0:
        detail = done.stderr.decode("utf-8", "replace").strip()
        raise ToolError(f"'git {' '.join(arguments)}' failed:\n{detail}")
    return done.stdout


def fetch_core(source: str, ref: str | None, scratch: Path) -> Path:
    """Return the core/ directory of the source. Use scratch for a clone or an archive."""
    local = Path(source)
    if (local / "core" / "VERSION").is_file():
        if ref is None:
            return local / "core"
        archive = run_git(["-C", source, "archive", "--format=tar", ref, "core"])
        try:
            with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
                if hasattr(tarfile, "data_filter"):
                    tar.extractall(scratch, filter="data")
                else:
                    tar.extractall(scratch)
        except tarfile.TarError as exc:
            raise ToolError(f"cannot read the archive of {ref}: {exc}") from None
        core = scratch / "core"
    else:
        branch = ["--branch", ref] if ref else []
        clone = scratch / "clone"
        run_git(["clone", "--quiet", "--depth", "1", *branch, "--", source, str(clone)])
        core = clone / "core"
    if not (core / "VERSION").is_file():
        where = f"{source} at {ref}" if ref else source
        raise ToolError(f"{where} has no core/VERSION")
    return core


def upgrade_notes(text: str, old: str, new: str) -> list[str]:
    """Return the UPGRADING.md sections for each version v with old < v <= new.

    A section starts with a line '## <version>'. It stops at the next heading of
    level 1 or 2. The result is sorted from the oldest version to the newest.
    """
    low, high = version_key(old), version_key(new)
    sections: list[tuple[tuple[int, ...], list[str]]] = []
    current: list[str] | None = None
    in_code = False
    for line in text.splitlines():
        if line.lstrip().startswith(("```", "~~~")):
            in_code = not in_code
        elif not in_code and line.startswith(("# ", "## ")):
            current = None
            match = re.match(r"##\s+v?(\d+(?:\.\d+)*)(?![\w.])", line)
            if match and low < version_key(match.group(1)) <= high:
                current = []
                sections.append((version_key(match.group(1)), current))
        if current is not None:
            current.append(line)
    sections.sort(key=lambda section: section[0])
    return ["\n".join(lines).rstrip() for _, lines in sections]


def install_core(root: Path, new_core: Path, files: Iterable[str]) -> None:
    """Replace root/core with a copy of the given files of new_core.

    The tool copies the files to a temporary directory in root first. Then it
    renames the old core to a backup, renames the copy to core/ and deletes the
    backup. Thus a failure cannot leave a core/ that is only partly copied.
    """
    core = root / "core"
    work = Path(tempfile.mkdtemp(prefix=".gsp-update-", dir=root))
    staged, backup = work / "new", work / "old"
    try:
        for relative in files:
            target = staged / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(new_core / relative, target)
        if core.exists():
            os.rename(core, backup)
        os.rename(staged, core)
    except BaseException:
        if backup.exists() and not core.exists():
            try:
                os.rename(backup, core)
            except OSError:
                pass
        if backup.exists():
            print(f"error: the old core is now in {backup}", file=sys.stderr)
        else:
            shutil.rmtree(work, ignore_errors=True)
        raise
    try:
        shutil.rmtree(work)
    except OSError as exc:
        print(f"warning: cannot delete {work}: {exc}", file=sys.stderr)


def apply_update(root: Path, new_core: Path, force: bool, dry_run: bool) -> int:
    """Replace root/core with new_core and write gsp.lock. Return the exit code."""
    core = root / "core"
    new_version = read_version(new_core)
    if not new_version:
        raise ToolError("the core/VERSION of the source is empty")
    new_files = scan_core(new_core)
    if irregular_files(new_files):
        names = ", ".join(irregular_files(new_files))
        raise ToolError(f"the source core/ must contain regular files only: {names}")
    old_files = scan_core(core) if core.is_dir() else {}
    try:
        lock = read_lock(root)
    except ToolError:
        if not force:
            raise
        lock = None
    old_version = read_version(core) if core.is_dir() else None
    if old_version is None and lock is not None:
        old_version = lock[0]

    if old_files and lock is None and not force:
        print(f"update refused: {LOCK_NAME} was not found.")
        print("The tool cannot tell if core/ has local edits.")
        print("Use --force to replace core/.")
        return 1
    # If core/ has no file, the update cannot discard an edit.
    edits = lock_problems(lock[1], old_files) if lock and old_files else []
    if edits:
        print("core/ has local edits:")
        for line in edits:
            print(line)
        count = plural(len(edits), "local edit")
        if not force:
            print(f"update refused: the update discards {count}.")
            print("Use --force to continue.")
            return 1
        print(f"--force: the update discards {count}.")

    common = [p for p in sorted(new_files) if p in old_files]
    changed = [p for p in common if old_files[p] != new_files[p]]
    added = [p for p in sorted(new_files) if p not in old_files]
    removed = [p for p in sorted(old_files) if p not in new_files]
    same = not (changed or added or removed)
    if not dry_run:
        if not same:
            install_core(root, new_core, sorted(new_files))
        write_lock(root, new_version, new_files)

    print(f"core {old_version or '(none)'} -> {new_version}")
    counts = f"{len(added)} added, {len(removed)} removed"
    print(f"{plural(len(changed), 'file')} changed, {counts}")
    if dry_run:
        groups = {"changed": changed, "added": added, "removed": removed}
        for label, paths in groups.items():
            for path in paths:
                print(f"  {label}: {path}")
    notes_file = new_core / "UPGRADING.md"
    if notes_file.is_file():
        try:
            text = notes_file.read_text(encoding="utf-8", errors="replace")
            notes = upgrade_notes(text, old_version or "0.0.0", new_version)
        except ValueError as exc:
            notes = []
            print(f"The tool cannot select the upgrade notes: {exc}.")
        if notes:
            print("\nUpgrade notes from core/UPGRADING.md:\n")
            print("\n\n".join(notes) + "\n")
    if dry_run:
        print("dry run: the tool changed no file")
    elif same:
        print("core/ is up to date")
    else:
        print("Now build the plugin and run the tests of the plugin.")
    return 0


def cmd_update(args: argparse.Namespace) -> int:
    """Replace core/ with the core of an upstream checkout."""
    root = repo_root(args)
    core = root / "core"
    local_core = Path(args.source) / "core"
    if core.exists() and local_core.exists() and os.path.samefile(core, local_core):
        raise ToolError(
            "the source core/ and the target core/ are the same directory. "
            "Run update in a plugin repository, or give the plugin with --root."
        )
    if core.is_symlink():
        raise ToolError(f"{core} is a symbolic link. update replaces a directory only.")
    if args.ref is not None and args.ref.startswith("-"):
        raise ToolError(f"'{args.ref}' is not a git ref")
    with tempfile.TemporaryDirectory(prefix="gsp-source-") as scratch:
        new_core = fetch_core(args.source, args.ref, Path(scratch))
        return apply_update(root, new_core, args.force, args.dry_run)


# --------------------------------------------------------------------------- binaries

MH_MAGIC, MH_MAGIC_64 = 0xFEEDFACE, 0xFEEDFACF
FAT_MAGIC, FAT_MAGIC_64 = 0xCAFEBABE, 0xCAFEBABF
CPU_TYPE_ARM64, CPU_TYPE_X86_64 = 0x0100000C, 0x01000007
CPU_SUBTYPE_MASK, CPU_SUBTYPE_ARM64E = 0x00FFFFFF, 2
LC_SYMTAB, LC_VERSION_MIN_MACOSX, LC_BUILD_VERSION = 0x2, 0x24, 0x32
LC_DYLD_INFO, LC_DYLD_INFO_ONLY, LC_DYLD_EXPORTS_TRIE = 0x22, 0x80000022, 0x80000033
TRIE_NAME_BUDGET = 1 << 28
PLATFORM_MACOS = 1
N_STAB, N_TYPE, N_EXT, N_SECT = 0xE0, 0x0E, 0x01, 0x0E
PE_AMD64 = 0x8664
PE_MACHINES = {PE_AMD64: "AMD64", 0x14C: "x86", 0xAA64: "ARM64", 0x1C4: "ARM"}


def unpack(fmt: str, data: bytes, offset: int) -> tuple[int, ...]:
    """Read integers at an offset. Raise ParseError if the data is too short."""
    end = offset + struct.calcsize(fmt)
    if end > len(data):
        raise ParseError(f"the file has {len(data)} bytes, but a field ends at {end}")
    return struct.unpack_from(fmt, data, offset)


def cpu_name(cpu: int, subtype: int) -> str:
    """Return the architecture name of a Mach-O CPU type."""
    if cpu == CPU_TYPE_ARM64:
        is_arm64e = subtype & CPU_SUBTYPE_MASK == CPU_SUBTYPE_ARM64E
        return "arm64e" if is_arm64e else "arm64"
    names = {CPU_TYPE_X86_64: "x86_64", 7: "i386", 12: "arm"}
    return names.get(cpu, f"cpu type 0x{cpu:x}")


def macho_slices(data: bytes) -> list[tuple[str, int, int]]:
    """Return (architecture, offset, size) for each slice of a thin or fat Mach-O file."""
    (magic,) = unpack(">I", data, 0)
    if magic in (FAT_MAGIC, FAT_MAGIC_64):  # A fat header is big-endian.
        (count,) = unpack(">I", data, 4)
        fmt = ">IIQQII" if magic == FAT_MAGIC_64 else ">IIIII"
        step = struct.calcsize(fmt)
        if 8 + count * step > len(data):
            raise ParseError("the fat header is larger than the file")
        slices = []
        for index in range(count):
            cpu, subtype, offset, size = unpack(fmt, data, 8 + index * step)[:4]
            if offset + size > len(data):
                raise ParseError(f"slice {index} is outside the file")
            slices.append((cpu_name(cpu, subtype), offset, size))
        return slices
    (magic,) = unpack("<I", data, 0)
    if magic not in (MH_MAGIC, MH_MAGIC_64):
        raise ParseError("not a Mach-O file")
    cpu, subtype = unpack("<II", data, 4)
    return [(cpu_name(cpu, subtype), 0, len(data))]


def macho_exports(
    image: bytes, symoff: int, nsyms: int, stroff: int, strsize: int
) -> set[str]:
    """Return the external symbols that a Mach-O image defines, from LC_SYMTAB."""
    if symoff + nsyms * 16 > len(image) or stroff + strsize > len(image):
        raise ParseError("the symbol table is outside the file")
    strings = image[stroff : stroff + strsize]
    symbols = image[symoff : symoff + nsyms * 16]
    names: set[str] = set()
    for strx, n_type, _, _, _ in struct.iter_unpack("<IBBHQ", symbols):
        if n_type & N_STAB or not n_type & N_EXT or (n_type & N_TYPE) != N_SECT:
            continue
        end = strings.find(b"\0", strx)
        if strx >= strsize or end < 0:
            raise ParseError("a symbol name is outside the string table")
        name = strings[strx:end].decode("utf-8", "replace")
        names.add(name.removeprefix("_"))
    return names


def read_uleb(data: bytes, offset: int) -> tuple[int, int]:
    """Read a ULEB128 number. Return (value, offset of the next byte)."""
    value = shift = 0
    while True:
        if offset >= len(data) or shift > 63:
            raise ParseError("a number in the export trie is damaged")
        byte = data[offset]
        offset += 1
        value |= (byte & 0x7F) << shift
        shift += 7
        if byte < 0x80:
            return value, offset


def trie_exports(trie: bytes) -> set[str]:
    """Return the symbol names of a Mach-O export trie.

    dyld uses the trie to find a symbol. The trie is complete also after
    'strip' removed the symbols from LC_SYMTAB.
    """
    names: set[str] = set()
    todo = [(0, b"")] if trie else []
    seen: set[int] = set()
    budget = TRIE_NAME_BUDGET
    while todo:
        offset, prefix = todo.pop()
        if offset in seen:
            raise ParseError("the export trie has a loop")
        seen.add(offset)
        terminal_size, offset = read_uleb(trie, offset)
        if terminal_size:
            names.add(prefix.decode("utf-8", "replace").removeprefix("_"))
        offset += terminal_size
        if offset >= len(trie):
            raise ParseError("a node of the export trie is outside the trie")
        child_count = trie[offset]
        offset += 1
        for _ in range(child_count):
            end = trie.find(b"\0", offset)
            if end < 0:
                raise ParseError("a name in the export trie has no end")
            child, next_offset = read_uleb(trie, end + 1)
            budget -= len(prefix) + end - offset
            if budget < 0:
                raise ParseError("the export trie is too large")
            todo.append((child, prefix + trie[offset:end]))
            offset = next_offset
    return names


def macho_image(image: bytes) -> tuple[tuple[int, int, int] | None, set[str]]:
    """Return the minimum macOS version and the exports of one 64-bit Mach-O image.

    The version is None if the image has no LC_BUILD_VERSION for macOS and no
    LC_VERSION_MIN_MACOSX. The exports are the external symbols of LC_SYMTAB
    together with the symbols of the export trie.
    """
    magic, _, _, _, command_count, command_bytes = unpack("<6I", image, 0)
    if magic != MH_MAGIC_64:
        raise ParseError("the arm64 slice is not a 64-bit Mach-O image")
    end = 32 + command_bytes
    if end > len(image):
        raise ParseError("the load commands are outside the file")
    build = legacy = None
    exports: set[str] = set()
    offset = 32
    for _ in range(command_count):
        if offset + 8 > end:
            raise ParseError("a load command is outside the header")
        command, size = unpack("<II", image, offset)
        if size < 8 or offset + size > end:
            raise ParseError("a load command has an incorrect size")
        if command == LC_BUILD_VERSION:
            platform, minimum = unpack("<II", image, offset + 8)
            if platform == PLATFORM_MACOS:
                build = minimum
        elif command == LC_VERSION_MIN_MACOSX:
            (legacy,) = unpack("<I", image, offset + 8)
        elif command == LC_SYMTAB:
            exports |= macho_exports(image, *unpack("<4I", image, offset + 8))
        elif command in (LC_DYLD_EXPORTS_TRIE, LC_DYLD_INFO, LC_DYLD_INFO_ONLY):
            # LC_DYLD_INFO has the trie location in its last two fields.
            fields = offset + (8 if command == LC_DYLD_EXPORTS_TRIE else 40)
            start, length = unpack("<II", image, fields)
            if start + length > len(image):
                raise ParseError("the export trie is outside the file")
            exports |= trie_exports(image[start : start + length])
        offset += size
    packed = legacy if build is None else build
    if packed is None:
        return None, exports
    return (packed >> 16, (packed >> 8) & 0xFF, packed & 0xFF), exports


def read_macho(
    data: bytes,
) -> tuple[list[str], tuple[int, int, int] | None, set[str] | None]:
    """Parse a thin or fat Mach-O file.

    Return the architecture names, then the minimum macOS version and the
    exports of the arm64 slice. The exports are None if there is no arm64 slice.
    An arm64e slice has the CPU type arm64 too. The tool uses it if the file
    has no plain arm64 slice, because an arm64 process can load it.
    """
    slices = macho_slices(data)
    architectures = [name for name, _, _ in slices]
    for wanted in ("arm64", "arm64e"):
        for name, offset, size in slices:
            if name == wanted:
                minimum, exports = macho_image(data[offset : offset + size])
                return architectures, minimum, exports
    return architectures, None, None


def read_pe(data: bytes) -> tuple[int, bool, set[str]]:
    """Parse a PE image. Return (machine, is managed, exported names).

    An image is managed if it has a CLR header (data directory 14). The tool
    does not read the exports of a managed image.
    """
    if data[:2] != b"MZ":
        raise ParseError("no MZ header")
    (pe,) = unpack("<I", data, 0x3C)
    if data[pe : pe + 4] != b"PE\0\0":
        raise ParseError("no PE signature")
    machine, section_count = unpack("<HH", data, pe + 4)
    (optional_size,) = unpack("<H", data, pe + 20)
    optional = pe + 24
    (magic,) = unpack("<H", data, optional)
    if magic not in (0x10B, 0x20B):
        raise ParseError(f"unknown optional header magic 0x{magic:x}")
    directories = optional + (112 if magic == 0x20B else 96)
    (directory_count,) = unpack("<I", data, directories - 4)
    table = optional + optional_size
    # Each item: virtual size, virtual address, raw size, raw offset.
    sections = [unpack("<4I", data, table + 40 * i + 8) for i in range(section_count)]

    def directory(index: int) -> int:
        if index >= directory_count:
            return 0
        return unpack("<I", data, directories + 8 * index)[0]

    def file_offset(address: int) -> int:
        for _, start, raw_size, raw_offset in sections:
            if start <= address < start + raw_size:
                return raw_offset + address - start
        raise ParseError(f"the address 0x{address:x} is not in a section")

    managed = directory(14) != 0
    names: set[str] = set()
    if directory(0) and not managed:
        exports = file_offset(directory(0))
        (name_count,) = unpack("<I", data, exports + 24)
        (pointers_address,) = unpack("<I", data, exports + 32)
        pointers = file_offset(pointers_address) if name_count else 0
        if pointers + 4 * name_count > len(data):
            raise ParseError("the export name table is outside the file")
        for index in range(name_count):
            start = file_offset(unpack("<I", data, pointers + 4 * index)[0])
            end = data.find(b"\0", start)
            if end < 0:
                raise ParseError("an export name has no end")
            names.add(data[start:end].decode("ascii", "replace"))
    return machine, managed, names


# --------------------------------------------------------------------------- check-package

# The tool compares file names in lower case.
HOST_OWNED = frozenset(
    name.lower()
    for name in (
        "RhinoCommon.dll",
        "Grasshopper.dll",
        "GH_IO.dll",
        "GH_Util.dll",
        "Eto.dll",
        "Ed.Eto.dll",
        "Eto.Wpf.dll",
        "Eto.macOS.dll",
        "Rhino.UI.dll",
        "RhinoWindows.dll",
        "Rhino.Runtime.Code.dll",
        "Microsoft.macOS.dll",
    )
)
V1_NATIVE = frozenset({"geosharpluscpp.dll", "libgeosharpluscpp.dylib"})
V1_LEFTOVERS = V1_NATIVE | {"geosharplusnet.dll", "google.flatbuffers.dll"}
GSP_EXPORTS = frozenset({"gsp_abi_version", "gsp_call", "gsp_free"})
BINARY_SUFFIXES = (".dll", ".gha", ".dylib")
PLATFORM_NEEDS = {
    "win": "a native AMD64 .dll that exports gsp_call",
    "mac": "an arm64 .dylib that exports gsp_call",
}
HOST_MESSAGE = "Rhino supplies this file at run time. Do not ship it."
V1_MESSAGE = (
    "GeoSharPlus v1 file. This fixed name collides when two plugins load in one "
    "Rhino process. v2 compiles the core into the plugin assembly and gives the "
    "native library a plugin-specific name."
)


def format_version(version: Sequence[int]) -> str:
    """Return a version as text, for example (12, 4, 0) as '12.4'."""
    parts = list(version)
    while len(parts) > 2 and parts[-1] == 0:
        parts.pop()
    return ".".join(str(part) for part in parts)


def check_binary(
    relative: str,
    data: bytes,
    native: str | None,
    min_macos: Sequence[int],
    findings: list[str],
) -> str | None:
    """Check one .dll, .gha or .dylib file and add the findings.

    Return 'win' or 'mac' if the file is a GeoSharPlus native library that has
    the necessary architecture and exports gsp_call. If not, return None.
    """

    def error(text: str) -> None:
        findings.append(f"ERROR: {relative}: {text}")

    name = relative.rsplit("/", 1)[-1]
    if name.lower().endswith(".dylib"):
        architectures, minimum, exports = read_macho(data)
        if exports is None:
            error(f"no arm64 slice (found: {', '.join(architectures) or 'no slice'})")
            return None
        if "x86_64" in architectures:
            text = "has an x86_64 slice. Intel Macs are not supported."
            findings.append(f"WARN: {relative}: {text}")
        if minimum is None:
            text = "no LC_BUILD_VERSION for macOS and no LC_VERSION_MIN_MACOSX"
            error(f"no minimum macOS version ({text})")
        elif minimum > tuple(min_macos):
            limit = format_version(min_macos)
            error(
                f"minimum macOS version is {format_version(minimum)}, higher than {limit}"
            )
        platform, expected, usable = "mac", f"lib{native}.dylib", True
    else:
        machine, managed, exports = read_pe(data)
        if managed:
            return None
        platform, expected, usable = "win", f"{native}.dll", machine == PE_AMD64
        if not usable:
            machine_name = PE_MACHINES.get(machine, f"0x{machine:x}")
            error(f"machine is {machine_name}. AMD64 is necessary.")
    # The v1 native library has no gsp_ export, but its name shows what it is.
    if not exports & GSP_EXPORTS and name.lower() not in V1_NATIVE:
        text = "is not a GeoSharPlus native library (no gsp_call export)"
        findings.append(f"WARN: {relative} {text}")
        return None
    missing = sorted(GSP_EXPORTS - exports)
    extra = sorted(exports - GSP_EXPORTS)
    if missing:
        error(f"missing exports: {', '.join(missing)}")
    if extra:
        shown = [e if len(e) <= 60 else e[:57] + "..." for e in extra[:10]]
        more = f" (the first 10 of {len(extra)})" if len(extra) > 10 else ""
        error(f"{plural(len(extra), 'unexpected export')}{more}: {', '.join(shown)}")
    if native is not None and name != expected:
        error(f"the GeoSharPlus native library must have the name {expected}")
    return platform if usable and "gsp_call" in exports else None


def check_package(
    folder: Path, require: Sequence[str], native: str | None, min_macos: Sequence[int]
) -> tuple[list[str], int]:
    """Check all files of a package. Return the finding lines and the file count."""
    files = sorted(
        (Path(base) / name).relative_to(folder).as_posix()
        for base, _, names in os.walk(folder)
        for name in names
    )
    findings: list[str] = []
    binaries: dict[str, list[str]] = {}
    platforms: set[str] = set()
    for relative in files:
        lower = relative.rsplit("/", 1)[-1].lower()
        if lower in HOST_OWNED:
            findings.append(f"ERROR: {relative}: {HOST_MESSAGE}")
        if lower in V1_LEFTOVERS:
            findings.append(f"ERROR: {relative}: {V1_MESSAGE}")
        if not lower.endswith(BINARY_SUFFIXES):
            continue
        binaries.setdefault(lower, []).append(relative)
        if lower in HOST_OWNED:
            continue
        try:
            data = (folder / relative).read_bytes()
            platform = check_binary(relative, data, native, min_macos, findings)
        except OSError as exc:
            findings.append(f"ERROR: {relative}: cannot read ({exc.strerror or exc})")
        except ParseError as exc:
            findings.append(f"ERROR: {relative}: cannot parse ({exc})")
        else:
            if platform:
                platforms.add(platform)
    for paths in binaries.values():
        if len(paths) > 1:
            findings.append(
                f"ERROR: {len(paths)} files have the same name: {', '.join(paths)}"
            )
    for platform in require:
        if platform not in platforms:
            findings.append(
                f"ERROR: no GeoSharPlus native library for {platform} "
                f"({PLATFORM_NEEDS[platform]})"
            )
    return findings, len(files)


def cmd_check_package(args: argparse.Namespace) -> int:
    """Check a built plugin package for known mistakes."""
    path = Path(args.path)
    options = (args.require, args.native, args.min_macos)
    if path.is_dir():
        findings, count = check_package(path, *options)
    elif path.is_file() and zipfile.is_zipfile(path):
        with tempfile.TemporaryDirectory(prefix="gsp-package-") as scratch:
            try:
                with zipfile.ZipFile(path) as archive:
                    archive.extractall(scratch)
            except (zipfile.BadZipFile, RuntimeError, NotImplementedError) as exc:
                raise ToolError(f"cannot extract {path}: {exc}") from None
            findings, count = check_package(Path(scratch), *options)
    else:
        raise ToolError(f"{path} is not a directory and not a .yak or .zip archive")
    for line in findings:
        print(line)
    errors = sum(line.startswith("ERROR") for line in findings)
    warnings = len(findings) - errors
    print(
        f"{'FAILED' if errors else 'OK'}: {plural(errors, 'error')}, "
        f"{plural(warnings, 'warning')} in {plural(count, 'file')}"
    )
    return 1 if errors else 0


# --------------------------------------------------------------------------- inspect

# dtype: (name, struct code, element size). See core/SPEC.md, section 3.
DTYPES = {
    1: ("f64", "d", 8),
    2: ("i32", "i", 4),
    3: ("u8", "B", 1),
    4: ("i64", "q", 8),
    5: ("f32", "f", 4),
}


def read_bundle(data: bytes) -> list[tuple[str, int, int, int, int]]:
    """Validate a bundle. Return (name, dtype, rows, cols, data offset) per entry.

    Raise BundleError if the bundle breaks a validation rule of the specification.
    """
    length = len(data)
    if length < 16:
        raise BundleError(f"the length is {length} bytes, smaller than 16")
    magic, version, count, _ = struct.unpack_from("<4sIII", data, 0)
    if magic != b"GSPB":
        raise BundleError("the magic is not 'GSPB'")
    if version != 1:
        raise BundleError(f"the format version is {version}, not 1")
    if 16 + 40 * count > length:
        raise BundleError(f"the table of {count} entries is larger than the bundle")
    entries = []
    seen: set[bytes] = set()
    for index in range(count):
        fields = struct.unpack_from("<IIIIQQQ", data, 16 + 40 * index)
        name_off, name_len, dtype, _, rows, cols, data_off = fields
        if name_len == 0:
            raise BundleError(f"entry {index}: the name is empty")
        if name_len > 255:
            raise BundleError(f"entry {index}: the name is longer than 255 bytes")
        if name_off + name_len > length:
            raise BundleError(f"entry {index}: the name is outside the bundle")
        raw = data[name_off : name_off + name_len]
        name = raw.decode("utf-8", "replace")
        if CONTROL.search(name):
            name = name.encode("unicode_escape").decode("ascii")
        if raw in seen:
            raise BundleError(f"two entries have the name '{name}'")
        seen.add(raw)
        if dtype not in DTYPES:
            raise BundleError(f"entry '{name}': the dtype {dtype} is not in the table")
        size = rows * cols * DTYPES[dtype][2]
        if size >= 1 << 64:
            raise BundleError(
                f"entry '{name}': rows * cols * element size overflows 64 bits"
            )
        if data_off % 8:
            raise BundleError(
                f"entry '{name}': data_off {data_off} is not a multiple of 8"
            )
        if data_off + size > length:
            raise BundleError(f"entry '{name}': the data block is outside the bundle")
        entries.append((name, dtype, rows, cols, data_off))
    return entries


def as_text(data: bytes) -> str | None:
    """Return the text if the bytes are UTF-8 and have no control character."""
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError:
        return None
    return None if CONTROL.search(text) else text


def preview(data: bytes, dtype: int, rows: int, cols: int, offset: int) -> str:
    """Return a short preview of an array: a string in quotes, or the first values."""
    name, code, _ = DTYPES[dtype]
    count = rows * cols
    if name == "u8" and cols == 1:
        text = as_text(data[offset : offset + count])
        if text is not None:
            return f'"{text[:60]}"' + ("..." if len(text) > 60 else "")
    values = struct.unpack_from(f"<{min(count, 6)}{code}", data, offset)
    shown = [f"{v:.6g}" if isinstance(v, float) else str(v) for v in values]
    if count > 6:
        shown.append("...")
    return "[" + ", ".join(shown) + "]"


def cmd_inspect(args: argparse.Namespace) -> int:
    """Print the entries of a bundle file."""
    data = Path(args.file).read_bytes()
    try:
        entries = read_bundle(data)
    except BundleError as exc:
        print(f"invalid bundle: {exc}")
        return 1
    for name, dtype, rows, cols, offset in entries:
        if name == "__fn" and DTYPES[dtype][0] == "u8" and cols == 1:
            function = as_text(data[offset : offset + rows])
            if function is not None:
                print(f"case file for function {function}")
    print(f"bundle: {len(entries)} entries, {len(data)} bytes")
    shapes = [f"{rows} x {cols}" for _, _, rows, cols, _ in entries]
    name_width = max((len(entry[0]) for entry in entries), default=0)
    shape_width = max((len(shape) for shape in shapes), default=0)
    for (name, dtype, rows, cols, offset), shape in zip(entries, shapes):
        print(
            f"  {name:<{name_width}}  {DTYPES[dtype][0]:<3}  {shape:<{shape_width}}  "
            + preview(data, dtype, rows, cols, offset)
        )
    return 0


# --------------------------------------------------------------------------- check

PROPS_NAME = "Directory.Build.props"
Step = tuple[str, list[str], Path]


def plugin_property(text: str, name: str, default: str) -> str:
    """Return the value of an MSBuild property in Directory.Build.props."""
    match = re.search(rf"<{name}>\s*([^<]*?)\s*</{name}>", text)
    return match.group(1) if match and match.group(1) else default


INTERFACE_NAME = "INTERFACE.md"
INTERFACE_NOTICE = (
    "<!-- Generated by core/tools/gsp.py interface. Do not edit by hand. -->"
)
InterfaceRow = tuple[str, str, str, str, str, str]


def interface_columns(cols: list[int]) -> str:
    return " or ".join(str(value) for value in cols) if cols else "any"


def interface_parameter_row(
    direction: str, parameter: dict[str, object]
) -> InterfaceRow:
    kind = parameter.get("kind")
    name = parameter.get("name")
    if kind not in {"array", "scalar", "string", "ragged", "mesh"}:
        raise ToolError(f"gsp.describe has an unknown parameter kind: {kind!r}")
    if not isinstance(name, str):
        raise ToolError("gsp.describe has a parameter without a string name")
    any_value = parameter.get("any_value")
    if type(any_value) is not bool:
        raise ToolError(f"gsp.describe has an invalid any_value property for {name!r}")
    geometry = parameter.get("geometry")
    if geometry is not None and (
        not isinstance(geometry, str)
        or geometry not in {"points", "vectors", "transform"}
    ):
        raise ToolError(f"gsp.describe has an invalid geometry for {name!r}")
    cols = parameter.get("cols")
    if not isinstance(cols, list) or not all(type(value) is int for value in cols):
        raise ToolError(f"gsp.describe has invalid column counts for {name!r}")

    if kind == "mesh":
        prefix = f"{name}." if name else ""
        arrays = f"{prefix}V, {prefix}F"
        dtype = "V: f64; F: i32"
        shape = f"V: any × 3; F: any × {interface_columns(cols)}"
    elif kind == "ragged":
        arrays = f"{name}.values, {name}.offsets"
        dtype = "i32"
        rows_of = parameter.get("rows_of")
        offset_rows = f"rows of {rows_of} + 1" if rows_of is not None else "any"
        shape = f"values: any × 1; offsets: {offset_rows} × 1"
    elif kind == "scalar":
        arrays = name
        dtype = str(parameter.get("dtype"))
        shape = "1 × 1"
    elif kind == "string":
        arrays = name
        dtype = "u8"
        shape = "any × 1"
    else:
        arrays = name
        dtype = str(parameter.get("dtype"))
        rows = parameter.get("rows")
        rows_of = parameter.get("rows_of")
        if rows_of is not None:
            row_count = f"rows of {rows_of}"
        else:
            row_count = str(rows) if rows is not None else "any"
        shape = f"{row_count} × {interface_columns(cols)}"

    properties = []
    if parameter.get("optional") is True:
        properties.append("optional")
    rows = parameter.get("rows")
    if kind == "array" and rows is not None:
        properties.append(f"rows={rows}")
    rows_of = parameter.get("rows_of")
    if rows_of is not None:
        properties.append(f"rows_of={rows_of}")
    index_of = parameter.get("index_of")
    index_none = parameter.get("index_none")
    if index_none is not None and type(index_none) is not int:
        raise ToolError(f"gsp.describe has an invalid index_none property for {name!r}")
    if index_none is not None and index_of is None:
        raise ToolError(f"gsp.describe has index_none without index_of for {name!r}")
    if index_of is not None:
        property_text = f"index_of={index_of}"
        if index_none is not None:
            property_text += f" or {index_none}"
        properties.append(property_text)
    value_range = parameter.get("range")
    if value_range is not None:
        if not isinstance(value_range, dict):
            raise ToolError(f"gsp.describe has an invalid range for {name!r}")
        minimum = value_range.get("min")
        maximum = value_range.get("max")
        minimum_text = "any" if minimum is None else str(minimum)
        maximum_text = "any" if maximum is None else str(maximum)
        left = "(" if value_range.get("min_exclusive") is True else "["
        properties.append(f"range={left}{minimum_text}, {maximum_text}]")
    float_values = kind == "mesh" or (
        kind in {"array", "scalar"} and dtype in {"f64", "f32"}
    )
    integer_scalar_input = direction == "input" and kind == "scalar" and dtype in {
        "i32",
        "i64",
    }
    if integer_scalar_input and any_value:
        properties.append("any value")
    elif float_values:
        properties.append("finite" if parameter.get("finite") is True else "any_value")
    return (
        direction,
        arrays,
        str(geometry or kind),
        dtype,
        shape,
        ", ".join(properties) or "none",
    )


def markdown_cell(value: str) -> str:
    return (
        value.replace("\\", r"\\")
        .replace("\n", r"\n")
        .replace("\r", r"\r")
        .replace("|", r"\|")
    )


def render_interface(description: dict[str, object]) -> str:
    functions = description.get("functions")
    if not isinstance(functions, list):
        raise ToolError("gsp.describe JSON does not have a functions list")

    named_functions: list[tuple[str, dict[str, object]]] = []
    for function in functions:
        if not isinstance(function, dict) or not isinstance(function.get("name"), str):
            raise ToolError("gsp.describe has a function without a string name")
        named_functions.append((function["name"], function))

    lines = [
        INTERFACE_NOTICE,
        "",
        "# Native function interface",
    ]
    header = "| Direction | Arrays | Kind | Dtype | Shape | Properties |"
    separator = "|---|---|---|---|---|---|"
    for name, function in sorted(named_functions, key=lambda entry: entry[0]):
        lines.extend(("", f"## {name}", "", header, separator))
        rows: list[InterfaceRow] = []
        for direction in ("inputs", "outputs"):
            parameters = function.get(direction)
            if not isinstance(parameters, list):
                raise ToolError(
                    f"gsp.describe function {name!r} has invalid {direction}"
                )
            label = "input" if direction == "inputs" else "output"
            for parameter in parameters:
                if not isinstance(parameter, dict):
                    raise ToolError(
                        f"gsp.describe function {name!r} has an invalid parameter"
                    )
                rows.append(interface_parameter_row(label, parameter))
        lines.extend(
            "| " + " | ".join(markdown_cell(cell) for cell in row) + " |"
            for row in rows
        )
    return "\n".join(lines) + "\n"


def interface_library(root: Path, native_name: str) -> tuple[Path, str]:
    folder = root / "artifacts" / "native"
    if sys.platform == "darwin":
        return folder / f"lib{native_name}.dylib", "macos"
    if sys.platform == "win32":
        return folder / f"{native_name}.dll", "windows"
    raise ToolError("interface requires a macOS or Windows native library")


def load_interface_description(root: Path) -> dict[str, object]:
    props = root / PROPS_NAME
    if not props.is_file():
        raise ToolError(f"{props} was not found. It must set GspNativeName.")
    text = props.read_text(encoding="utf-8")
    native_name = plugin_property(text, "GspNativeName", "")
    if not native_name:
        raise ToolError(f"{props} does not set GspNativeName")
    native_source = root / plugin_property(text, "GspNativeSourceDir", "native")
    library_path, preset = interface_library(root, native_name)
    build_help = (
        f"Build it from {native_source}:\n"
        f"  cmake --preset {preset}\n"
        f"  cmake --build --preset {preset}"
    )
    if not library_path.is_file():
        raise ToolError(f"native library {library_path} was not found.\n{build_help}")

    try:
        library = ctypes.CDLL(str(library_path))
        call = library.gsp_call
        free = library.gsp_free
    except (AttributeError, OSError) as exc:
        raise ToolError(
            f"native library {library_path} could not be loaded: {exc}\n{build_help}"
        ) from None

    byte_pointer = ctypes.POINTER(ctypes.c_uint8)
    call.argtypes = (
        ctypes.c_char_p,
        byte_pointer,
        ctypes.c_uint64,
        ctypes.POINTER(byte_pointer),
        ctypes.POINTER(ctypes.c_uint64),
    )
    call.restype = ctypes.c_int32
    free.argtypes = (byte_pointer,)
    free.restype = None
    output = byte_pointer()
    output_length = ctypes.c_uint64()
    status = call(
        b"gsp.describe",
        None,
        0,
        ctypes.byref(output),
        ctypes.byref(output_length),
    )
    has_output = bool(output)
    try:
        payload = ctypes.string_at(output, output_length.value) if has_output else b""
    finally:
        if has_output:
            free(output)

    if status != 0:
        message = payload.decode("utf-8", "replace")
        raise ToolError(f"gsp.describe failed with status {status}: {message}")
    if not has_output:
        raise ToolError("gsp.describe returned no output bundle")
    try:
        entries = read_bundle(payload)
    except BundleError as exc:
        raise ToolError(f"gsp.describe returned an invalid bundle: {exc}") from None
    if len(entries) != 1:
        raise ToolError("gsp.describe must return one string array named 'json'")
    name, dtype, rows, cols, offset = entries[0]
    if name != "json" or dtype != 3 or cols != 1:
        raise ToolError("gsp.describe must return one string array named 'json'")
    try:
        description = json.loads(payload[offset : offset + rows].decode("utf-8"))
    except (UnicodeDecodeError, ValueError) as exc:
        raise ToolError(f"gsp.describe returned invalid JSON: {exc}") from None
    if not isinstance(description, dict):
        raise ToolError("gsp.describe JSON must be an object")
    return description


def first_different_line(expected: str, actual: str) -> int | None:
    expected_lines = expected.splitlines(keepends=True)
    actual_lines = actual.splitlines(keepends=True)
    for index in range(max(len(expected_lines), len(actual_lines))):
        if index >= len(expected_lines) or index >= len(actual_lines):
            return index + 1
        if expected_lines[index] != actual_lines[index]:
            return index + 1
    return None


def cmd_interface(args: argparse.Namespace) -> int:
    root = repo_root(args)
    description = load_interface_description(root)
    expected = render_interface(description)
    try:
        return gsp_csharp.run_interface(
            root,
            description,
            expected,
            check=args.check,
            stdout=args.stdout,
        )
    except gsp_csharp.GenerationError as exc:
        raise ToolError(str(exc)) from None


def build_jobs() -> str:
    """Return the number of parallel build jobs: the processor count.

    The build steps must give a number. Without a number, "cmake --build --parallel"
    runs "make -j" with a Makefile generator. That command has no limit: it starts all
    compile commands at the same time, and a machine with little memory stops for hours.
    """
    return str(os.cpu_count() or 1)


def check_steps(root: Path) -> list[Step]:
    """Return the steps of the check command: title, command and working directory.

    Directory.Build.props sets GspNativeName. It can also set GspNativeSourceDir,
    GspTestsDir and GspPluginDir. The defaults are native, tests and plugin.
    The plugin project puts the package content in artifacts/plugin.
    """
    props = root / PROPS_NAME
    if not props.is_file():
        raise ToolError(f"{props} was not found. It must set GspNativeName.")
    text = props.read_text(encoding="utf-8")
    native_name = plugin_property(text, "GspNativeName", "")
    if not native_name:
        raise ToolError(f"{props} does not set GspNativeName")
    native = root / plugin_property(text, "GspNativeSourceDir", "native")
    tests = root / plugin_property(text, "GspTestsDir", "tests")
    plugin = root / plugin_property(text, "GspPluginDir", "plugin")

    windows = sys.platform == "win32"
    preset = "windows" if windows else "macos"
    tool = [sys.executable, str(Path(__file__).resolve())]
    steps: list[Step] = [
        ("core/ agrees with gsp.lock", [*tool, "--root", str(root), "verify"], root)
    ]

    # Only the upstream GeoSharPlus repository has core-tests/.
    core_tests = root / "core-tests"
    if core_tests.is_dir():
        source = str(core_tests / "cpp")
        build = str(core_tests / "cpp" / "build")
        sanitize = f"-DGSP_SANITIZE={'OFF' if windows else 'ON'}"
        discover = ["-m", "unittest", "discover", "-s", str(core_tests / "tools")]
        steps += [
            (
                "core tests, C++: configure",
                ["cmake", "-S", source, "-B", build, sanitize],
                root,
            ),
            (
                "core tests, C++: build",
                [
                    "cmake",
                    "--build",
                    build,
                    "--config",
                    "Release",
                    "--parallel",
                    build_jobs(),
                ],
                root,
            ),
            (
                "core tests, C++: run",
                ["ctest", "--test-dir", build, "-C", "Release", "--output-on-failure"],
                root,
            ),
            ("core tests, tool", [sys.executable, *discover], root),
        ]

    steps += [
        ("native library: configure", ["cmake", "--preset", preset], native),
        (
            "native library: build",
            ["cmake", "--build", "--preset", preset, "--parallel", build_jobs()],
            native,
        ),
        ("native library: exports", ["ctest", "--preset", preset], native),
    ]
    steps.append(
        (
            "interface listing is current",
            [*tool, "--root", str(root), "interface", "--check"],
            root,
        )
    )
    if core_tests.is_dir():
        steps.append(
            ("core tests, C#", ["dotnet", "test", str(core_tests / "cs")], root)
        )
    package = [
        *tool,
        "check-package",
        str(root / "artifacts" / "plugin"),
        "--require",
        "win" if windows else "mac",
        "--native",
        native_name,
    ]
    steps += [
        ("plugin tests", ["dotnet", "test", str(tests)], root),
        ("plugin build", ["dotnet", "build", str(plugin), "-c", "Release"], root),
        ("plugin package", package, root),
    ]
    if not windows:
        steps += sanitizer_steps(root, native, tests)
    return steps


def sanitizer_steps(root: Path, native: Path, tests: Path) -> list[Step]:
    artifacts = root / "artifacts" / "sanitize"
    build = artifacts / "build"
    cases = tests / "cases"
    return [
        (
            "sanitizer build: configure",
            [
                "cmake",
                "--preset",
                "macos",
                "-B",
                str(build),
                "-DGSP_SANITIZE=ON",
                f"-DGSP_ARTIFACTS_DIR={artifacts}",
                f"-DGSP_CASES_DIR={cases}",
            ],
            native,
        ),
        (
            "sanitizer build: build",
            [
                "cmake",
                "--build",
                str(build),
                "--config",
                "Release",
                "--parallel",
                build_jobs(),
            ],
            root,
        ),
        (
            "sanitizer build: replay the case files",
            [
                "ctest",
                "--test-dir",
                str(build),
                "-C",
                "Release",
                "--output-on-failure",
            ],
            root,
        ),
    ]


# core/cs/Testing/GspCase.cs reads this variable. A test run with it records case files.
RECORD_VARIABLE = "GSP_RECORD_DIR"
TRACE_GLOB = "gsp-last-call*.txt"


def interrupted_calls(project: Path, since: float) -> list[str]:
    """Return a message for each native call with no matching end event.

    Generic checks write JSON lines to a trace file before and after every call.
    A start record without an end record means that the process stopped or the
    call did not return. A file older than `since` is from an earlier run.
    """
    messages: list[str] = []
    for path in sorted(project.glob(f"bin/**/{TRACE_GLOB}")):
        try:
            if path.stat().st_mtime < since:
                continue
            lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
        except OSError:
            continue
        active: dict[str, dict[str, object]] = {}
        for line in lines:
            try:
                event = json.loads(line)
            except ValueError:
                continue
            if not isinstance(event, dict) or not isinstance(event.get("id"), str):
                continue
            call_id = event["id"]
            if event.get("event") == "start":
                active[call_id] = event
            elif event.get("event") == "end":
                active.pop(call_id, None)
        for event in active.values():
            context = ", ".join(
                f"{key} {event.get(key, '?')}"
                for key in ("test", "function", "case", "pass", "thread")
            )
            messages.append(
                "A native call stopped the test process or did not return.\n"
                f"  {path}: call in progress: {context}"
            )
    return messages


def run_steps(steps: list[Step], dry_run: bool, check_test_traces: bool = False) -> int:
    for number, (title, command, cwd) in enumerate(steps, 1):
        label = f"step {number}/{len(steps)}: {title}"
        print(f"== {label}\n   {shlex.join(command)}", flush=True)
        if dry_run:
            continue
        if not cwd.is_dir():
            raise ToolError(f"{cwd} is not a directory")
        # File times can have a resolution of 1 second or more.
        started = time.time() - 2.0
        try:
            code = subprocess.run(command, cwd=cwd, check=False).returncode
        except FileNotFoundError:
            raise ToolError(f"the program '{command[0]}' was not found") from None
        if code != 0:
            if check_test_traces and command[:2] == ["dotnet", "test"]:
                # A crash of native code gives no useful test output. Name the call.
                for message in interrupted_calls(Path(command[2]), started):
                    print(message)
            print(f"FAILED: {label} (exit code {code})")
            return 1
    if dry_run:
        print(f"{plural(len(steps), 'step')} listed. No step ran.")
    else:
        print(f"OK: all {len(steps)} steps passed")
    return 0


def cmd_check(args: argparse.Namespace) -> int:
    """Run the acceptance steps. Stop at the first step that fails."""
    root = repo_root(args)
    steps = check_steps(root)
    if os.environ.get(RECORD_VARIABLE) and not args.dry_run:
        # A run that records case files skips the generic tests.
        raise ToolError(
            f"{RECORD_VARIABLE} is set. The acceptance command does not record case "
            "files. Remove the variable, then run the command again."
        )
    return run_steps(steps, args.dry_run, check_test_traces=True)


def cmd_sanitize(args: argparse.Namespace) -> int:
    if sys.platform == "win32":
        print("Sanitizer steps are not available on Windows.", file=sys.stderr)
        return 2

    root = repo_root(args)
    props = root / PROPS_NAME
    if not props.is_file():
        raise ToolError(f"{props} was not found. It must set GspNativeName.")
    text = props.read_text(encoding="utf-8")
    native = root / plugin_property(text, "GspNativeSourceDir", "native")
    tests = root / plugin_property(text, "GspTestsDir", "tests")
    steps = sanitizer_steps(root, native, tests)
    return run_steps(steps, args.dry_run)


# --------------------------------------------------------------------------- command line


def platform_list(text: str) -> list[str]:
    """Parse the value of --require, for example 'win,mac'."""
    names = [name.strip() for name in text.split(",") if name.strip()]
    for name in names:
        if name not in PLATFORM_NEEDS:
            raise argparse.ArgumentTypeError(f"'{name}' is not 'win' or 'mac'")
    return names


def macos_version(text: str) -> tuple[int, ...]:
    """Parse the value of --min-macos, for example '12.4'."""
    if not re.fullmatch(r"\d+(\.\d+){0,2}", text):
        raise argparse.ArgumentTypeError(f"'{text}' is not a version such as 12.4")
    parts = [int(part) for part in text.split(".")]
    return tuple(parts + [0] * (3 - len(parts)))


def build_parser() -> argparse.ArgumentParser:
    """Return the command line parser."""
    root_help = (
        "repository root (default: the directory that has the core/ of this script)"
    )
    parser = argparse.ArgumentParser(
        prog="gsp.py",
        description="Run the acceptance steps of a plugin repository. "
        "Lock, verify and update the vendored GeoSharPlus core. "
        "Check a plugin package. Print a bundle file or write an interface listing.",
        epilog="Exit codes: 0 = OK, 1 = a check failed, 2 = usage or IO error.",
    )
    parser.add_argument("--root", metavar="DIR", help=root_help)
    commands = parser.add_subparsers(dest="command", metavar="<command>", required=True)
    # --root is also permitted after the command.
    shared = argparse.ArgumentParser(add_help=False)
    shared.add_argument(
        "--root", metavar="DIR", default=argparse.SUPPRESS, help=root_help
    )

    text = "run all acceptance steps for this platform"
    sub = commands.add_parser("check", parents=[shared], help=text, description=text)
    sub.add_argument("--dry-run", action="store_true", help="print the steps only")
    sub.set_defaults(run=cmd_check)

    text = "run the sanitizer steps. This command is not available on Windows."
    sub = commands.add_parser(
        "sanitize", parents=[shared], help=text, description=text
    )
    sub.add_argument("--dry-run", action="store_true", help="print the steps only")
    sub.set_defaults(run=cmd_sanitize)

    text = "write gsp.lock from the files in core/ (upstream repository only)"
    sub = commands.add_parser("lock", parents=[shared], help=text, description=text)
    sub.set_defaults(run=cmd_lock)

    text = "check that core/ agrees with gsp.lock"
    sub = commands.add_parser("verify", parents=[shared], help=text, description=text)
    sub.set_defaults(run=cmd_verify)

    text = "replace core/ with the core of an upstream checkout"
    sub = commands.add_parser("update", parents=[shared], help=text, description=text)
    sub.add_argument(
        "--from",
        dest="source",
        required=True,
        metavar="SOURCE",
        help="a local directory that contains core/VERSION, or a git URL",
    )
    text = "branch or tag (a local source also takes a commit)"
    sub.add_argument("--ref", help=text)
    sub.add_argument(
        "--force", action="store_true", help="discard local edits in core/"
    )
    sub.add_argument("--dry-run", action="store_true", help="print the changes only")
    sub.set_defaults(run=cmd_update)

    text = "check a built plugin package for known mistakes"
    sub = commands.add_parser("check-package", help=text, description=text)
    sub.add_argument("path", help="a package directory, or a .yak or .zip archive")
    sub.add_argument(
        "--require",
        type=platform_list,
        default=[],
        metavar="win,mac",
        help="platforms that must have a GeoSharPlus native library",
    )
    sub.add_argument(
        "--native",
        metavar="NAME",
        help="the native library must have the name NAME.dll or libNAME.dylib",
    )
    sub.add_argument(
        "--min-macos",
        type=macos_version,
        default=(12, 4, 0),
        metavar="VERSION",
        help="highest permitted minimum macOS version (default: 12.4)",
    )
    sub.set_defaults(run=cmd_check_package)

    text = "print the entries of a bundle file"
    sub = commands.add_parser("inspect", help=text, description=text)
    sub.add_argument("file", help="a bundle file, for example a .gspb case file")
    sub.set_defaults(run=cmd_inspect)

    text = "write, print or check INTERFACE.md from the native library"
    sub = commands.add_parser(
        "interface", parents=[shared], help=text, description=text
    )
    output = sub.add_mutually_exclusive_group()
    output.add_argument("--check", action="store_true", help="check INTERFACE.md")
    output.add_argument(
        "--stdout", action="store_true", help="print Markdown to stdout"
    )
    sub.set_defaults(run=cmd_interface)
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    """Run the tool. Return the exit code."""
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(errors="backslashreplace")
    args = build_parser().parse_args(argv)
    try:
        return args.run(args)
    except ToolError as exc:
        print(f"error: {exc}", file=sys.stderr)
    except OSError as exc:
        where = f": {exc.filename}" if exc.filename else ""
        print(f"error: {exc.strerror or exc}{where}", file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
