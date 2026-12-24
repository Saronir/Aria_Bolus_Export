# Phase 8 developer manual for SDF reconstruction

Use the [end-to-end guide](SDF_Guide.md) for setup and a worked Eclipse run. This manual explains the numerical decisions in the C# implementation. The [Phase 8 export study](SDF_PHASE8.md) contains the file benchmarks, geometry measurements and reproduction commands.

**Scope.** Experimental use with dummy structures. A global volume check cannot establish surface fit, local thickness, anatomical alignment or dose accuracy. Changes that preserve global volume can still alter a small corner, a thin wall or a gap.

## 1. Follow one structure through the code

Build the solution for **Release | x64** using .NET Framework 4.8, C# 7.3 and WPF. Restore geometry3Sharp 1.0.324 through [packages.config](packages.config) and resolve the local VMS API and Types references. The [project file](Aria_Bolus_Export.csproj) lists each compiled source explicitly. The optimized assembly is `bin\x64\Release\Bolus_Export.esapi.dll`. Phase 8 uses the scalar distance kernel and multiple grid workers. The former ReleaseSIMD configuration and System.Numerics.Vectors package are absent.

The project copies [param_config.xml](param_config.xml) to the build output with `PreserveNewest`. Verify the deployed copy beside the executing assembly, including the existing base export directory. [Param_config](param_config.cs) parses invariant-culture numbers and requires the `params` root. It reads and checks settings for several modes before dispatch. A malformed value in an unused section can prevent startup. The XML version element is informational.

| Stage | Entry point | Result |
|---|---|---|
| Select and copy | [Script.Execute](Script.cs), [Mesh](Mesh.cs) | Private positions and triangle indices for each qualifying segment |
| Prepare | [SDF_Reconstruction.ReconstructForExport](SDF_Reconstruction.cs) and `Prepare` | Checked input and target volume in mm³ |
| Sample and filter | [SmoothedDistanceField.Create](SmoothedDistanceField.cs) | A filtered float grid, its origin and spacing, and an interpolated field |
| Predict | [FieldVolumeEstimator](FieldVolumeEstimator.cs) | Optional first level for HYBRID |
| Extract and correct | `SolveMesh` and `ExtractChecked` in [SDF_Reconstruction.cs](SDF_Reconstruction.cs) | Validated mesh at the best accepted isovalue |
| Serialize | [SdfStlExport.Write](SdfStlExport.cs) | A completed file, its measured size, timings and any fallback reason |

`Script.Execute` needs a structure set. It processes structures with `HasSegment` true whose IDs contain `bolus`, ignoring case. The code copies `Structure.MeshGeometry` into WPF collections on the script thread. Every three indices define a triangle, and their order fixes the normal direction. Coordinates pass through in the supplied XYZ frame in millimetres. The exporter applies no automatic rotation, translation, axis exchange or rescaling.

For `smoothing_method=SDF`, the entry point receives both checked volumes from `ReconstructForExport`. The public `Reconstruct` wrapper still returns the mesh and report to existing callers. Only the script initiates file export in this workflow. A reconstruction failure stops processing and includes the structure ID in the exception. Files from earlier structures can remain.

### Which settings belong to which method?

`sdf_volume_solver=HYBRID` selects a starting-level predictor inside SDF reconstruction. `smoothing_method=SDF_VCF_HYBRID` selects a different, correspondence-based smoother. SDF reconstructs connectivity from a scalar field, so its output has no one-to-one vertex correspondence with the input. The settings `mesh_max_triangles`, `mesh_max_edge_length`, `max_displacement` and `smoothing_iterations` do not control the SDF output mesh.

The remaining methods use the original ASCII export route. `NONE` copies the geometry. [Laplacian smoothing](LaplacianSmoother.cs) moves each vertex from p to p + λ(m − p), where m is the mean of its unique one-ring neighbours. Each pass uses the previous positions. [Constrained Taubin smoothing](ConstrainedTaubinSmoother.cs) uses a positive λ pass and a negative μ pass, then limits cumulative displacement from the original position. See [correspondence modes](CORRESPONDENCE_MODES.md) for `SDF_DEFORMATION`, `VOLUME_CONSTRAINED_TAUBIN` and the [SDF-VCF hybrid](HYBRID_SDF_VCF.md).

## 2. Establish the reference volume

The target is the absolute signed volume of the **prepared input mesh**. The algorithm does not read `Structure.Volume` to set this target. A repair can change the reference surface. Record the repair counts when comparing runs.

### Signed tetrahedra and edge incidence

For an oriented triangle with vertices a, b and c, subtract a common origin o from each vertex. Write u = a − o, v = b − o and w = c − o. The scalar triple product gives six times the signed volume of the tetrahedron with apex o.

$$
V_{\mathrm{signed}} = \frac{1}{6}\sum_{f} u_f \cdot (v_f \times w_f),
\qquad V_{\mathrm{target}} = |V_{\mathrm{signed}}|.
$$

`CheckedVolume` copies the WPF data to arrays. `CheckArrays` uses the first position as o to reduce coordinate magnitudes. It checks finite positions, index ranges, repeated IDs and triangle area, then accumulates volume and directed edge incidence. A squared cross-product norm at or below 10⁻²⁴ is degenerate. The indexed extractor can temporarily flag these raw faces for cleanup, but it cannot accept their provisional volume.

Each undirected edge has two endpoint IDs in ascending order. Its balance adds +1 for a traversal from low to high and −1 for the reverse. An accepted edge has exactly two uses and balance zero. One use indicates an open edge, three or more indicate a nonmanifold edge and two uses with equal direction indicate inconsistent winding. This test alone cannot detect every bad vertex fan or self-intersection.

The code rejects a nonfinite or essentially zero aggregate volume. It uses the absolute value **after** summation. Inconsistent orientations of disconnected shells can therefore cause cancellation. The conversion to geometry3Sharp reverses every triangle when the aggregate sign is negative. It does not determine the desired orientation separately for each shell. Volume is computed in mm³ and divided by 1,000 for cm³.

### Repair sequence

`Prepare` and `RepairInvalid` try the following operations in order, returning once a candidate validates.

1. Validate the indexed source directly. Distinct IDs at identical coordinates can carry topological meaning.
2. Remove degenerate faces and recheck if any were removed. This step is allowed even with `mesh_auto_repair=false`.
3. If the result is invalid and automatic repair is disabled, stop.
4. For input only, try separating two shells that share one balanced four-face edge. All other edges must have normal incidence. A breadth-first traversal through ordinary edges must split the four incident faces into two groups of two. Duplicate shared IDs by component while keeping positions and triangles geometrically fixed. SDF uses `mesh_auto_repair` here. The separate `mesh_repair_nonmanifold` setting belongs to correspondence preparation.
5. If enabled, cap eligible holes on the cleaned mesh. Boundary edges must form simple loops with a single incoming and outgoing edge per vertex. Each loop must meet the configured count and pairwise diameter limits, be strictly convex and lie within min(0.01 mm, 0.02 × diameter) of its plane. A fan closes the loop with winding opposite the boundary.
6. Weld the original source, remove degenerate faces again and recheck. If necessary, try bounded hole filling on the welded mesh and recheck.
7. If validation still fails, report the failed stages. No candidate with an unresolved edge defect supplies a target or an accepted volume.

At zero tolerance the weld matches equal coordinates. For positive tolerance a spatial index searches the current cell and its 26 neighbours for a retained point within the distance limit. The retained point becomes the representative. Merging distinct points can move incident faces, and competing representatives can make traversal order matter. The indexed extraction path has additional guards described in section 6.

## 3. Build the distance grid

Let h denote `sdf_voxel_spacing`, q denote `sdf_cube_size`, σ denote `sdf_gaussian_sigma`, and d denote `sdf_max_iso_offset`. All four use millimetres. For a point x near the surface S, the magnitude of the ideal signed distance φ(x) is the minimum distance to a point on S. Material has negative sign and the exterior positive sign. On a planar boundary at x = 0 with material at x < 0, φ(x) = x.

### Lattice and memory limits

[SmoothedDistanceField.Create](SmoothedDistanceField.cs) copies the prepared triangles into a geometry3Sharp `DMesh3` with the aggregate orientation corrected. A rejected triangle stops reconstruction. The exact-distance band must cover the filter support and the permitted level search.

$$
w = \max\left(3,\left\lceil\frac{3\sigma+d+2\max(h,q)}{h}\right\rceil+3\right).
$$

The code rejects w > 256. The shipped settings h = q = σ = d = 0.50 mm give w = 9 cells. [SdfDistanceGrid.Compute](SdfDistanceGrid.cs) pads the mesh bounding box by 2wh on each side, here 9 mm. It uses float arithmetic for the lattice origin, spacing and extents. For each axis the code divides the padded extent by h, truncates the quotient and adds one node.

The initial grid estimate along each axis is ceil(extent/h) + 2w + 10. The extraction estimate uses that estimate × h/q + 3. Products of the three dimensions are compared with `sdf_max_grid_samples`. The code separately checks the actual SDF dimensions before allocating the dense grid. The field predictor checks the number of stored transition samples against the same cap.

These checks limit sample counts. Memory also includes triangle data, worker arrays, Gaussian scratch and the mesh. At the default cap of 30 million samples, one float array occupies 120 MB. At fixed physical extent, halving h can increase sample count about eightfold. Padding changes the exact ratio.

### Per-slice work and sign

The flat index is `x + nx * (y + ny * z)`. X changes fastest. Grid point (i, j, k) is at the grid origin plus h(i, j, k). A worker owns one complete XY plane at a time and obtains the next Z index from a shared counter. The number of worker slots is min(nz, logical processor count). Workers reuse private scratch arrays.

The grid builder bins triangles in slabs of 16 Z planes, visits nearby faces first and rejects candidates whose squared bounding-box distance already exceeds the current squared minimum. [TriangleDistance](TriangleDistance.cs) caches terms for the projected barycentric calculation. A projection inside the triangle gives the point-to-plane distance. Outside, the code checks the appropriate line segments. Pathological inputs use the geometry3Sharp distance routine. Computation uses doubles and the stored distances are floats.

For each Y and Z pair the implementation projects faces onto the YZ plane and accumulates signed intersections along X using the geometry3Sharp edge tie rule. Positive running winding gives a negative distance. The initial far value is (nx + ny + nz)h. Samples outside the evaluated band can retain that signed sentinel, so the stored grid is unsuitable as a global distance map. The code rejects nonfinite samples or a grid with no negative samples. A thin region can fall between grid nodes.

## 4. Smooth the scalar field once

[GaussianFilter.Smooth](GaussianFilter.cs) converts σ to grid units s = σ/h using the actual stored spacing. At σ = 0 it returns the original samples. Marching Cubes still runs in SDF mode. For s > 0 the one-dimensional kernel has radius R = ceil(3s).

$$
K_k = \frac{\exp[-k^2/(2s^2)]}{\sum_{j=-R}^{R}\exp[-j^2/(2s^2)]}.
$$

At s = 1 the seven coefficients are approximately 0.0044, 0.0540, 0.2420, 0.3991, 0.2420, 0.0540 and 0.0044. The separable filter applies X, Y, then Z. At each boundary it clamps sample indices to the nearest valid node. Interior work scales as roughly 3N(2R+1) for N nodes. Two float buffers alternate roles. The last pass leaves its output in the scratch buffer and the grid adopts that buffer directly. Constant far-field intervals can be skipped when the kernel reproduces the same float exactly.

The resulting field ψ can round corners, shrink thin regions and join nearby surfaces. Its gradient magnitude may depart from one. The code checks all filtered values for finiteness. Boundary samples must be strictly above d when volume preservation is enabled and strictly above zero otherwise. The code stops if the requested level could reach the grid boundary.

The interpolated field uses the eight corner values of a grid cell. With fractional coordinates u, v, w, each corner contributes its value times the corresponding weights chosen from (1−u, u), (1−v, v) and (1−w, w). [AlignedExtractionField](AlignedExtractionField.cs) can crop the extraction domain around all potentially active samples and read the grid directly when q equals the stored spacing and all relevant lattice positions remain identical. Otherwise the extractor uses the general interpolated path. All correction trials reuse the same filtered field.

## 5. Predict the first extraction level

The surface is ψ(x) = c and its continuous enclosed region is ψ(x) ≤ c. Increasing c expands the sublevel set. The local normal motion is approximately Δc/|∇ψ| at a regular point. An isovalue limit therefore cannot serve as a geometric displacement limit.

`MESH` begins at c = 0. The supplied `HYBRID` solver can predict a different first level if volume preservation is enabled and d > 0. The predictor selects a starting point. Acceptance always uses an extracted and validated mesh.

[FieldVolumeEstimator](FieldVolumeEstimator.cs) integrates over (nx−1)(ny−1)(nz−1) cells. It subdivides each active cell into r³ equal subcells using `sdf_field_subsamples` for r, samples the trilinear interpolant at their centres, and uses a transition half-width ε = h × `sdf_field_epsilon_voxels`. Let t = (c−ψ)/ε. The regularized interior indicator H(t) is zero for t ≤ −1, one for t ≥ 1 and 1/2 + 3t/4 − t³/4 between them. For subcell samples i the estimator computes both the volume and its derivative.

$$
\widehat V(c)=(h/r)^3\sum_i H(t_i),
\qquad
\widehat V'(c)=\frac{(h/r)^3}{\varepsilon}
\sum_{|t_i|<1}\frac{3}{4}(1-t_i^2).
$$

The algorithm counts permanently interior samples once, skips permanently exterior samples and stores only possible transition samples. It uses the extrema of the eight corners to skip saturated cells. The reported band count refers to this stored subset, separate from the distance band's width w.

The predictor evaluates zero first, then the necessary endpoint if needed. With a strict bracket it attempts safeguarded Newton steps and uses bisection periodically or when a proposal is unsafe. Its relative stopping tolerance is min(`sdf_volume_tolerance`, 0.0001). The field iteration limit excludes the initial zero and endpoint evaluations. If the regularized band reaches the boundary, exceeds its storage cap or cannot yield a converged prediction, the mesh solve starts at zero. If a nonzero seeded mesh solve throws `InvalidOperationException`, the code retries once from zero with a fresh mesh bracket.

## 6. Extract and validate each candidate

[FastMarchingCubes](FastMarchingCubes.cs) classifies each cube's eight corners using the strict test ψ < c. The resulting mask indexes the [triangle table](MarchingCubesCases.cs). An edge shared by adjacent cubes has one vertex ID, identified by the starting lattice node and axis. Two rolling XY planes hold values and edge IDs. The extractor can skip portions of a row known to be outside.

For an ordinary crossing between points a and b with values p₀ and p₁, the fraction is t = (c−p₀)/(p₁−p₀) and the point is a + t(b−a). For values −0.2 and +0.3 mm at c = 0, t = 0.4. The crossing lies 0.2 mm along a 0.5 mm edge. Smaller q can refine the triangles representing the interpolated field. Detail lost to the original sampling or smoothing remains lost.

The implementation preserves the geometry3Sharp crossing rules. When the absolute endpoint-value difference is below 10⁻⁵ it uses the midpoint. For a single endpoint within 10⁻⁵ of c, it weights that endpoint by 0.999999. Otherwise it orders endpoints by ascending scalar value before interpolation. A direction-sensitive crossing, coincident XYZ crossings on distinct edges or a rolling-plane scratch estimate above 64 MiB can trigger the general extractor.

### What the extractor labels mean

- **Indexed** means the raw indexed mesh passed edge, area and volume checks. The code creates the WPF collections after array validation.
- **Indexed stable repair** means the raw surface had tiny faces and passed the raw edge checks. The repair path must establish a traversal-independent result when welding is needed. The default policy can reject an order-sensitive choice of representative.
- **Indexed serial repair** uses the serial geometry3Sharp traversal order on eligible indexed repairs when `sdf_mc_serial_repair=true`. Different ordering can change weld representatives or counts. This option leaves parallel distance-grid construction enabled.
- **g3 fallback** means the indexed result could not be accepted. The code runs geometry3Sharp Marching Cubes on the original field at the same c, converts the library result and independently calls `Prepare` with shell splitting disabled. Compact vertex IDs need no remapping dictionary. The serial repair setting does not force the library fallback to run serially.

For isolated tiny faces, `TryIndexedRepair` can restrict the spatial weld search to eligible vertices near grid nodes. `sparse weld candidates 641/143152` means 641 raw vertices were considered in that search. The worked example merged 149 vertices and removed 298 faces, leaving 286,300 − 298 = 286,002 triangles. Failure of the sparse shortcut allows the general repair logic. Traversal-dependent hole capping or failed validation can send the attempt to geometry3Sharp. Every accepted candidate must pass the mesh checks regardless of the route.

## 7. Correct volume using the measured mesh

Let V(c) be the absolute signed volume of a valid extracted mesh. `SolveMesh` accepts a valid candidate immediately when preservation is disabled. Otherwise its target is

$$
\frac{|V(c)-V_{\mathrm{target}}|}{V_{\mathrm{target}}}
\leq \text{tol}.
$$

The supplied tolerance 0.001 means 0.1%. A target of 20,000 mm³ permits a 20 mm³ difference. The report shows a signed percentage, so a negative value indicates a smaller result. If the first candidate lies within tolerance, zero mesh correction trials are needed even when the field predictor performed several evaluations.

### Why the Newton step uses a gradient

A small normal displacement ds changes ψ by approximately |∇ψ| ds. Moving a patch of area dA by ds changes volume by approximately dA ds. Integrating over a regular level surface gives the coarea derivative. The solver approximates it by centroid quadrature on the current best mesh.

$$
\frac{dV}{dc}=\int_{\psi=c}\frac{dA}{|\nabla\psi|}
\approx \sum_f \frac{A_f}{|\nabla\psi(m_f)|},
\qquad
c_{\mathrm{next}}=c+\frac{V_{\mathrm{target}}-V(c)}{V'(c)}.
$$

For face vertices a, b, e, the area is half the length of (b−a) × (e−a), and the centroid m is (a+b+e)/3. V′ has units mm². A true signed distance has unit gradient magnitude at regular points, making the integral equal to surface area. Smoothing changes the gradient. A weak gradient implies larger motion for the same level change.

[TrilinearField.TrySample](TrilinearField.cs) finds the centroid's grid cell and fractions u, v, w. For the X derivative take the differences p₁₀₀−p₀₀₀, p₁₁₀−p₀₁₀, p₁₀₁−p₀₀₁ and p₁₁₁−p₀₁₁. Interpolate the first and second pairs along v, then their results along w. Divide by h. The other two components follow by exchanging axes. This computes the analytic gradient inside the cell without storing three more grids.

A nonfinite area or gradient, an unavailable sample or a gradient magnitude below 10⁻⁶ invalidates the derivative estimate. The solver also requires a positive finite total. It caches the derivative until a better valid mesh replaces the current best.

**Worked Newton step.** Suppose the target is 20,000 mm³, V(0) is 19,600 mm³ and V′ is 3,200 mm². The proposal is +400/3,200 = +0.125 mm. If the new mesh measures 19,990 mm³, its absolute relative error is 0.05%, within the 0.1% limit. A measured 20,090 mm³ would narrow the high side of the bracket and require another trial.

### Bounds, fallbacks and stopping

For an initial extraction at c₀ outside tolerance, a zero permitted offset stops the solve. Otherwise only one endpoint has a measured mesh volume initially.

| Initial result | Lower bound | Upper bound | Known volume |
|---|---|---|---|
| Too small | c₀ | +d | V(c₀) at the lower bound |
| Too large | −d | c₀ | V(c₀) at the upper bound |

1. After a rejected candidate, try an interior midpoint between that level and the best valid level. Rejected candidates provide no sign information.
2. Otherwise consider Newton within the interval. Allow up to three unbracketed Newton trials. With a bracket, limit the number of trials before bisection. Reject steps outside the guarded interior or too close to the current level. The numerical guard is max(10⁻¹², interval width × 10⁻⁸).
3. Without a suitable step, measure the missing endpoint. When both endpoint volumes are known, use safe interpolation or bisection. A repeated level triggers a search for the widest untested interval.
4. Extract again from the same field. If extraction throws `InvalidOperationException`, the rejected candidate consumes one trial. Only a valid mesh can update the bracket. Replace the current best only on an improvement in absolute volume error.
5. Stop on tolerance. A measured extreme on the wrong side of the target, stalled interval or exhausted budget fails the solve. Each solve allows one initial extraction plus up to `sdf_max_iterations` correction trials. A permitted HYBRID restart has its own budget.

A failed solve cannot silently export its closest out-of-tolerance mesh. A successful indexed result with unique coordinates retains its validated signed volume. The general library result receives a fresh volume check. After an input shell split, that general path also validates a temporary exact-coordinate weld to test what could reconnect in STL. The solver checks the final tolerance when enabled and reverses triangle winding if the aggregate signed volume is negative.

## 8. Serialize the accepted mesh

[SdfStlExport](SdfStlExport.cs) works on an export copy. `ASCII` writes the original full mesh with [STL_Exporter](STL_Exporter.cs). `BINARY` first attempts a full-resolution representation. A positive `sdf_stl_max_error_mm` additionally requests reduction. The value zero disables removal of faces and still permits checked single-precision rounding.

### Float coordinates and error limits

[StlQuantization.TryRound](StlQuantization.cs) converts each used vertex once. It guards against merged positions, nonfinite values, shifts greater than 0.0001 mm, collapsed faces and changes in face-normal direction. It requires a positive normal dot product with cosine at least 0.998. If at most 128 faces need attention, it can try moving one rounded coordinate by one representable float step on one axis. Every affected incident face must pass. The report's adjustment count concerns rounding, separate from the earlier triangle cleanup.

For unchanged connectivity, use matching barycentric weights on the original and rounded triangles. Their displacement is a weighted sum of the three vertex displacements. The maximum vertex shift therefore bounds the surface displacement in both directions. This bound refers to the **accepted SDF mesh before export**. It excludes the earlier effects of input repair, smoothing and reconstruction.

### Optional patch reduction

[SdfStlExport.PrepareBinary](SdfStlExport.cs) subtracts rounding from the available budget. [StlReduction.Reduce](StlReduction.cs) attempts two passes with the remainder. Within a pass it chooses independent centre vertices with 4–12 neighbours. The old and new triangle fans must cover the same projected polygon. Both lie inside the height range of their shared patch, so the height range bounds their separation along the projection direction. The largest accepted range in each pass contributes to the total bound through the triangle inequality.

Surviving vertices keep their coordinates. It checks projection orientation, nearby folds, sliver quality and the length of new diagonals, limited to 3q. A final array check verifies face areas, edge incidence, winding and volume. These local checks cannot exclude every nonlocal self-intersection or bound the change in thickness along a grazing ray.

### Fallback and file handling

Both binary candidates must have positive volume and remain within the configured relative tolerance of the reconstructed mesh. When volume preservation is active, they must also satisfy the original prepared target. If reduction fails, the full binary is retained. If the full binary fails, including when rounding alone exceeds a positive budget, the original ASCII mesh is used. File errors propagate to the caller.

The binary writer recomputes normals from the coordinates it serializes. It writes an 80-byte header, a little-endian four-byte face count and 50 bytes per triangle. Each record contains twelve floats and a zero two-byte attribute field. A 286,002-face file occupies 14,300,184 bytes. STL does not enforce units or carry the ESAPI coordinate frame as structured metadata.

The path uses a dated directory under `export_path`, the structure ID and the final up-to-three patient-ID characters. Treat names and files accordingly. SDF writes to a temporary file in the destination directory, closes it, then moves or replaces the final path. A repeated same-day run can overwrite an earlier result. The SDF report appears after the successful file operation.

## 9. Interpret diagnostics without double counting

The worked example comes from one Release x64 Eclipse run on four logical processors. These numbers describe one dummy structure. The headless export medians in [the benchmark report](SDF_PHASE8.md) are a separate measurement.

| Additive stage | Displayed time | Includes |
|---|---:|---|
| Input preparation | 0.01 s | Validation, repair and conversion to DMesh3 |
| SDF grid | 0.28 s | Setup and parallel slice wall time |
| Grid checks + Gaussian | 0.07 s | Sample validation, filtering and extraction bounds |
| Field + extraction + correction | 0.16 s | Predictor, every solve attempt and any restart |
| Final checks | 0.00 s | Final acceptance and orientation, rounded to two decimals |
| Export | 0.293 s | 0.042 s preparation and 0.251 s writing, closing and publishing the file |

The first five displayed stages total about 0.52 s. Adding the export gives **about 0.81 s of instrumented work**. The rounded timers exclude parts of the script such as reading the ESAPI object, creating the directory and displaying the dialog. A displayed 0.00 s can mean a short, nonzero interval.

- **Grid concurrency.** Setup took 0.023 s and the slices took 0.257 s of wall time. The 1.027 s summed over slices overlaps in time. Dividing summed slice time by wall time gives approximately four concurrently active slices. This metric includes descheduling.
- **Prediction and solve.** The 0.028 s predictor and 0.127 s mesh solve are already inside the 0.16 s stage. The field estimate of 64,754.2816 mm³ at c = 0.0087669869 mm seeded one successful mesh extraction. The resulting 64.7270 cm³ mesh differed by −0.0421% from the 64.7542 cm³ prepared target.
- **Mesh detail.** The roughly 58 ms of Marching Cubes, 5 ms of conversion and 64 ms of preparation explain the initial extraction. The correction trace can include a failed seeded solve. Its extraction count spans all attempts. The Newton, fallback, rejected and gradient diagnostics marked successful solve only describe that final solve.
- **File detail.** The first lines describe the actual file. The later SDF section describes the pre-export result. Reduced files can have different face counts and volumes. The rounding and total error bounds concern only conversion and optional reduction.

## 10. Configuration and regression checks

| XML setting | Supplied value | Implementation detail |
|---|---|---|
| `sdf_voxel_spacing`, `sdf_cube_size`, `sdf_gaussian_sigma` | 0.50 mm each | Sample spacing, extraction cell and physical filter width are independent |
| `sdf_preserve_volume`, `sdf_volume_tolerance` | true, 0.001 | Global relative tolerance of 0.1% |
| `sdf_max_iso_offset`, `sdf_max_iterations` | 0.50 mm, 20 | Absolute level bound and mesh correction budget per solve |
| `sdf_volume_solver` | HYBRID | Missing setting uses MESH |
| `sdf_field_epsilon_voxels`, `sdf_field_subsamples`, `sdf_field_max_iterations` | 1.0, 1, 12 | Allowed ranges are 0.1–2, 1–3 and 1–100 |
| `sdf_max_grid_samples` | 30,000,000 | Also caps stored predictor samples |
| `mesh_auto_repair`, `mesh_fill_holes` | true, true | Govern the optional SDF repairs |
| `mesh_max_hole_edges`, `mesh_max_hole_diameter` | 10, 0.5 mm | Both limits apply |
| `mesh_weld_tolerance` | 0.001 mm | Omission uses 0.0001 mm. Allowed range is 0–0.01 mm |
| `sdf_mc_serial_repair` | false | The worked serial-repair run used true |
| `sdf_stl_format`, `sdf_stl_max_error_mm` | BINARY, 0 | Missing format uses ASCII. Reduction budget range is 0–0.5 mm |

For a numerical change, preserve an input mesh and its exact configuration. Start with a closed analytic test such as a 10 mm cube of volume 1,000 mm³. Set σ = 0 and disable volume preservation to isolate sampling and extraction. Restore filtering at fixed h and q, then enable correction. Test thin plates, narrow gaps, touching shells, rotations, sub-grid translations and deliberately invalid meshes. Record rejection paths as well as successful outputs.

Use [run_sdf_benchmark.py](tests/run_sdf_benchmark.py) to exercise the regression suite and compare raw and filtered grids, ordered positions, indices and legacy ASCII bytes. Use [run_sdf_export.py](tests/run_sdf_export.py) to time one fixed reconstruction under each writer. [measure_export.py](tests/measure_export.py) independently reads binary files and compares them to the double-precision surface. The optional intersection scan examines triangles without shared vertices and checks nearly folded shared edges. Overlaps involving one shared vertex can escape detection. Surface samples and normal chords do not exhaust all local errors.

The [Phase 8 verification commands](SDF_PHASE8.md#reproduce) cover both benchmark paths. Compare results within the same runtime and repair policy. Keep the original and candidate output directories separate. The test-only WPF substitutes and ESAPI stubs cannot exercise the installed host, filesystem permissions or downstream importer.
