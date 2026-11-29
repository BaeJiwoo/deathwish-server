"""Export a registered map from the asset repository, verify it, and replace maps/<Name>/<Name>.json.

    python features/map-generation/publish_map.py Atrium [--source PATH] [--blender PATH]

The server embeds maps/<Name>/<Name>.json and integrations/Unity/Install.ps1 copies the same file to
Unity, so both sides always read one reviewed resource. The file is replaced only after Blender export
and verify_arena.py both succeed. PhysicsLab keeps its own Export-PhysicsLab.ps1 (caution lines and
verify_map.py). Requires Blender 4.2 and numpy.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
EXPORTER = ROOT / "tools/physics_lab/export_map.py"
VERIFIER = Path(__file__).resolve().parent / "verify_arena.py"
# Keep in step with src/DeathWish.Protocol/GameMaps.cs, the server .csproj and Install.ps1.
REGISTERED_MAPS = ("Atrium",)


def default_blender():
    return shutil.which("blender") or str(
        Path(os.environ.get("ProgramFiles", "C:/Program Files")) / "Blender Foundation/Blender 4.2/blender.exe")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("name", choices=REGISTERED_MAPS)
    parser.add_argument("--source", type=Path, help="defaults to ../deathwish-asset/Map/<name>.blend")
    parser.add_argument("--blender", default=default_blender())
    args = parser.parse_args()

    source = (args.source or ROOT.parent / "deathwish-asset" / "Map" / f"{args.name}.blend").resolve()
    destination = ROOT / "maps" / args.name / f"{args.name}.json"
    if not source.is_file():
        parser.error(f"missing source {source}")
    destination.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(dir=destination.parent) as staging:
        staged = Path(staging) / destination.name
        subprocess.run([
            args.blender, "--background", "--factory-startup", "--disable-autoexec", str(source),
            "--python-exit-code", "1", "--python", str(EXPORTER), "--", "--output", str(staged),
        ], check=True)
        subprocess.run([sys.executable, str(VERIFIER), str(staged)], check=True)
        unchanged = destination.is_file() and destination.read_bytes() == staged.read_bytes()
        os.replace(staged, destination)
    print(f"{source.name} -> {destination}" + (" (unchanged)" if unchanged else ""), flush=True)
    print("Rebuild the server and rerun integrations/Unity/Install.ps1 so both sides load the new file.")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except subprocess.CalledProcessError as error:
        print(f"Publishing stopped; {Path(error.cmd[0]).name} exited with {error.returncode}. The resource was not changed.",
              file=sys.stderr)
        sys.exit(1)
