#!/usr/bin/env python3
"""Compare all measured oriented triangle pairs, ignoring parallel enumeration order."""
from pathlib import Path
import argparse
import filecmp
import numpy as np


def ordered(path):
    if path.stat().st_size % 72:
        raise ValueError(f"Truncated triangle data in {path}")
    faces = np.fromfile(path, dtype="<f8").reshape(-1, 3, 3)
    if not len(faces) or not np.isfinite(faces).all():
        raise ValueError(f"Empty or invalid geometry in {path}")
    # Only the sort keys use rounded coordinates. Rotate each face to put its
    # smallest vertex first, without reversing winding or discarding duplicates.
    keys = np.round(faces, 7)
    starts = np.lexsort(keys.transpose(2, 0, 1)[::-1], axis=1)[:, 0]
    ids = (starts[:, None] + np.arange(3)) % 3
    faces = faces[np.arange(len(faces))[:, None], ids]
    order = np.lexsort(np.round(faces, 7).reshape(-1, 9).T[::-1])
    return faces[order]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    suite = parser.add_mutually_exclusive_group()
    suite.add_argument("--stl", action="store_const", dest="fixture", const="local_stl",
                       help="compare the local STL outputs")
    suite.add_argument("--medium", action="store_const", dest="fixture", const="medium",
                       help="compare only the synthetic slab")
    suite.add_argument("--near-node", action="store_const", dest="fixture", const="near_node",
                       help="compare only the stretched synthetic slab")
    suite.add_argument("--box", action="store_const", dest="fixture", const="box",
                       help="thin box with a stable near-node extraction")
    suite.add_argument("--tilted", action="store_const", dest="fixture", const="tilted",
                       help="compare the slab with a position-dependent tilt")
    suite.add_argument("--fallback", action="store_const", dest="fixture", const="fallback",
                       help="compare only the controlled extraction field")
    parser.add_argument("--exact", action="store_true",
                        help="also require byte-identical oriented XYZ triples in original output order")
    parser.add_argument("--repeats", type=int, help="require this many rounds for each fixture")
    args = parser.parse_args()
    dirs = (args.baseline, args.candidate)
    names = (args.fixture,) if args.fixture else ("reference", "dense4", "large8")
    files = [{p.name for p in d.glob("*.xyz64")} for d in dirs]
    # Legacy runs saved only the first surface per fixture, without a suffix.
    legacy = files[0] == {f"{name}.xyz64" for name in names}
    rounds = args.repeats if args.repeats is not None else len(files[0]) // len(names)
    suffixes = [""] if legacy and rounds == 1 else [f"-{i+1:04}" for i in range(rounds)]
    expected = {f"{name}{suffix}.xyz64" for name in names for suffix in suffixes}
    if rounds < 1 or files[0] != files[1] or files[0] != expected:
        raise ValueError("Missing, unmatched or unexpected fixtures or round numbers")
    for name in names:
        differences, counts = [], set()
        for suffix in suffixes:
            filename = f"{name}{suffix}.xyz64"
            if args.exact and not filecmp.cmp(dirs[0]/filename, dirs[1]/filename, shallow=False):
                raise ValueError(f"{filename} is not byte-identical in original triangle order")
            a, b = [ordered(d / filename) for d in dirs]
            if a.shape != b.shape:
                raise ValueError(f"{filename} face count changed")
            counts.add(len(a))
            delta = np.linalg.norm(a - b, axis=2).max()
            if delta > 1e-8:
                raise ValueError(f"{filename} mismatched corners or ambiguous sort order ({delta:.6g} mm)")
            differences.append(delta)
        if len(counts) != 1:
            raise ValueError(f"{name} face count changed between rounds")
        if args.exact:
            print(f"{name}  {rounds} byte-identical pairs")
        print(f"{name}  {counts.pop():,} oriented triangles  {rounds} pairs  "
              f"maximum corner difference across runs {min(differences):.6g} to {max(differences):.6g} mm")


if __name__ == "__main__":
    main()
