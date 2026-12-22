"""Run the mod's own code without the game (tools/play-check).

  - on the recomp's memory: seeds with an item of any kind at any location are played, saved half way and loaded
    again after a death. Every own item must be there once, and none twice.
  - against a local Archipelago server, with a generated seed: the names of the room's games are asked for once and
    then read from this PC, and what was checked offline is sent on the next connection.

Usage: ref/archipelago/.venv/Scripts/python.exe tools/verify_play.py
"""
import os
import socket
import subprocess
import sys
import tempfile
import time

import sotn_world

TOOL = os.path.join(sotn_world.ROOT, "tools", "play-check")


def play_check(folder, *args):
    program = os.path.join(TOOL, "bin", "Release", "net10.0", "play-check.dll")
    run = subprocess.run(["dotnet", program, *args], cwd=folder, capture_output=True, text=True, encoding="utf-8", timeout=120)
    lines = [line for line in run.stdout.splitlines() if not line.startswith(("[Archipelago]", "[Dispatcher]"))]
    print("\n".join(lines) or run.stderr[-2000:])
    return run.returncode == 0


def main():
    subprocess.run(["dotnet", "build", TOOL, "-c", "Release", "-v", "q", "--nologo"], check=True,
                   stdout=subprocess.DEVNULL)
    with tempfile.TemporaryDirectory(prefix="sotn_play_", ignore_cleanup_errors=True) as work:
        print("on the game's memory:")
        ok = play_check(work)

        sotn_world.install()
        players, output = os.path.join(work, "players"), os.path.join(work, "output")
        os.makedirs(players)
        os.makedirs(output)
        for name, game in (("Alucard", sotn_world.GAME), ("Maria", "APQuest")):
            with open(os.path.join(players, f"{name}.yaml"), "w") as f:
                f.write(f"name: {name}\ngame: {game}\n{game}: {{}}\n")
        subprocess.run([sys.executable, "Generate.py", "--player_files_path", players, "--outputpath", output,
                        "--seed", "1"], cwd=sotn_world.AP, check=True, stdin=subprocess.DEVNULL, capture_output=True)
        seed = next(os.path.join(output, name) for name in os.listdir(output) if name.endswith(".zip"))
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            port = s.getsockname()[1]
        with open(os.path.join(work, "server.txt"), "w") as log:
            server = subprocess.Popen([sys.executable, "MultiServer.py", seed, "--host", "127.0.0.1", "--port",
                                       str(port), "--disable_save"], cwd=sotn_world.AP, stdin=subprocess.PIPE,
                                      stdout=log, stderr=log)
            try:
                for _ in range(100):
                    with socket.socket() as s:
                        if s.connect_ex(("127.0.0.1", port)) == 0:
                            break
                    time.sleep(0.2)
                print("against a server:")
                ok &= play_check(work, "server", f"127.0.0.1:{port}", "Alucard")
            finally:
                server.kill()
                server.wait()
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
