PERFORMANCE UPDATE: See PERFORMANCE_UPDATE.md for the hybrid field predictor,
configuration, tests and benchmarking instructions. The older notes below
describe the refactored baseline before this update.

Experimental SDF update for Aria_Bolus_Export (uploaded commit 868accc).

Refactor of uploaded commit 2a7acd256e16b4c5471de9f8c1cbdd10b8ff34e0.
Read SDF_Developer_Manual.md for the complete algorithm and testing guide.

LaplacianSmoother.cs and ConstrainedTaubinSmoother.cs contain the two vertex
smoothing algorithms. MeshAdjacency.cs provides shared adjacency construction.
Mesh.cs retains the original IMesh methods as thin compatibility delegates.
The three new files are included in the supplied .csproj. The SDF algorithm,
Gaussian filter, configuration loader, dispatch and STL exporter are unchanged.
The XML now documents each parameter; all values remain identical.

Back up local changes. Open the supplied solution or add the three new .cs
files to your existing project. Restore geometry3Sharp 1.0.324 using the existing
packages.config and verify the ESAPI reference hint paths. Build x64 on Windows.
The supplied .csproj lists param_config.xml as Content, but does not set it to
copy automatically: copy the XML beside the executing DLL or configure Copy if
newer. Deploy the ESAPI assembly, geometry3Sharp dependency and XML together
subject to your site's ESAPI assembly loading and approval policies.
Review export_path. No Windows compilation or runtime regression was performed.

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
