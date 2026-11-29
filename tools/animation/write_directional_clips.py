"""Write native Unity clips from sample_directional_walks.mjs JSON.

Usage: python write_directional_clips.py samples.json
To sample run, sprint and crouch clips, pass "actions" as the final argument
to sample_directional_walks.mjs after the output JSON path.
Uses the checked-in forward clip for the verified Bob hierarchy and binding table.
FBXLoader interpolates FBX keys linearly; Unity's importer may use cubic FBX curves.
"""
import json
from pathlib import Path
import re
import sys
import uuid

RESOURCES = Path(__file__).resolve().parents[2] / "integrations/Unity/Resources"

def curve(values, path):
    axes = "xyzw"[:len(values[0])]
    def vector(v):
        return "{" + ", ".join(f"{a}: {x:.9g}" for a, x in zip(axes, v)) + "}"
    lines = ["  - curve:", "      serializedVersion: 2", "      m_Curve:"]
    for i, value in enumerate(values):
        before = [(a-b)*30 for a,b in zip(value, values[max(0,i-1)])]
        after = [(a-b)*30 for a,b in zip(values[min(len(values)-1,i+1)],value)]
        lines += ["      - serializedVersion: 3", f"        time: {i/30:.9g}",
                  "        value: " + vector(value), "        inSlope: " + vector(before),
                  "        outSlope: " + vector(after), "        tangentMode: 0", "        weightedMode: 0",
                  "        inWeight: " + vector([0]*len(value)), "        outWeight: " + vector([0]*len(value))]
    lines += ["      m_PreInfinity: 2", "      m_PostInfinity: 2", "      m_RotationOrder: 4", "    path: " + path]
    return "\n".join(lines) + "\n"

def main():
    samples = json.loads(Path(sys.argv[1]).read_text())
    template = (RESOURCES / "ShooterWalk.anim").read_text()
    rotation_section = template.split("  m_RotationCurves:\n")[1].split("  m_CompressedRotationCurves:")[0]
    paths = re.findall(r"    path: (.+)", rotation_section)
    assert len(paths) == 9
    for sample in samples:
        name = sample.get("resource")
        if name is None:
            direction = sample["direction"]
            name = "ShooterWalk" + ("" if direction == "forward" else direction.title().replace(" ", ""))
        if name == "ShooterWalk":
            continue  # Preserve the existing Unity-baked forward asset and its GUID.
        rotations = []
        for bone, path in enumerate(paths):
            values = [f["rotations"][bone][:] for f in sample["frames"]]
            for i in range(1,len(values)):
                if sum(a*b for a,b in zip(values[i-1],values[i])) < 0:
                    values[i] = [-x for x in values[i]]
            rotations.append(curve(values,path))
        result = re.sub(r"  m_RotationCurves:.*?(?=  m_CompressedRotationCurves:)",
                        "  m_RotationCurves:\n" + "".join(rotations), template, flags=re.S)
        result = re.sub(r"  m_PositionCurves:.*?(?=  m_ScaleCurves:)",
                        "  m_PositionCurves:\n" + curve([f["position"] for f in sample["frames"]],paths[0]), result, flags=re.S)
        result = re.sub(r"  m_EditorCurves:.*?(?=  m_HasGenericRootTransform:)",
                        "  m_EditorCurves: []\n  m_EulerEditorCurves: []\n",result,flags=re.S)
        result = result.replace("  m_Name: ShooterWalk\n", "  m_Name: " + name + "\n")
        target = RESOURCES / (name + ".anim")
        target.write_text(result)
        meta = Path(str(target) + ".meta")
        if not meta.exists():
            meta.write_text("fileFormatVersion: 2\nguid: " + uuid.uuid4().hex + "\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 7400000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n")
        print(f"Wrote {target.name}: {len(sample['frames'])} phases")

if __name__ == "__main__":
    main()
