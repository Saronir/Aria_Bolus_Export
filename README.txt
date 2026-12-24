Experimental Aria Bolus Export — SDF phase 8

The supplied param_config.xml now selects SDF. The HYBRID volume solver predicts
an initial isovalue, then checks the reconstructed mesh against the target
volume. The sample settings use 0.50 mm spacing, 0.50 mm cubes, 0.50 mm Gaussian
sigma and 0.1% relative volume tolerance. SDF can change surface connectivity
and has no per-vertex displacement bound.

Start with SDF_Guide.md for the complete workflow and README.md for the
project index. See SDF_PHASE8.md for export options and benchmarks. Release x64
uses the scalar distance kernel, Phase 7 grid scheduling and accelerated
Marching Cubes. ReleaseSIMD and the Vectors dependency have been removed.

The supplied SDF settings write binary STL with all triangles. Older XML
files without sdf_stl_format retain ASCII. Positive sdf_stl_max_error_mm
values opt into experimental reduction before binary output. The dummy
benchmarks use sdf_mc_serial_repair true. The supplied default remains false.
The SDF dialog reports actual STL size, timing and any fallback after writing.

SDF_PHASE7.md records the historical SIMD experiments.

See SDF_PHASE6.md for mesh repair, validation and runtime diagnostics.

See SDF_PHASE5.md for the distance-grid benchmark and byte-for-byte
grid and mesh checks.

See SDF_PHASE4.md for the Marching Cubes repair benchmarks and local
STL checks. The guarded repair path is enabled by default. Keep the optional
sdf_mc_serial_repair setting false to preserve parallel weld behavior.

SDF_PHASE3.md covers the medium slab benchmark, mesh preparation,
Gaussian filter, volume predictor and geometry checks. MARCHING_CUBES.md
covers the preceding indexed extraction and its fallback conditions.
SDF_OPTIMIZATION.md documents the preceding distance-grid optimization.
SDF_Developer_Manual.md covers reconstruction and PERFORMANCE_UPDATE.md covers
the volume solver. For the previous correspondence mode, set smoothing_method
to SDF_VCF_HYBRID and see HYBRID_SDF_VCF.md. All prior modes remain selectable.

For a non-clinical build, restore geometry3Sharp 1.0.324, check ESAPI references
and build Release x64 on Windows. Keep the XML beside the DLL. Set export_path
to an existing test directory and keep baseline exports separate to avoid
overwriting them. Back up any site-specific XML before updating.

One supplied Eclipse dialog documents successful full-resolution binary export
on the dummy in Release x64. Experimental use only. Global volume agreement
alone cannot establish local fit, thickness or dosimetric accuracy.
