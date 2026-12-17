#!/usr/bin/env python3
"""Keep one igMesh version in the plug-in, the citation file and the README.

  python scripts/version.py check [--tag v0.6.5]
  python scripts/version.py set 0.6.5 [--date 2027-01-15]

"check" compares every version entry and stops with exit code 1 if one differs.
With --tag, the version must also match the release tag. "set" writes a new
version to every entry and sets the release date (today by default).
"""

import argparse
import datetime
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
VERSION = r"\d+\.\d+\.\d+"

# (file, pattern with one capture group for the value, what the value is)
ENTRIES = [
    ("igm/igm.csproj", rf"<Version>({VERSION})</Version>", "version"),
    ("igm/00_igmInfo.cs", rf'Version => "({VERSION})";', "version"),
    ("CITATION.cff", rf"(?m)^version: ({VERSION})$", "version"),
    ("CITATION.cff", r'(?m)^date-released: "(\d{4}-\d{2}-\d{2})"$', "date"),
    (".github/README.md", rf"version = \{{({VERSION})\}}", "version"),
    (".github/README.md", r"year = \{(\d{4})\}", "year"),
]


def read_text(path):
    # newline="" keeps CRLF line endings unchanged when the file is written back.
    with open(path, encoding="utf-8", newline="") as file:
        return file.read()


def read_entries():
    values = []
    for rel, pattern, kind in ENTRIES:
        text = read_text(ROOT / rel)
        matches = re.findall(pattern, text)
        if len(matches) != 1:
            sys.exit(f"{rel}: expected one {kind} entry, found {len(matches)}")
        values.append((rel, kind, matches[0]))
    return values


def check(tag):
    values = read_entries()
    versions = {value for _, kind, value in values if kind == "version"}
    date = next(value for _, kind, value in values if kind == "date")
    year = next(value for _, kind, value in values if kind == "year")
    errors = []
    if len(versions) != 1:
        errors.append("the version entries differ")
    if tag is not None and versions != {tag.removeprefix("v")}:
        errors.append(f"the version entries do not match the tag {tag}")
    if year != date[:4]:
        errors.append(f"the README year {year} does not match date-released {date}")
    for rel, kind, value in values:
        print(f"{rel:22} {kind:8} {value}")
    if errors:
        for error in errors:
            print(f"error: {error}", file=sys.stderr)
        print("Run: python scripts/version.py set <version>", file=sys.stderr)
        sys.exit(1)
    print("All version entries match.")


def set_version(version, date):
    if not re.fullmatch(VERSION, version):
        sys.exit(f"not a version: {version}")
    datetime.date.fromisoformat(date)
    new_value = {"version": version, "date": date, "year": date[:4]}
    for rel, pattern, kind in ENTRIES:
        path = ROOT / rel
        text = read_text(path)
        match = re.search(pattern, text)
        if match is None:
            sys.exit(f"{rel}: no {kind} entry found")
        start, end = match.span(1)
        text = text[:start] + new_value[kind] + text[end:]
        with open(path, "w", encoding="utf-8", newline="") as file:
            file.write(text)
    check(None)


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = parser.add_subparsers(dest="command", required=True)
    check_parser = sub.add_parser("check", help="compare all version entries")
    check_parser.add_argument("--tag", help="release tag, for example v0.6.5")
    set_parser = sub.add_parser("set", help="write a new version to all entries")
    set_parser.add_argument("version", help="new version, for example 0.6.5")
    set_parser.add_argument("--date", default=datetime.date.today().isoformat(),
                            help="release date as YYYY-MM-DD (default: today)")
    args = parser.parse_args()
    if args.command == "check":
        check(args.tag)
    else:
        set_version(args.version, args.date)


if __name__ == "__main__":
    main()
