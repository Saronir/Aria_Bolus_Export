# SDF phase 3 performance and geometry checks

Median reconstruction time on a synthetic medium bolus fell from **2.441 s to 1.662 s** compared with the [indexed Marching Cubes build](MARCHING_CUBES.md). All eight paired runs were faster. In a separate stress test with 149 vertices to weld and 298 faces to remove, preparation fell from **1.578 s to 0.282 s**. The reconstruction did not need that repair, so these savings cannot be added.

## Synthetic medium bolus

The [fixture](tests/MediumBolus.cs) is a curved, tapered slab generated from dimensions and counts. It contains no patient geometry. The slab has 4,496 input triangles, 64.7542 cm³ input volume and 370 × 140 × 259 samples. Both builds used 0.50 mm grid spacing, 0.50 mm cubes, 0.50 mm Gaussian sigma, a ±0.50 mm search interval and 0.1% relative tolerance. The HYBRID solver used one predictor sample per cell, three field evaluations and one indexed extraction. Both returned 143,004 vertices and 286,004 oriented triangles at c = 0.0083025888421 mm. Output volume was 64.7265752 cm³, a change of −0.042661%.

[Full reconstruction timings](tests/phase3/medium.csv) include every operation in Reconstruct, including validation and reporting. Stage medians are calculated separately and need not sum to the total.

| Medium reconstruction | Marching Cubes build | Phase 3 | Speedup |
|---|---:|---:|---:|
| Distance grid, unchanged | 1,314.44 ms | 1,327.29 ms | 0.99× |
| Grid checks and Gaussian filter | 312.45 ms | 66.06 ms | 4.73× |
| Field predictor, including solve | 247.12 ms | 26.90 ms | 9.19× |
| Marching Cubes generation, unchanged | 150.66 ms | 141.65 ms | 1.06× |
| Preparation of the valid extracted mesh | 181.63 ms | 54.64 ms | 3.32× |
| Final checks | 180.93 ms | 53.17 ms | 3.40× |
| **Reconstruction** | **2,440.76 ms** | **1,662.14 ms** | **1.47×** |

Full times ranged from 2.000 to 2.777 s before and 1.582 to 1.985 s after. The median of the eight per-run fractions spent constructing the distance grid was **78.2%** in phase 3. Wall time outside that grid fell from a median 1.095 s to 0.357 s. Distance evaluation and triangle-box traversal are good targets for the next profile.

A [separate four-pair comparison](tests/phase3/pre_mc.csv) used the earlier [grid-optimized build](SDF_OPTIMIZATION.md) with geometry3Sharp extraction. On this same synthetic slab, median reconstruction fell from 4.156 s to 1.524 s (2.73× including the Marching Cubes change). After aligning orientation-preserving face order, maximum corner difference was 0 mm. Parallel enumeration in the earlier build changed the summation order and final low bits of volume. These two experiments have independent timing samples.

## Isolated operations

Each operation below was measured with a dedicated timer over eight rounds per build. [Mixed seams](tests/phase3/mixed.csv) used 75 exact duplicates and 74 vertices displaced by 0.00025 mm. [Coincident seams](tests/phase3/coincident.csv) used 149 exact duplicates. Both versions of the repair fixture start with 286,300 triangles and use the standard 0.001 mm tolerance. Every run removed 298 faces, merged 149 vertices, filled no holes, and recovered the 286,002-face reference mesh with the expected coordinates, indices and signed volume. The exact STL topology recheck was timed separately to exercise the check used for inputs that require touching-shell separation.

| Operation | Marching Cubes build | Phase 3 | Speedup |
|---|---:|---:|---:|
| Output preparation, mixed seams | 1,577.50 ms | 282.33 ms | 5.59× |
| Output preparation, coincident seams | 1,977.96 ms | 327.34 ms | 6.04× |
| Validation of repaired mesh | 156.82 ms | 49.24 ms | 3.18× |
| Exact weld plus STL topology validation | 197.41 ms | 81.11 ms | 2.43× |
| Gaussian filter alone | 184.63 ms | 69.97 ms | 2.64× |
| Transition-band construction alone | 246.43 ms | 20.41 ms | 12.08× |
| Full field predictor, including that construction | 263.41 ms | 27.22 ms | 9.68× |

All rows except coincident preparation use the mixed run. The independent runs also show timing variability. The first coincident run measured 2.52× for filtering and 10.35× for band construction. The stage harness compares all 13,416,200 filtered float values and all 463,749 ordered band samples byte for byte, then checks predictor evaluations, isovalue, volume and repair outputs. The mixed run and both final smoke tests passed these checks. The original coincident run predated the per-sample band comparison.

### What changed

- **Mesh preparation and validation.** The validator indexes edges by the smaller endpoint and keeps the first 16 neighbors in a short chain. Additional neighbors use a dictionary. Matched edges stay visible to detect third and fourth uses. Hole inspection can reuse complete incidence data after a failed topology check. Welding groups fine bins in blocks of eight per axis and tests the original 27-bin neighborhood, distance threshold and tie order. Index cleanup compacts copied arrays. Signed-volume arithmetic, face winding, repair order, hole limits, final validation and fallback criteria are preserved.
- **Filtering.** Parallel checks validate every raw and filtered sample, reduce integer crop bounds and preserve failure order. The Gaussian filter skips constant exterior intervals only when the kernel reproduces the exact finite, nonzero float. It extends active ranges over each axis by the full kernel support and specializes the seven-tap case. Accumulation stays in double precision in the same order with one float rounding per axis. The two row-bound arrays take about 567 KiB on this fixture.
- **Predictor.** During validation each row records where at least one corner could contribute. The estimator counts active samples per slice, applies the cap, computes offsets, and fills one exact-sized array in the original sample order. Volume and derivative sums remain serial. The estimated volume only seeds the mesh solve. Row and slice metadata add about 286 KiB on this fixture.
- **SIMD experiment.** The [standalone .NET 8 test](tests/simd/README.md) widened eight floats to two four-lane double vectors. On .NET 8.0.21 it took 21.88 ms versus 31.51 ms for the optimized scalar filter, a further 1.44× across [12 paired rounds](tests/simd/results.csv). Every sample matched bitwise. This test has its own runtime and two warm-ups. The .NET Framework 4.8 project uses the portable implementation and has no new assembly dependency. None of the full reconstruction timings include the SIMD experiment.

## Regression coverage

The default and 0.40 mm cube runs passed the numerical regression suite, including all 256 cube masks, 810,574 bitwise raw-grid checks, variable filter support, signed zero, grid boundaries, sample caps, all three quadrature orders, touching shells, high-valence vertices, degenerate faces, winding, invalid IDs, hole caps, weld ties and fallback tests. The default settings, acceptance checks and indexed extractor are unchanged from the Marching Cubes build.

| Fixture | Cube | Pairs | Median before | Median after | Faster pairs | Output faces |
|---|---:|---:|---:|---:|---:|---:|
| Medium | 0.50 mm | 8 | 2,440.76 ms | 1,662.14 ms | 8/8 | 286,004 |
| Reference | 0.50 mm | 6 | 105.48 ms | 91.12 ms | 5/6 | 2,096 |
| Dense 4× | 0.50 mm | 6 | 514.69 ms | 487.06 ms | 5/6 | 32,320 |
| Large 8× | 0.50 mm | 6 | 765.16 ms | 594.73 ms | 6/6 | 127,184 |
| Reference | 0.40 mm | 4 | 108.47 ms | 100.08 ms | 4/4 | 3,100 |
| Dense 4× | 0.40 mm | 4 | 564.27 ms | 544.79 ms | 3/4 | 48,748 |
| Large 8× | 0.40 mm | 4 | 989.47 ms | 778.49 ms | 4/4 | 195,148 |

Across all 38 pairs against the indexed build, **4,245,616 oriented triangles** had byte-identical XYZ doubles in original output order. Vertex counts, face counts, extraction attempts and signed volumes also matched. All timed full runs against the indexed baseline used the indexed path. The three stepped fixtures are related. Their smaller changes should be interpreted in light of run-to-run variability. See [default](tests/phase3/standard.csv) and [finer](tests/phase3/finer.csv) measurements.

## Reproduction

Use a Visual Studio Developer Prompt with .NET Framework 4.8 targeting assemblies or Linux with Mono and mcs. Python 3.9+ runs the harness and NumPy compares surfaces. Restore geometry3Sharp 1.0.324 or pass `--geometry PATH` for its net45 DLL. Run from the new source directory with the prior source unzipped beside it. Use fresh output paths.

```sh
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --test --cube 0.40
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-MarchingCubes --medium --repeats 8 --surfaces ../medium > medium.csv
python tests/compare_sdf.py ../medium/baseline ../medium/candidate --medium --repeats 8 --exact
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-MarchingCubes --stages mixed --repeats 8 --raw-grid medium.f32 > mixed.csv
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-MarchingCubes --stages coincident --repeats 8 > coincident.csv
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-MarchingCubes --repeats 6 --surfaces ../standard > standard.csv
python tests/compare_sdf.py ../standard/baseline ../standard/candidate --repeats 6 --exact
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-MarchingCubes --cube 0.40 --repeats 4 --surfaces ../finer > finer.csv
python tests/compare_sdf.py ../finer/baseline ../finer/candidate --repeats 4 --exact
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-optimized --medium --repeats 4 --surfaces ../pre-mc > pre_mc.csv
python tests/compare_sdf.py ../pre-mc/baseline ../pre-mc/candidate --medium --repeats 4
```

Measurements used Linux x64 on an AMD EPYC 9V74 with nine visible processors, Mono 6.12 and test-only WPF substitutes. Each build ran in a separate warm process. One warm-up per case preceded alternating measured rounds, with only one build active at a time. Medians and their ratios use unrounded times. Fixture creation, post-run comparisons and file I/O are outside the timers. The test harness increases timing precision only in temporary builds.

The production sources and benchmark compiled against .NET Framework 4.8 WPF references with ESAPI stubs. Actual Eclipse performance, WPF overhead, STL export, clinical fit, local thickness and dosimetric effects were not measured. A different surface may require touching-shell repair, geometry3Sharp fallback or additional extractions. The numerical agreement here establishes software regression coverage only.
