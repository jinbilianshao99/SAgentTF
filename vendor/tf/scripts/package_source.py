"""Create a clean, deterministic source ZIP for tf releases."""
from __future__ import annotations

import argparse
import os
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FIXED_FILES = {
    ".clang-tidy",
    ".gitattributes",
    ".gitignore",
    "CMakeLists.txt",
    "CMakePresets.json",
    "LICENSE",
    "M1优化记录.md",
    "M2迭代记录.md",
    "M3迭代记录.md",
    "M3.1-IDE迭代记录.md",
    "README.md",
    "build.bat",
    "package.bat",
    "使用手册.md",
}
SOURCE_DIRS = {".github", ".vscode", "cmake", "docs", "scripts", "src", "tests"}
EXCLUDED_DIRS = {
    ".git", ".idea", ".vs", "__pycache__", "build", "out",
    "_t", "_m1", "_m2", "_deep", "_docs", "_bench", "_smoke",
    "cmake-build-debug", "cmake-build-release",
}
EXCLUDED_SUFFIXES = {".exe", ".dll", ".pdb", ".obj", ".lib", ".ilk", ".exp", ".pyc", ".tmp", ".log"}


def iter_files() -> list[Path]:
    files: list[Path] = []
    for name in FIXED_FILES:
        path = ROOT / name
        if path.is_file():
            files.append(path)
    for dirname in SOURCE_DIRS:
        base = ROOT / dirname
        if not base.is_dir():
            continue
        for current, dirs, filenames in os.walk(base):
            dirs[:] = sorted(d for d in dirs if d not in EXCLUDED_DIRS)
            for filename in sorted(filenames):
                path = Path(current) / filename
                if path.suffix.lower() in EXCLUDED_SUFFIXES:
                    continue
                if filename.endswith("~") or filename.startswith(".#"):
                    continue
                files.append(path)
    return sorted(set(files), key=lambda p: (p.relative_to(ROOT).as_posix().casefold(), p.relative_to(ROOT).as_posix()))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, default=ROOT / "out" / "packages" / f"tf-{project_version()}-source.zip")
    args = parser.parse_args()
    output = args.output if args.output.is_absolute() else ROOT / args.output
    output.parent.mkdir(parents=True, exist_ok=True)

    version = project_version()
    archive_root = f"tf-{version}/"
    files = iter_files()
    if not files:
        parser.error("no project files found")

    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in files:
            rel = path.relative_to(ROOT).as_posix()
            info = zipfile.ZipInfo(archive_root + rel, date_time=(2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = (0o100644 & 0xFFFF) << 16
            archive.writestr(info, path.read_bytes())

    print(f"source package: {output} ({len(files)} files, {output.stat().st_size:,} bytes)")
    return 0


def project_version() -> str:
    text = (ROOT / "CMakeLists.txt").read_text(encoding="utf-8")
    import re
    match = re.search(r"project\(tf\s+VERSION\s+([0-9]+\.[0-9]+\.[0-9]+)", text)
    if not match:
        raise RuntimeError("project version not found in CMakeLists.txt")
    return match.group(1)


if __name__ == "__main__":
    raise SystemExit(main())
