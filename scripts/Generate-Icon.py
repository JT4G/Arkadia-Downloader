#!/usr/bin/env python3
"""Import the approved Arkadia crest from the official brand-kit ZIP.

The checked-in PNG/ICO are the original brand-kit files. Never redraw or
regenerate them from a different logo. Requires only Python's standard library.
"""
import argparse
import hashlib
from pathlib import Path
from zipfile import ZipFile

ASSETS = Path(__file__).resolve().parents[1] / "assets"
APPROVED = {
    "arkadia-256.png": ("Arkadia.png", "eda69a026c716aae3f5c9f48c3aeee655f883769af916249ec7a32e6faa73fa0"),
    "arkadia.ico": ("Arkadia.ico", "847936bb9df2237c28ceede65c3b6d8d1747bfed366910d3761aaa0a87f0698e"),
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("brand_kit", type=Path)
    args = parser.parse_args()
    with ZipFile(args.brand_kit) as archive:
        wanted = {}
        for name, (target, expected) in APPROVED.items():
            matches = [entry for entry in archive.namelist() if Path(entry).name == name]
            if len(matches) != 1:
                raise ValueError(f"Expected exactly one brand-kit file: {name}")
            data = archive.read(matches[0])
            if hashlib.sha256(data).hexdigest() != expected:
                raise ValueError(f"Not the approved official artifact: {name}")
            wanted[target] = data
    ASSETS.mkdir(exist_ok=True)
    for name, data in wanted.items():
        (ASSETS / name).write_bytes(data)
    print("Imported approved Arkadia crest: PNG and seven-frame Windows ICO.")


if __name__ == "__main__":
    main()
