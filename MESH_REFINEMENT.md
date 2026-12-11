# Geometry-preserving mesh refinement (correspondence v2)

Experimental non-clinical update to `Aria_Bolus_Export-correspondence-clean.zip`.
Applies to `SDF_DEFORMATION`, `VOLUME_CONSTRAINED_TAUBIN` and `SDF_VCF_HYBRID`. The old
`SDF`, `TAUBIN`, `LAPLACIAN`, and `NONE` execution paths are unchanged.

## Configuration

```xml
<mesh_refinement_enabled>true</mesh_refinement_enabled>
<mesh_max_edge_length>0.5</mesh_max_edge_length>
<mesh_max_refinement_passes>6</mesh_max_refinement_passes>
<mesh_max_triangles>150000</mesh_max_triangles>
<mesh_repair_nonmanifold>true</mesh_repair_nonmanifold>
<max_displacement>0.30</max_displacement>
<sdf_volume_tolerance>0.001</sdf_volume_tolerance>
```

All five new settings have these defaults if absent. The edge length is a
physical length in mm, not a grid size. The triangle cap applies when refinement
is enabled; an oversized input is rejected. A pass is skipped atomically when
its complete face count would exceed the cap. If a pass/cap stops refinement,
the last conforming reference is used and the unmet target is reported. No
partial or nonconforming splits are performed. Setting refinement false skips
subdivision, not the independently controlled shell separation or validation.
For a lower-cost first test, try 0.75–1.0 mm; compare with 0.5 mm. A smaller
edge length increases the number of vertices processed by smoothing and volume
correction. There is no runtime benchmark on Eclipse patient geometry.

## Algorithm

1. Check raw finite coordinates, indices, nondegenerate faces, and exact
   coincident used vertices. Compute signed raw mesh volume using a translated
   origin and compensated sum. Check closed edges and consistent orientation.
2. If edge validation fails and repair is enabled, reuse the existing narrow
   touching-shell splitter: exactly one balanced four-face edge, with the
   other edges valid and the four faces separable into two independent groups
   of two. Duplicate shared vertex IDs by shell component. Verify the ordered
   coordinates of every triangle are identical before and after repair.
   No hole fill, weld, vertex movement or face removal is allowed. Reject
   ambiguous topology or disconnected vertex fans. This is not a general
   nonmanifold repair; coincident seam positions are expected after splitting.
3. Mark all edges longer than the requested edge length. Each undirected edge
   is assigned exactly one midpoint, shared by both adjacent triangles.
   A parent with zero, one, two or three marked edges becomes one, two, three
   or four children respectively. For a two-edge split choose the diagonal
   maximizing the minimum child mean-ratio quality, `4*sqrt(3)*area/sum(l^2)`.
   The children tile their parent and retain winding. This is not full isotropic
   remeshing: skinny triangles can persist, and quality can decrease.
4. Repeat for at most the configured number of complete passes. Check vertex
   fans, signed volume, edge topology and geometry before freezing anchors.
5. For SDF deformation, construct the field from the coarse, possibly
   shell-separated mesh rather than the subdivided mesh (identical geometric
   surface in exact arithmetic). Sample and deform the refined vertices.
   For Taubin, use refined adjacency directly. Apply the same displacement cap
   and shared exact-volume correction as v1. Output is accepted only if the
   existing hard constraints, local face guards and exact distinct used-vertex
   checks pass. There are no post-smoothing connectivity changes other than
   possible global winding reversal.

The geometry-preserving preprocessing costs no surface-displacement budget in
exact arithmetic. The subdivision reference has the same surface and volume
as the original; a maximum corresponding vertex displacement of delta bounds
symmetric Hausdorff distance to that original surface by delta. Floating-point
roundoff and downstream STL import must still be independently verified.

## Important shell-separation limitation

Duplicating vertex IDs alone does not separate physically touching shells. The
SDF deformation field can move coincident reference positions identically;
if they remain coincident after smoothing and volume correction, the exporter
rejects them. Do not disable the final distinct-vertex check to bypass this.
Even separated vertex coordinates do not prove absence of intersections or
contact elsewhere. Independently check self-intersections, shell nesting,
local thickness, physical contact and dosimetric suitability before clinical
use. There is no guarantee of smoothing convergence or acceptable printability.

## Report and testing

`Correspondence solver v2` reports raw and refined triangle counts, passes,
stop reason, duplicated IDs, max edge length and minimum triangle quality before
and after refinement, preparation/smoothing/volume timings, volume error,
correspondence displacement and fallback retained fraction. Compare both modes
on the same non-clinical bolus and save separate output files.

`python tests/test_refinement.py` checks all 64 shared-edge patterns on a closed
tetrahedron, child containment, winding, vertex fans, volume, barycentric
bounds, repeated edge-length refinement, atomic cap and a synthetic example of
coordinate-preserving shell-index separation. This is a numerical analogue,
not execution of the C# repair routine. `tests/MeshRefinerTests.cs` is an
optional native integration test (temporarily include in project and call Run
from a separate non-clinical harness). Existing correspondence and predictor
Python tests are also retained. No native Windows compiler, ESAPI run, actual
bolus timing or clinical commissioning was available here.

Apply `Correspondence_Mesh_Refinement.patch` to the clean v1 baseline, or use the
full ZIP. Restore the existing geometry3Sharp package and local ESAPI references;
build Release x64, deploy the XML beside the DLL, verify export path. Do not
merge in the retired local-optimizer code or XML. Use separate export folders.
