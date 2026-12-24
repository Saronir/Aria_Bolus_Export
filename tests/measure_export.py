#!/usr/bin/env python3
"""Independent checks for binary STL or ordered XYZ64 triangle streams in mm.

Requires NumPy, SciPy and VTK 9.3+. Surface distances and material chord
differences are sampled estimates. They do not bound unsampled deviations or
establish local fit. Optional intersection checks use floating-point tests
on faces with no shared vertex and flag near-180° folds across shared edges.
Overlaps between faces sharing only one vertex may go undetected. Reported
face indices start at zero in the input triangle order.
"""
import argparse
import json
import struct
from pathlib import Path

import numpy as np
from scipy.sparse import csr_matrix
from scipy.sparse.csgraph import connected_components
from scipy.spatial import cKDTree
from vtkmodules.util.numpy_support import numpy_to_vtk, numpy_to_vtkIdTypeArray
from vtkmodules.vtkCommonCore import mutable, vtkIdList, vtkPoints
from vtkmodules.vtkCommonDataModel import (vtkCellArray, vtkGenericCell, vtkPolyData,
                                           vtkStaticCellLocator, vtkTriangle)


def read(path):
    if path.suffix.lower() == ".xyz64":
        if path.stat().st_size % 72:
            raise ValueError(f"Truncated XYZ64 triangle stream in {path}")
        data = np.fromfile(path, dtype="<f8").reshape(-1, 3, 3)
        normals = None
    else:
        with path.open("rb") as src:
            header = src.read(84)
            if len(header) != 84:
                raise ValueError(f"Short STL header in {path}")
            count = struct.unpack_from("<I", header, 80)[0]
            if path.stat().st_size != 84 + count * 50:
                raise ValueError(f"Expected a complete binary STL in {path}")
            record = np.dtype([("n", "<f4", 3), ("v", "<f4", (3, 3)), ("attribute", "<u2")])
            rows = np.fromfile(src, dtype=record, count=count)
            data = rows["v"].astype(np.float64)
            normals = rows["n"].astype(np.float64)
    if not len(data) or not np.isfinite(data).all():
        raise ValueError(f"Empty or nonfinite triangle data in {path}")
    return data, normals


def dot(a, b):
    return np.einsum("...i,...i->...", a, b)


def components(src, dst, size):
    graph = csr_matrix((np.ones(len(src), dtype=np.int8), (src, dst)), shape=(size, size))
    return connected_components(graph, directed=False)


def intersection_checks(xyz, ids, left, right, cosine):
    # Adjacent triangles normally meet at their common edge. Nearly opposite
    # normals there can indicate a fold even when edge incidence is correct.
    folded = np.flatnonzero(cosine <= -0.99999999)
    fold_pair = None
    if len(folded):
        k = folded[0]
        fold_pair = sorted([int(left[k] // 3), int(right[k] // 3)])

    # If bounding boxes overlap, the distance between centers in the max
    # norm is at most twice the larger box radius. Query from that box only,
    # breaking ties by face ID. Add rounding slack for centers far from zero.
    low, high = xyz.min(axis=1), xyz.max(axis=1)
    centers = 0.5 * (low + high)
    radius = 0.5 * (high - low).max(axis=1)
    slack = 8 * np.finfo(float).eps * max(1.0, np.abs(xyz).max())
    tree = cKDTree(centers)
    tested = hits = 0
    first = None
    for start in range(0, len(ids), 4096):
        stop = min(start + 4096, len(ids))
        neighbors = tree.query_ball_point(centers[start:stop], 2 * radius[start:stop] + slack,
                                          p=np.inf, return_sorted=False)
        i = np.repeat(np.arange(start, stop), [len(row) for row in neighbors])
        j = np.concatenate(neighbors)
        keep = (radius[i] > radius[j]) | ((radius[i] == radius[j]) & (i < j))
        i, j = i[keep], j[keep]
        overlap = np.all((low[i] <= high[j]) & (high[i] >= low[j]), axis=1)
        i, j = i[overlap], j[overlap]
        # Eliminate normal vertex/edge contacts before invoking VTK. Each
        # surviving unordered pair is tested once, in file order.
        shared = (ids[i, :, None] == ids[j, None, :]).any(axis=(1, 2))
        i, j = i[~shared], j[~shared]
        tested += len(i)
        for a, b in zip(np.minimum(i, j), np.maximum(i, j)):
            if vtkTriangle.TrianglesIntersect(*xyz[a], *xyz[b]):
                hits += 1
                pair = [int(a), int(b)]
                if first is None or pair < first:
                    first = pair
    return dict(tested_pairs_without_shared_vertices=tested, intersecting_pairs=hits,
                first_intersecting_pair=first, folded_edges=len(folded), first_folded_pair=fold_pair,
                min_adjacent_normal_dot=float(cosine.min()) if len(cosine) else None)


class Surface:
    def __init__(self, path, intersections=False):
        self.xyz, file_normals = read(path)
        points = self.xyz.reshape(-1, 3).copy()
        points[points == 0] = 0  # identify signed zeros, no tolerance welding
        _, first, inv = np.unique(points.view("V24"), return_index=True, return_inverse=True)
        order = np.argsort(first)
        self.vertices = points[first[order]]
        self.ids = np.argsort(order)[inv].reshape(-1, 3)
        a, b, c = self.xyz.transpose(1, 0, 2)
        normals = np.cross(b - a, c - a)
        length = np.linalg.norm(normals, axis=1)
        self.normals = normals / np.where(length > 0, length, 1)[:, None]
        self.areas = length / 2
        self.volume = float(dot(a - a[0], normals).sum() / 6)
        self.stats = dict(file=path.name, bytes=path.stat().st_size, vertices=len(self.vertices),
                          triangles=len(self.ids), zero_area=int(np.count_nonzero(length == 0)),
                          signed_volume_mm3=self.volume, area_mm2=float(self.areas.sum()))
        if file_normals is not None:
            self.stats["invalid_or_nonpositive_file_normals"] = int(np.count_nonzero(
                ~np.isfinite(file_normals).all(axis=1) | ~(dot(file_normals, normals) > 0)))
        self.check_edges(intersections)
        self.build_locator()

    def check_edges(self, intersections):
        # Each directed edge starts at a face corner. Pair by undirected
        # endpoints and then check that the two traversals are opposite.
        n = len(self.vertices)
        a = self.ids.ravel()
        b = np.roll(self.ids, -1, axis=1).ravel()
        keys = np.minimum(a, b) * n + np.maximum(a, b)
        order = np.argsort(keys)
        counts = np.diff(np.r_[0, np.flatnonzero(np.diff(keys[order])) + 1, len(a)])
        starts = (counts.cumsum() - counts)[counts == 2]
        left, right = order[starts], order[starts + 1]
        bad = int(np.count_nonzero(a[left] != b[right]))
        self.stats.update(edges=len(counts), boundary_edges=int(np.count_nonzero(counts == 1)),
                          nonmanifold_edges=int(np.count_nonzero(counts > 2)), inconsistent_edges=bad,
                          euler_characteristic=n - len(counts) + len(self.ids))
        # Midpoints on creases get dedicated probes even when area sampling
        # would be unlikely to hit either side of a small sharp feature.
        cosine = dot(self.normals[left // 3], self.normals[right // 3])
        if intersections:
            self.stats["intersections"] = intersection_checks(self.xyz, self.ids, left, right, cosine)
        crease = cosine <= np.cos(np.deg2rad(20))
        corners = left[crease]
        self.creases = (self.vertices[a[corners]] + self.vertices[b[corners]]) * 0.5
        self.stats["closed_oriented_manifold"] = False
        if bad or np.any(counts != 2) or self.stats["zero_area"]:
            return
        self.stats["face_components"] = int(components(left // 3, right // 3, len(self.ids))[0])
        # Walking across the adjacent face around a vertex must visit all
        # its incident corners in one cycle, including at touching shells.
        twin = np.empty_like(a)
        twin[left], twin[right] = right, left
        successor = twin // 3 * 3 + (twin + 1) % 3
        fans, labels = components(np.arange(len(a)), successor, len(a))
        first = np.unique(labels, return_index=True)[1]
        self.stats["split_fan_vertices"] = int(np.count_nonzero(np.bincount(a[first]) > 1))
        self.stats["closed_oriented_manifold"] = bool(fans == n)

    def build_locator(self):
        points = vtkPoints()
        points.SetData(numpy_to_vtk(self.vertices, deep=True))
        cells = vtkCellArray()
        cells.SetData(3, numpy_to_vtkIdTypeArray(self.ids.ravel().astype(np.int64), deep=True))
        self.poly = vtkPolyData()
        self.poly.SetPoints(points)
        self.poly.SetPolys(cells)
        self.locator = vtkStaticCellLocator()
        self.locator.SetDataSet(self.poly)
        self.locator.BuildLocator()
        self.cell = vtkGenericCell()
        self.hits = vtkPoints()
        self.hits.SetDataTypeToDouble()
        self.hit_ids = vtkIdList()

    def sample(self, size):
        rng = np.random.default_rng(731)
        faces = rng.choice(len(self.areas), size, p=self.areas / self.areas.sum())
        u, v = rng.random((2, size))
        s = np.sqrt(u)
        weights = np.column_stack([1 - s, s * (1 - v), s * v])
        return np.einsum("ij,ijk->ik", weights, self.xyz[faces]), self.normals[faces]

    def distances(self, points):
        closest = [0.0, 0.0, 0.0]
        cell, sub, d2 = mutable(0), mutable(0), mutable(0.0)
        distances = np.empty(len(points))
        for i, point in enumerate(points):
            self.locator.FindClosestPoint(point, closest, self.cell, cell, sub, d2)
            distances[i] = float(d2)
        if np.any(distances < 0) or not np.isfinite(distances).all():
            raise ArithmeticError("Invalid point-to-surface query")
        return np.sqrt(distances)

    def crossings(self, start, end, origin, direction):
        self.hits.Reset()
        self.hit_ids.Reset()
        # Zero tolerance misses axis-aligned faces at the locator bounds
        # when rounding puts the hit just outside a bin.
        self.locator.IntersectWithLine(start, end, 1e-10, self.hits, self.hit_ids, self.cell)
        # Keep every intersection. Sorting by signed position allows several
        # separate material intervals on one ray without spanning the gaps.
        return sorted((float((self.hits.GetPoint(j) - origin) @ direction),
                       float(self.normals[self.hit_ids.GetId(j)] @ direction))
                      for j in range(self.hits.GetNumberOfPoints()))


def summary(values):
    if not len(values):
        return {"n": 0}
    q = np.percentile(values, [50, 95, 99, 100])
    return dict(n=len(values), median_mm=float(q[0]), p95_mm=float(q[1]),
                p99_mm=float(q[2]), max_mm=float(q[3]))


def directed(source, target, random_count):
    probes = dict(vertices=source.vertices, centroids=source.xyz.mean(axis=1),
                  crease_midpoints_20deg=source.creases, area_random=source.sample(random_count)[0])
    result = {name: summary(target.distances(p)) for name, p in probes.items()}
    result["sampled_max_mm"] = max(s.get("max_mm", 0) for s in result.values())
    return result


def chords(reference, candidate, count):
    pts, normals = reference.sample(count)
    span = 1 + np.linalg.norm(np.maximum(reference.vertices.max(0), candidate.vertices.max(0)) -
                              np.minimum(reference.vertices.min(0), candidate.vertices.min(0)))
    invalid = changed = multi = 0
    errors, normal_exits = [], []
    for p, direction in zip(pts, -normals):
        start, end = p - span * direction, p + span * direction
        a = reference.crossings(start, end, p, direction)
        b = candidate.crossings(start, end, p, direction)
        if len(a) != len(b):
            changed += 1
            continue
        # Require alternating entry/exit crossings on both surfaces. Compare
        # the interval starting on the sampled reference face at depth zero.
        if not a or len(a) % 2 or any(s * (-1 if j % 2 else 1) >= 0
                                     for hits in (a, b) for j, (_, s) in enumerate(hits)):
            invalid += 1
            continue
        i = min(range(0, len(a), 2), key=lambda j: abs(a[j][0]))
        if abs(a[i][0]) > 1e-7 or i != min(range(0, len(b), 2), key=lambda j: abs(b[j][0])):
            invalid += 1
            continue
        multi += int(len(a) > 2)
        err = abs((b[i+1][0] - b[i][0]) - (a[i+1][0] - a[i][0]))
        errors.append(err)
        if min(a[i+1][1], b[i+1][1]) >= 0.5:
            normal_exits.append(err)
    return dict(rays=count, changed_crossing_count=changed, ambiguous=invalid,
                matched_multiple_intervals=multi, absolute_difference=summary(errors),
                absolute_difference_exit_within_60deg=summary(normal_exits))


def compare(ref, out, count):
    report = dict(mesh=out.stats, volume_delta_mm3=out.volume - ref.volume)
    if np.array_equal(ref.ids, out.ids):
        report["same_ordered_connectivity"] = True
        # Equal barycentric weights in corresponding faces give an upper
        # bound on the surface displacement from the largest corner shift.
        report["max_vertex_shift_mm"] = float(np.linalg.norm(ref.vertices - out.vertices, axis=1).max())
        cosines = dot(ref.normals, out.normals)
        report["min_face_normal_dot"] = float(cosines.min())
        report["nonpositive_face_normal_dot"] = int(np.count_nonzero(cosines <= 0))
    else:
        report["same_ordered_connectivity"] = False
    report["reference_to_export"] = directed(ref, out, count)
    report["export_to_reference"] = directed(out, ref, count)
    report["normal_chord_mm"] = chords(ref, out, count)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", type=Path)
    parser.add_argument("candidates", nargs="+", type=Path)
    parser.add_argument("--samples", type=int, default=16384,
                        help="area-weighted points per direction and inward normal rays (default 16384)")
    parser.add_argument("--intersections", action="store_true",
                        help="test nonadjacent faces for intersections and shared edges for folds")
    args = parser.parse_args()
    if args.samples < 1:
        parser.error("samples must be positive")
    ref = Surface(args.reference, args.intersections)
    reports = [compare(ref, Surface(path, args.intersections), args.samples) for path in args.candidates]
    print(json.dumps(dict(reference=ref.stats, candidates=reports), indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
