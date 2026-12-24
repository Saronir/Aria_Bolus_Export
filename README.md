# Aria Bolus Export

Export segmented Eclipse structures as STL files. The Phase 8 example uses signed distance field reconstruction, a scalar distance kernel, HYBRID volume prediction and full-resolution binary output. This repository documents an experimental workflow for non-clinical dummy data.

**[Read the complete workflow](SDF_Guide.md)** · [Developer manual](SDF_Developer_Manual.md) · [Export benchmarks](SDF_PHASE8.md) · [XML settings](param_config.xml)

## First export

1. Open [the Visual Studio solution](Aria_Bolus_Export.sln). Restore geometry3Sharp 1.0.324, resolve the two local ESAPI references and rebuild for **Release x64** with .NET Framework 4.8.
2. Set an existing, writable dummy-only `export_path` in the supplied XML. Deploy `Bolus_Export.esapi.dll`, `geometry3Sharp.dll` and the checked XML together. Keep `sdf_stl_max_error_mm` at 0 for full resolution. Set `sdf_mc_serial_repair` to true to reproduce the worked repair order. The template leaves it false.
3. Open the dummy structure set and inspect **every segmented structure with “bolus” anywhere in its ID**. The script processes all matches. Run it from the test host. Check the SDF report for the active scalar kernel, actual file format, triangle count and repair details.
4. Check the dated export directory. Filenames include a structure ID and up to three trailing patient-ID characters. They can identify a case and collide on repeated runs. Keep trials separate and verify units, orientation, local shape and thickness independently.

The supplied Eclipse example reported **286,002 triangles, 14.30 MB and approximately 0.81 s** across instrumented stages. Export accounted for 0.293 s. The [paired export measurements](tests/phase8/summary.csv) describe separate local tests. A successful run and global volume agreement do not establish clinical suitability.

## Find the right document

| Task | Read |
|---|---|
| Build, configure, export, read the dialog, troubleshoot | [End-to-end guide](SDF_Guide.md) |
| Follow the SDF mathematics, guards and C# implementation | [Developer manual](SDF_Developer_Manual.md) |
| Choose a file format or test reduction | [Phase 8](SDF_PHASE8.md) and [readback measurements](tests/phase8/geometry.json) |
| Understand the volume predictor | [HYBRID volume solver](PERFORMANCE_UPDATE.md) |
| Understand earlier optimization decisions | [Grid and filtering](SDF_OPTIMIZATION.md), [indexed extraction](MARCHING_CUBES.md), [Phase 3](SDF_PHASE3.md), [Phase 4](SDF_PHASE4.md), [Phase 5](SDF_PHASE5.md), [Phase 6](SDF_PHASE6.md) and [Phase 7](SDF_PHASE7.md) |
| Compare other smoothing modes | [Correspondence](CORRESPONDENCE_MODES.md), [refinement](MESH_REFINEMENT.md) and [SDF–VCF hybrid](HYBRID_SDF_VCF.md) |

The historical reports preserve the configurations under test at the time. Phase 8 keeps Phase 7 scheduling and Marching Cubes improvements. ReleaseSIMD and System.Numerics.Vectors are no longer required. Only the SDF reconstruction route uses the Phase 8 binary and reduction settings.

## Verify a change

Run the [regression harness](tests/run_sdf_benchmark.py) for solver changes. Use the [export benchmark](tests/run_sdf_export.py) and [binary geometry checker](tests/measure_export.py) for serialization changes. Sections 10 and 11 of the guide walk through these commands and distinguish the small bundled fixture from the original dummy.

[License](LICENSE.txt) · [Third-party notices](THIRD_PARTY_NOTICES.txt)
