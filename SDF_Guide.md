# Aria Bolus Export

**From an Eclipse structure to a checked STL**

This guide follows the Phase 8 signed distance field (SDF) workflow on a deliberately imperfect dummy bolus. It covers the Visual Studio build, the first export, the mathematics behind the result, and a repeatable comparison against the previous implementation.

The example uses **Release x64**, the **scalar** distance kernel, **HYBRID** volume prediction and **full-resolution binary STL**. The Eclipse dialog reports 286,002 triangles and 14.30 MB. The displayed reconstruction and export stages add up to about 0.81 s on four logical CPUs.

Experimental engineering workflow for dummy structures. A closed mesh and agreement in total volume cannot establish local fit, thickness, print quality or dose accuracy.

## 01 Build and deploy the script

Start with the complete Phase 8 solution, or apply the matching update to a clean copy of your earlier checkout. Save your local XML and reference settings first. Keep the earlier build and its exports in a separate directory so that you can repeat a comparison.

### Build in Visual Studio

1. Open `Aria_Bolus_Export.sln` in Visual Studio 2022 on Windows. The project is a C# 7.3 class library targeting .NET Framework 4.8. Install the .NET desktop build tools and 4.8 targeting pack if the framework references are unresolved.
2. Restore NuGet packages for the solution. Check that `geometry3Sharp` resolves to version `1.0.324`. Its DLL lives under `packages\geometry3Sharp.1.0.324\lib\net45`.
3. In the project's References, resolve `VMS.TPS.Common.Model.API.dll` and `VMS.TPS.Common.Model.Types.dll` against the ESAPI installation used by the test host. The relative paths in the project depend on the installation. The source package omits these proprietary assemblies.
4. Select **Release** and **x64** in Configuration Manager. Rebuild the solution. Use the output in `bin\x64\Release\`. Phase 8 removed the ReleaseSIMD configuration and its Vectors dependency.

### Deploy a matching set

Use the site's existing non-clinical ESAPI script location. Keep the three files below together. Preserve the site's normal method of resolving the VMS assemblies.

| File | Role |
|---|---|
| `Bolus_Export.esapi.dll` | Compiled entry point for Eclipse |
| `geometry3Sharp.dll` | Pinned mesh and geometry dependency |
| `param_config.xml` | Settings loaded beside the executing assembly at each invocation |

The project copies the XML only when it is newer. Inspect the actual deployed copy after every update. If several script folders exist, compare the built and deployed files with PowerShell.

```powershell
Get-FileHash .\bin\x64\Release\Bolus_Export.esapi.dll
Get-FileHash 'C:\TestScripts\Bolus_Export.esapi.dll'
```

> Replace the example path with the test deployment path. Equal hashes identify matching files. The run dialog confirms the build and kernel that actually executed.

## 02 Configure the first run

Create a fresh writable directory for dummy output. The script creates a dated subfolder, but the base directory must already exist. Replace the site-specific export path in the supplied XML.

### Settings used for the worked example

Edit these entries in the existing `<params>` root. Keep the remaining template values. Element names are case-sensitive. Replace existing entries because the reader takes the first matching element. Use a decimal point for numeric values. Even unused settings must parse correctly.

```xml
<export_path>C:\BolusTests\Phase8</export_path>
<smoothing_method>SDF</smoothing_method>
<sdf_voxel_spacing>0.50</sdf_voxel_spacing>
<sdf_cube_size>0.50</sdf_cube_size>
<sdf_gaussian_sigma>0.50</sdf_gaussian_sigma>
<sdf_preserve_volume>true</sdf_preserve_volume>
<sdf_volume_tolerance>0.001</sdf_volume_tolerance>
<sdf_max_iso_offset>0.50</sdf_max_iso_offset>
<sdf_volume_solver>HYBRID</sdf_volume_solver>
<sdf_mc_serial_repair>true</sdf_mc_serial_repair>
<mesh_weld_tolerance>0.001</mesh_weld_tolerance>
<sdf_stl_format>BINARY</sdf_stl_format>
<sdf_stl_max_error_mm>0</sdf_stl_max_error_mm>
```

**Serial repair is the deliberate override.** The supplied template leaves it off. Turning it on fixes the traversal order for eligible repairs on this dummy. The distance grid still runs in parallel.

### Migrating an older XML

| Element | Shipped XML | Absent or blank |
|---|---|---|
| `sdf_volume_solver` | HYBRID | MESH |
| `sdf_stl_format` | BINARY | ASCII |
| `mesh_weld_tolerance` | 0.001 mm | 0.0001 mm |
| `sdf_mc_serial_repair` | false | false |

The version tag is informational. Old settings can silently select different behavior. A tolerance of 0.001 is a relative volume error of 0.1%. The weld tolerance uses millimetres.

> Choose SDF as the smoothing method and HYBRID as its volume solver. SDF_VCF_HYBRID is a separate correspondence-preserving method with an ASCII output path.

## 03 Run the dummy in Eclipse

Open a non-clinical dummy case with an active patient and structure set. Check the entire list of structure IDs before invoking the deployed script through your site's Eclipse scripting menu.

### Which structures will be written?

The script visits **every structure** that has a segment and contains `bolus` anywhere in its ID, ignoring case. This includes `Bolus1` and `Old_BOLUS_Copy`. Selection highlighting and structure type do not restrict the loop. An empty match set produces no file or completion dialog.

### Follow one structure

1. The script copies positions and triangle indices from the structure's mesh. It works on this copy and leaves the Eclipse structure unchanged.
2. SDF reconstruction validates and prepares the input, generates a distance field, filters it and extracts a checked surface. The export step prepares and writes the chosen format.
3. Read the first lines of the SDF dialog after the save. Record the actual format, triangle count, volume, size and any fallback. Dismiss the dialog to continue to the next match.

### Locate the file

For a dummy ID ending in `312`, a structure called `Bolus1` produces the following path under the chosen base directory.

```text
C:\BolusTests\Phase8\YYYY-MM-DD\Bolus1_312.stl
```

The date comes from the host's local calendar. The suffix uses the last three patient-ID characters, or the whole ID if shorter. Structure names and suffixes can identify a case. Treat the output as identifiable and keep test exports separate.

> A second run on the same day can replace an existing file. Different IDs can share a suffix. Use a new base directory for each settings comparison. If a later structure fails, earlier files may already have been written.

### First-run checks

Look for **Build Release**, **64-bit**, **distance kernel scalar** and **STL BINARY**. On the worked dummy, the indexed serial repair path finished in one extraction. Other shapes can legitimately take a different path. Check the file that was actually saved before comparing geometry.

## 04 Prepare a closed input surface

The reconstruction starts with XYZ coordinates in millimetres. Each group of three indices gives an oriented triangle. The script keeps the original coordinate frame. It applies no recentering, axis swap or physical scale change during export.

### Compute the reference volume

Every undirected edge must have two incident faces traversing it in opposite directions. The checks also reject invalid coordinates, invalid indices, degenerate faces and negligible or nonfinite total volume. Using one fixed origin O, each triangle contributes a signed tetrahedron.

```text
u = A - O       v = B - O       w = C - O
Vtarget = abs(sum(dot(u, cross(v, w))) / 6)
```

The target is the absolute signed volume of the **prepared input mesh** in mm³. Divide by 1,000 for cm³. This is a mesh calculation independent of the contour volume a planning system might report.

### Repair only when needed

1. Check the original indexed mesh. If it fails, clean degenerate triangles and recheck. This cleanup can occur even when automatic repair is off.
2. With automatic repair enabled, test whether a single balanced four-face edge joins two otherwise separable shells. Duplicate its endpoints only when connectivity proves the split and the new mesh passes validation.
3. Try eligible planar convex hole caps. If needed, weld close coordinates, remove degenerate faces and recheck. A final bounded cap attempt can follow welding. Unresolved topology stops the export.

| Worked input | Interpretation |
|---|---|
| 4,496 triangles | Original dummy surface |
| 2 vertices duplicated | Two shells separated at their shared edge |
| 0 removed, welded or filled | No other input repair was needed |
| 64.7542 cm³ | Repaired target for the volume solver |

> The template allows small caps up to 10 boundary edges and 0.5 mm diameter. Its 0.001 mm weld threshold concerns nearby vertices. The correspondence setting `mesh_repair_nonmanifold` does not control this SDF repair.

## 05 Build and smooth the distance field

Near the surface, a signed distance field records negative distances inside and positive distances outside. The zero crossing represents the boundary. Filtering this field lets the algorithm build a new triangulation.

### Sample the mesh

After orienting the prepared mesh, the grid builder assigns complete XY slices to workers. Each slice checks nearby triangles, evaluates point-to-triangle distances within a narrow band and counts oriented ray crossings along X to determine the sign. Farther away, signed sentinel values stand in for exact distances.

The dummy used **370 × 140 × 259 = 13,416,200 samples**. A single float array occupies about 51.2 MiB. The filter, extraction and repair operations require additional memory. The 30,000,000-sample guard applies to individual estimates and allocations. It cannot predict total memory use.

| Control | At 0.50 mm | Effect of changing it |
|---|---|---|
| Voxel spacing | Field samples 0.50 mm apart | Halving spacing can require about eight times as many samples at fixed physical extent. |
| Gaussian sigma | One voxel | A larger sigma rounds corners more and can alter thin regions. Zero bypasses the filter. |
| Cube size | Same nominal spacing as the grid | Smaller cubes triangulate the interpolated field more finely. They cannot recover discarded detail. |

### Filter in three directions

The Gaussian radius is the ceiling of three times sigma divided by spacing. Here the radius is 3, so each pass uses seven normalized weights. The X, Y and Z passes alternate buffers and clamp samples at boundaries. The code rejects nonfinite values, an absent interior in the input grid or a filtered boundary that could intersect a permitted level.

> At Z = −3.82 mm, the leftmost X in the dummy section changed from −29.617 to −28.793 mm during reconstruction. Binary export changed that X by less than 0.000001 mm. The 0.824 mm difference measures a change in section extent. Thickness needs its own check.

## 06 Predict a level and extract a mesh

Gaussian filtering can change the volume enclosed by the zero surface. The solver varies the isovalue c of the filtered field. Increasing c expands the continuous region below the level. After filtering, one change in c can move different parts of the surface by different amounts.

### HYBRID predicts a starting level

The predictor samples the trilinearly interpolated field at subcell centres. It counts fully interior samples once and stores values near possible crossings. A smooth transition assigns fractional occupancy around the surface. A safeguarded field search estimates which level encloses the target volume.

| Quantity | Worked dummy |
|---|---|
| Target from repaired input | 64,754.2 mm³, rounded |
| Stored band samples | 438,440 |
| Field evaluations | 3 |
| Predicted level | 0.0087669869 mm |
| Estimated field volume | 64,754.2816 mm³ |
| Measured reconstructed volume | 64,727.0 mm³, rounded |

The estimate selects a starting point. Only a validated mesh can satisfy the volume test. MESH starts at zero. If prediction is unavailable, HYBRID can also start at zero. A failed nonzero seeded solve can restart at zero with a fresh search.

### Marching Cubes creates triangles

Eight corner classifications form one of 256 cell cases. The extractor interpolates crossed edges, reuses shared vertex IDs, and tracks two XY planes. It can skip inactive rows. If its fast path cannot preserve the required behavior, the program can regenerate the surface with geometry3Sharp, shown as **g3 fallback**.

On the dummy, 286,300 raw triangles included very small faces near grid nodes. The indexed serial repair welded 149 vertices and removed 298 faces, leaving **286,002 triangles**. Those changes preceded STL encoding.

> Three field evaluations required only one mesh extraction. The sparse search considered 641 of 143,152 raw vertices. The 149 welded vertices are the actual changes.

## 07 Check volume and write the file

### Accept or correct the surface

With preservation enabled, the solver tests the magnitude of the relative volume error against `sdf_volume_tolerance`. The report keeps the sign so that shrinkage and expansion remain distinguishable.

```text
signed change (%) = 100 × (Vmesh - Vtarget) / Vtarget
accept when abs(Vmesh - Vtarget) / Vtarget <= 0.001
```

The first mesh was about 27.26 mm³ below the target, a change of **−0.0421%**. Its allowed difference was about 64.75 mm³. The solver therefore needed zero Newton trials and zero fallback trials.

When correction is necessary, the program estimates the change in volume per unit isovalue from triangle areas and field gradients. It tries a bounded Newton step, then measured bounds, interpolation or bisection as needed. Invalid candidates cannot establish a volume bracket. If no acceptable candidate is found within the limits, reconstruction stops.

### Serialize a checked copy

| Stage | What the exporter checks |
|---|---|
| Float conversion | Unique positions, distance from each original vertex, nondegenerate faces and normal directions |
| Optional reduction | Local surface separation, orientation, new edges and triangle shape, followed by a new incidence and volume check |
| Final volume | Agreement with the reconstructed mesh and, when preservation is enabled, the repaired input |
| File write | Recomputed normals and complete records in a temporary file beside the destination, then a move or replacement |

The original solver mesh remains available. If reduction fails its checks, the writer keeps full binary. If binary rounding or its volume test fails, it uses the original ASCII mesh. A filesystem error is reported as a write failure.

### Verify the expected size

Standard binary STL stores 80 header bytes, a four-byte count and 50 bytes per triangle. For the full dummy, **84 + 50 × 286,002 = 14,300,184 bytes**. The following PowerShell check reads the actual length.

```powershell
(Get-Item -LiteralPath '.\Bolus1_312.stl').Length
```

Run it from the dated output directory. This checks file length only. Confirm geometry independently before interpreting the result.

## 08 Read the Eclipse report

The worked dialog shows one Release x64 run on four logical CPUs. Read the STL lines first, then the reconstruction section. A reduced file can have a different triangle count and volume from the pre-export mesh.

### Identify the result

| Displayed value | Meaning |
|---|---|
| STL BINARY, 286002 triangles | All accepted triangles were written. |
| 14.30 MB, 64.72695 cm³ | Size and volume of the serialized geometry |
| 7.6183E−06 mm, adjusted 12 | Largest reported rounding displacement and count of adjusted vertices |
| Indexed serial repair | The extractor handled the tiny triangles without a g3 regeneration. |
| Accepted indexed surface, unique XYZ | The final check reused validated connectivity and coordinate uniqueness. |

### Add only non-overlapping intervals

| Top-level interval | Displayed time |
|---|---:|
| Input preparation | 0.01 s |
| SDF grid | 0.28 s |
| Grid checks and Gaussian | 0.07 s |
| Field, extraction and correction | 0.16 s |
| Final checks | 0.00 s rounded |
| Export preparation and write | 0.293 s |

The rounded reconstruction stages total **about 0.52 s**. Export adds **0.293 s**, giving **about 0.81 s** of instrumented work. Script loading, ESAPI access, folder creation and dialog interaction are outside this sum.

### Avoid double counting

The grid includes 0.023 s setup and 0.257 s of slice wall time. Workers overlapped, so 1.027 s of summed slice time corresponds to about four active workers. The 0.16 s solve includes a 0.028 s predictor and a 0.127 s mesh solve. The 0.293 s export includes 0.042 s preparation and 0.251 s writing.

> The 0.00 s final check is rounded. The 0.251 s write includes closing and publishing the file. Neither value is a separate interval to add to the total.

## 09 Choose full or compact output

**Start with full binary.** It retained all accepted triangles and gave the shortest local export time. Try a 0.025 mm budget if file size or transfer time matters. Compare on the intended drive because simplification adds computation before the first byte is written.

### What the error setting means

With `sdf_stl_format` set to `BINARY`, a zero `sdf_stl_max_error_mm` disables triangle reduction. Binary coordinates still use single precision. For this dummy, naive rounding would have reversed 12 thin faces. The guarded conversion adjusted 12 vertices by one adjacent float step along a single axis and checked the incident faces.

With a positive budget of up to 0.5 mm, the reducer removes selected vertices in two passes and retriangulates the surrounding patches. It keeps surviving coordinates fixed and counts the float displacement toward the budget. A 0.025 mm budget limits the local surface approximation relative to the reconstructed mesh. It does not bound the earlier SDF smoothing or a thickness measurement.

### Local comparison on the same mesh

| Writer or budget | Triangles | MB | Export | Max sampled gap |
|---|---:|---:|---:|---:|
| Phase 7 ASCII | 286,002 | 81.81 | 1,054 ms | Reference |
| Full binary | 286,002 | 14.30 | 45 ms | 0.00000738 mm |
| 0.010 mm | 196,352 | 9.82 | 96 ms | 0.00497 mm |
| 0.025 mm | 171,330 | 8.57 | 94 ms | 0.01227 mm |
| 0.050 mm | 157,610 | 7.88 | 92 ms | 0.03243 mm |
| 0.100 mm | 146,504 | 7.33 | 91 ms | 0.05420 mm |

These are nine-run medians on Linux, .NET 8 and four logical CPUs, using local storage. Export includes preparation, checks and writing. The reference for surface measurements was the double-precision reconstruction. The Eclipse run in section 08 used a different host and destination.

> Full binary saved 82.5% of the bytes and ran 23.2 times faster than the earlier ASCII writer in this benchmark. The 0.025 mm file saved 89.5% of the bytes. Its extra reduction time made the local export about twice as long as full binary.

Set the format to ASCII to retain the legacy text workflow. The other smoothing methods also use ASCII. Changing format never changes physical units.

## 10 Reproduce the comparison

Run from the Phase 8 project root. On Windows, use a Visual Studio Developer Prompt with Python, the C# compiler and .NET Framework 4.8 references. Restore NuGet packages first. Keep the complete Phase 8 XML in the project root, including `sdf_mc_serial_repair`. Replace `../phase7` and `../dummy.stl` with the Phase 7 folder and raw input path. Quote paths containing spaces. Enter each Python command on one line.

### Check the implementation

```text
python tests/run_sdf_benchmark.py --test
python tests/run_sdf_benchmark.py --test --cube 0.4
```

These tests use bundled fixtures, including a smaller reference mesh. To reproduce the worked case, supply the original 4,496-face dummy STL. Previously exported SDF output would undergo another smoothing pass. The project archive omits the private dummy.

### Compare reconstruction byte for byte

```text
python tests/run_sdf_benchmark.py --baseline ../phase7 --stl ../dummy.stl --serial-repair --verify-grid --verify-export
```

The runner uses temporary builds and a shared configuration. It compares the lattice, raw and filtered samples, ordered vertices and indices, and legacy ASCII bytes. On the dummy, all 13,416,200 samples in each grid, 143,003 vertices and 858,006 indices matched. Binary precision and reduced connectivity need separate checks.

### Time all six export settings

```text
python tests/run_sdf_export.py --baseline ../phase7 --stl ../dummy.stl --out check --rounds 9 --serial-repair
```

Choose a new output directory. The runner reconstructs once, warms each path, then alternates forward and reverse order. Here the baseline option selects only the previous ASCII writer. The temporary runner uses the same in-memory surface for each mode.

Open `check/timings.csv` and inspect the format, face count and fallback fields. Compare median export times for each mode. Verify that every intended compact file actually used reduction. A fallback may have written a full mesh under a compact test filename.

> On Linux, use Mono and mcs. Add --dotnet8 for the .NET 8 execution path, and --geometry followed by the DLL path if the package is elsewhere. The historical four-CPU trials restricted process affinity to logical CPUs 0–3. The script itself does not enforce that limit.

## 11 Check the file independently

There are two different geometry questions. How much did SDF smoothing change the input? How much did exporting alter the reconstructed surface? Use the original mesh for the first comparison and the pre-export double mesh for the second.

### Read back the written files

The optional Python checker uses NumPy, SciPy and VTK 9.3 or later. It accepts binary STL or ordered XYZ64 triangle data. Check the format column in the timing file first and omit any ASCII fallback. Run the following as one command.

```text
python tests/measure_export.py --intersections check/reference.xyz64 check/full.stl check/compact025.stl > geometry.json
```

To inspect a real Eclipse binary, substitute its path for a candidate. Use a reference generated from the same raw input with matching reconstruction settings. A different input or repair order confounds the comparison. The JSON reports measurements for review. Successful execution alone is insufficient.

| Inspect | What the worked files showed |
|---|---|
| Topology | One closed, consistently oriented component, Euler characteristic 2 and no split vertex fans |
| Full binary | Same ordered connectivity, zero reversed face normals and maximum vertex shift about 0.00000762 mm |
| Intersections | No detected intersections among tested triangles with no shared vertex, and no flagged near-180° shared-edge folds |
| Compact 0.025 mm | Maximum sampled surface gap 0.01227 mm. Absolute chord change at the 95th percentile was 0.00440 mm, with a maximum of 0.02642 mm. |

### Interpret the limits

The surface check samples both directions at vertices, centroids, sharp-edge midpoints and area-weighted points. The chord check follows 16,384 inward normal rays and compares matched material intervals. Grazing rays can magnify small surface differences. The 0.050 mm trial reached 0.153 mm on one chord.

The offline intersection scan can miss some contacts involving shared vertices. The production writer does not perform this global search. Sampled distances and chords cannot prove bounds on every point.

> Open the saved file in the intended independent viewer or slicer. Confirm millimetres, orientation, extents, components and thin regions. Inspect cross-sections at sharp corners and both contact surfaces. Record any automatic repair or rescaling before comparing results.

## 12 Troubleshoot a run

Start with the first unexpected line in the dialog or the exception text. Change one setting at a time, preserve the original input, and write each trial to its own directory.

| Symptom | Check next |
|---|---|
| Build fails on a VMS or WPF type | Resolve both ESAPI assemblies for the host and the .NET Framework 4.8 targeting pack. Restore the pinned geometry package. |
| Still seeing ReleaseSIMD | Compare DLL hashes and check the folder Eclipse loaded. The current report says Release and distance kernel scalar. |
| No report or file | Confirm the patient and structure set, a segment, and an ID containing bolus. Check the deployed XML, existing base directory and permissions. |
| Unexpected ASCII or MESH | Check missing or duplicate tags and the selected smoothing method. Read the fallback reason at the top of the SDF report. |
| Mesh edge validation fails | Inspect open edges, winding and overlapping shells. The special split accepts a narrow two-shell case. Increasing weld tolerance can join separate surfaces. |
| No interior or boundary failure | Inspect source topology, thin features, grid spacing and padding. Reject a clipped or unresolved field. |
| Sample limit exceeded | Identify the field or extraction grid named in the message. Review physical extents and spacing before increasing memory limits. |
| g3 fallback | Read the extraction reason. Order-sensitive welding may require the library path. Hold the serial-repair setting fixed when comparing files. |
| Volume correction fails | Review rejected levels, target, offset and iteration budget. Preserve failed cases for inspection instead of automatically relaxing tolerance. |
| Write fails or seems slow | Check filename characters, temporary-file and replacement permissions, open files and available space. Compare identical settings on a local test drive. |

### Keep a useful run record

Save the input identifier or checksum, deployed DLL hash, configuration, runtime, CPU count, destination type, report, actual file size and independent results. Remove identifying strings before sharing. Separate first runs from warmed repetitions.

> A closed surface can still have the wrong thickness or shape. Stop a comparison if units, coordinate frame or the identity of the reference mesh are uncertain.

## 13 How the implementation evolved

The work began with a geometric problem. Smoothing the original vertices can preserve the mesh layout while retaining artifacts from a coarse triangulation. Reconstructing from a filtered distance field gives a new triangulation, so the project needed independent checks for volume, topology and surface change.

| Development step | What changed and why |
|---|---|
| Volume solver | HYBRID estimated the level on the field to avoid unnecessary mesh extractions. The checked mesh retained final authority. |
| Early grid and extraction | Band-limited distance work, buffer reuse, aligned cropping and cached edge IDs reduced repeated computation. |
| Phase 3 | Parallel grid checks, Gaussian passes, predictor preparation and indexed validation reduced median reconstruction from 2.441 to 1.662 s on a synthetic curved slab. |
| Phase 4 | Tiny triangles could force a second extraction. Indexed repair kept eligible surfaces and added the serial-order option for difficult welds. |
| Phase 5 | Direct signed slices and cached triangle arithmetic reduced dummy grid time from 1.170 to 0.263 s in the paired Mono trial. |
| Phase 6 | A sparse weld search and reuse of verified unique indexed surfaces reduced dummy reconstruction from 0.979 to 0.561 s in a separate comparison. |
| Phase 7 | Dynamic slice scheduling and faster Marching Cubes traversal survived. Wide SIMD helped one test host. The observed two-lane Eclipse run took longer than scalar on the grid. |
| Phase 8 | The project returned to scalar distances and added buffered binary output, guarded float conversion and optional local reduction. |

Keep each comparison within its own fixture, runtime, processor count and timing scope. Multiplying the ratios would mix different experiments.

### Where to read the implementation

Start with `Script.cs` and `param_config.cs`. Follow `SDF_Reconstruction.cs` into `SmoothedDistanceField.cs`, `SdfDistanceGrid.cs`, `GaussianFilter.cs`, `FieldVolumeEstimator.cs` and `FastMarchingCubes.cs`. The export path lives in `SdfStlExport.cs`, `StlQuantization.cs` and `StlReduction.cs`.

The project includes the mathematical developer manual, phase reports, benchmark CSV files and the independent geometry report. Use the project README to navigate them.
