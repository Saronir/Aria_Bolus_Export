> **Performance update:** This manual describes the original mesh-only correction. See `PERFORMANCE_UPDATE.md` for the optional hybrid scalar-field predictor and updated diagnostics. The original mathematical and mesh-validation steps remain applicable.

# Signed-distance field reconstruction

**Developer manual | Aria Bolus Export**

Source baseline: uploaded archive `Aria_Bolus_Export-SDF.zip`, commit `2a7acd256e16b4c5471de9f8c1cbdd10b8ff34e0`. This manual describes the implementation in `SDF_Reconstruction.cs` and `GaussianFilter.cs`, not an idealized replacement algorithm. Line references refer to the unchanged uploaded SDF source. All numerical examples are illustrative, not measured clinical results.

## 1. Mental model and execution map

The algorithm changes the representation of the bolus twice: from a triangular surface into a sampled scalar field, and then back into a triangular surface. Smoothing is performed on the field, not on the original vertices. A numerical search then adjusts the level of that field used to extract the final surface. It does not repeatedly smooth the mesh.

```text
Eclipse Structure.MeshGeometry
    -> Mesh (copy of positions and triangle indices)
    -> Prepare (validate / repair input)
    -> DMesh3 (geometry3Sharp)
    -> MeshSignedDistanceGrid.Compute()
    -> GaussianFilter.Smooth()
    -> DenseGridTrilinearImplicit
    -> Extract(c = 0): Marching Cubes + Prepare
    -> optional isovalue search: Extract(c_trial) repeatedly
    -> final checks and orientation
    -> STL_Exporter.ExportMeshToSTL()
```

**Three representations.** An indexed mesh contains a list of points and triples of integer indices. A grid contains a single floating-point number at each regularly spaced location. An implicit field evaluates the interpolated grid at arbitrary positions. Marching Cubes samples that implicit field to produce a new indexed mesh with its own vertices and triangles.

**Why this method?** Eclipse contour-derived surfaces may contain stair-step artifacts or touching shells. Direct vertex smoothing can reduce stair steps but preserves existing connectivity and can shrink the shape. SDF reconstruction can change connectivity and remove some artifacts, but it also introduces sampling and smoothing errors. Volume correction mitigates one global error; it does not recover the exact original shape.

**Key symbols**

| Symbol | Meaning | Units |
|---|---|---|
| x | Position in patient-coordinate space | mm |
| φ(x) | Signed distance before smoothing | mm |
| ψ(x) | Gaussian-smoothed scalar field | mm |
| h | SDF grid spacing (`h`) | mm |
| q | Marching Cubes cell size (`cube`) | mm |
| σ | Gaussian standard deviation (`sigma`) | mm |
| c | Extraction isovalue (`iso`, `trial`) | mm |
| V(c) | Validated extracted mesh volume | mm³ |
| Vtarget | Prepared input mesh volume (`target`) | mm³ |
| ε | Relative volume tolerance (`tol`) | dimensionless |

The code calls the grid and interpolated field `sdf` and `field`; this manual uses φ for the original signed distance and ψ for the smoothed field to emphasize that the smoothed result need not be an exact signed-distance function.

## 2. Entry point and mesh representation

**Read:** `Script.cs`, `Mesh.cs`, `param_config.cs`; `Reconstruct`, lines 14–37.

`Script.Execute` requires a selected structure set, creates `Param_config`, and visits structures with a segment whose IDs contain `bolus` (case-insensitive). `new Mesh(structure)` copies the two WPF collections. This means smoothing operates on the copy, not on the Eclipse structure. `IMesh.Positions[i]` contains a `Point3D`; every three entries in `TriangleIndices` form a triangle. For instance `[0, 1, 2, 0, 2, 3]` represents two triangles sharing the edge 0–2. The order of each triple controls its normal direction.

`Param_config` loads `param_config.xml` next to the executing assembly. Missing optional elements use defaults from `Get`; `export_path` is required and its directory must exist. Decimal parsing uses invariant culture. The `version` element is not currently read. Several settings are validated at configuration load even if a different smoothing mode is selected.

The switch in `Script.cs` selects NONE, LAPLACIAN, TAUBIN or SDF. For SDF, `Reconstruct` returns a replacement `IMesh` plus a text report. The report is shown before exporting. An exception is wrapped with the structure ID; the failing structure is not exported, but earlier structures may already have been written.

### Step 1 — Check configuration and prepare input

`Reconstruct` reads grid spacing, cube size, sigma, offset, tolerance and limits. It rejects nonfinite or invalid values. It calls `Prepare(source, ..., allowSplit: true, out signedVolume)`. See Section 3 for the actual repair sequence. The important distinction is that `target = Math.Abs(signedVolume)` is computed from the prepared triangular surface. It is not the volume stored in `Structure.Volume` and is not necessarily identical to the original unprepared geometry.

A `g3.DMesh3` is built by appending each point and then each triangle. If the aggregate signed volume is negative, the second and third indices are exchanged for all triangles. This reverses the overall winding convention. A rejected `AppendTriangle` triggers an exception. The external geometry library is version 1.0.324; the archive contains its reference, not its implementation or DLL. Do not assume undocumented library internals from the wrapper code.

## 3. Mesh validation, repair and volume

**Read:** `Prepare` (lines 391–446), `TrySplitTouchingShells`, `FillSmallHoles`, `Weld`, `CleanTriangles`, `CheckedVolume` (lines 725–779).

### Step 2 — Establish a trustworthy closed mesh

A signed distance requires a meaningful inside/outside distinction. The program first tries `CheckedVolume` on the indexed mesh as-is. It copies the WPF collections to arrays, rejects empty/malformed data, nonfinite vertices, invalid indices, repeated vertex IDs or near-zero-area triangles, and accumulates edge counts and signed volume in one face pass.

Every undirected edge is encoded as `(minIndex << 32) | maxIndex`. Each directed use increments the count and adds +1 if a < b, otherwise −1. A closed consistently wound triangle surface should have exactly two incident faces per edge with balance zero. One face means an open edge; more than two means nonmanifold; two in the same direction means inconsistent orientation. These tests do not prove a mesh has no self-intersections or nonmanifold vertices.

For a triangle with vertices a, b, c, choose a common origin o and compute vectors u = a − o, v = b − o, w = c − o. The signed tetrahedral volume contribution is:

**Vtriangle = u · (v × w) / 6**

Summing these contributions over a closed oriented mesh gives its signed volume. The origin is the first mesh position, reducing coordinate magnitudes. The code uses the absolute aggregate volume for the target and candidates. Oppositely oriented disconnected shells can cancel, so passing these checks alone is not a complete geometric proof. In the report, mm³ is converted to cm³ by division by 1000.

### Step 3 — Attempt conservative repair only when needed

The exact fallback order in `Prepare` is:

1. Return the original mesh if directly valid (fast path).
2. Run `CleanTriangles`; remove degenerate faces, reject malformed indices. If faces were removed and the result validates, return it. This can occur even when automatic repair is disabled.
3. If `mesh_auto_repair` is false, throw an error.
4. For the input mesh only (`allowSplit = true`), attempt touching-shell separation. If accepted, return it.
5. If enabled, attempt small-hole caps on the cleaned indexed mesh; return only if caps were added and validation succeeds.
6. Weld the original source, clean degenerate triangles, and validate. If still invalid, optionally cap small holes on the welded mesh and validate again.
7. If all attempts fail, throw with before-weld, split, after-weld and after-hole diagnostics.

**Touching shells.** `TrySplitTouchingShells` handles exactly one balanced four-face edge with every other edge valid. It creates a graph of faces connected across ordinary edges, ignoring the offending seam. Breadth-first search labels connected components. The four seam faces must divide into two separate groups of two. It duplicates shared vertex IDs by component without moving any coordinates or adding faces. The candidate must pass validation. This is not a general nonmanifold repair algorithm.

**Small holes.** Boundary edges are collected with reverse direction so a new cap is wound opposite to the existing boundary. Each boundary vertex must have one incoming and one outgoing edge. A loop is eligible only within the configured edge count and pairwise diameter, approximately planar (distance ≤ min(0.01 mm, 0.02 × diameter)), and strictly convex by cross-product tests. A triangle fan from the first boundary vertex closes the loop. A failed global validation rejects the repair.

**Welding.** Exact coordinates are matched first. For a positive tolerance, a spatial hash partitions space into bins of size tolerance; the current bin plus 26 neighbors are searched for the closest already retained point within tolerance. Indices are remapped, and any resulting degenerate triangles are removed. This changes geometry when distinct nearby points merge; it is not indiscriminate averaging.

**Performance detail.** `EdgeKeyComparer` uses `Mix64` before folding to a 32-bit hash; this reduces collisions that arise from XOR-folding nearby packed vertex IDs. `PointKeyComparer` hashes coordinate bit patterns and normalizes signed zero. Hashing changes lookup performance, not equality or physical coordinates. The fast path avoids unnecessary cleaning, welding and WPF copies on already-valid meshes.

## 4. Construct the signed-distance grid

**Read:** `Reconstruct`, lines 38–72.

### Step 4 — Define the mathematical field

For a surface S, the unsigned distance at point x is the minimum Euclidean distance from x to any point on S. Assign a negative sign inside, positive outside, and zero on the boundary:

- φ(x) < 0: inside the bolus.
- φ(x) = 0: on the boundary.
- φ(x) > 0: outside the bolus.

For an ideal flat boundary at x = 0 with material at x < 0, φ(x) = x. A grid with h = 0.5 mm samples values such as −1, −0.5, 0, +0.5, +1 mm. The original shape can be represented by the set of points where φ = 0. This is a scalar representation of the geometry, not CT intensity, dose, occupancy probability or material density.

### Step 5 — Choose spacing, narrow band and memory guard

The code constructs `MeshSignedDistanceGrid(dm, (float)h)`. Near the surface, accurate distances are especially important because the Gaussian filter mixes neighboring values and the isosurface may be shifted by the correction. The wrapper requests an exact band width in grid cells:

`band = ceil((3σ + offset + 2 max(h, cube))/h) + 3`

`width = max(3, band)`; a band greater than 256 is rejected. With the supplied h = cube = σ = offset = 0.50 mm, the width is 9 cells. The padding includes the nominal three-sigma filter support, permitted offset, and extra sampling margin. The actual distance computation and band semantics are delegated to geometry3Sharp.

Each estimated grid dimension is `ceil(extent/h) + 2*width + 10`, where extent is the coordinate range of the input mesh along that axis. The extra 10 samples are a conservative implementation margin. The product is compared to `sdf_max_grid_samples`; a second estimate checks the Marching Cubes grid using `(nxEst*h/cube + 3)` and its y/z equivalents. These are guards, not exact allocation predictions. The actual SDF sample count is checked after `Compute()`.

### Step 6 — Compute and copy the grid

`Compute()` fills the library grid. The wrapper reads dimensions `grid.ni`, `grid.nj`, `grid.nk`, uses a long integer for the product, allocates a float buffer and copies all samples. It rejects nonfinite values or a grid with no negative samples. A very thin bolus can fall between grid points and lack sampled interior even if its continuous surface encloses volume.

The index formula is `index = x + nx*(y + ny*z)`. In other words, x changes fastest, then y, then z. This layout is shared by the Gaussian filter and gradient evaluator. For nx = 4, ny = 3, sample (2,1,1) is index 18. The physical coordinate is grid origin + cell size × grid index. The library's actual `sdf.CellSize` and `sdf.GridOrigin` are used when needed.

The grid cost grows approximately as h⁻³ for a fixed 3D bounding box (padding complicates the exact relationship). Halving h can increase sample counts about eightfold. At 30 million samples, one float array alone occupies 120 MB (about 114 MiB). Library buffers, Gaussian scratch, meshes and dictionaries add further memory usage.

## 5. Gaussian smoothing of the field

**Read:** `GaussianFilter.Smooth`; `Reconstruct`, lines 73–86.

### Step 7 — Convert physical sigma to grid units

Gaussian smoothing replaces each field sample by a weighted average of nearby field samples. The configured σ is in millimetres; the filter expects `sigmaVoxels = sigma / sdf.CellSize`. With the uploaded settings 0.50/0.50 = 1 grid cell. If sigma is zero, the filter returns immediately; the grid is still reconstructed by Marching Cubes later.

The one-dimensional unnormalized weight at integer displacement k is:

**w(k) = exp(−0.5 (k/σvoxels)²)**

The radius is `r = ceil(3*sigmaVoxels)`. The code divides each weight by the sum of all weights so the discrete kernel sums to one. With sigmaVoxels = 1, r = 3 and seven weights are approximately 0.0044, 0.0540, 0.2420, 0.3991, 0.2420, 0.0540, 0.0044.

### Step 8 — Apply separable convolution

A three-dimensional isotropic Gaussian can be applied as three one-dimensional convolutions. The implementation loops over axes 0, 1, 2 (x, y, z). For each output sample, it sums the weighted input samples along the selected axis. For example, in the x pass:

`out[x,y,z] = sum(k=-r..r) kernel[k+r] * in[clamp(x+k),y,z]`

Each pass writes a scratch buffer, then `Array.Copy` replaces the input with that pass's result. This avoids updating a sample in place while it is still needed by another sample. `Parallel.For` distributes independent z planes within each axis pass. The boundary treatment clamps out-of-range indices to the nearest valid index (edge replication); the axes execute sequentially. Complexity is roughly 3 × N × (2r+1), instead of N × (2r+1)³ for a direct cubic kernel.

### Step 9 — Check the smoothed field and construct an implicit function

The code checks every boundary sample against `maxIso = offset` if volume preservation is enabled, or zero if disabled. A boundary sample less than or equal to that level is rejected because the surface could touch or escape the grid. Smoothed samples are copied back to `sdf.Grid`. `DenseGridTrilinearImplicit` uses the grid, origin and cell size to evaluate the smoothed field at arbitrary positions.

Gaussian smoothing blunts high-frequency geometric variations but also rounds corners and can shrink thin regions or merge nearby surfaces. It does not generally preserve volume. For a sphere with a convex boundary, averaging the distance field can shift the zero level inward. The smoothed field ψ is no longer necessarily a true SDF: |∇ψ| is not guaranteed to equal 1. This is exactly why the correction uses a gradient-weighted derivative rather than just surface area.

## 6. From a field to a mesh: Marching Cubes

**Read:** `Extract`, lines 331–389; `Reconstruct`, lines 86–98.

### Step 10 — Interpret an isovalue

An isosurface is the set of points where ψ(x) = c. Material is represented by ψ(x) ≤ c. The first extraction always uses c = 0. Positive c includes more of the field and generally expands the enclosed region; negative c contracts it. These statements apply to the continuous sublevel sets; discrete extraction and repair can introduce deviations.

If ψ is exactly a signed distance, moving from c = 0 to c = +0.2 mm is a local outward offset of 0.2 mm wherever the distance field is regular. After Gaussian filtering, the local normal motion is approximately Δc / |∇ψ|, so an isovalue bound is not a bound on actual geometric displacement.

### Step 11 — Interpolate and extract the surface

The implicit function interpolates within each SDF cell using its eight corner samples. Let u, v, w be fractional coordinates from 0 to 1 along the three axes. The trilinear field is the sum of the eight corner values multiplied by the appropriate products of u or (1−u), v or (1−v), w or (1−w). This lets Marching Cubes sample between grid nodes.

`new MarchingCubes { Implicit=field, Bounds=field.Bounds(), CubeSize=cube, IsoValue=iso }` constructs the extractor and `Generate()` runs it. Conceptually the method classifies eight cube corners by which side of c they lie on and places triangle vertices along crossed edges. For edge endpoints x0 and x1 with values p0 and p1, the linear crossing fraction is t = (c−p0)/(p1−p0), giving x = x0 + t(x1−x0). As an illustration, values −0.2 and +0.3 with c = 0 imply t = 0.4, or 0.2 mm along a 0.5 mm edge. The exact library root-finding/triangulation details are not included in the archive.

`cube` and `h` are different settings. A smaller cube size can produce a finer triangulation of the same interpolated field, but cannot restore detail already lost in coarse SDF sampling or smoothing. Smaller cube size also usually increases extraction and validation costs.

### Step 12 — Convert and validate the output

Marching Cubes produces a library mesh, whose vertex IDs may not be dense. `Extract` creates a dictionary mapping each g3 vertex ID to the next WPF collection index and then remaps each triangle. It wraps the collections in `Mesh`, calls `Prepare(..., allowSplit: false)` and returns the validated candidate plus its signed volume. Every extraction—including every correction trial—runs this sequence. The method times Marching Cubes, mesh conversion and preparation separately even if an exception occurs.

The first valid candidate is `best`, its volume is `bestVolume`, and its level is `iso = 0`. If preservation is disabled or the relative error is already within tolerance, no correction loop is required. If the first extraction fails, the script stops for that structure rather than searching alternate levels.

## 7. Volume correction: Newton's method

**Read:** `Reconstruct`, lines 99–155; `EstimateVolumeDerivative`, lines 279–328.

### Step 13 — Define the objective

The code seeks an isovalue c such that `V(c) = target`. Equivalently, solve F(c) = V(c) − Vtarget = 0. The accepted relative error is:

**e = |V(c) − Vtarget| / Vtarget ≤ tol**

The supplied tolerance 0.001 means 0.1%. For a target of 20,000 mm³, the permitted absolute error is 20 mm³ (0.020 cm³). A valid candidate meeting this criterion is sufficient; exact equality is not required.

Newton's method linearizes F around the current best c. Since F′(c) = V′(c), the proposed update is:

**cnext = c + (Vtarget − V(c)) / V′(c)**

If the current shape is too small, the numerator is positive and the next c increases. If too large, it decreases. The derivative must be finite and strictly positive; otherwise Newton is not used.

### Step 14 — Understand the gradient weighting

For a point on ψ(x) = c, a small normal displacement ds causes a field change approximately equal to |∇ψ| ds. Therefore ds ≈ dc / |∇ψ|. Moving a small surface patch of area dA by ds changes volume by approximately dA × ds. Integrating over the surface gives the coarea derivative:

**dV/dc = ∫surface (1 / |∇ψ|) dA**

For a perfect SDF, |∇φ| ≈ 1 and dV/dc is approximately surface area. The filtered field is not necessarily distance-preserving, so the gradient correction matters. Where the gradient is weak, the same change in c moves the level surface farther. Where it is strong, the motion is smaller. V′ has units mm² because volume is mm³ and c is mm.

`EstimateVolumeDerivative` approximates this integral using centroid quadrature over the current best validated triangles. For each triangle, compute its area `0.5*|cross(b-a,c-a)|`, centroid `(a+b+c)/3`, and the gradient magnitude at that centroid. Add `area/magnitude` to the derivative. If any area or gradient is nonfinite, or a gradient is less than 1e-6, return NaN to force a safer fallback. This is an approximation based on the implicit field and the discrete triangulation, not a finite difference of two independently extracted meshes.

### Step 15 — Calculate the gradient from the existing grid

`GradientMagnitude` converts the centroid's physical coordinate into grid coordinates `(point-origin)/h`. It checks bounds and that each grid dimension has at least two nodes. It takes the floor to find the cell (clamped to the last valid cell), computes u, v, w, then retrieves eight corner values p000 through p111 from the flat buffer.

For the x partial derivative, form the four x-direction differences: p100−p000, p110−p010, p101−p001 and p111−p011. Interpolate the first pair and second pair along v, then interpolate those results along w. Divide by h. The y and z partial derivatives follow the same pattern using the other axes. `Lerp(a,b,t) = a+(b−a)t`.

Finally `GradientMagnitude` returns sqrt(gx²+gy²+gz²). This differentiates the same trilinear field used for reconstruction (within each cell), avoiding a separate gradient volume or extra distance-field calculations. The code caches the estimated derivative while the best candidate is unchanged and invalidates it when a better candidate replaces it.

### Worked Newton example (illustrative)

Suppose the target is 20,000 mm³, the zero-level mesh is 19,600 mm³, and the centroid integral estimates V′ = 3,200 mm². Newton proposes c = 0 + 400/3200 = +0.125 mm. If the extracted and validated candidate measures 19,990 mm³, its relative error is 10/20,000 = 0.0005 = 0.05%; this satisfies the 0.1% tolerance. If it instead measures 20,090 mm³, the tolerance is not met and the valid high-side measurement narrows the search bracket.

## 8. Safeguarded search and failure behavior

**Read:** `Reconstruct`, lines 99–254.

### Step 16 — Initialize bounds, not necessarily a bracket

If volume preservation is requested and the initial error exceeds tolerance, zero allowed offset causes an exception. Otherwise initialize `[lo, hi]` depending on the initial error:

| Initial volume | lo | hi | Measured endpoint |
|---|---:|---:|---|
| Too small | 0 | +offset | vlo = bestVolume |
| Too large | −offset | 0 | vhi = bestVolume |

The other endpoint's volume is NaN. Thus the search interval is allowed but not yet a measured bracket. `bracketed = Finite(vlo) && Finite(vhi)`. Delaying extraction of the extreme saves a full reconstruction if Newton succeeds quickly. `attempted` initially holds 0; `guard = max(1e-12, span*1e-8)` prevents near-repeat or boundary-stagnating trials.

### Step 17 — Select the next trial

At each iteration, in order:

1. If the last extraction failed, propose the midpoint between the best valid isovalue and the failed trial, only if it is strictly within the allowed interval and sufficiently distinct.
2. Otherwise consider Newton, if `iso` lies in the interval and fewer than three unbracketed Newton trials have occurred, or (when bracketed) fewer than two trials since the last bisection have occurred. Compute/reuse the derivative and accept the Newton proposal only strictly inside the guarded bounds and away from the current iso.
3. If no method was selected and the interval is unbracketed, evaluate the missing endpoint. If bracketed, propose the midpoint (bisection). When the trial counter permits and vhi > vlo, use bracket interpolation: `lo + span*(target-vlo)/(vhi-vlo)` if it lies safely inside the interval.
4. If the proposal was already attempted within the guard, bisect the widest untested subinterval (using attempted values inside the interval plus the upper boundary). If that interval is too small, stop. Rejected values are not assigned volume signs.

The counters increment for Newton or fallback proposals; a true bisection resets `sinceBisection`. The policy encourages periodic bisection of measured brackets; it is not a proof of convergence for invalid topology or nonmonotone discrete volume measurements.

### Step 18 — Extract, validate and update

Call `Extract` on the unchanged smoothed field at the trial level. Catch `InvalidOperationException` from an invalid extraction; record the rejected level and error, and continue without modifying measured bracket signs. Other exception types propagate. The loop still consumes an iteration for a rejection.

For a valid candidate, calculate the absolute signed volume. Update `best`, `bestVolume` and `iso` only if the absolute volume error improves. Invalidate the cached derivative on improvement. If the best error meets tolerance, exit successfully. Otherwise update the lower bound for a too-small trial and upper bound for a too-large trial. If a measured allowed extreme still has the wrong sign, throw an exception because the target is not bracketed by the permitted offset.

Repeat for at most `sdf_max_iterations` loop iterations (20 in the uploaded XML), plus the initial extraction. If the interval becomes invalid, the trials stagnate, or the budget is exhausted without meeting tolerance, throw an exception with the best relative error and extraction trace. The algorithm does not silently export its best failed candidate.

### Step 19 — Final checks and export

If the input underwent touching-shell splitting, the code welds a temporary copy of the best output with zero tolerance and validates it. This is because STL stores coordinates rather than shared vertex IDs; identical-position seams could reconnect during import. It does not export that welded test copy. It then runs `CheckedVolume(best)` again and reverses all triangle windings if the signed aggregate volume is negative. The report includes target/output volume, signed percentage change, isovalue, repair counts, grid dimensions, timings, Newton/fallback/rejected counts and trial traces.

`Script.cs` shows the report and passes the resulting mesh to `STL_Exporter`, which writes an ASCII STL with triangle coordinates and normalized cross-product facet normals. The export directory is the existing configured base plus a date folder; filenames contain structure ID and the last up-to-three patient-ID characters. STL carries no explicit unit metadata. The existing naming may overwrite a same-day file and is not a complete anonymization scheme.

## 9. Refactored code structure

The requested refactor moves only the two vertex-smoothing algorithms and adjacency construction out of `Mesh.cs`. `SDF_Reconstruction.cs`, `GaussianFilter.cs`, `Script.cs`, `param_config.cs` and `STL_Exporter.cs` are byte-for-byte unchanged. The original `IMesh` interface and calling convention are retained deliberately to avoid breaking other code.

| File | Responsibility |
|---|---|
| `Mesh.cs` | Copy/hold geometry; delegate smoothing calls |
| `MeshAdjacency.cs` | Build one-ring neighbor sets once per smoothing call |
| `LaplacianSmoother.cs` | Iteratively update vertex positions |
| `ConstrainedTaubinSmoother.cs` | Two-pass smoothing and cumulative displacement cap |
| `SDF_Reconstruction.cs` | Grid creation, extraction, repair, volume correction |
| `GaussianFilter.cs` | Separable parallel scalar-field Gaussian filter |
| `param_config.cs` / `.xml` | Load and document configuration |
| `Script.cs` | ESAPI orchestration and smoothing-mode dispatch |
| `STL_Exporter.cs` | Serialize triangles to ASCII STL |

### Laplacian smoothing

For each vertex pi with neighbors N(i), compute their arithmetic mean m. Update pi to pi + λ(m−pi). All output points are computed from the old positions, then copied back together, so ordering does not change the iteration result. Isolated vertices stay fixed. `MeshAdjacency.Build` uses `HashSet<int>` to avoid counting repeated neighbors. This maintains the original triangle indices; repeated passes can shrink the mesh. The XML sets 100 iterations and λ = 0.30, which are not used by SDF.

### Constrained Taubin smoothing

Save original positions. Apply one Laplacian displacement pass with positive λ, then another with negative μ, using the contracted positions as the second pass's input. The expansion pass counteracts some shrinkage. At the end of each pair, compute d = pcurrent − poriginal. If |d| exceeds Dmax, project back to the sphere centered on the original point: `p = poriginal + d*(Dmax/|d|)`. This is a cumulative cap, not a per-step cap, and does not constrain intermediate positions within the two passes. It does not guarantee exact global volume, valid topology or preserved thickness.

`LaplacianSmoother.Smooth(mesh, ...)` updates the supplied positions in place. `ConstrainedTaubinSmoother.Smooth(mesh, ...)` computes and returns a new `Point3DCollection`; the `Mesh` compatibility method assigns it to `Positions`, as before. Keeping these two behaviors intentionally preserves existing semantics. The old `IMesh` methods now delegate. A future breaking redesign could make `IMesh` data-only and expose a common smoother strategy interface, but that is outside this refactor.

```csharp
IMesh mesh = new Mesh(structure);
mesh.LaplacianSmooth(100, 0.30);
// OR, on a fresh mesh:
mesh.Constrained_Taubin_Smooth(100, 0.30, -0.31, 0.30);
```

The project uses explicit `<Compile Include=...>` entries, so all three new `.cs` files have been added to the `.csproj`. The original arithmetic, iteration counts, default arguments on `IMesh`, and triangle index behavior are retained. No numerical performance or clinical improvement is claimed by this structural refactor.

## 10. Configuration and performance troubleshooting

The annotated XML is the authoritative example of the current settings. All values from the original were retained. Settings below are for experimental testing, not a clinical prescription.

| Setting (XML element) | Supplied value | Meaning |
|---|---|---|
| `smoothing_method` | SDF | Selects the code path |
| `sdf_voxel_spacing` | 0.50 mm | Grid sampling interval |
| `sdf_cube_size` | 0.50 mm | Extraction cell size |
| `sdf_gaussian_sigma` | 0.50 mm | Gaussian standard deviation |
| `sdf_preserve_volume` | true | Enable isovalue search |
| `sdf_volume_tolerance` | 0.001 | 0.1% relative global error |
| `sdf_max_iso_offset` | 0.50 mm | Absolute level-search bound |
| `sdf_max_iterations` | 20 | Correction trial budget |
| `sdf_max_grid_samples` | 30,000,000 | Grid-size guard |
| `mesh_auto_repair` | true | Enable fallback repairs |
| `mesh_weld_tolerance` | 0.001 mm | Weld proximity tolerance |
| `mesh_fill_holes` | true | Allow bounded planar caps |
| `mesh_max_hole_edges` | 10 | Loop size limit |
| `mesh_max_hole_diameter` | 0.5 mm | Loop diameter limit |

### Interpret the timing report

Input preparation includes input validation, optional repairs and conversion to DMesh3. SDF grid time covers `Compute()`. Grid copy + Gaussian time includes both copies, filtering and boundary checking. Extraction + correction time includes all Marching Cubes extractions, conversions, preparations and gradient integration. Final checks are timed separately. `Initial extraction` is the first `Extract(0)`; `Volume correction` is the remainder of the extraction/correction interval, with gradient time included rather than additive. Individual breakdowns identify the actual cost of MC generation, conversion and preparation for every c, including failures.

If preparation dominates, inspect how many triangles each candidate contains and whether direct validation succeeds or falls through to repair. The current code already combines edge validation with volume calculation, uses mixed hashes, and avoids a second cleaning pass for valid indexed meshes. Repeated failed candidates can be far more expensive than one valid extraction. Avoid blindly increasing weld tolerance or disabling validation. If Marching Cubes dominates, investigate cube size; if SDF grid or filtering dominates, investigate h and sigma. A coarser grid or extraction changes geometry, so benchmark against a fine reference and independently verify shape errors. Changing volume tolerance or iteration limits changes the acceptance criterion; do not treat it as a free performance optimization.

| Symptom | What to inspect |
|---|---|
| No interior SDF samples | Input validity, grid spacing, thin regions |
| Grid exceeds sample limit | Mesh bounds, h, cube, sigma and offset padding |
| SDF boundary not outside | Grid extent and filter/offset support |
| Nonmanifold edge | Incident-face counts; whether shell-split prerequisites hold |
| Volume target not bracketed | Initial error, offset bound, smoothing strength, discrete volume response |
| Correction did not converge | Trial trace, rejected levels, derivative behavior, iteration budget |
| Degenerate triangle | Input/output preparation diagnostics and mesh quality |

## 11. Non-clinical verification and build notes

### A controlled test sequence

1. Start with an independently generated closed, consistently wound synthetic cube or sphere. For a 10 mm cube the analytic volume is 1000 mm³ (1 cm³). Confirm the baseline mesh volume using an independent tool. Test NONE, Laplacian and Taubin on separate copies and confirm the original indices are unchanged. For Taubin, compare each vertex to its original index and verify the final displacement cap.
2. Set SDF sigma = 0 and preserve_volume = false to isolate grid/interpolation/Marching Cubes errors. Compare volume, surface distance and topology to the baseline. Use a fresh export destination for each run.
3. Enable sigma at fixed grid and cube size with preservation disabled; quantify what filtering changes. Next enable correction without changing other settings and inspect whether error decreases while local deviations remain acceptable.
4. Repeat with several grid and cube sizes, rotations and sub-grid translations. Include thin plates, curved surfaces, corners, disconnected shells, narrow gaps and known invalid meshes. Exercise repair-enabled and disabled paths, and deliberate failures (e.g. a too-small grid limit). Use the report to compare runtime and trial counts.
5. For regression of the refactor, build the original and new projects with identical references and parameters; compare per-vertex output and indices for the two direct smoothing modes, and compare SDF outputs for the same valid synthetic inputs. Verify STL import into an independent checker and slicer. Inspect closedness, vertex manifoldness, self-intersections, surface distances, local thickness, component count, coordinate conventions, printability and physical/dosimetric suitability as relevant.

**Important limitation:** The SDF code does not prove absence of self-intersections, preserve patient-facing contact geometry, maintain bolus thickness, or validate dose. A 0.1% global volume match can hide substantial compensating local errors. This project is experimental and requires independent non-clinical commissioning and appropriate site review before clinical deployment. NONE, LAPLACIAN and TAUBIN do not pass through SDF's validation/repair workflow.

### Build and deploy

The project targets .NET Framework 4.8 and uses WPF types, ESAPI and geometry3Sharp 1.0.324. Restore the NuGet dependency using the existing `packages.config`, check the actual ESAPI DLL hint paths, and build x64 using the local Windows Visual Studio environment. The project explicitly includes the XML as Content but does not currently set `CopyToOutputDirectory`; copy the XML beside the executing DLL manually or configure Copy if newer in Visual Studio. Ensure the required dependency is available according to site ESAPI loading rules. Verify the base export path exists. Do not overwrite the original deployment before testing.

The supplied archive does not include the Varian DLLs, WPF runtime or NuGet binary. The refactored archive was statically checked for unchanged SDF-related files, equivalent XML values, and existence of all compile items. A Windows compilation, execution in Eclipse, numerical regression, and clinical validation were not performed here.

### Where to extend the code next

The natural boundaries for further refactoring are mesh preparation/validation, implicit grid generation, extraction, and the safeguarded volume solver. Keep the numerical behavior fixed while moving one responsibility at a time. First establish synthetic regression cases and a timing baseline; only then change the solver or validation algorithms. In particular, an optimization that skips candidate validation could change the accepted topology and the meaning of the volume search, so it should not be introduced as a routine performance shortcut.
