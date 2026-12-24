#!/usr/bin/env python3
"""Compare welded .xyz64 surfaces, including variability across parallel runs.

Coordinates identify the vertices in these triangle streams. This assumes the
output has no distinct vertex IDs at exactly the same position. The limit is a
numerical comparison bound in mm and is independent of the repair tolerance.
"""
import argparse
from itertools import combinations, product
from math import dist, isfinite
from pathlib import Path
import numpy as np


def read(path):
    if not path.stat().st_size or path.stat().st_size % 72:
        raise ValueError(f"Empty or truncated triangle stream in {path}")
    xyz = np.fromfile(path, dtype="<f8").reshape(-1, 3)
    if not np.isfinite(xyz).all():
        raise ValueError(f"Nonfinite coordinate in {path}")
    # Deduplicate only exact XYZ triples. Never quantize the measured geometry.
    order = np.lexsort(xyz.T[::-1])
    xyz = xyz[order]
    first = np.r_[True, np.any(xyz[1:] != xyz[:-1], axis=1)]
    ids = np.empty(len(xyz), dtype=np.int64)
    ids[order] = np.cumsum(first) - 1
    return xyz[first], ids.reshape(-1, 3)


def oriented(faces):
    # Canonical cyclic rotation preserves winding. Sorting preserves duplicates.
    col = (faces.argmin(axis=1)[:, None] + np.arange(3)) % 3
    f = np.take_along_axis(faces, col, axis=1)
    if np.any((f[:, 0] == f[:, 1]) | (f[:, 1] == f[:, 2]) | (f[:, 2] == f[:, 0])):
        raise ValueError("Repeated triangle corner after exact-coordinate indexing")
    return f[np.lexsort(f.T[::-1])]


class Reference:
    def __init__(self, path, limit):
        self.points, faces = read(path)
        self.faces = oriented(faces)
        self.limit = limit
        self.bins, near = {}, []
        if limit:
            # A competing match in any two runs requires the two reference
            # vertices to be within 3*limit by the triangle inequality. Store
            # those pairs once, then test actual distances for every run pair.
            for i, cell in enumerate(self.cells(self.points)):
                for j in self.neighbours(cell):
                    d = dist(self.points[i], self.points[j])
                    if d <= limit:
                        raise ValueError(f"Ambiguous reference vertices {i}, {j} in {path}")
                    if d <= 3 * limit:
                        near.append((i, j))
                self.bins.setdefault(tuple(cell), []).append(i)
        self.near = np.asarray(near, dtype=np.int64).reshape(-1, 2)

    def cells(self, points):
        # Allow slack for a cell boundary near a floating-point rounding tie.
        scaled = points / (4 * self.limit)
        if np.max(np.abs(scaled)) >= 2**48:
            raise ValueError("Coordinate range too large for the requested bin size")
        return np.floor(scaled).astype(np.int64).tolist()

    def neighbours(self, cell):
        x, y, z = cell
        for key in product((x-1, x, x+1), (y-1, y, y+1), (z-1, z, z+1)):
            yield from self.bins.get(key, ())

    def align(self, path):
        xyz, faces = read(path)
        if xyz.shape != self.points.shape or faces.shape != self.faces.shape:
            raise ValueError(f"Vertex or triangle count changed in {path}")
        if not np.array_equal(self.points, xyz):
            if not self.limit:
                raise ValueError(f"Coordinates changed in {path}")
            # Lexicographic lookup finds all exact matches even if moved
            # representatives change sort order. Search locally for the rest.
            key = np.dtype("f8,f8,f8")
            ids = np.searchsorted(self.points.view(key).ravel(), xyz.view(key).ravel())
            ids = np.minimum(ids, len(xyz) - 1)
            missing = np.flatnonzero(np.any(xyz != self.points[ids], axis=1))
            for i, cell in zip(missing, self.cells(xyz[missing])):
                choices = [j for j in self.neighbours(cell)
                           if dist(xyz[i], self.points[j]) <= self.limit]
                if len(choices) != 1:
                    raise ValueError(f"{path} vertex {i} has {len(choices)} reference matches")
                ids[i] = choices[0]
            if np.any(np.bincount(ids) != 1):
                raise ValueError(f"Vertex map is not one-to-one for {path}")
            faces = ids[faces]
            ordered = np.empty_like(xyz)
            ordered[ids] = xyz
            xyz = ordered
        if not np.array_equal(self.faces, oriented(faces)):
            raise ValueError(f"Connectivity, winding or face multiplicity changed in {path}")
        return xyz

    def compare(self, a, b, label, exact=False):
        if len(self.near):
            i, j = self.near.T
            for source, target in ((a, b), (b, a)):
                if np.any(np.hypot.reduce(source[i] - target[j], axis=1) <= self.limit):
                    raise ValueError(f"Ambiguous vertex map for {label}")
        changed = np.any(a != b, axis=1)
        count = int(np.count_nonzero(changed))
        maximum = np.hypot.reduce(a[changed] - b[changed], axis=1).max(initial=0.0)
        if maximum > self.limit or (exact and count):
            raise ValueError(f"{label} differs at {count} vertices by up to {maximum:.12g} mm")
        return count, maximum


def files(folder, fixture, repeats=None):
    found = sorted(folder.glob(f"{fixture}-*.xyz64"))
    expected = [folder / f"{fixture}-{i+1:04}.xyz64" for i in range(repeats or len(found))]
    if not found or found != expected:
        raise ValueError(f"Expected consecutive {fixture} rounds beginning at 0001 in {folder}")
    return found


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--serial", type=Path, help="also require exact candidate agreement with serial g3")
    parser.add_argument("--fixture", default="fallback")
    parser.add_argument("--repeats", type=int)
    parser.add_argument("--limit-mm", type=float, default=1e-8, help="maximum Euclidean vertex shift")
    args = parser.parse_args()
    if not isfinite(args.limit_mm) or args.limit_mm < 0 or (args.repeats is not None and args.repeats < 1):
        parser.error("Use a finite nonnegative limit and a positive round count.")
    base = files(args.baseline, args.fixture, args.repeats)
    runs = {"baseline": base, "candidate": files(args.candidate, args.fixture, len(base))}
    if args.serial:
        runs["serial"] = files(args.serial, args.fixture)
    index = Reference(base[0], args.limit_mm)
    data = {base[0]: index.points}
    for paths in runs.values():
        for path in paths:
            if path not in data:
                data[path] = index.align(path)
    print(f"{args.fixture}  {len(index.points):,} vertices  {len(index.faces):,} oriented faces  "
          f"limit {args.limit_mm:g} mm")
    for left, right in [("baseline", "baseline"), ("candidate", "candidate"), *combinations(runs, 2)]:
        pairs = (combinations(runs[left], 2) if left == right else product(runs[left], runs[right]))
        results = [index.compare(data[a], data[b], f"{a} vs {b}", right == "serial" and left == "candidate")
                   for a, b in pairs]
        if results:
            counts, maxima = zip(*results)
            print(f"{left} vs {right}  {len(results)} pairs  changed vertices {min(counts)}–{max(counts)}  "
                  f"maximum shift {max(maxima):.12g} mm")


if __name__ == "__main__":
    main()
