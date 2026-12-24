# Phase 6 — mesh preparation and final validation

On the unmodified Bolus1_312 dummy, median reconstruction time fell from **0.979 s to 0.561 s**. That’s a **42.7% reduction**. Phase 6 finished first in all 12 paired measurements. Every measured output matched the earlier serial reference byte for byte.

## Running the same test in Eclipse

Build the x64 Release configuration. The Phase 5 incremental patch preserves your XML, project and STL formatting. Keep the existing SDF and HYBRID settings and use the following value for the existing XML element to reproduce the deterministic repair path.

```xml
<sdf_mc_serial_repair>true</sdf_mc_serial_repair>
```

The sample XML still defaults to false. That setting retains the geometry3Sharp fallback when weld order depends on thread scheduling. Its earlier parallel results can vary on this particular input. The exact comparison below is for the serial option on both builds. See [Phase 4](SDF_PHASE4.md) for the weld order tests.

For the dummy, look for `indexed serial repair`, `sparse weld candidates 641/143152` and `Final validation: accepted indexed surface, unique XYZ.` The report also prints the build, process bitness, CLR version, logical CPU count, grid setup time and slice timings. A displayed final time of 0.00 s is expected when the winning mesh has already passed validation and needs no winding reversal.

## Dummy benchmark

| Stage | Phase 5 median | Phase 6 median |
|---|---:|---:|
| SDF grid | 0.260 s | 0.256 s |
| Checks and Gaussian filter | 0.073 s | 0.061 s |
| Field predictor | 0.029 s | 0.024 s |
| Mesh solve | 0.460 s | 0.182 s |
| ↳ Marching Cubes | 0.138 s | 0.113 s |
| ↳ Conversion | 0.006 s | 0.007 s |
| ↳ Preparation | 0.312 s | 0.066 s |
| Final checks after mesh acceptance | 0.173 s | <0.001 s |
| **Whole reconstruction** | **0.979 s** | **0.561 s** |

Mesh preparation ran **4.73×** faster. The final check reuses the result computed during preparation. The grid and Marching Cubes algorithms are unchanged from Phase 5. Their timings fluctuate. Phase 5 totals ranged from 0.920 to 1.551 s and Phase 6 from 0.492 to 0.693 s. The indented rows are part of the mesh solve. Medians are taken separately and exclude no outliers.

The [timings](tests/phase6/bolus.csv) cover the reconstruction call with optimized C# under 64-bit Mono 6.12 on Linux, nine visible AMD EPYC 9V74 logical CPUs, geometry3Sharp 1.0.324 and headless WPF substitutes. File I/O, the UI, ESAPI and independent comparisons are outside the timer. The project compiled against .NET Framework 4.8 WPF references with ESAPI stubs. Timing in Windows/Eclipse and clinical accuracy, including local thickness and surface fit, remain unverified.

## Implementation

- [Repair](SDF_Reconstruction.cs) first checks the entire indexed surface for valid coordinates, indices and paired, oppositely directed edges. A tiny raw face invalidates the provisional volume. If the directly degenerate faces are vertex-disjoint and too small to cap from every cyclic starting point, deleting them would leave disjoint triangular holes. In that case the existing cleanup must proceed to welding. Phase 6 skips constructing and validating that intermediate mesh.
- Each indexed crossing lies on a distinct lattice edge. With the guarded weld tolerance below a quarter cube, only crossings near a shared lattice node can be within tolerance. A conservative margin of 0.00001 cell covers rounding for the accepted scale range. Only 641 of 143,152 vertices needed spatial lookup on this input. The original spatial lookup still decides every merge in world coordinates, preserving traversal order, nearest-point decisions and ties. The code then compacts in original order and fully validates the cleaned arrays. Uncertain cases retain the ordinary repair or geometry3Sharp fallback and the default slice-order guards.
- WPF collections are constructed after validation on the fast path. Every solver trial carries its own mesh, signed volume and extraction provenance. The accepted indexed surface has unique coordinates because the extractor rejects duplicate XYZ triples and the subsequent cleanup can only discard positions. Exact welding would preserve the same indices even for a split input. The solver reuses that surface's validation while it remains unmodified, checks the final tolerance and enforces outward orientation. General geometry3Sharp results retain independent validation and the exact weld check for split inputs.
- [Grid profiling](SdfDistanceGrid.cs) separates setup from the parallel slice loop. Summed slice time divided by wall time estimates the mean number of overlapping slice calls. The peak counts the most simultaneous calls. Both include time awaiting scheduling and can exceed the visible CPU count. These numbers help diagnose host differences without estimating utilization.

## Controls

The paired runner warmed each build once per fixture, then alternated run order with only one reconstruction active. Ratios use unrounded medians. The wins columns count pairs in which Phase 6 took less time. The fallback fixture times extraction alone. The thin box and fallback tests use the default order guard. Other timed runs use serial repair. Voxel spacing and Gaussian sigma stay at 0.50 mm even for 0.40 mm Marching Cubes controls.

| Input | Cube (mm) | Preparation (s), 5 → 6 | Speedup | Total (s), 5 → 6 | Speedup | Prep wins | Total wins |
|---|---:|---:|---:|---:|---:|---:|---:|
| [Bolus1_312](tests/phase6/bolus.csv) | 0.50 | 0.3117 → 0.0659 | 4.73× | 0.9786 → 0.5607 | 1.75× | 12/12 | 12/12 |
| [Curved slab](tests/phase6/medium.csv) | 0.50 | 0.0477 → 0.0269 | 1.78× | 0.5571 → 0.5001 | 1.11× | 4/4 | 3/4 |
| [reference](tests/phase6/stepped.csv) | 0.50 | 0.0008 → 0.0003 | 2.22× | 0.0479 → 0.0522 | 0.92× | 4/4 | 2/4 |
| [dense4](tests/phase6/stepped.csv) | 0.50 | 0.0105 → 0.0047 | 2.24× | 0.2503 → 0.2024 | 1.24× | 4/4 | 4/4 |
| [large8](tests/phase6/stepped.csv) | 0.50 | 0.0204 → 0.0098 | 2.09× | 0.2612 → 0.2056 | 1.27× | 4/4 | 4/4 |
| [reference](tests/phase6/stepped40.csv) | 0.40 | 0.0012 → 0.0005 | 2.70× | 0.0747 → 0.0675 | 1.11× | 4/4 | 2/4 |
| [dense4](tests/phase6/stepped40.csv) | 0.40 | 0.0210 → 0.0092 | 2.29× | 0.3658 → 0.3235 | 1.13× | 4/4 | 3/4 |
| [large8](tests/phase6/stepped40.csv) | 0.40 | 0.0394 → 0.0165 | 2.39× | 0.4845 → 0.4299 | 1.13× | 4/4 | 4/4 |
| [near_node](tests/phase6/near.csv) | 0.50 | 0.2804 → 0.0601 | 4.66× | 0.8633 → 0.5263 | 1.64× | 4/4 | 4/4 |
| [tilted](tests/phase6/tilted.csv) | 0.50 | 0.3511 → 0.0705 | 4.98× | 1.0241 → 0.5884 | 1.74× | 4/4 | 4/4 |
| [box](tests/phase6/box.csv) | 0.50 | 0.3572 → 0.0764 | 4.67× | 0.6218 → 0.2566 | 2.42× | 4/4 | 4/4 |
| [fallback](tests/phase6/fallback.csv) | 0.50 | 0.3442 → 0.0780 | 4.41× | 0.4064 → 0.1430 | 2.84× | 4/4 | 4/4 |
| [reference (repeat)](tests/phase6/recheck.csv) | 0.50 | 0.0007 → 0.0004 | 1.86× | 0.0493 → 0.0521 | 0.95× | 9/12 | 3/12 |
| [dense4 (repeat)](tests/phase6/recheck.csv) | 0.50 | 0.0124 → 0.0051 | 2.44× | 0.2496 → 0.2455 | 1.02× | 12/12 | 7/12 |
| [large8 (repeat)](tests/phase6/recheck.csv) | 0.50 | 0.0208 → 0.0101 | 2.05× | 0.2584 → 0.2377 | 1.09× | 12/12 | 10/12 |
| [reference (alone)](tests/phase6/small.csv) | 0.50 | 0.0008 → 0.0004 | 1.93× | 0.0475 → 0.0484 | 0.98× | 58/60 | 31/60 |

The smallest 0.50 mm fixture took **4.2 ms longer** in the initial suite and **2.8 ms longer** on a 12-pair rerun, despite faster preparation. Much of its time is spent in the grid step. A further 60 pairs on that input alone showed a 0.9 ms higher median with 31 wins for Phase 6. There is no clear end-to-end gain for this small case. The targeted dummy and both near-node slab variants improved in every pair.

## Exact comparison

- [Geometry log](tests/phase6/geometry.txt) covers 152 timed pairs, including the extra small-case runs. All 12,930,216 oriented triangles matched in order as binary XYZ doubles. On the dummy, all 24 outputs also matched the previous Phase 4 serial reference. The [independent comparison](tests/phase6/compare.txt) measured a maximum corner difference of **0 mm**.
- In 25 additional comparisons the runner captured dimensions, origin, spacing, raw and filtered signed floats, final double XYZ positions and ordered integer indices. All matched byte for byte. Each of three paired dummy reconstructions checked 13,416,200 samples per grid (370 × 140 × 259), 143,003 vertices and 858,006 indices.
- The unmodified dummy had 4,496 input triangles. Both builds duplicated two vertices to repair the touching shells. At the predicted 0.0087669869 mm level each took one extraction, produced 286,300 raw triangles, welded 149 vertices, removed 298 faces, filled no holes and returned 286,002 faces. The final volume was 64.72695256562408 cm³, a change of −0.04209785% from 64.75421269794166 cm³.
- The [standard](tests/phase6/test.txt) and [0.40 mm](tests/phase6/test40.txt) suites check 30 translated and scaled sparse repairs against full welding, conservatively rejected cases, final winding, touching shells, nonconvergence and HYBRID restart. They retain the previous 256 cube masks, grid, field, topology and correspondence tests. Every timed result is checked again for signed volume outside the timer.

## Reproduction

Use the Phase 6 source folder and put an unmodified Phase 5 source folder alongside it. Use Python 3.9+ and a Visual Studio Developer Prompt with .NET Framework 4.8 targeting assemblies, or Mono and mcs. Restore geometry3Sharp 1.0.324 or pass `--geometry PATH` pointing to the net45 DLL. The independent comparison uses NumPy. Supply the original dummy separately and choose a fresh output folder.

```sh
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --test --cube 0.40
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase5 --stl Bolus1_312.stl --serial-repair --verify-grid --repeats 2
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase5 --stl Bolus1_312.stl --serial-repair --repeats 12 --surfaces ../bolus6 > bolus.csv
python tests/compare_sdf.py ../bolus6/baseline ../bolus6/candidate --stl --exact --repeats 12
```

The runner sets serial repair for both temporary builds when requested. Grid capture includes the warm-up and runs separately from timing. For controls, replace the STL argument with `--medium`, `--near-node`, `--tilted`, or leave it out for the stepped suite. Use `--cube 0.40` for finer extraction. For `--box` and `--fallback` timing omit `--serial-repair`. Use four pairs and a new surfaces folder for each run. The stepped repeat used 12 pairs and the isolated small case used `--stl tests/hybrid_benchmark_output/reference.stl` with 60 pairs. The additional grid checks used one repeat per control with serial repair plus one repeat for the box with the default guard. The extraction-only fixture has no SDF grid.

Input SHA-256 `f52e39317977beb2d16ff84a5eafb1ba63383953d8370250adfb86c1f077a5fb`.
