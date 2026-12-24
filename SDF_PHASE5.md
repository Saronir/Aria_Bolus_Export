# Phase 5 — signed distance grid construction

On the unmodified Bolus1_312 dummy, the median time to build the grid fell from **1.170 s to 0.263 s**. Median reconstruction time fell from **1.982 s to 0.944 s**. Eight of ten Phase 5 reconstructions finished in under a second. Every measured mesh matched the saved Phase 4 reference byte for byte.

## Settings for an exact comparison

Both builds used the same SDF settings, including `sdf_mc_serial_repair=true`. This existing Phase 4 option fixes the weld order on the dummy. It preserves the indexed serial result from the previous test. The supplied XML still defaults to false, so an installation with the default XML can still take the slower parallel geometry3Sharp fallback and produce different welds. See [Phase 4](SDF_PHASE4.md) for the order checks. No new project setting is required for the grid optimization itself.

The incremental patch retains local XML and STL export settings. Build the x64 project including the new TriangleDistance.cs source. To reproduce the dummy comparison in the non-clinical host, keep SDF and HYBRID and use the following value for the existing XML element.

```xml
<sdf_mc_serial_repair>true</sdf_mc_serial_repair>
```

## Paired benchmark

Each build ran one warm-up per fixture. The runner then alternated which of two warm processes ran first, with only one reconstructing at a time. Values are medians in seconds. Ratios use the unrounded medians. The last two columns count the pairs in which Phase 5 was faster. CSV files identify Phase 4 as baseline and Phase 5 as candidate.

| Input | MC cube (mm) | Grid (s), 4 → 5 | Grid speedup | Total (s), 4 → 5 | Total speedup | Grid wins | Total wins |
|---|---:|---:|---:|---:|---:|---:|---:|
| [Bolus1_312](tests/phase5/bolus.csv) | 0.50 | 1.1702 → 0.2625 | 4.46× | 1.9824 → 0.9443 | 2.10× | 10/10 | 10/10 |
| [Curved slab](tests/phase5/medium.csv) | 0.50 | 1.1472 → 0.2532 | 4.53× | 1.4754 → 0.5569 | 2.65× | 4/4 | 4/4 |
| [reference](tests/phase5/stepped.csv) | 0.50 | 0.0756 → 0.0416 | 1.82× | 0.0941 → 0.0526 | 1.79× | 4/4 | 4/4 |
| [dense4](tests/phase5/stepped.csv) | 0.50 | 0.3435 → 0.1387 | 2.48× | 0.4467 → 0.2100 | 2.13× | 4/4 | 4/4 |
| [large8](tests/phase5/stepped.csv) | 0.50 | 0.4492 → 0.1075 | 4.18× | 0.5694 → 0.2316 | 2.46× | 4/4 | 4/4 |
| [reference](tests/phase5/stepped40.csv) | 0.40 | 0.0783 → 0.0370 | 2.11× | 0.1054 → 0.0680 | 1.55× | 4/4 | 4/4 |
| [dense4](tests/phase5/stepped40.csv) | 0.40 | 0.3526 → 0.1440 | 2.45× | 0.5319 → 0.3179 | 1.67× | 4/4 | 4/4 |
| [large8](tests/phase5/stepped40.csv) | 0.40 | 0.4401 → 0.1233 | 3.57× | 0.7553 → 0.4362 | 1.73× | 4/4 | 4/4 |

The dummy grid was 370 × 140 × 259. The voxel spacing and Gaussian sigma remained 0.50 mm, including in the 0.40 mm extraction controls. The HYBRID predictor used one subsample per axis, a 0.50 mm offset limit and 0.1% relative volume tolerance. The 4,496 input faces included the original overlapping pair. The input repair split two vertices. Both builds predicted 0.0087669869 mm, extracted 286,300 raw triangles in one attempt and welded 149 vertices, removing 298 triangles and filling no holes. The final volume was 64.72695256562408 cm³, a change of −0.04209785% from 64.75421269794166 cm³.

The ten measured dummy reconstructions ranged from 1.681 to 2.245 s for Phase 4 and 0.878 to 1.241 s for Phase 5. Phase 5 spent a median 0.421 s in the mesh solve, including 0.282 s in mesh preparation. Final checks took a median 0.147 s. These stages are unchanged and fluctuate between runs. Medians need not add to the total.

## What changed

- [SdfDistanceGrid.cs](SdfDistanceGrid.cs) computes each XY slice once. Phase 4 built a zero-width geometry3Sharp field for signs and first estimates, then revisited the padded triangle boxes. Phase 5 directly evaluates the same full band. It uses geometry3Sharp's projection predicate, shared-edge rule and normal direction for intersections. Each worker accumulates integer crossings in one reusable plane and applies the positive winding rule after the unsigned minimum, including negative zero and interior sentinel values.
- Each worker visits faces close to the current Z slice first, then checks the rest. An early small distance tightens the existing bounding-box rejection test. The squared X gap is reused across the Y rows of each face. The bucket order changes no band limits. Slice ownership avoids shared writes.
- [TriangleDistance.cs](TriangleDistance.cs) caches edge vectors, dot products and the inverse determinant once per triangle. It follows geometry3Sharp 1.0.324's choice of projected point or two candidate edges, preserves double arithmetic and applies the square root after choosing the smaller squared distance. Very small or invalid determinants use the pinned library calculation. The output still rounds to float before comparison.
- The field builder is shared with SDF deformation and hybrid correspondence. Their projection rules, the Gaussian filter, predictor, Marching Cubes, mesh repair and acceptance checks are unchanged.

## Verification

[Exact comparisons](tests/phase5/geometry.txt) include 38 timed pairs with 5,638,420 oriented triangles. All matched in original order. All 20 dummy outputs also matched the ordered XYZ double stream from the previous Phase 4 serial-reference test.

In 19 additional comparisons, `--verify-grid` checked the dimensions, origin, spacing, raw float samples, filtered float samples, final double-precision positions and ordered integer indices. All matched byte for byte. Three of these comparisons used the dummy, checking 13,416,200 samples at each stage, 143,003 vertices and 858,006 indices per run. Capture writes temporary snapshots outside the timed benchmark and deletes them after comparison.

Both [standard](tests/phase5/test.txt) and [0.40 mm](tests/phase5/test40.txt) suites passed. Each included 49,344 direct double-precision distance comparisons with geometry3Sharp and 1,031,846 bitwise sample checks over 35 grids. Fixtures include signed zeros, grid limits, translations, sparse IDs, nested and coincident components, reverse winding, and thin or degenerate triangles. The tests also cover extraction, repair and correspondence.

## Reproduction

Use the Phase 5 source folder with the unmodified Phase 4 source alongside. Restore geometry3Sharp 1.0.324 or pass `--geometry PATH` to its net45 DLL. Use Python 3.9+ and a Visual Studio Developer Prompt with .NET Framework 4.8 targeting assemblies, or Mono and mcs. NumPy is needed for compare_sdf.py. Supply the original dummy STL separately and use a fresh surfaces folder.

```sh
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --test --cube 0.40
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase4 --stl Bolus1_312.stl --serial-repair --verify-grid --repeats 2
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase4 --stl Bolus1_312.stl --serial-repair --repeats 10 --surfaces ../bolus5 > bolus.csv
python tests/compare_sdf.py ../bolus5/baseline ../bolus5/candidate --stl --exact --repeats 10
```

The verification command checks the warm-up as well as both repeats. For controls replace the STL argument with `--medium`, omit it for the stepped suite, or use `--cube 0.40` for the finer stepped suite. Use four timed repeats and a fresh directory for each. The thin box uses `--box` for verification only. The runner sets serial repair in a temporary configuration for **both** builds.

Input SHA-256 `f52e39317977beb2d16ff84a5eafb1ba63383953d8370250adfb86c1f077a5fb`.

The benchmark ran on Linux x64, nine visible AMD EPYC 9V74 processors, Mono 6.12 and optimized C# with test-only WPF substitutes. Timings cover the reconstruction call, excluding reading or writing an STL, independent output comparisons, ESAPI and UI overhead. The project also compiled against .NET Framework 4.8 WPF references and ESAPI stubs. Windows/Eclipse timing and clinical accuracy, including local thickness and fit, remain unverified. Repeat the exact checks when changing runtime or library version.
