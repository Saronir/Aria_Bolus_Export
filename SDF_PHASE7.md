> Historical Phase 7 build notes. For the current scalar solution and STL settings see [SDF_PHASE8.md](SDF_PHASE8.md).

# Phase 7 — SDF grid scheduling, vector distances and Marching Cubes

With four logical CPUs, the full four-lane build reduced median reconstruction time on the unmodified Bolus1_312 dummy from **403.8 to 254.6 ms** on .NET 8. It finished first in all 12 pairs. The [scalar build](tests/phase7/core-all-scalar.csv) took 338.0 ms against its own 450.2 ms baseline on the same runtime. On Mono the combined scalar improvement was smaller, 822.2 to 799.3 ms, with 7 wins in 12 pairs. Windows and Eclipse have yet to be timed.

## Trying the historical Phase 7 builds in Eclipse

Use the Phase 6 incremental patch on your Phase 6 checkout or open the complete solution. Restore NuGet packages in Visual Studio. The two configurations target .NET Framework 4.8. Keep your existing ESAPI references, export path and STL precision settings.

| Configuration | What to deploy with the existing dependencies |
|---|---|
| **Release, x64** | The DLL from `bin\x64\Release`. This build includes the slice queue and Marching Cubes changes with the scalar distance kernel. |
| **ReleaseSIMD, x64** | The DLL and `System.Numerics.Vectors.dll` from `bin\x64\ReleaseSIMD`. NuGet restores System.Numerics.Vectors 4.5.0. Keep the dependency next to the script DLL. |

Use a non-clinical installation. The loader reads `param_config.xml` next to the running `Bolus_Export.esapi.dll`. Preserve the following value for the existing XML element in **both** builds when comparing this dummy.

```xml
<sdf_mc_serial_repair>true</sdf_mc_serial_repair>
```

The supplied default remains false, which retains the previous geometry3Sharp fallback for welds that depend on slice order. The parallel fallback can change weld representatives on this particular structure. The incremental patch leaves the XML untouched. For the timing comparison use SDF, HYBRID, 0.50 mm voxel spacing, cube size and Gaussian sigma, 0.001 mm weld tolerance and 0.1% relative volume tolerance.

The report should show `indexed serial repair` and `sparse weld candidates 641/143152`. Its new grid line identifies the worker limit and selected distance kernel.

- `SIMD (4 doubles)` indicates a wide hardware vector path. The runtime determines the width. The grid still handles short rows, partial blocks and degenerate triangles with the scalar implementation.
- `scalar (no wide SIMD)` indicates that the vector build selected the scalar path. Two-lane results were close to baseline in testing. The build requires hardware acceleration and at least four double lanes to use vector blocks.
- `scalar` indicates the ordinary Release or Debug build. In a four-CPU process the queue uses at most four concurrent slice workers. Grid time includes setup. Summed slice time counts overlapping intervals and includes time awaiting CPU scheduling.

### Two-lane Eclipse observation

On the four-logical-CPU test host the first ReleaseSIMD dialog showed hardware support, two double lanes and **zero** vector batches. Its scalar distance grid took 0.28 s. The two-lane experiment then reported 9,448,719 vector batches and 0.41 s for the grid. Each value comes from one run. These observations show which kernel executed, while the wide-vector benchmarks below concern a different host. Phase 8 retains the scalar distance path.

## Paired benchmark

The [summary CSV](tests/phase7/summary.csv) records stage medians, speedup ratios, win counts and total ranges. Each row below has its own Phase 6 comparison. All times are medians in milliseconds. MC measures generation only. The final columns report the ratio of total medians and how often the trial took less total time.

| Runtime | Change | Grid, 6 → trial | MC, 6 → trial | Total, 6 → trial | Speedup | Wins |
|---|---|---:|---:|---:|---:|---:|
| .NET 8 | [Slice queue](tests/phase7/core-schedule.csv) | 225.7 → 196.4 | 101.2 → 103.8 | 488.9 → 418.4 | 1.17× | 9/12 |
| .NET 8 | [SIMD distances](tests/phase7/core-simd.csv) | 220.1 → 122.3 | 105.1 → 102.0 | 456.1 → 365.8 | 1.25× | 11/12 |
| .NET 8 | [Marching Cubes](tests/phase7/core-mc.csv) | 222.8 → 227.6 | 114.3 → 56.7 | 443.4 → 413.4 | 1.07× | 9/12 |
| .NET 8 | [Queue + MC](tests/phase7/core-all-scalar.csv) | 198.3 → 186.1 | 85.6 → 38.5 | 450.2 → 338.0 | 1.33× | 12/12 |
| .NET 8 | [Queue + SIMD + MC](tests/phase7/core-all-simd.csv) | 206.1 → 105.6 | 83.2 → 41.0 | 403.8 → 254.6 | 1.59× | 12/12 |
| Mono | [Slice queue](tests/phase7/mono-schedule.csv) | 452.6 → 417.6 | 128.0 → 141.9 | 836.6 → 823.9 | 1.02× | 5/8 |
| Mono | [Marching Cubes](tests/phase7/mono-mc.csv) | 462.5 → 486.6 | 154.1 → 107.1 | 914.7 → 941.1 | 0.97× | 3/8 |
| Mono | [Queue + MC](tests/phase7/mono-all-scalar.csv) | 450.6 → 417.9 | 127.8 → 94.0 | 822.2 → 799.3 | 1.03× | 7/12 |

The three isolated .NET 8 comparisons improved the targeted stage by **1.15×**, **1.80×** and **2.02×**, respectively. The four-lane combined build ranged from 211.8 to 327.5 ms. The Mono MC-only runs illustrate the variability elsewhere in the pipeline. MC fell from 154.1 to 107.1 ms but the total rose from 914.7 to 941.1 ms. Ratios from separate runs do not multiply.

### Scheduling and vector width controls

| Runtime | Change | Grid, 6 → trial | MC, 6 → trial | Total, 6 → trial | Speedup | Wins |
|---|---|---:|---:|---:|---:|---:|
| .NET 8 | [Limit 2](tests/phase7/core-caps.csv) | 208.6 → 339.3 | 97.1 → 115.6 | 444.9 → 604.1 | 0.74× | 1/8 |
| .NET 8 | [Limit 3](tests/phase7/core-caps.csv) | 208.6 → 262.1 | 97.1 → 97.7 | 444.9 → 547.7 | 0.81× | 3/8 |
| .NET 8 | [Limit 4](tests/phase7/core-caps.csv) | 208.6 → 218.0 | 97.1 → 108.9 | 444.9 → 455.2 | 0.98× | 4/8 |
| Mono | [Limit 2](tests/phase7/mono-caps.csv) | 461.2 → 784.1 | 122.4 → 135.9 | 811.3 → 1124.0 | 0.72× | 0/8 |
| Mono | [Limit 3](tests/phase7/mono-caps.csv) | 461.2 → 528.8 | 122.4 → 130.1 | 811.3 → 894.7 | 0.91× | 2/8 |
| Mono | [Limit 4](tests/phase7/mono-caps.csv) | 461.2 → 484.2 | 122.4 → 130.4 | 811.3 → 842.5 | 0.96× | 3/8 |
| .NET 8 | [Two-lane trial](tests/phase7/core-two-lane-trial.csv) | 217.0 → 212.4 | 130.3 → 128.1 | 506.4 → 486.0 | 1.04× | 5/8 |

The limit sweep used Phase 6 with only `ParallelOptions.MaxDegreeOfParallelism` changed. Each runtime ran eight rounds of all four builds with rotated and reversed order. A fixed cap alone slowed grid generation. The Phase 7 queue distributes individual slices to reduce imbalance. The two-lane pilot used the same vector kernel before the width guard was added, with AVX2 disabled in the .NET 8 process. The shipped configuration uses the scalar kernel under those conditions.

### Measurement conditions

Linux x64 on AMD EPYC 9V74, process affinity restricted to logical CPUs 0–3. The runners reported four processors. All timed comparisons used the same unmodified dummy, geometry3Sharp 1.0.324, optimized x64 C# and headless WPF collection substitutes. Both executables in each comparison used the same runtime, either .NET 8.0.21 with tiered compilation off or Mono 6.12. The timing covers the reconstruction call. File I/O, UI, ESAPI and independent geometry checks are outside the timer. Each process ran one warm-up. The paired comparisons alternated which warm process went first, and only one reconstruction ran at a time. No measured outliers were removed.

## What changed

1. [SdfDistanceGrid.cs](SdfDistanceGrid.cs) separates setup, scheduling and plane evaluation. Each worker claims one Z index at a time and owns its reusable scratch arrays. The rasterization, per-sample triangle order and positive winding rule are unchanged. The worker count follows the visible CPU count and the number of planes.
2. The archived Phase 7 file `TriangleDistance.Simd.cs` handles adjacent X samples. It widens the current float distances, applies the original squared bounding-box test per lane, computes the barycentric projection and exact pair of edges in double precision, then rounds to float before the minimum update. Rejected lanes retain their old values. [TriangleDistance.cs](TriangleDistance.cs) remains the scalar reference and fallback.
3. [FastMarchingCubes.cs](FastMarchingCubes.cs) reads the original grid directly only when [AlignedExtractionField.cs](AlignedExtractionField.cs) can prove that the entire cropped lattice lies inside the interpolation domain. The four adjacent X rows bound the columns that could intersect the surface. Any intersected cube has at least one inside node. Keeping the cell left of the first such node and the cell at the last node preserves the same traversal order. Each rolling plane remembers the first vertex ID that could belong to it, so stale edge slots require no clearing. The coordinate hash still compares exact XYZ triples. Sampling, interpolation, fallback checks, weld order, repair and volume acceptance retain the Phase 6 rules.

## Geometry checks

The [geometry log](tests/phase7/geometry.txt) covers all 88 primary timing pairs. Both outputs in each pair matched the fixed serial reference in original triangle order, including winding. The 64 scheduling sweep outputs and 16 two-lane pilot outputs matched its SHA-256 digest as well. The dummy produced 143,152 raw positions and 286,300 triangles, then 149 welds and 298 removed faces. The result had 143,003 vertices and **286,002 triangles** with volume **64.72695256562408 cm³**. The input target was 64.75421269794166 cm³.

There were 47 additional byte comparisons, 27 on the dummy and 20 on other fixtures. Each dummy comparison checked the lattice, 13,416,200 raw signed floats, 13,416,200 filtered floats, every double XYZ and all 858,006 ordered integer indices. Nine also compared the complete ASCII STL including normals, with each build compared against Phase 6 on the same runtime. Floating-point text formatting can differ between runtimes. A separate check found identical raw positions, indices and per-slice offsets between Phase 6 and the wide SIMD build.

[Regression tests](tests/phase7/tests.txt) include all 256 cube masks, sparse rows, empty slices, exact thresholds, off-grid interpolation, touching shells, near-node welds, 44 signed grid fixtures and direct SIMD lane and tail checks. Both build configurations compiled against .NET Framework 4.8 WPF references with ESAPI stubs. These comparisons test numerical equivalence to Phase 6. Clinical fit, local thickness and surface accuracy remain unvalidated.

## Reproducing the comparison

Use the original Phase 7 source and its test runner for the SIMD commands below. Phase 8 removed the vector build, vector tests and `--simd` flag. The [current guide](SDF_Guide.md) uses scalar Release x64 throughout.

Use the Phase 7 folder with the unmodified Phase 6 sources alongside it. Supply the dummy STL separately. These Bash examples require Python 3.9+, Mono with mcs, the .NET 8 runtime on PATH and a restored geometry3Sharp 1.0.324 package. Pass `--geometry PATH` for a different location of the net45 DLL. Choose four CPUs allowed by your host and use a new directory for each set of surfaces.

```bash
base=../Aria_Bolus_Export-SDF-phase6
bench=(taskset -c 0-3 python tests/run_sdf_benchmark.py)
args=(--baseline "$base" --serial-repair --stl Bolus1_312.stl)
for change in schedule simd mc; do
    "${bench[@]}" "${args[@]}" --dotnet8 --phase7-only "$change" --repeats 12 \
        --surfaces "../out-$change" > "$change.csv"
    python tests/compare_sdf.py "../out-$change/baseline" "../out-$change/candidate" --stl --exact --repeats 12
done
"${bench[@]}" "${args[@]}" --dotnet8 --simd --repeats 12 --surfaces ../out-full > full.csv
python tests/compare_sdf.py ../out-full/baseline ../out-full/candidate --stl --exact --repeats 12
"${bench[@]}" "${args[@]}" --dotnet8 --simd --verify-grid --verify-export --repeats 2
"${bench[@]}" --dotnet8 --simd --test
"${bench[@]}" --dotnet8 --simd --test --cube 0.40
```

NumPy is needed for `compare_sdf.py`. Grid verification compares the warm-up and both repeats and deletes temporary captures. To rerun an isolated grid check replace `--simd` with `--phase7-only schedule`, `--phase7-only simd` or `--phase7-only mc`. The limit controls can be rerun individually with `--phase7-only cap2`, `cap3` or `cap4`. For a scalar run omit `--simd`. Omit `--dotnet8` to use Mono on Linux or .NET Framework from a Visual Studio Developer Prompt on Windows. On Windows call Python directly without taskset. Check the SIMD diagnostic before interpreting any vector benchmark. On .NET 8 setting `DOTNET_EnableAVX2=0` exercises the narrow fallback on the test CPU.

The reference input SHA-256 is `f52e39317977beb2d16ff84a5eafb1ba63383953d8370250adfb86c1f077a5fb`. The project includes synthetic controls and the logs. The dummy STL remains separate.
