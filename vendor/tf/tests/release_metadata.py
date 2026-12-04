"""Check that the CMake project version and user-facing release docs agree."""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path


def main() -> int:
    if len(sys.argv) != 3:
        print("usage: release_metadata.py <project-root> <expected-version>", file=sys.stderr)
        return 2

    root = Path(sys.argv[1]).resolve()
    expected = sys.argv[2]
    cmake = (root / "CMakeLists.txt").read_text(encoding="utf-8")
    match = re.search(r"project\(tf\s+VERSION\s+([0-9]+\.[0-9]+\.[0-9]+)", cmake)
    if not match or match.group(1) != expected:
        print(f"CMake project version mismatch: expected {expected}, got {match.group(1) if match else 'missing'}")
        return 1

    checks = {
        "README.md": rf"当前版本\s+\*\*{re.escape(expected)}（M3.1）\*\*",
        "使用手册.md": rf"适用版本：tf {re.escape(expected)}",
        "src/version.h.in": r"TF_VERSION_STRING",
    }
    failed = False
    for filename, pattern in checks.items():
        path = root / filename
        if not path.exists() or re.search(pattern, path.read_text(encoding="utf-8")) is None:
            print(f"release metadata check failed: {filename}")
            failed = True

    presets = root / "CMakePresets.json"
    try:
        data = json.loads(presets.read_text(encoding="utf-8"))
        names = {p["name"] for p in data.get("configurePresets", [])}
        required_configure = {
            "windows-ninja-release", "windows-ninja-debug",
            "windows-ninja-mingw-release", "linux-mingw-release",
        }
        if not required_configure.issubset(names):
            raise ValueError("required cross-IDE / cross-build presets are missing")
        test_names = {p["name"] for p in data.get("testPresets", [])}
        if not {"windows-ninja-quick", "windows-ninja-full", "windows-ninja-mingw-quick", "linux-mingw-metadata"}.issubset(test_names):
            raise ValueError("required CTest presets are missing")
    except (OSError, ValueError, KeyError, json.JSONDecodeError) as exc:
        print(f"preset validation failed: {exc}")
        failed = True

    required_ide_files = [
        ".vscode/extensions.json",
        ".vscode/settings.json",
        ".vscode/tasks.json",
        ".vscode/launch.json",
        "docs/IDE_GUIDE.zh-CN.md",
        "cmake/toolchains/mingw-w64-x86_64.cmake",
        "M3.1-IDE迭代记录.md",
    ]
    for relative in required_ide_files:
        if not (root / relative).is_file():
            print(f"IDE integration file missing: {relative}")
            failed = True

    if failed:
        return 1
    print(f"release metadata OK: tf {expected}, docs, IDE files and presets are synchronized")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
