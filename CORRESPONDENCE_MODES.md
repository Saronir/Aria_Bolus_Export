# Correspondence-preserving smoothing (v3)

Experimental, non-clinical Aria Bolus Export update. Clean baseline: December 9
`Aria_Bolus_Export-SDF-hybrid.zip`. December 10's adaptive-envelope, direct
mesh-distance, adaptive extraction, local refinement, Hausdorff certification
cache and local projection systems are removed, not simply disabled. The
December 9 `SDF` reconstruction with `MESH` or `HYBRID` volume solver remains;
its field creation and trilinear gradient are now shared helpers. The old SDF
manual and performance guide describe that reconstruction branch, not the new
modes. The new XML supersedes today's XML: do not merge old `LOCAL` or
`sdf_surface_*` settings back in.

## Select a mode

```xml
<smoothing_method>SDF_DEFORMATION</smoothing_method>
<max_displacement>0.30</max_displacement>
<sdf_volume_tolerance>0.001</sdf_volume_tolerance>
<deformation_projection_iterations>8</deformation_projection_iterations>
<deformation_volume_iterations>12</deformation_volume_iterations>
<deformation_max_step>0.10</deformation_max_step>
```

To benchmark the cheaper method change only `smoothing_method` to
`VOLUME_CONSTRAINED_TAUBIN`. The existing `smoothing_iterations`,
`smoothing_strength` and `expansion_strength` control that method. All three
modes always enforce original-mesh volume and `max_displacement`, even if
`sdf_preserve_volume` is false (that switch controls the old SDF reconstruction
only). `deformation_max_step` controls SDF projection and volume correction, not
individual Taubin Laplacian passes. The SDF deformation mode uses the existing
`sdf_voxel_spacing` and `sdf_gaussian_sigma`. It ignores cube size, the hybrid
predictor and isovalue-offset search. Zero sigma or zero maximum displacement
skips deformation; zero Taubin iterations returns unchanged geometry for VCF. In hybrid mode, each stage can be disabled independently. See HYBRID_SDF_VCF.md.
All three modes now share the geometry-preserving preparation described in MESH_REFINEMENT.md. The old geometry-changing SDF repair is still not used.

## Algorithm

1. Validate the raw input, optionally separate one unambiguous four-face edge,
   and split long edges on the original triangles. Check closed edges, vertex fans,
   winding and signed volume. Store the refined mesh as fixed reference. The
   raw face geometry and raw target volume are preserved. Reject coincident used
   output vertices (STL reconnects by position).
2. Calculate a desired position array:
   - SDF_DEFORMATION: create a sampled SDF, Gaussian-filter it and evaluate the
     trilinear value and analytic gradient at original vertices. Up to eight
     bounded Newton-like steps `-phi*grad(phi)/|grad(phi)|^2` move toward the zero
     level, with a per-vertex residual-reducing line search. Skip unused vertices.
     Near-zero gradients, a saturated ball or stalled projections are normal;
     smoothing is allowed to be incomplete. No Marching Cubes or spatial
     nearest-triangle queries occur during vertex deformation.
   - VOLUME_CONSTRAINED_TAUBIN: reuse the original constrained Taubin smoother
     with its contraction and expansion passes and cumulative displacement cap.
     No SDF construction, Gaussian filter or extraction is performed.
   - SDF_VCF_HYBRID: project the refined vertices using the SDF, optionally
     attenuate the displacement by `hybrid_sdf_weight`, then run the same
     Taubin passes from those positions while retaining the fixed reference.
     Perform volume correction only after both stages. See HYBRID_SDF_VCF.md.
3. Clamp all desired positions to fixed spheres around the original positions.
   The working radius is smaller than the hard limit by at most 1e-8 mm for
   double arithmetic; the final hard limit is not increased. There is no
   grid-dependent envelope margin.
4. Calculate the exact signed triangular mesh volume (fixed translated origin,
   compensated sum) and analytic per-vertex gradient. Let `n_i` be the
   normalized volume gradient, `g_i=|grad_i V|`, `w_i` one third of incident
   face areas. Move along `n_i`, solving the linearized problem
   `min sum(w_i*u_i^2)/2`, `sum(g_i*u_i)=target-current`. The interval for each
   `u_i` comes from the quadratic intersection of the line with the fixed
   sphere: `u = -b +/- sqrt(b*b-c)`, where `b=(v-v0) dot n` and
   `c=|v-v0|^2-r^2`. Intersect with the per-step limit. Bisection on a scalar
   multiplier gives `u_i=clamp(lambda*g_i/w_i,lo_i,hi_i)`. If the required
   linearized volume is outside the attainable range, take the bounded change
   toward it. Recompute the exact volume; backtrack if the trial does not
   improve volume or fails the face guard. Signed volume supports either
   globally consistent winding.
5. If the desired mesh has poor faces or the volume steps stall, reduce the
   original desired displacement by factors 1/2, 1/4, ..., 2^-16. Accept the
   first candidate meeting all numerical guards; reject if none do. This is a
   bounded conservative fallback, NOT a maximization of smoothing quality.
   Volume can be matched by nearly reverting to the original, so inspect the
   retained fraction and RMS displacement in the report. The report flags
   effectively unchanged output; a nonzero displacement is not proof of useful
   smoothing. The fallback does not assume volume varies monotonically.
6. Validate final indexed mesh and hard displacement bound, volume tolerance,
   absence of exact coincident used vertices, and face area/orientation guard.
   If the aggregate winding is negative, reverse every output triangle's
   winding (geometric connectivity and triangle correspondence unchanged).
   Export only after success. ASCII vertex coordinates use round-trip format.

## Surface-distance proof

Every reference triangle `a,b,c` has a corresponding triangle `a',b',c'` with
all three original-to-output vertex displacements bounded by `delta`. For any
barycentric weights `u,v,w >= 0`, `u+v+w=1`, the displacement of the corresponding
points is `u(a'-a)+v(b'-b)+w(c'-c)`. The triangle inequality bounds its norm by
`(u+v+w)*delta=delta`. The reference is an exact subdivision of the original geometric surface in exact arithmetic. The correspondence works in both directions, so the
symmetric Hausdorff distance is at most the maximum corresponding vertex
movement. The report gives this upper bound, not the actual Hausdorff distance.
It is conservative: tangential displacement can use the budget without changing
surface distance by that much. No geometry-changing cleanup follows the bound.
The guarantee pertains to the in-memory piecewise-linear surfaces; independently
verify serialization/import, printer geometry and physical bolus tolerances.

## Source map

- `SmoothedDistanceField.cs`: shared SDF build, filter and grid metadata.
- `TrilinearField.cs`: trilinear value + analytic physical gradient; reused by
  the old reconstruction derivative.
- `SdfVertexDeformation.cs`: bounded per-vertex implicit-surface projection.
- `ConstrainedTaubinSmoother.cs`: unchanged December 9 Taubin routine.
- `CorrespondenceGeometry.cs`: anchor balls, blending and face guard.
- `MeshVolumeGradient.cs`: exact signed volume and gradient, area weights.
- `CorrespondenceVolumeCorrector.cs`: shared constrained scalar solve and fallback.
- `CorrespondenceSmoother.cs`: entry point, validation, timing and reporting.

## Limitations and verification

This is experimental code. Preparation supports only one narrow shell-separation case and cannot recover lost features. Closed-edge and vertex-fan checks and local normal/area guards do not prove absence of global self-intersections, proper nesting
of shells, local bolus thickness or patient contact. Aggregate signed volume
assumes a consistently oriented valid solid, not arbitrary overlapping surfaces.
SDF guidance is limited by the refined vertex density and sampled gradient;
stepped features may remain. Taubin can also preserve stair steps or produce
uneven smoothing on irregular meshes. The hard 0.3 mm and 0.1% tolerances are
engineering examples, not clinical acceptance criteria.

`python tests/test_correspondence.py` (NumPy) checks the signed volume gradient
against finite differences, expansion/contraction with both windings, fallback
and barycentric bounds, and trilinear gradient in physical units.
`python tests/benchmark_predictor.py` retains the old independent predictor test.
Both were run in Linux. These are numerical analogues, not execution of C#.
For standalone C# numerical tests on Windows, from a Developer Command Prompt:

```bat
csc /nologo /optimize+ /r:WindowsBase.dll /r:PresentationCore.dll /out:CorrespondenceTests.exe TrilinearField.cs CorrespondenceGeometry.cs MeshVolumeGradient.cs CorrespondenceVolumeCorrector.cs tests\CorrespondenceTests.cs
CorrespondenceTests.exe
```

You may need full paths to the .NET Framework 4.8 reference assemblies. The
native tests and ESAPI project were not compiled in this environment. Restore
geometry3Sharp 1.0.324, set your local ESAPI reference paths and build Release
x64. Copy the updated XML beside the executing DLL (the project now uses Copy
if newer). Verify `export_path`. Use the updated ZIP in a new directory or apply
the refinement patch against the supplied `Aria_Bolus_Export-correspondence-clean.zip` source;
merely overwriting a folder will leave stale files behind. Do not delete your
local modifications before backing them up. The patch is not guaranteed to
apply if you changed the source or paths locally.

Test both new modes on the same non-clinical bolus; preserve separate outputs
because legacy export naming can overwrite files. Compare candidate and volume
correction timings, maximum displacement, retained fraction, RMS displacement,
visual smoothness, topology, global intersections, thickness and contact against
an independent geometry checker. No actual clinical runtime or speedup is claimed.
