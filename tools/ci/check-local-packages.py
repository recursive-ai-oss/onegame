#!/usr/bin/env python3
"""The package smokes' guard: the engine packages a run restored are the ones it packed.

  check-local-packages.py <packages folder> <feed folder> <smoke version> [<tool folder>]

Every RecursiveAI.OneGame.* package in NuGet's packages folder must be at the smoke version and its .nupkg.metadata must name the
local feed as its source (a copy from nuget.org, or any other version, means the smoke tested something else). The installed
onegame tool, when a tool folder is given, must be at the smoke version too. Prints one summary line; exits 1 on any finding.
"""
import glob, json, os, sys

packages, feed, version = sys.argv[1:4]
tools = sys.argv[4] if len(sys.argv) > 4 else None


def norm(p):
    return os.path.normcase(os.path.normpath(p.replace("\\", "/"))).replace("\\", "/").rstrip("/")


bad, ok = [], 0
for pkg in sorted(glob.glob(os.path.join(packages, "recursiveai.onegame.*"))):
    for ver in sorted(os.listdir(pkg)):
        name = os.path.basename(pkg) + " " + ver
        if ver != version:
            bad.append(f"{name}: not the smoke version {version}")
            continue
        try:
            with open(os.path.join(pkg, ver, ".nupkg.metadata"), encoding="utf-8-sig") as f:
                source = json.load(f).get("source", "")
        except (OSError, ValueError) as e:
            bad.append(f"{name}: no readable .nupkg.metadata ({e})")
            continue
        if norm(source) != norm(feed):
            bad.append(f"{name}: restored from {source}, not the local feed")
        else:
            ok += 1
if ok == 0:
    bad.append(f"no RecursiveAI.OneGame.* package in {packages}: the guard checked nothing")
if tools:
    for ver in glob.glob(os.path.join(tools, ".store", "recursiveai.onegame.cli", "*")):
        if os.path.basename(ver) != version:
            bad.append(f"installed tool is {os.path.basename(ver)}, not {version}")
if bad:
    print("local-package guard FAILED:\n  " + "\n  ".join(bad))
    sys.exit(1)
print(f"local-package guard: ok ({ok} RecursiveAI.OneGame.* packages, all {version}, all from the local feed)")
