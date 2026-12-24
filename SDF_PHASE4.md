# Marching Cubes repair and geometry checks

Phase 3 ran Marching Cubes twice when a single tiny triangle prevented initial validation of an otherwise closed indexed surface. Phase 4 keeps that surface when it can establish that the original extraction and repair would preserve the same vertices and faces. A separate check still validates the final mesh and volume. The default settings retain the old geometry3Sharp path for uncertain cases.

## Results

On the controlled field, the entire extraction including cleanup fell from **1.988 s to 0.488 s**. The generation step accounts for most of the gain. Both builds removed 298 faces, welded 149 vertices, filled no holes and returned 286,002 faces. For the full box reconstruction, median wall time fell from **3.140 s to 1.479 s**.

| Synthetic workload | Phase 3 | Phase 4 | Speedup | Faster pairs |
|---|---:|---:|---:|---:|
| [Controlled field, complete extraction](tests/phase4/fallback.csv) | 1.988 s | 0.488 s | 4.08× | 6/6 |
| Marching Cubes alone in the controlled field | 1.330 s | 0.070 s | 19.07× | 6/6 |
| [Thin box, full reconstruction](tests/phase4/box.csv) | 3.140 s | 1.479 s | 2.12× | 6/6 |
| [Unmodified slab, full reconstruction](tests/phase4/medium.csv) | 2.025 s | 1.980 s | 1.02× | 2/4 |
| [Stretched slab, guarded default](tests/phase4/near.csv) | 4.313 s | 4.138 s | 1.04× | 2/4 |
| [Stretched slab, optional serial repair](tests/phase4/optin.csv) | 4.420 s | 2.059 s | 2.15× | 6/6 |

The [geometry checks](tests/phase4/geometry.txt) found **zero displaced vertices** on both stable fixtures at a 0 mm comparison limit. Each of the six Phase 4 results matched all six Phase 3 results, including every oriented face and its multiplicity. Serial g3 also matched in original output order. Volume summation can differ in the last digits with parallel triangle enumeration. The unmodified slab and the order-sensitive slab under the default policy show no consistent timing benefit.

On the stretched slab both default builds used g3, with 16 welds and 285,972 faces. Comparing runs of Phase 3 against itself gave a maximum displacement of 0.00082731 mm. Comparing those Phase 3 runs against Phase 4 gave the same maximum. The one-to-one mapping preserved all oriented faces, but these coordinates are not identical. In a separate optional serial-repair experiment all six Phase 4 outputs matched serial g3 exactly. They differed from the parallel Phase 3 samples at two vertices by at most 0.00045616 mm. The tilted slab also matched the serial reference exactly. The two experiments use separate timing samples. The optional mode stays disabled by default.

### Clean controls

The [0.50 mm trials](tests/phase4/standard.csv) and [initial](tests/phase4/finer.csv) and [extended](tests/phase4/extended.csv) 0.40 mm trials measure complete reconstruction. The first three finer rounds were slower on all three fixtures by median, so nine more pairs were run. The table pools all twelve per fixture. At 0.40 mm the median full reconstruction was 5.6% slower on dense4 and 8.2% slower on large8. The corresponding Marching Cubes medians rose by 8.9% and 10.0%. Distance-grid times also varied even though that code was unchanged. These runs do not establish the cause of the slowdown.

| Fixture | Cube | Phase 3 | Phase 4 | Speedup | Faster pairs |
|---|---:|---:|---:|---:|---:|
| dense4 | 0.50 mm | 0.737 s | 0.702 s | 1.05× | 3/4 |
| large8 | 0.50 mm | 0.930 s | 0.925 s | 1.01× | 3/4 |
| reference | 0.50 mm | 0.123 s | 0.115 s | 1.08× | 3/4 |
| dense4 | 0.40 mm | 0.661 s | 0.698 s | 0.95× | 3/12 |
| large8 | 0.40 mm | 0.967 s | 1.047 s | 0.92× | 4/12 |
| reference | 0.40 mm | 0.137 s | 0.130 s | 1.06× | 6/12 |

Including the unmodified slab, the 52 clean pairs had byte-identical oriented XYZ triples in the same order (4,754,368 faces compared), identical vertex counts, signed volumes and attempt counts. The [default](tests/phase4/regression.txt) and [finer](tests/phase4/regression40.txt) suites passed, including all 256 cube masks, exact raw and repaired indexed arrays against serial g3, topology and order guards, and disabled repair. Production and test sources compiled against .NET Framework 4.8 WPF reference assemblies with ESAPI stubs. The local STL runner returned byte-identical output for both pairs on a binary reference STL. For the small box written by the project's ASCII exporter, all four cross-build comparisons matched exactly in vertex positions and oriented faces after repair.

## What triggers the second extraction

The pinned geometry3Sharp 1.0.324 crossing rule biases an intersection very close to a grid node when one endpoint's field value is within 1e−5 of the isovalue. With a 0.50 mm cube, three crossings on edges of the same corner can be only about 0.0000005 mm from that corner. The resulting face can fail the existing squared cross-product threshold of 1e−24. Phase 3 discarded the indexed mesh at the first failure and ran geometry3Sharp before attempting repair. One such face can trigger welding across the **whole** mesh, which explains how a single near-node event can lead to many more removals.

- The [controlled field](tests/FallbackField.cs) uses a 370 × 140 × 259 scalar grid, 352 × 8 × 191 inside nodes and a line of 148 near-level samples. Real extraction produces 147 close pairs and one triple. This yields 149 merged vertices and 298 removed faces. No mesh is altered to trigger the test. The field isolates extraction, conversion, preparation and validation. It bypasses distance construction and filtering.
- The [box](tests/MediumBolus.cs) measures the full HYBRID pipeline from a 140.4 × 4.25 × 119.358168 mm closed input. Its predicted isovalue is about 0.00853726 mm. A near-level corner produces four removals and two welds. The 287,232-face output has a −0.02278% volume change. A smaller box and its X/Y swap test the two possible order decisions.
- The curved [Phase 3 slab](SDF_PHASE3.md) is a clean control. Scaling its Y coordinates by 1.000001 creates the order-sensitive near-node case. A separate position-dependent tilt creates a harder case where even Phase 3 can vary between 144 and 145 welds and between 304,504 and 304,502 faces across parallel extractions of the same field.

These synthetic fixtures reproduce a failure mechanism and the observed repair counts. They cannot identify the precise trigger in an unsupplied Eclipse mesh.

## Safeguards

1. The extractor keeps the Phase 3 table, edge interpolation, comparison rules, rolling memory limit and exact-position collision check. Direction-sensitive ties and coincident crossings on different edges go to geometry3Sharp.
2. The validator can defer **only** tiny geometric triangles on a provisional indexed candidate. It checks all raw IDs and directed edge incidences before any removal. Every edge must occur twice with opposite directions. This protects against geometry3Sharp rejecting a third incident face. A provisional volume is never used for acceptance.
3. Both paths share the same cleanup, repair flags, hole limits, 0.001 mm weld tolerance in the supplied XML (0.0001 mm when omitted), orientation and final volume checks. The default path rejects possible slice-order conflicts early. At welding it checks the actual representatives, including candidates that do not share a triangle. Each displaced vertex must follow its representative in every Z slice that could introduce it, and there must be no other surviving point within tolerance. The original g3 implementation parallelizes Z slices and visits cells in Y, X and triangle-table order within each slice. These checks ensure the same winner under every such interleaving. A failed proof, a cap, or an unsuccessful repair sends the unmodified field back to g3.
4. The report labels attempts as `indexed`, `indexed stable repair`, `indexed serial repair` or `g3 fallback`. A reason follows the latter three. A fallback's generation and preparation times include work on the first candidate.

Keep **sdf_mc_serial_repair = false** for the guarded behavior. Missing settings also select false. An experimental true setting uses indexed traversal in serial g3 order for eligible repairs, including order-sensitive ones. This can select a different original point or change a weld count relative to a given parallel run. It never raises the tolerance or disables final checks. It does not switch unresolved g3 fallbacks to serial execution. It is intended for controlled comparisons where serial g3 is the chosen reference.

## Run on a local STL

Use a Visual Studio Developer Prompt with .NET Framework 4.8 targeting assemblies and Python 3.9+, or Linux with Mono and mcs. Restore geometry3Sharp 1.0.324, or pass `--geometry PATH` for its net45 DLL. NumPy is needed only for the comparison scripts. Run from the Phase 4 source folder with a separate unmodified Phase 3 source folder. Use new output directories.

```sh
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase3 --stl "raw-bolus.stl" --repeats 4 > local.csv
```

This reads a single-solid ASCII STL from the exporter or a binary STL in millimetres, reconstructs exact-coordinate vertex IDs, and lets each build prepare its input. The runner uses a temporary configuration and does not launch Eclipse. Without `--surfaces` it saves no output surfaces. If local retention is appropriate, add `--surfaces ../local-check` to save oriented XYZ triples, then run the following command.

```sh
python tests/compare_sdf.py ../local-check/baseline ../local-check/candidate --stl --repeats 4
```

Keep derived surfaces and reports in the same protected environment as the input. Binary STL coordinates have float precision. Export can change vertex order and duplicate handling. The closest reproduction is still a run on the original indexed input in the non-clinical host.

## Reproduce the synthetic tests

```sh
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --test --cube 0.40
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase3 --fallback --repeats 6 --surfaces ../fallback > fallback.csv
python tests/compare_welded.py ../fallback/baseline ../fallback/candidate --fixture fallback --repeats 6 --limit-mm 0
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase3 --box --repeats 6 --surfaces ../box > box.csv
python tests/compare_welded.py ../box/baseline ../box/candidate --fixture box --repeats 6 --limit-mm 0
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase3 --near-node --repeats 4 --surfaces ../near > near.csv
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase3 --near-node --serial-repair --repeats 6 --surfaces ../optin > optin.csv
python tests/run_sdf_benchmark.py --baseline ../Aria_Bolus_Export-SDF-phase3 --near-node --serial-reference --serial-repair --repeats 1 --surfaces ../serial > serial.csv
python tests/compare_sdf.py ../serial/baseline ../serial/candidate --near-node --exact --repeats 1
python tests/compare_welded.py ../optin/baseline ../optin/candidate --fixture near_node --repeats 6 --serial ../serial/baseline --limit-mm 0.001
```

The last command measures the sensitivity to parallel ordering. Its explicit 0.001 mm search radius is for that diagnostic only. The tool requires a one-to-one vertex map, oriented connectivity and multiplicity, and exact agreement with the serial reference when supplied. The default comparison threshold in compare_sdf.py remains 1e−8 mm. For the serial reference, the runner changes only the temporary baseline extractor's ParallelCompute setting in addition to timing precision. Those timings are excluded from speedups. Repeat the serial pair with `--tilted`, `--box` or `--fallback` in place of `--near-node` for the other fixtures. The stepped controls use the default suite with four rounds and separate three- and nine-round runs at `--cube 0.40`. The clean medium control uses `--medium --repeats 4`.

The benchmark uses two warm processes, one active at a time, one warm-up per fixture and alternating build order. It compares medians from identical inputs and XML, except where a serial reference is explicitly identified. Timings exclude fixture generation, file I/O, independent post-run comparisons, the UI and STL writing. The runner was Linux x64 with nine visible AMD EPYC 9V74 processors, Mono 6.12, geometry3Sharp 1.0.324 and test-only WPF substitutes. Windows/Eclipse runtime, patient fit, thickness and dosimetric performance remain unverified. Recheck traversal and equivalence assumptions before changing the pinned library.
