#!/usr/bin/env python3
"""Check the per-package version.json files that ADR-0032 relies on.

Every package under src/ is versioned on its own by Nerdbank.GitVersioning, so:

1. Each src/<Project>/ needs its own version.json that sets a version, inherits
   the root file, and filters on its own folder plus the shared build inputs
   (Directory.Build.props, Directory.Packages.props and build/).
   A package without one would silently take the root version instead.
2. A package's major version must not trail the major of any package it
   references. A provider built against core 6.x but versioned 4.x would keep
   declaring a "core >= 4.x" floor that NuGet satisfies with 5.0, which breaks at
   runtime when core's 5.0 is binary-incompatible. Bump the dependent's major in
   the same pull request as the dependency's.

Exits 1 and prints every violation, so one run lists all of them.
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
REQUIRED_FILTERS = {".", ":/Directory.Build.props", ":/Directory.Packages.props", ":/build"}


def major(version: str) -> int:
    return int(re.match(r"\s*(\d+)", version).group(1))


def main() -> int:
    errors = []
    packages = {}  # project name -> (dir, version string)

    for proj in sorted(ROOT.glob("src/*/*.csproj")):
        vfile = proj.parent / "version.json"
        rel = vfile.relative_to(ROOT).as_posix()
        if not vfile.exists():
            errors.append(f"{rel}: missing. Every package under src/ needs its own version.json.")
            continue
        data = json.loads(vfile.read_text(encoding="utf-8-sig"))
        if not data.get("inherit"):
            errors.append(f"{rel}: set \"inherit\": true so the root publicReleaseRefSpec applies.")
        if "version" not in data:
            errors.append(f"{rel}: no \"version\".")
            continue
        missing = REQUIRED_FILTERS - set(data.get("pathFilters", []))
        if missing:
            errors.append(f"{rel}: pathFilters lacks {sorted(missing)}.")
        packages[proj.stem] = (proj, data["version"])

    for name, (proj, version) in packages.items():
        text = proj.read_text(encoding="utf-8-sig")
        for ref in re.findall(r'<ProjectReference\s+Include="([^"]+)"', text):
            dep = pathlib.PureWindowsPath(ref).stem
            if dep in packages:
                dep_version = packages[dep][1]
                if major(version) < major(dep_version):
                    errors.append(
                        f"{name} is {version} but references {dep} {dep_version}: "
                        f"raise {name}'s major to at least {major(dep_version)}."
                    )

    if errors:
        print("Package version check failed:")
        for e in errors:
            print(f"  - {e}")
        return 1

    print(f"Package version check passed for {len(packages)} packages.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
