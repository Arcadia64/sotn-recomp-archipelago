# Running a test

All of this runs on this PC, in a normal (not elevated) PowerShell window, as your own Windows account,
starting in the project folder. Each step gets its own PowerShell window because the server and the game both
keep running. First-time setup of `ref\` is at the end of this file.

## 1. Start the Archipelago server

```powershell
cd ref\archipelago
```
```powershell
.\.venv\Scripts\python.exe MultiServer.py (Get-ChildItem output\AP_*.zip | Sort-Object LastWriteTime | Select-Object -Last 1).FullName --host 127.0.0.1 --port 38281
```

Leave that window open. It only listens on this PC (127.0.0.1), no password. Useful commands typed into that window:
- `/send Alucard Soul of Bat` - give the Alucard slot an item (tests receiving)
- `/players` - who is connected
- `/exit` - stop the server

## 2. Start the game

```powershell
cd ref\SymphonyRecomp
```
```powershell
dotnet run --no-build
```

## 3. Connect

In the game's menu bar (F1 shows it): **Archipelago** -> Server `localhost:38281`, Slot name `Alucard`, Password empty -> **Connect**.
Connect before starting a new game so the seed's options (like skipping the prologue) apply.

## Making a new seed

Player files are in `ref\archipelago\Players\` (`alucard.yaml` is the one you play, `maria.yaml` is a second slot nobody plays),
both for `game: Symphony of the Night (Recomp)`, this project's world.
Build this project's AP world into Archipelago first (from the project folder). The build runs Archipelago's own
"Build APWorlds" in `ref\archipelago`, which writes the manifest's `version` and `compatible_version`:

```powershell
py -3.12 tools\build_apworld.py; Copy-Item dist\sotn_recomp.apworld ref\archipelago\custom_worlds\ -Force
```

Then, in the `ref\archipelago` window:

```powershell
.\.venv\Scripts\python.exe Generate.py --skip_prog_balancing
```

The new seed lands in `ref\archipelago\output\`. Stop the server (`/exit`) and start it again (step 1); it picks the newest seed.

## After changing mod code

Copy the mod into the game's mods folder, laid out like the recomp's bundled mods (`mod.json` and
`mod-icon.png` at the top, the code in `source\`). From the project folder, in Git Bash:

```bash
tools/deploy-mod.sh
```

Then in the game: **Mods** -> the **Archipelago** entry's menu -> **Reload**, or restart the game.
For another copy of the recomp (a release download, say), pass its folder: `tools/deploy-mod.sh <folder>`.

## After changing the world's logic or option tweaks

The mod carries a copy of the world's rules (`Rules.py`, `Regions.py`) and of its option tweaks (`FIXED_PATCHES` in
`Rom.py`). After changing either, write them into the mod again (with the Archipelago venv, from the project folder):

```powershell
ref\archipelago\.venv\Scripts\python.exe tools\gen_logic_data.py       # mod\LogicData.g.cs
ref\archipelago\.venv\Scripts\python.exe tools\gen_option_patches.py   # mod\OptionPatches.g.cs
```

`verify_logic.py` and `verify_payload.py` below fail if either file is out of date.

The mod also has the rules of the versions already released, so their seeds keep their map logic. They are saved in
`tools/logic-versions`, and `gen_logic_data.py` writes what differs from the current rules into the mod. When releasing
a version, save its rules: `gen_logic_data.py --keep <version>` (it writes nothing if an earlier version had the same).

## Checks that don't need the game

From the project folder, with the Archipelago venv (they need the game built for the compile check). `verify_placement`
and `verify_payload` need a seed generated with the environment variable `SOTN_RECOMP_DEBUG_TOKENS=1`
(`tools/make_test_seeds.sh` makes some).

```powershell
dotnet build tools\modcheck                                                      # mod compiles against the game
ref\archipelago\.venv\Scripts\python.exe tools\verify_placement.py <seed zip> 1  # placement vs the AP patch
ref\archipelago\.venv\Scripts\python.exe tools\verify_payload.py <seed zip>      # what the mod builds from a seed vs the world's whole patch
ref\archipelago\.venv\Scripts\python.exe tools\verify_logic.py                   # the mod's map logic vs Archipelago's own
ref\archipelago\.venv\Scripts\python.exe tools\fuzz_options.py                   # every value of every option generates and passes verify_payload
ref\archipelago\.venv\Scripts\python.exe tools\verify_balancing.py [seed]        # game data built after progression balancing
ref\archipelago\.venv\Scripts\python.exe tools\verify_goal.py                    # what each goal puts in the seed, and what it takes
ref\archipelago\.venv\Scripts\python.exe tools\verify_traps.py                   # traps in the pool, and own traps on every kind of spot
ref\archipelago\.venv\Scripts\python.exe tools\verify_play.py                    # the mod's code in play: lost items, offline checks, names
py -3.12 tools\check_hooks.py [--game <folder>]                                   # every hook names a real function
```

The world's unit tests are in `apworld/sotn_recomp/test`, in Archipelago's format. They run from source: copy
`apworld/sotn_recomp` to `worlds/sotn_recomp` in an Archipelago checkout, then from that checkout:

```powershell
python -m unittest discover -s worlds/sotn_recomp/test -t .
python -m unittest discover -s test/general -t .            # Archipelago's own, for every world installed
```

The compile and hook checks also run on GitHub against the recomp's latest release, once a day and on pushes that touch
the mod (`.github/workflows/recomp-check.yml`). To run them against a download yourself:
`dotnet build tools\modcheck -p:GameBin=<folder>` and `py -3.12 tools\check_hooks.py --game <folder>`.

## Setting up a PC

`ref/` is not in git. To build and test:

1. `git clone --depth 1 --branch <latest release tag> https://github.com/BlackLabelHQ/SymphonyRecomp.git ref/SymphonyRecomp`,
   then `git -C ref/SymphonyRecomp submodule update --init --recursive --depth 1`.
2. US bin/cue in `ref/SymphonyRecomp/disc` (exact names in its README). If a private NuGet feed is set up
   globally, add `ref/SymphonyRecomp/nuget.config` listing only nuget.org (copy `tools/modcheck/nuget.config`).
3. **Before building**, add `ref/SymphonyRecomp/Directory.Build.targets` with
   `<Project><ItemGroup><Compile Remove="mods/**" /></ItemGroup></Project>`. The game project compiles
   every `.cs` under its folder, so without this a deployed mod gets compiled into the game itself.
4. .NET 10 SDK. From `ref/SymphonyRecomp`: `dotnet build RecompOne/RecompOne.sln`, then
   `dotnet run --project RecompOne/RecompOne.Recompiler config/sotn.json`, then `dotnet build RecompOne.SoTN.csproj`
   (about 7 minutes).
5. `git clone --depth 1 --branch 0.6.7 https://github.com/ArchipelagoMW/Archipelago.git ref/archipelago`;
   Python 3.12 venv in `ref/archipelago/.venv`; `pip install -r requirements.txt "setuptools<81"`;
   `python -c "import ModuleUpdate; ModuleUpdate.update(yes=True)"`; `mkdir custom_worlds`.
6. For `tools/make_test_seeds.sh`, which also makes seeds with fdelduque's world: download `sotn.apworld` from
   https://github.com/fdelduque/Archipelago/releases/tag/b08161 into `ref/ap-world/apworld-b08161/`.
7. `tools/deploy-mod.sh` copies `mod/` into the game's `mods/archipelago` (enable it once in the game's Mods menu).
