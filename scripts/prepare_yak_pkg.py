"""Prepare the v2 files for a Yak package on Windows or macOS."""

from __future__ import annotations

import re
import shutil
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PLUGIN = ROOT / "artifacts" / "plugin"
YAK_PACKAGE = ROOT / "artifacts" / "yak-package"
NATIVE_NAMES = {"IgMeshNative.dll", "libIgMeshNative.dylib"}
SUPPORT_FILES = {
    "LICENSE.txt": ROOT / "LICENSE",
    "THIRD-PARTY-NOTICES.txt": ROOT / "THIRD-PARTY-NOTICES.txt",
    "pluginIcon.png": ROOT / "scripts" / "pluginIcon.png",
}


def plugin_version() -> str:
    project = ET.parse(ROOT / "igm" / "igm.csproj").getroot()
    values = [element.text for element in project.iter("Version")]
    if len(values) != 1 or not values[0]:
        raise ValueError("igm/igm.csproj must have one Version property")
    return values[0]


def plugin_id() -> str:
    """Return the Id of the GH_AssemblyInfo class. Yak finds a package for a file by it."""
    text = (ROOT / "igm" / "00_igmInfo.cs").read_text(encoding="utf-8")
    match = re.search(r'Id\s*=>\s*new Guid\("([0-9a-fA-F-]{36})"\)', text)
    if match is None:
        raise ValueError("igm/00_igmInfo.cs must give the plugin Id")
    return match.group(1).lower()


def manifest_text(version: str, guid: str) -> str:
    return "\n".join(
        [
            "name: igMesh",
            f"version: {version}",
            "authors:",
            '  - "Dr. Zhao MA"',
            'description: "Mesh processing for Grasshopper. Free for noncommercial use. Commercial use requires prior written permission. See LICENSE.txt."',
            'url: "https://github.com/xarthurx/igMesh"',
            "keywords:",
            "  - mesh",
            "  - geometry",
            "  - high-performance",
            f"  - guid:{guid}",
            "icon: pluginIcon.png",
            "",
        ]
    )


def require_inputs() -> list[Path]:
    if not PLUGIN.is_dir():
        raise FileNotFoundError(f"{PLUGIN} is missing. Build the plug-in first.")
    assembly = PLUGIN / "igm.gha"
    if not assembly.is_file():
        raise FileNotFoundError(f"{assembly} is missing. Build the plug-in first.")
    native = sorted(path for path in PLUGIN.iterdir() if path.name in NATIVE_NAMES)
    if not native:
        raise FileNotFoundError(f"{PLUGIN} has no IgMeshNative library")
    unexpected = sorted(
        path.name
        for path in PLUGIN.iterdir()
        if path.suffix.lower() in {".gha", ".dll", ".dylib"}
        and path.name != assembly.name
        and path.name not in NATIVE_NAMES
    )
    if unexpected:
        raise ValueError("unexpected package binaries: " + ", ".join(unexpected))
    missing = [str(path) for path in SUPPORT_FILES.values() if not path.is_file()]
    if missing:
        raise FileNotFoundError("required package files are missing: " + ", ".join(missing))
    return [assembly, *native]


def prepare() -> None:
    binaries = require_inputs()
    manifest = manifest_text(plugin_version(), plugin_id())
    if YAK_PACKAGE.exists():
        shutil.rmtree(YAK_PACKAGE)
    YAK_PACKAGE.mkdir(parents=True)

    for name, source in SUPPORT_FILES.items():
        shutil.copy2(source, YAK_PACKAGE / name)
    (YAK_PACKAGE / "manifest.yml").write_text(manifest, encoding="utf-8", newline="\n")
    for binary in binaries:
        shutil.copy2(binary, YAK_PACKAGE / binary.name)

    files = sorted(path.name for path in YAK_PACKAGE.iterdir() if path.is_file())
    print("Prepared artifacts/yak-package:")
    for name in files:
        print(f"  {name}")


def main() -> int:
    try:
        prepare()
    except (OSError, ValueError, ET.ParseError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
