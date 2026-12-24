# SDF reconstruction performance

> These are the earlier grid optimization results. The updated [Marching Cubes comparison](MARCHING_CUBES.md) uses this build as its baseline. The current benchmark saves all measured rounds when surface output is enabled.

The sample configuration selects `SDF` with the existing `HYBRID` volume solver. This reconstructs a new surface and uses the predicted level only to start the mesh solve. The previous `SDF_VCF_HYBRID` smoothing mode remains available for fixed connectivity and bounded vertex displacement.

## Measurements

| Synthetic input | Input faces | Output faces | Baseline | Optimized | Speedup | Final volume change |
|---|---:|---:|---:|---:|---:|---:|
| Reference | 3,904 | 2,096 | 2.696 s | 0.209 s | 12.92× | -0.030149% |
| 4× scale, subdivided | 15,616 | 32,320 | 9.561 s | 1.186 s | 8.06× | -0.000235% |
| 8× scale | 3,904 | 127,184 | 5.094 s | 2.184 s | 2.33× | -0.034311% |

Grid construction accounted for most of the baseline runtime. The number of mesh extractions stayed the same on both builds in all rounds. Corner differences compare the oriented faces from the first measured run of each build.

| Synthetic input | Grid before | Grid after | Extractions | Maximum corner difference |
|---|---:|---:|---:|---:|
| Reference | 2.610 s | 0.160 s | 2 | 2.07e-14 mm |
| 4× scale, subdivided | 8.755 s | 0.655 s | 2 | 4.62e-13 mm |
| 8× scale | 3.440 s | 0.795 s | 1 | 0 mm |

Each build ran the same C# `SDF_Reconstruction.Reconstruct` on a Linux x64 runner with nine visible processors, Mono 6.12, optimized compilation and geometry3Sharp 1.0.324 for .NET Framework. A small test adapter provides point/vector operations and list-backed collections. The timed interval excludes reading the synthetic fixture, building its indexed mesh, verification after return, STL writing, the UI and ESAPI. These results measure the numerical reconstruction in this environment. Actual Windows WPF collection costs and Eclipse performance remain unmeasured.

The baseline was [SDF-VCT-H at f77c0de](https://github.com/Saronir/Aria_Bolus_Export/commit/f77c0dea41cd2018aa569c4a617fc3d79f75c938) with the benchmark explicitly selecting SDF. Both builds used 0.50 mm spacing, 0.50 mm cubes, 0.50 mm Gaussian sigma, ±0.50 mm maximum offset, one field subsample per axis and 0.1% relative volume tolerance. Each process ran one warm-up per fixture. Six measured rounds followed with alternating build order, one process computing at a time. The table uses the ratio of the two median wall times. [Individual runs](tests/sdf_benchmark_results.csv) include stage times parsed from the reports. Grid and filter times are rounded to 0.01 s and can appear as zero. The total is measured independently with a stopwatch.

All cases derive from the repository's synthetic stepped bolus in `tests/hybrid_benchmark_output/reference.stl`. The dense case scales coordinates by four and splits each triangle into four coplanar triangles. The large case scales coordinates by eight without subdivision. These are related stress tests, so the timings cannot estimate a distribution of clinical workloads.

## Changes

- **Distance grid.** Geometry3Sharp still produces the padded lattice, interior signs, initial distances and exterior sentinel. The wrapper moves the same padding to `ExpandBounds` for a zero-width initial pass. It then visits the full original band for each triangle. Workers own distinct Z slices. A lower bound from the outward-expanded triangle bounding box rules out distances that cannot improve a sample. Remaining candidates use the same g3 point-to-triangle function and float sampling coordinates. A fixed permutation of each slab's face list establishes small upper bounds earlier. No random sampling or face reduction occurs.
- **Grid storage and Gaussian filter.** The filter alternates between the g3 buffer and one scratch array. The final buffer feeds both extraction and the volume solver. This removes a separate full float array and the per-pass copies. The Y and Z passes read contiguous rows while retaining tap order, double accumulation, float rounding at each pass and edge replication. The grid builder also allocates face descriptors and slab lists, so peak process memory depends on the mesh. The sample cap is checked before and after the g3 allocation.
- **Volume predictor.** Each node gets a finiteness check once. Direct comparisons skip cells whose eight corners are all on one saturated side of the prediction band. Quadrature, regularization, solver bounds, restart and acceptance tests are unchanged.
- **Marching Cubes.** When the two lattices align, the extractor uses a box around all samples at or below the highest allowed isovalue plus neighboring cells. It verifies that shifting the box reproduces the original sample coordinates exactly. Otherwise it uses the full g3 field. Exact interior lattice queries read the grid directly. Off-grid and high-boundary queries use g3 interpolation.
- **Mesh conversion.** Consecutive vertex IDs need no dictionary. Sparse IDs still use a remap. WPF collections are built in bulk. Every candidate and the final mesh still pass the existing validation and signed-volume checks.

The shared field builder and filter also serve `SDF_DEFORMATION` and `SDF_VCF_HYBRID`. Their projection and displacement constraints are unchanged. Only SDF reconstruction uses Marching Cubes. The grid optimizations depend on geometry3Sharp 1.0.324's padding, layout and band rules. Rerun the reference comparisons before upgrading the package.

## Reproduction

Use Python 3.9+ and a Visual Studio Developer Prompt with .NET Framework 4.8 targeting assemblies, or use Mono with `mcs` on Linux. Restore the pinned NuGet dependency first. Outside the standard project packages directory, pass `--geometry PATH` to the runner with the path of the net45 DLL. Only the surface comparison needs NumPy.

Run from the optimized source directory. The runner compiles in a temporary folder using the project's compile list, a test-only Structure stub and a private XML copy. It uses real WPF on Windows and the headless types only on Mono. It never opens a patient or calls the export script.

```sh
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --repeats 6
```

For an alternating comparison, supply an untouched baseline folder. In a Git checkout containing the baseline commit, create the folder once with the first command below. If using the original unzipped source, point `--baseline` at that folder instead. Choose a fresh surfaces directory for each run.

```sh
git worktree add --detach ../bolus-baseline f77c0dea41cd2018aa569c4a617fc3d79f75c938
python tests/run_sdf_benchmark.py --baseline ../bolus-baseline --surfaces ../sdf-surfaces > timings.csv
python tests/compare_sdf.py ../sdf-surfaces/baseline ../sdf-surfaces/candidate
```

The comparison saves the first measured surface per fixture as XYZ doubles, three vertices per oriented triangle. It sorts faces and rotates corners cyclically to account for parallel enumeration order, preserving winding and multiplicity. Sort keys use rounded coordinates. The error calculation uses the original doubles. A count discrepancy or a maximum paired corner difference above 1e-8 mm fails this numerical regression check. Ambiguous ordering can also require inspection.

## Limits

The tests exercise 11 raw grids with 810,574 bitwise sample comparisons, including signed zero, translated and skewed geometry, disjoint components and the grid limit. They also cover five filter widths, paired serial extractions at three isovalues, unequal cube spacing fallback, sparse vertex conversion, volume prediction, mesh refinement and the existing correspondence tests.

The production source was compiled against .NET Framework 4.8 WPF references and compile-only ESAPI substitutes. A Windows build against actual vendor assemblies, non-clinical local testing, and separate checks of local thickness, fit and dosimetric impact are outstanding. SDF can alter topology. Global volume agreement alone does not validate local anatomy.
