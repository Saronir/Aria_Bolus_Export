# Phase 8 | Scalar reconstruction and fast SDF export

Use **Release | x64**. The scalar distance kernel retains the Phase 7 work queue and Marching Cubes traversal. The project no longer has a ReleaseSIMD configuration or a System.Numerics.Vectors dependency. Restore geometry3Sharp 1.0.324, resolve the local ESAPI references and rebuild. Deploy the rebuilt script with the usual dependencies and the intended XML beside it. Choose a separate test export directory and preserve site-specific settings, including any ASCII precision patch.

## Choose a file size

The supplied XML selects binary STL for SDF. To reuse an older XML, add or update these two elements inside `<params>`. Missing format settings retain ASCII compatibility.

```xml
<sdf_stl_format>BINARY</sdf_stl_format>
<sdf_stl_max_error_mm>0</sdf_stl_max_error_mm>
```

- **Fastest local export** — Leave the error setting at 0. All faces, their order and their winding are retained. Standard binary STL uses single-precision coordinates. The setting 0 disables simplification, and float rounding is still checked.
- **Smaller files** — Try 0.025 for the error setting. This enables experimental reduction on an export copy, with rounding included in the distance budget. The error setting accepts 0 through 0.5 mm. It sets a geometric budget, so the retained face count varies. The dimensions, position, SDF sampling and Gaussian smoothing settings stay unchanged.
- **Original text output** — Set the format to ASCII. This always uses the original full mesh and ignores reduction. Other smoothing modes still use the existing ASCII path.

Keep `sdf_mc_serial_repair` set to true to match the dummy benchmark and the indexed serial repair shown in the Eclipse runs. The template retains the Phase 7 default of false, which allows parallel fallback on order-sensitive repairs. Leave the site setting unchanged for apples-to-apples comparisons.

After saving, look for **distance kernel scalar** and **STL BINARY**. The first lines show the actual file's triangle count, volume, decimal MB, preparation and write times and any fallback. The reconstruction section gives the values before serialization. Same-day exports can replace a file with the same name. The SDF writer stages a temporary file in the destination directory and moves or replaces it after closing. An I/O or replacement error is reported to the caller. An existing destination requires filesystem support and permissions for replacement.

## Observed Eclipse export

The [start-to-finish guide](SDF_Guide.md) and [developer manual](SDF_Developer_Manual.md) explain the successful Bolus1 run. The dialog shows Release x64, four logical CPUs, four workers, the scalar distance kernel and indexed serial repair. A single mesh extraction produced 286,002 accepted triangles. The full binary output contained the same count and reported 14.30 MB, 64.72695 cm³ and 12 adjusted vertices.

| Interval | Reported time |
|---|---:|
| Preparation, grid, filtering, solve and final checks | About 0.52 s |
| Binary preparation | 0.042 s |
| File writing, close and publication | 0.251 s |
| Total reported work | About 0.81 s |

The 0.293 s export includes both export rows. The 0.257 s slice wall time is already part of the 0.28 s grid interval. This single observation excludes some script and UI overhead. The headless medians below use another runtime and local storage, so the observed Eclipse run cannot establish an Eclipse speedup relative to ASCII.

## Dummy bolus results

The Phase 7 scalar and Phase 8 solvers matched byte for byte on both runtimes for all 13,416,200 raw samples, all filtered samples, 143,003 ordered vertices, 858,006 indices and the legacy ASCII export within each runtime. The reconstructed volume was 64.726952566 cm³ against a repaired input of 64.754212698 cm³. The 370 × 140 × 259 grid used 0.50 mm spacing, cube size and Gaussian sigma, HYBRID and the 0.1% volume tolerance.

| Export | Triangles | MB on .NET 8 | Median .NET 8 | Median Mono | Largest sampled surface gap | Change vs repaired input |
|---|---:|---:|---:|---:|---:|---:|
| Phase 7 ASCII | 286,002 | 81.81 | 1,054.0 ms | 4,521.9 ms | Reference mesh | −0.04210% |
| Full binary | 286,002 | 14.30 | 45.4 ms | 148.6 ms | 0.00000738 mm | −0.04210% |
| 0.010 mm | 196,352 | 9.82 | 96.3 ms | 312.8 ms | 0.004975 mm | −0.04348% |
| 0.025 mm | 171,330 | 8.57 | 93.6 ms | 255.5 ms | 0.012273 mm | −0.04611% |
| 0.050 mm | 157,610 | 7.88 | 92.0 ms | 246.7 ms | 0.032427 mm | −0.05228% |
| 0.100 mm | 146,504 | 7.33 | 90.7 ms | 264.8 ms | 0.054199 mm | −0.06523% |

Full binary saved 82.5% of the bytes and was 23.2 times faster than ASCII on .NET 8. At 0.025 mm, the file used 40.1% fewer triangles and 89.5% fewer bytes than the ASCII baseline. Binary write time fell from 18.7 to 9.9 ms with this reduction, but preparation increased from 27.1 to 83.4 ms. Stage medians need not add to the total median. Compare the total export time on the actual destination share.

One fixed reconstruction per process. The benchmark compiles the supplied Phase 7 checkout's ASCII writer in a separate namespace and passes the same mesh to all six exporters. Each ran once for warm-up, then in alternating forward and reverse order for nine .NET 8.0.21 rounds and five Mono 6.12 rounds. The four-CPU affinity was 0–3 on Linux x64, AMD EPYC 9V74, optimized C#, headless WPF substitutes, tiered compilation off. Timing includes export checks, reduction if requested, serialization, closing the local file and any replacement. It excludes reconstruction, user interaction and independent geometry measurements. The OS can cache writes. These are local measurements. Windows, Eclipse and a network share can differ.

[Summary](tests/phase8/summary.csv) · [All .NET 8 rounds](tests/phase8/net8.csv) · [All Mono rounds](tests/phase8/mono.csv) · [Independent checks](tests/phase8/geometry.json)

### Comparing input shape and export precision

A planar section through the supplied dummy illustrates two separate effects. For each triangle straddling Z = −3.82 mm, linearly interpolate its edge intersections with the plane and take the smallest X over all intersections. The input STL gave −29.6168678 mm. The double-precision reconstruction gave −28.79306029 mm and the full binary readback gave −28.79306039 mm. The shift in the left extent of this slice was about 0.824 mm during reconstruction and about 0.00000010 mm during serialization.

The extrema can occur at different Y values. This one-dimensional comparison measures the section extent. It does not measure matched-point displacement, wall thickness or a global maximum surface distance. The table above isolates serialization and reduction by using the reconstructed double surface as the reference.

## What changes in a file

1. The exporter copies the checked SDF mesh into arrays. `StlQuantization.cs` rejects merged positions, nonfinite conversion, displacements over 0.0001 mm and degenerate or strongly rotated faces. For difficult faces it tries one adjacent representable float on one axis and checks every incident triangle. It allows at most 128 problem faces. Straight nearest rounding inverted 12 thin faces on this dummy. With 12 adjustments the full binary file had zero inversions, the same ordered connectivity, a minimum face-normal cosine of 0.99836, and maximum vertex displacement 0.000007619 mm. All five binary files matched byte for byte between .NET 8 and Mono.
2. `StlReduction.cs` optionally removes centers of independent patches with 4–12 neighbors in two passes. Each fan projects onto the same simple polygon as its replacement. The shared height range above the local plane bounds the separation on the patch in either direction. Per-pass maxima add to the rounding displacement. Remaining vertices stay fixed. Checks constrain orientation, new diagonals (at most three cube widths), near-folds across the boundary and the shape of new triangles. An early 0.050 mm experiment folded over a thin face despite passing volume and incidence checks. The added boundary and sliver guards protected this region in the repeat tests.
3. `SdfStlExport.cs` checks signed volume against the reconstructed mesh and, with preservation enabled, the repaired input. Full binary inherits the checked incidence and verifies uniqueness and face orientation after rounding. A reduced candidate receives a fresh edge, winding, area and volume check. A rejected reduction keeps full binary. Failed binary checks restore the original ASCII mesh. The writer recomputes normals on the serialized geometry and writes 1,024 records per block. Binary STL occupies exactly 84 + 50 × face count bytes.
4. Each final file was read back independently. All had one closed, consistently oriented component with Euler characteristic 2, no split vertex fans, zero degenerate triangles and no incorrect normal directions. The VTK tests detected no intersections between triangles with no shared vertex and no nearly 180° shared-edge folds. These offline tests use floating point and can miss intersections between faces sharing a vertex. The production exporter does not run a global intersection search.
5. Distances are measured from the pre-export double mesh, in both directions, at all vertices, face centroids, 20° crease midpoints and 16,384 area-weighted samples. All 16,384 sampled inward normal rays had matching material intervals for each file. At 0.025 mm, the 95th percentile absolute chord-length change was 0.00440 mm and the maximum was 0.02642 mm. The 0.050 mm setting reached 0.15301 mm on one chord. A surface-distance budget does not bound thickness changes along grazing rays. These are experimental checks on dummy geometry. They establish neither clinical fit nor local thickness accuracy.

## Reproduce

From the project root, use a Visual Studio Developer Prompt with Python, C# 7.3 and .NET Framework 4.8 after NuGet restore. The benchmark reads a local STL, the project XML and an optional Phase 7 folder. Select a new output folder. Omitting `--baseline` compares with the current legacy ASCII writer. To test on Linux, use Mono with mcs and add `--dotnet8` for the .NET 8 runtime. Supply `--geometry path/to/geometry3Sharp.dll` if necessary.

```text
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --test --cube 0.4
python tests/run_sdf_benchmark.py --baseline ../phase7 --stl ../dummy.stl --serial-repair --verify-grid --verify-export
python tests/run_sdf_export.py --baseline ../phase7 --stl ../dummy.stl --out export-check --rounds 9 --serial-repair
```

The optional independent readback requires NumPy, SciPy and VTK. Check `timings.csv` for fallbacks first. Supply only binary candidates to this command.

```text
python tests/measure_export.py --intersections export-check/reference.xyz64 export-check/full.stl export-check/compact010.stl export-check/compact025.stl export-check/compact050.stl export-check/compact100.stl > geometry.json
```

The runner stores meshes locally. Use dummy data and verify binary STL import, units, orientation, thickness and fit in the intended downstream workflow before relying on it. The project compiled using .NET Framework 4.8 WPF references and ESAPI stubs. The full test suite ran on .NET 8 and Mono with 0.50 and 0.40 mm cube sizes. A separate user-supplied Eclipse report confirms one successful full binary export. Compact output in Eclipse and downstream import were not established by that report.
