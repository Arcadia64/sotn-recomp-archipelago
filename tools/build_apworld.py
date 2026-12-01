"""Package apworld/sotn_recomp into dist/sotn_recomp.apworld with Archipelago's own "Build APWorlds".

That tool writes the manifest's `version` and `compatible_version` itself (the source archipelago.json must
not have them) and only builds world folders inside an Archipelago source checkout, so the world is copied
into <Archipelago>/worlds for the build and removed again.

Usage: py -3.12 tools/build_apworld.py [output path] [--ap <Archipelago source folder>]
The Archipelago folder defaults to ref/archipelago; its .venv is used if it has one.
"""
import json
import os
import shutil
import subprocess
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PACKAGE = "sotn_recomp"  # the world's module name; the .apworld and its folder must match it
SRC = os.path.join(ROOT, "apworld", PACKAGE)

# The Launcher's "Build APWorlds" component, without the folder window it opens when it's done.
BUILD = """
import sys
import Launcher
Launcher.open_folder = lambda *args, **kwargs: None
from worlds.LauncherComponents import components
build = next(c for c in components if c.display_name == "Build APWorlds")
build.func(sys.argv[1])
"""


def main():
    args = sys.argv[1:]
    ap = os.path.join(ROOT, "ref", "archipelago")
    if "--ap" in args:
        i = args.index("--ap")
        ap = os.path.abspath(args[i + 1])
        del args[i:i + 2]
    out = os.path.abspath(args[0]) if args else os.path.join(ROOT, "dist", f"{PACKAGE}.apworld")
    if not os.path.isfile(os.path.join(ap, "Launcher.py")):
        sys.exit(f"no Archipelago source checkout at {ap} (see TESTING.md, or pass --ap <folder>)")
    venv = os.path.join(ap, ".venv", "Scripts" if os.name == "nt" else "bin", "python")
    python = next((p for p in (venv + ".exe", venv) if os.path.isfile(p)), sys.executable)
    game = json.load(open(os.path.join(SRC, "archipelago.json"), encoding="utf-8"))["game"]

    world = os.path.join(ap, "worlds", PACKAGE)
    built = os.path.join(ap, "build", "apworlds", f"{PACKAGE}.apworld")
    shutil.rmtree(world, ignore_errors=True)
    if os.path.exists(built):
        os.remove(built)
    try:
        shutil.copytree(SRC, world, ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
        shutil.copy(os.path.join(ROOT, "apworld", "LICENSE"), os.path.join(world, "LICENSE"))
        run = subprocess.run([python, "-c", BUILD, game], cwd=ap, capture_output=True, text=True,
                             stdin=subprocess.DEVNULL)
        if run.returncode != 0 or not os.path.isfile(built):
            sys.exit(f"Build APWorlds failed:\n{run.stdout}\n{run.stderr}")
    finally:
        shutil.rmtree(world, ignore_errors=True)

    os.makedirs(os.path.dirname(out), exist_ok=True)
    shutil.move(built, out)
    with zipfile.ZipFile(out) as z:
        manifest = json.loads(z.read(f"{PACKAGE}/archipelago.json"))
        count = len(z.namelist())
    print(f"wrote {count} files to {out}: {manifest['game']} {manifest.get('world_version')}, "
          f"container version {manifest.get('version')}")


if __name__ == "__main__":
    main()
