"""Load this repo's AP world inside the Archipelago checkout (ref/archipelago), for the tools that need it.

Run them with the Archipelago venv: ref/archipelago/.venv/Scripts/python.exe tools/<tool>.py
"""
import importlib
import os
import shutil
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
AP = os.path.join(ROOT, "ref", "archipelago")
GAME = "Symphony of the Night (Recomp)"


def install() -> None:
    """Build the world from apworld/sotn_recomp and put it in Archipelago's custom_worlds."""
    subprocess.run([sys.executable, os.path.join(ROOT, "tools", "build_apworld.py")], check=True,
                   stdout=subprocess.DEVNULL)
    os.makedirs(os.path.join(AP, "custom_worlds"), exist_ok=True)
    shutil.copy(os.path.join(ROOT, "dist", "sotn_recomp.apworld"), os.path.join(AP, "custom_worlds"))


def load(build: bool = True):
    """The world class, and a function that returns one of its modules by name ("Rom", "data.Zones", ...).
    Changes the working directory to the Archipelago checkout, as its code expects."""
    if build:
        install()
    os.chdir(AP)
    if AP not in sys.path:
        sys.path.insert(0, AP)
    from worlds.AutoWorld import AutoWorldRegister
    world_type = AutoWorldRegister.world_types[GAME]
    return world_type, lambda name: importlib.import_module(f"{world_type.__module__}.{name}")
