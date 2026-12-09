# Hybrid scalar-field / mesh volume correction

Experimental non-clinical update to the refactored Aria Bolus Export SDF project.

## What changed

The original solver reconstructs and validates a mesh at c=0, calculates its
volume, and then uses the coarea derivative to choose further extraction
levels. Each trial entails Marching Cubes, WPF mesh conversion and preparation.
The hybrid solver predicts an initial level from the smoothed scalar field,
then uses the same validated mesh solver for the actual volume constraint.
It can avoid the zero-level extraction entirely, not just accelerate the
Newton derivative. All original extraction, mesh repair and validation
routines remain in place. The baseline solver starts at zero exactly as before.

```
Prepared mesh -> SDF -> Gaussian -> smoothed field psi
                                      |
                          HYBRID: field predictor
                                      |
                                  seed c
                                      |
                       Marching Cubes + mesh preparation
                                      |
                     measured volume within tolerance?
                         yes -> final checks -> STL
                         no  -> existing mesh Newton/bracket solver
```

The predictor never changes the field, uses an estimated volume as the
export acceptance test, or supplies signs to the mesh bracket. If a field
prediction is unavailable, use c=0. If a nonzero-seeded mesh solve throws
InvalidOperationException, restart once at c=0 with a fresh mesh bracket.
A failure of the baseline or of the final checks still prevents export.
The iteration limit applies to each mesh solve independently; a restart
can therefore increase the total number of attempted extractions.

## Mathematics and narrow-band implementation

For negative-inside field psi, the target is the volume of the prepared
input mesh (mm^3), not Structure.Volume. Approximate the volume using

    V_field(c) = integral H_e(c - psi(x)) dx
    V_field'(c) = integral delta_e(c - psi(x)) dx

with a compact, continuously differentiable regularization. For t=s/e,

    H_e(s) = 0                       if t <= -1
             1/2 + 3t/4 - t^3/4      if -1 < t < 1
             1                       if t >= 1
    delta_e(s) = 3(1-t^2)/(4e)       if |t| < 1, otherwise 0

The derivative is positive, and its units are mm^2. The half-width e is
`epsilon_voxels * sdf.CellSize`, in scalar-field units (nominally mm).
It is not a physical displacement limit after Gaussian filtering.

We use physical grid cells rather than assigning h^3 to every grid node.
With r subdivisions per axis, evaluate the trilinear interpolant at subcell
midpoints and assign each weight w=(h/r)^3. Let B be the set of sampled field
values in (-offset-e, offset+e) and N_full be the count below that interval.
For all c in [-offset,offset],

    V_field(c) = w * [N_full + sum_{b in B} H_e(c-b)]
    V_field'(c) = w * sum_{b in B} delta_e(c-b)

For a trilinear cell, the value is a convex combination of eight corner
values. If all corners are below the lower band, all r^3 samples contribute
exactly 1 for every candidate. If all corners are above the upper band, all
contribute 0. Such cells need no interpolation or sample storage. Other cells
are sampled once; the cache is reused for each field evaluation. The field
predictor also checks that the entire regularization band lies inside the
padded grid. If not, it skips prediction rather than truncating the indicator.

Use bounded Newton steps

    c_next = c + (V_target - V_field(c)) / V_field'(c)

with bisection if the slope/step is invalid or every third iteration. The
field convergence criterion is min(mesh tolerance, 0.0001). It is tighter
than the default mesh criterion so that root-solving error is not the dominant
error, but it does NOT constrain the systematic quadrature/extraction bias.
If no strict field bracket is found or the field iterations are exhausted,
return to the baseline. In particular, field failure is not proof that the
actual mesh target is unreachable.

## Source files

- `FieldVolumeEstimator.cs`: self-contained numerical estimator, cache,
  simultaneous volume/derivative evaluation, bounded root prediction.
- `SDF_Reconstruction.cs`: prediction after Gaussian filtering, `SolveMesh`
  extracted from original reconstruction routine with a configurable seed,
  restart and diagnostics. Final checked mesh volume is explicitly compared
  against the existing tolerance before return.
- `param_config.cs` / `param_config.xml`: new optional settings; old XML lacking
  them uses MESH. Supplied XML enables HYBRID for testing. All prior XML values
  are unchanged. If you implement IParam_config elsewhere, add its new properties.
- `.csproj`: compile the new class. No new runtime package dependencies.

## Configurations to benchmark

All options use the existing `sdf_preserve_volume`, `sdf_volume_tolerance`,
`sdf_max_iso_offset`, and `sdf_max_iterations`. When preservation is disabled
or the offset is zero, the field predictor is bypassed.

| Option | MESH baseline | HYBRID fast (supplied) | HYBRID refined |
| --- | --- | --- | --- |
| sdf_volume_solver | MESH | HYBRID | HYBRID |
| sdf_field_epsilon_voxels | 1.0 (ignored) | 1.0 | 0.25 |
| sdf_field_subsamples | 1 (ignored) | 1 | 3 |
| sdf_field_max_iterations | 12 (ignored) | 12 | 12 |

The refined setting is an example, not a universal optimum. r=3 uses up to
27 subcell samples per active cell, increasing predictor computation and
memory. The sample cap also limits the stored band (not total process memory);
if exceeded, the predictor is skipped. The field estimator does not accelerate
mesh preparation itself, initial SDF construction or Gaussian convolution.
Smaller epsilon is not always more accurate on a coarse grid. Different
Marching Cubes spacing, thin structures, curvature and topology can all change
predictor error. A successful prediction may still need mesh correction.

## Numerical verification (Python analogue)

`tests/synthetic_bolus_field.npz` is the synthetic, non-patient smoothed field
from the earlier visual atlas (h=0.5 mm, target=920 mm^3). It is not a clinical
case. The reference Python test checks the narrow-band sum against the full
quadrature, checks the analytic derivative with finite differences and tests
unbracketed prediction. Its mesh solver uses scikit-image Marching Cubes and a
simplified mesh fallback; it is not a g3 or C# runtime regression test.

| Mode | First c (mm) | First actual mesh error | Extractions | Final mesh error |
| --- | ---: | ---: | ---: | ---: |
| MESH | 0 | -4.51718% | 2 | +0.02848% |
| HYBRID fast | 0.0497433 | -0.31949% | 2 | +0.00033% |
| HYBRID refined | 0.0530738 | -0.03433% | 1 | -0.03433% |

The refined prediction saved one extraction in this example. Fast mode did
not save an extraction, although its initial error was lower. All final meshes
met the original 0.1% criterion. Refined mode cached 201,246 samples versus
11,856 for fast mode, so the extraction count alone is not a speed benchmark.
No Windows/ESAPI timing or C# compilation was performed here.

To reproduce the Python tests (numpy, scipy, scikit-image):

```bash
python -m pip install numpy scipy scikit-image
python tests/benchmark_predictor.py
```

Standalone C# numerical tests (Visual Studio Developer Command Prompt; no WPF,
Varian DLLs or NuGet dependencies needed for this test alone):

```bat
csc /nologo /optimize+ /out:FieldVolumeEstimatorTests.exe FieldVolumeEstimator.cs tests\FieldVolumeEstimatorTests.cs
FieldVolumeEstimatorTests.exe
```

These C# tests are included but were not executed in the Linux environment.
Build the actual solution in Release x64 and restore the existing geometry3Sharp
package. Deploy the XML beside the executing DLL as before. Check reference
paths and use a non-clinical test box. Keep the baseline STL separate, because
existing export naming can overwrite files.

## Performance validation

Run MESH, HYBRID fast and HYBRID refined on the same mesh and grid settings,
using separate output paths. Repeat at least several times after a warm-up.
Record total runtime, input preparation, SDF, Gaussian, field predictor,
mesh solve and final checks. Also record extraction attempts and rejections,
Marching Cubes/conversion/preparation breakdown per attempt, peak memory,
final volume error, local thickness and surface differences. Compare topology
and geometry, not just elapsed time. A faster method is useful only if it
passes the required local geometry and downstream dosimetric tests.

The report separates predictor time from mesh solve time, identifies the actual
seed used by the successful solve, and includes failed/restarted extraction
attempts in the total. A successful first predicted mesh has no mesh Newton
trials; its initial volume refers to that predicted mesh, not the zero surface.

This change is an experimental candidate optimization, not clinical validation
or a demonstrated wall-clock speedup. It does not add self-intersection,
local-thickness, patient conformity or dose validation.

## Mathematical reference

Long, Cai & Pan, *A conservative level-set method based on a posterior mass
correction preserving distance property for incompressible multiphase flows
simulations*, arXiv:2202.10275 (2022), https://arxiv.org/abs/2202.10275.
The scalar-field correction idea is inspired by level-set mass correction;
the compact cubic regularization, cell quadrature cache and hybrid fallback
are engineering choices in this implementation, not a direct port of the paper.
