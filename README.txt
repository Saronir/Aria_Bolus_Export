Experimental SDF update for Aria_Bolus_Export (uploaded commit 868accc).

Copy the seven .cs/.xml files and optional .csproj into the project directory.
Back up local changes first. The supplied .csproj preserves the original ESAPI
reference paths and adds geometry3Sharp 1.0.324 via PackageReference, the two
new source files, and XML copying to the output directory. If keeping your local
.csproj, add GaussianFilter.cs and SDF_Reconstruction.cs as existing items,
install geometry3Sharp 1.0.324 in NuGet, and set param_config.xml to Copy if newer.
Build x64. Deploy the ESAPI assembly, geometry3Sharp dependency and XML together
subject to your site's ESAPI assembly loading and approval policies.
Keep original .sln and Properties/AssemblyInfo.cs. Review export_path.

Modes: None, Laplacian, Taubin, SDF. SDF is default; set sigma to 0 and
preserve_volume to false to measure reconstruction-only error. Then enable
Gaussian smoothing and volume correction. Target volume is original closed
mesh volume, not Structure.Volume. Tolerance 0.001 is relative (0.1%).
The offset is an isovalue search bound, NOT a maximum surface displacement.
The grid sample limit is a guard, not a guarantee of peak memory. The method
rejects open/degenerate/inconsistently oriented meshes and fails if volume
correction does not converge; it does not check all topological problems,
self-intersections, local thickness, surface distances, or dosimetry.
SDF uses original mesh, not direct CT contour interpolation. Original export
naming convention retained; identical filenames can overwrite existing STL.
Use distinct export paths or save baseline separately.

Not compiled in this environment (no ESAPI/WPF toolchain or NuGet assembly).
Validate API compatibility, build and commission on non-clinical synthetic
meshes before use; not clinically validated.
Library: https://www.nuget.org/packages/geometry3Sharp/1.0.324
Workflow: https://www.gradientspace.com/tutorials/2017/11/21/signed-distance-fields-tutorial
