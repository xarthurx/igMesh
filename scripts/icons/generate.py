from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from io import BytesIO
from pathlib import Path

from PIL import Image
from resvg_py import svg_to_bytes


ROOT = Path(__file__).resolve().parents[2]
ICON_DIR = ROOT / "igm" / "Properties" / "icons"
RESX_PATH = ROOT / "igm" / "Properties" / "Resources.resx"
PLUGIN_ICON = "pluginIcon"
ICON_SIZE = (24, 24)
SVG_DIR = ROOT / "graphics" / "icons"
ET.register_namespace("", "http://www.w3.org/2000/svg")


def resource_icon_keys() -> set[str]:
    keys: set[str] = set()
    for entry in ET.parse(RESX_PATH).findall("data"):
        name = entry.get("name", "")
        path = entry.findtext("value", "").split(";", 1)[0].replace("\\", "/")
        if not path.startswith("icons/") and name != PLUGIN_ICON:
            continue
        if not name or path != f"icons/{name}.png" or name in keys:
            raise ValueError(f"Invalid or duplicate icon reference for {name!r} in Resources.resx: {path}")
        keys.add(name)
    if PLUGIN_ICON not in keys or not (ICON_DIR / f"{PLUGIN_ICON}.png").is_file():
        raise ValueError("Missing pluginIcon resource or PNG file")
    return keys - {PLUGIN_ICON}


def render(svg: str) -> Image.Image:
    data = svg_to_bytes(svg_string=svg, skip_system_fonts=True)
    with Image.open(BytesIO(data)) as image:
        return image.convert("RGBA")


def expected_files() -> dict[str, Path]:
    return {
        path.stem: path
        for path in ICON_DIR.glob("*.png")
        if path.is_file() and path.stem != PLUGIN_ICON
    }


def image_issue(name: str, image: Image.Image) -> list[str]:
    errors: list[str] = []
    if image.size != ICON_SIZE:
        errors.append(f"{name} has size {image.size}, expected {ICON_SIZE}")
        return errors
    if image.mode != "RGBA":
        errors.append(f"{name} has mode {image.mode}, expected RGBA")
        return errors
    bounds = image.getchannel("A").getbbox()
    if bounds is None:
        errors.append(f"{name} is fully transparent")
    elif bounds[0] < 1 or bounds[1] < 1 or bounds[2] > 23 or bounds[3] > 23:
        errors.append(f"{name} needs a clear one-pixel border")
    return errors


def clipping_issue(name: str, svg: ET.Element) -> list[str]:
    # Check the area around the icon without comparing translated antialiasing values.
    svg.attrib.update(width="72", height="72", viewBox="-24 -24 72 72")
    expanded = render(ET.tostring(svg, encoding="unicode"))
    bounds = expanded.getchannel("A").getbbox()
    if not bounds or min(bounds) < 25 or max(bounds) > 47:
        return [f"{name} draws outside the 22 by 22 pixel safe area"]
    return []


def duplicate_issues(images: dict[str, Image.Image]) -> list[str]:
    errors: list[str] = []
    seen: dict[bytes, str] = {}
    for name, image in sorted(images.items()):
        pixels = image.convert("RGBA").tobytes()
        prior = seen.get(pixels)
        if prior is not None:
            errors.append(f"{name} duplicates {prior} after RGBA decoding")
        else:
            seen[pixels] = name
    return errors


def render_all() -> tuple[dict[str, Image.Image], list[str]]:
    try:
        keys = resource_icon_keys()
    except (OSError, ValueError, ET.ParseError) as error:
        return {}, [str(error)]
    sources = {p.stem: p for p in SVG_DIR.glob("*.svg")}
    if set(sources) != keys or not keys:
        return {}, [
            "SVG files differ from Resources.resx. "
            f"Missing: {sorted(keys - sources.keys())}. Extra: {sorted(sources.keys() - keys)}."
        ]
    images: dict[str, Image.Image] = {}
    errors: list[str] = []
    for name, path in sorted(sources.items()):
        try:
            text = path.read_text(encoding="utf-8")
            svg = ET.fromstring(text)
            if svg.get("viewBox", "").split() != ["0", "0", "24", "24"]:
                raise ValueError('Set viewBox="0 0 24 24"')
            image = render(text)
            images[name] = image
            errors.extend(image_issue(name, image))
            errors.extend(clipping_issue(name, svg))
        except (OSError, ValueError, RuntimeError, ET.ParseError) as error:
            errors.append(f"{path.name} cannot render: {error}")
    errors.extend(duplicate_issues(images))
    return images, errors


def check_outputs(rendered: dict[str, Image.Image]) -> list[str]:
    errors: list[str] = []
    files = expected_files()
    keys = set(rendered)
    if set(files) != keys:
        errors.append(
            "PNG files differ from the icon source. "
            f"Missing: {sorted(keys - set(files))}. Extra: {sorted(set(files) - keys)}."
        )
    existing: dict[str, Image.Image] = {}
    for name in sorted(keys & set(files)):
        path_on_disk = files[name]
        try:
            with Image.open(path_on_disk) as source:
                image = source.copy()
            errors.extend(image_issue(path_on_disk.name, image))
            existing[name] = image.convert("RGBA")
            if image.size != ICON_SIZE or existing[name].tobytes() != rendered[name].tobytes():
                errors.append(f"{path_on_disk.name} is stale. Run generate.py to refresh it.")
        except OSError as error:
            errors.append(f"{path_on_disk.name} cannot be read: {error}")
    errors.extend(duplicate_issues(existing))
    return errors


def encode_png(image: Image.Image) -> bytes:
    output = BytesIO()
    image.save(output, format="PNG", optimize=False, compress_level=9)
    return output.getvalue()


def write_outputs(images: dict[str, Image.Image]) -> None:
    ICON_DIR.mkdir(parents=True, exist_ok=True)
    for name, image in images.items():
        (ICON_DIR / f"{name}.png").write_bytes(encode_png(image))


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate or check the igMesh function icons.")
    parser.add_argument("--check", action="store_true", help="Check the PNG files without writing them.")
    args = parser.parse_args()

    images, errors = render_all()
    if errors:
        print("Icon source check failed:")
        for error in errors:
            print(f"- {error}")
        return 1
    if args.check:
        output_errors = check_outputs(images)
        if output_errors:
            print("Icon output check failed:")
            for error in output_errors:
                print(f"- {error}")
            return 1
        print(f"Checked {len(images)} function icons. Pixels match the SVG source.")
        return 0

    write_outputs(images)
    print(f"Generated {len(images)} function icons in {ICON_DIR.relative_to(ROOT)}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())