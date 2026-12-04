#!/usr/bin/env python3
"""Create a clean, reproducible SAgentTF source archive."""
from __future__ import annotations
import argparse
import os
from pathlib import Path
import zipfile

EXCLUDED_DIRS = {
    ".git", ".idea", ".vs", ".vscode-server", "dist", "out", "bin", "obj",
    "__pycache__", ".compiler", ".pytest_cache",
}
EXCLUDED_FILES = {
    "assets/tf.exe", "assets/tf.version",
    "tools/shoot/Shoot.exe", "tests/deep/Harness.exe",
    "tests/deep/ProviderDeep.exe", "tests/deep/UiCrashTest.exe",
    "tests/deep/report.txt",
}
EXCLUDED_SUFFIXES = {".exe", ".dll", ".pdb", ".ilk", ".obj", ".tmp", ".log", ".user", ".suo"}


def include(path: Path, root: Path, output: Path) -> bool:
    rel = path.relative_to(root)
    if any(part in EXCLUDED_DIRS for part in rel.parts):
        return False
    if rel.as_posix() in EXCLUDED_FILES or path.suffix.lower() in EXCLUDED_SUFFIXES:
        return False
    if path.resolve() == output or path.is_symlink() or not path.is_file():
        return False
    return True


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, help="output ZIP (default: dist/SAgentTF-source.zip)")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    output = (args.output or root / "dist" / "SAgentTF-source.zip").resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    files = []
    for current, dirs, names in os.walk(root, topdown=True):
        dirs[:] = sorted(d for d in dirs if d not in EXCLUDED_DIRS)
        base = Path(current)
        for name in names:
            path = base / name
            if include(path, root, output):
                files.append(path)
    files.sort(key=lambda p: p.relative_to(root).as_posix().lower())
    if not files:
        raise SystemExit("No source files found; refusing to create empty archive.")
    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in files:
            archive.write(path, "SAgentTF/" + path.relative_to(root).as_posix())
    with zipfile.ZipFile(output, "r") as archive:
        bad = archive.testzip()
        if bad:
            raise SystemExit("ZIP CRC failed: " + bad)
        names = archive.namelist()
        if any(name.endswith("/assets/tf.exe") for name in names):
            raise SystemExit("Generated tf.exe must not be shipped in the source archive.")
        if not any(name.startswith("SAgentTF/vendor/tf/src/") for name in names):
            raise SystemExit("The embedded tf source tree is missing from the archive.")
    print("Archive: " + str(output))
    print("Files: " + str(len(files)))
    print("Size: " + format(output.stat().st_size, ",") + " bytes")
    print("Included: full vendor/tf source, prompts, assets, C# source and docs")
    print("Excluded: generated tf.exe, build outputs, IDE files and test binaries")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
