#!/usr/bin/env python3
"""Regenerates (or verifies) RealDebuffsTentacle/ from a RealDebuffs source tree.

RealDebuffsTentacle/ is the RealDebuffs code the tentacle needs, copied byte for byte under a short header that stands in for
RealDebuffs.csproj's project-wide <Using> items (FPSBooster has none). Nothing below the header is edited, so a change made to
the tentacle in either project can be carried to the other by re-running this.

  python3 Tools/vendor_realdebuffs_tentacle.py --source <RealDebuffs>/Effects            # regenerate
  python3 Tools/vendor_realdebuffs_tentacle.py --source <RealDebuffs>/Effects --check    # verify only; exit 1 on any difference

The file set is the compile closure of StrokeParasite + DiseaseEffect: Framework/**, Disease/**, DebuffKind.cs,
ISceneEffect.cs and Bind/StrokeRope.cs (the tentacle's slime film borrows StrokeRope.FilmOffset).
"""
import argparse, os, sys

ROOTS = ("Framework", "Disease")
SINGLES = ("DebuffKind.cs", "ISceneEffect.cs", os.path.join("Bind", "StrokeRope.cs"))
OPEN = "// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/{path}. Everything below the closing marker is byte-identical to the source. ----\n"
USINGS = """// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
"""
CLOSE = "// ---- end vendored header ----\n"


def source_files(src):
    out = []
    for root in ROOTS:
        for dp, _, fs in os.walk(os.path.join(src, root)):
            out += [os.path.relpath(os.path.join(dp, f), src) for f in fs if f.endswith(".cs")]
    out += list(SINGLES)
    return sorted(out)


def render(src, rel):
    text = open(os.path.join(src, rel), "rb").read().decode("utf-8-sig")  # the originals carry no BOM; tolerate one
    return (OPEN.format(path=rel.replace(os.sep, "/")) + USINGS + CLOSE + text).encode("utf-8")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--source", required=True, help="RealDebuffs/Effects directory")
    ap.add_argument("--dest", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "RealDebuffsTentacle"))
    ap.add_argument("--check", action="store_true", help="verify only")
    a = ap.parse_args()

    wanted = {rel: render(a.source, rel) for rel in source_files(a.source)}
    existing = set()
    for dp, _, fs in os.walk(a.dest):
        existing |= {os.path.relpath(os.path.join(dp, f), a.dest) for f in fs if f.endswith(".cs")}

    problems = [f"missing   {r}" for r in sorted(set(wanted) - existing)]
    problems += [f"unexpected {r}" for r in sorted(existing - set(wanted))]
    for rel, data in wanted.items():
        p = os.path.join(a.dest, rel)
        if os.path.exists(p) and open(p, "rb").read() != data:
            problems.append(f"differs   {rel}")

    if a.check:
        print(f"{len(wanted)} files expected; " + ("identical to the source." if not problems else f"{len(problems)} problem(s):"))
        for p in problems: print("  " + p)
        return 1 if problems else 0

    for rel, data in wanted.items():
        p = os.path.join(a.dest, rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        open(p, "wb").write(data)
    for rel in sorted(existing - set(wanted)):
        print("  note: no longer in the closure, left in place: " + rel)
    print(f"wrote {len(wanted)} files to {os.path.normpath(a.dest)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
