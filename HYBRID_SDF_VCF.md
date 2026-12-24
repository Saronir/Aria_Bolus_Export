# SDF–VCF hybrid (experimental)

Baseline: `Aria_Bolus_Export-correspondence-refined.zip` (December 10).
This is a third correspondence-preserving mode, not the older `SDF` reconstruction
mode's `sdf_volume_solver=HYBRID` field predictor. The sample XML now selects
`SDF`. To evaluate this correspondence mode, set `smoothing_method` to
`SDF_VCF_HYBRID`. Existing SDF_DEFORMATION and VOLUME_CONSTRAINED_TAUBIN
remain available; the hard displacement limit, face guards, refinement and
volume-correction implementation are unchanged. No new dependencies.

## Settings

Merge these elements into the existing `<params>` root (do not duplicate existing elements).

```xml
<smoothing_method>SDF_VCF_HYBRID</smoothing_method>
<hybrid_sdf_weight>0.25</hybrid_sdf_weight>
<smoothing_iterations>100</smoothing_iterations>
<smoothing_strength>0.30</smoothing_strength>
<expansion_strength>-0.31</expansion_strength>
<max_displacement>0.30</max_displacement>
<sdf_voxel_spacing>0.50</sdf_voxel_spacing>
<sdf_gaussian_sigma>0.50</sdf_gaussian_sigma>
<sdf_volume_tolerance>0.001</sdf_volume_tolerance>
<deformation_projection_iterations>8</deformation_projection_iterations>
<deformation_volume_iterations>12</deformation_volume_iterations>
<deformation_max_step>0.10</deformation_max_step>
```

The only new parameter is `hybrid_sdf_weight`, default 0.25 if absent. It is
in [0,1]. It scales the bounded SDF displacement, not sigma or the hard limit.
0 bypasses SDF construction and reproduces VCF for otherwise identical settings.
1 uses the complete SDF deformation as the Taubin seed. Zero sigma also skips
SDF, leaving VCF. Zero smoothing iterations skips Taubin; weight 1 with zero
iterations reduces to SDFD. Zero max displacement skips both stages (existing
preparation and checks still apply). All three modes always enforce volume,
regardless of `sdf_preserve_volume`. SDF cube size and isovalue solver settings
are irrelevant to these modes. The existing refinement options remain in force.

## Mathematics and execution

1. Prepare the input once. Store the exact subdivision of the original surface
   as the reference vertices `r_i`, faces `F`, and original signed target volume.
2. Generate the sampled, Gaussian-filtered SDF once from the coarse mesh.
   Project each reference vertex toward its zero isosurface (SDFD). Let `d_i`
   be the resulting bounded positions. Form seed `s_i = r_i + w*(d_i-r_i)`.
3. Run the existing uniform-neighbour Taubin contraction and expansion pairs
   starting at `s_i`, not `r_i`. After each pair, project the result onto the ball
   centered at `r_i` with radius slightly below `max_displacement`. A single
   adjacency construction is used. Intermediate unexported half-passes are not
   independently capped, consistent with the original Taubin method.
4. Correct the signed volume once using the existing analytic gradient solver
   with those SAME anchors. The existing bounded amplitude fallback can still
   reduce smoothing severely; inspect the reported retained fraction.
5. Run the existing final displacement, face, distinct-vertex and volume guards
   before STL export. No Marching Cubes, additional SDF generation or
   nearest-triangle certification. The correspondence bound is a conservative
   symmetric Hausdorff upper bound, not a measured distance.

`ConstrainedTaubinSmoother.SmoothFrom(reference, initial, ...)` separates
initial positions and constraint anchors; it clones the inputs. The existing
`Smooth(mesh, ...)` delegates to that overload with the mesh's own positions.
`CorrespondenceSmoother` is the shared orchestrator. Its old bool overload
remains available; the script dispatch uses the new string overload. The
configuration interface includes `Hybrid_Sdf_Weight`. Diagnostics show weighted
SDF seed volume/RMS, Taubin pairs and time, combined desired volume, final
volume and displacement, and volume fallback. No new project references.

## Synthetic benchmark

Run `python tests/benchmark_sdf_vcf.py` with numpy, scipy, trimesh, matplotlib.
Uses the same irregular stepped 211 mm³ solid from the previous benchmark,
1,954 refined vertices / 3,904 faces, exact distance samples and a Python
analogue of projection, Taubin and the volume corrector. This is not a direct
C# or geometry3Sharp execution. The script checks zero-weight/zero-iteration
endpoints, the displacement cap, volume tolerance, endpoint face guard and
watertight indexed topology. It writes CSV, a comparison image and four STLs.

At sigma 0.5 mm, 100 Taubin pairs and 0.30 mm cap:

| Mode | Final mean original-crease angle | Volume error | RMS displacement |
|---|---:|---:|---:|
| SDFD | 62.06° | +0.000077% | 0.1573 mm |
| VCF | 22.19° | +0.00425% | 0.0858 mm |
| Hybrid w=0.25 | 22.06° | +0.00152% | 0.0929 mm |
| Hybrid w=0.50 | 23.96° | +0.01929% | 0.1037 mm |
| Hybrid w=1.00 | 29.85° | +0.08528% | 0.1201 mm |

A quarter-strength seed is a reasonable initial comparison, not an optimum or
clinical recommendation. The hybrid was comparable to VCF rather than clearly
superior on this particular test. At sigma 1 mm SDFD reverted almost entirely;
quarter-weight hybrid retained its full candidate blend (mean crease 24.09°).
Hybrid runs both stages, so it normally costs more than VCF; no Eclipse timings
were measured. Test on other synthetic shapes and representative non-clinical
bolus geometries before deciding whether SDF provides useful guidance.

## Build and test

Restore geometry3Sharp, verify local ESAPI DLL paths and export_path, build
Release x64, and deploy the XML next to the DLL. Use different export folders
for different modes to avoid overwriting. Apply the accompanying patch to the
refined baseline or use the complete ZIP. Back up local modifications first.
`tests/HybridSmoothingTests.cs` is an optional native test; temporarily include
it in the project and invoke Run() on a non-clinical test installation. It is
not part of production dispatch. The Windows/.NET Framework/WPF/ESAPI build
and native tests could not be run here. The Python numerical benchmark ran.
No global intersection, local thickness, patient contact, printability or
clinical/dosimetric validation is provided. Do not use clinically without
appropriate commissioning and approval.
