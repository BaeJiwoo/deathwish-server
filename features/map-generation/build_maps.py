"""Build one DeathWish map resource per Blender scene in maps/input."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
EXPORTER = ROOT / "tools/physics_lab/export_map.py"


def build(source, output_dir, blender):
    destination = output_dir / (source.stem + ".json")
    with tempfile.TemporaryDirectory(dir=output_dir) as staging:
        staged = Path(staging) / "map.json"
        subprocess.run([
            blender, "--background", "--factory-startup", "--disable-autoexec",
            str(source), "--python-exit-code", "1", "--python", str(EXPORTER),
            "--", "--output", str(staged),
        ], check=True)
        os.replace(staged, destination)
    print(f"{source.name} -> {destination}", flush=True)


def main():
    default_blender = shutil.which("blender") or str(
        Path(os.environ.get("ProgramFiles", "C:/Program Files"))
        / "Blender Foundation/Blender 4.2/blender.exe"
    )
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--blender", default=default_blender)
    args = parser.parse_args()
    inbox = ROOT / "maps/input"
    output = ROOT / "maps/generated"
    inbox.mkdir(exist_ok=True)
    sources = sorted(p for p in inbox.iterdir() if p.is_file() and p.suffix.lower() == ".blend")
    if not sources:
        print(f"Place .blend files in {inbox} and run again.")
        return 0
    output.mkdir(exist_ok=True)
    failures = []
    for source in sources:
        try:
            build(source, output, args.blender)
        except (OSError, subprocess.CalledProcessError) as error:
            failures.append(source.name)
            print(f"{source.name}: {error}", file=sys.stderr)
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
