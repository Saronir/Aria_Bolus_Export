using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using g3;

namespace ABE
{
    public static class SDF_Reconstruction
    {
        private static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        public static IMesh Reconstruct(IMesh source, IParam_config p, out string report)
        {
            double target, volume;
            return ReconstructForExport(source, p, out report, out target, out volume);
        }

        // Keep both checked volumes at full precision across the export boundary.
        internal static IMesh ReconstructForExport(IMesh source, IParam_config p, out string report,
            out double targetMm3, out double meshMm3)
        {
            var timer = Stopwatch.StartNew();
            double h = p.Sdf_Voxel_Spacing, cube = p.Sdf_Cube_Size;
            double sigma = p.Sdf_Gaussian_Sigma, offset = p.Sdf_Max_Iso_Offset;
            double tol = p.Sdf_Volume_Tolerance;
            if (!Finite(h) || h <= 0 || !Finite(cube) || cube <= 0 ||
                !Finite(sigma) || sigma < 0 || !Finite(offset) || offset < 0 ||
                !Finite(tol) || tol <= 0 || tol >= 1 || p.Sdf_Max_Iterations < 1 ||
                p.Sdf_Max_Grid_Samples < 1)
                throw new ArgumentException("Invalid SDF configuration.");
            // Repair only bounded, simple planar convex holes; retain strict validation.
            int inputRemoved, inputHoles, inputWelded, inputSplit;
            IMesh input = Prepare(source, p, "Input Eclipse mesh", out inputRemoved, out inputHoles, out inputWelded, out inputSplit, true, out double signedVolume);
            double target = Math.Abs(signedVolume);
            double preparationSeconds = timer.Elapsed.TotalSeconds;
            var built = SmoothedDistanceField.Create(input, signedVolume, p, cube, offset,
                p.Sdf_Preserve_Volume ? offset : 0, true);
            double inputSeconds = preparationSeconds + built.ConversionSeconds;
            double sdfSeconds = built.SdfSeconds, filterSeconds = built.FilterSeconds;
            int nx = built.Nx, ny = built.Ny, nz = built.Nz;
            float[] data = built.Data;
            var field = built.Implicit;
            timer.Restart();
            // Predict the first extraction level without constructing a mesh. The field
            // estimate is never an acceptance test or a measured mesh-volume bracket.
            var trace = new List<string>();
            var extractionTrace = new List<string>();
            double seed = 0;
            string fieldStatus = "disabled";
            double fieldSeconds = 0;
            if (p.Sdf_Preserve_Volume && offset > 0 && p.Sdf_Volume_Solver == "HYBRID")
            {
                var fieldTimer = Stopwatch.StartNew();
                FieldVolumeEstimator estimator;
                string reason;
                if (FieldVolumeEstimator.TryCreate(data, nx, ny, nz, built.Spacing, offset,
                    p.Sdf_Field_Epsilon_Voxels, p.Sdf_Field_Subsamples,
                    p.Sdf_Max_Grid_Samples, out estimator, out reason))
                {
                    double predicted, predictedVolume;
                    int evaluations;
                    bool ok = estimator.TryPredict(target, Math.Min(tol, 0.0001),
                        p.Sdf_Field_Max_Iterations, out predicted, out predictedVolume,
                        out evaluations, out reason);
                    if (ok) seed = predicted;
                    fieldStatus = FormattableString.Invariant(
                        $"{reason}; {evaluations} field evaluations; {estimator.BandCount} band samples; predicted c={predicted:G8} mm, estimated V={predictedVolume:G9} mm³");
                }
                else fieldStatus = "prediction skipped: " + reason;
                fieldSeconds = fieldTimer.Elapsed.TotalSeconds;
                trace.Add("Field predictor: " + fieldStatus);
            }
            double meshStart = seed;
            var meshTimer = Stopwatch.StartNew();
            var gridOrigin = built.Origin;
            MeshSolution solution;
            try
            {
                solution = SolveMesh(field, data, nx, ny, nz, gridOrigin, built.Spacing,
                    cube, seed, target, offset, tol, p, extractionTrace, trace);
            }
            catch (InvalidOperationException ex) when (seed != 0)
            {
                // An approximate seed may produce invalid topology or fail correction.
                // Retry the original solver at zero, with an independent mesh bracket.
                // Do not suppress unrelated errors or relax any geometry checks.
                trace.Add("Hybrid mesh solve failed; restarting at c=0: " + ex.Message.Split('\n')[0]);
                meshStart = 0;
                solution = SolveMesh(field, data, nx, ny, nz, gridOrigin, built.Spacing,
                    cube, 0, target, offset, tol, p, extractionTrace, trace);
            }
            double meshSeconds = meshTimer.Elapsed.TotalSeconds;
            IMesh best = solution.Surface.Mesh;
            double iso = solution.Iso;
            int extractions = extractionTrace.Count;
            double extractionSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            // The accepted surface is private to this solve. Derivative estimates
            // only read it, and orientation correction below is its first mutation.
            // Indexed extraction rejects duplicate XYZ triples. Repair can only
            // discard points, so exact STL welding would be the identity there.
            if (inputSplit > 0 && !solution.Surface.UniqueIndexed)
            {
                IMesh stlTopology = Weld(best, 0);
                string stlError;
                if (!TryValidate(stlTopology, out stlError))
                    throw new InvalidOperationException("SDF output still contains invalid topology after exact STL coordinate welding: " + stlError);
            }
            // Keep the independent checks on the general geometry3Sharp path.
            double finalSignedVolume = solution.Surface.UniqueIndexed
                ? solution.Surface.SignedVolume : CheckedVolume(best);
            double bestVolume = Math.Abs(finalSignedVolume);
            targetMm3 = target;
            meshMm3 = bestVolume;
            if (p.Sdf_Preserve_Volume && Math.Abs(bestVolume-target)/target > tol)
                throw new InvalidOperationException("Final mesh volume is outside tolerance. No STL exported.");
            if (finalSignedVolume < 0)
                for (int i=0; i<best.TriangleIndices.Count; i+=3)
                { int tmp=best.TriangleIndices[i+1]; best.TriangleIndices[i+1]=best.TriangleIndices[i+2]; best.TriangleIndices[i+2]=tmp; }
            double finalSeconds = timer.Elapsed.TotalSeconds;
            report = FormattableString.Invariant($"Repaired input volume: {target/1000:F4} cm³\nOutput volume: {bestVolume/1000:F4} cm³\nVolume change: {100*(bestVolume-target)/target:F4}%\nIsovalue: {iso:F4} mm\nInput triangles: {source.TriangleIndices.Count/3}\nInput degenerate triangles removed: {inputRemoved}\nInput welded vertices: {inputWelded}\nInput holes filled: {inputHoles}\nInput vertices duplicated for touching-shell repair: {inputSplit}\nOutput triangles: {best.TriangleIndices.Count/3}\nGrid: {nx} x {ny} x {nz}\nTiming: input preparation {inputSeconds:F2} s; SDF grid {sdfSeconds:F2} s; grid checks + Gaussian {filterSeconds:F2} s; field + extraction + correction {extractionSeconds:F2} s ({extractions} extraction attempts); final checks {finalSeconds:F2} s\nVolume solver: {p.Sdf_Volume_Solver}; field predictor {fieldSeconds:F3} s; {fieldStatus}\nMesh solve: {meshSeconds:F3} s; successful solve started at c={meshStart:G8} mm\nInitial extraction of successful solve: {solution.InitialSeconds:F3} s; initial volume error: {100*(solution.InitialVolume-target)/target:F5}%\nOther mesh solve work (including any restart): {Math.Max(0,meshSeconds-solution.InitialSeconds):F3} s; gradient integration in successful solve: {solution.GradientSeconds:F3} s\nCorrection: {solution.Status}; Newton trials {solution.NewtonTrials}; fallback trials {solution.FallbackTrials}; rejected trials {solution.RejectedTrials} (successful solve only)\nPreparation: indexed edge incidence + spatial welding.\nExperimental only: local thickness and surface accuracy are not validated.");
            report += "\n" + built.GridProfile;
            report += solution.Surface.UniqueIndexed
                ? "\nFinal validation: accepted indexed surface, unique XYZ."
                : "\nFinal validation: independent mesh check.";
            if (trace.Count > 0) report += "\nCorrection trace:\n" + string.Join("\n", trace);
            if (extractionTrace.Count > 0) report += "\nExtraction breakdown:\n" + string.Join("\n", extractionTrace);
            return best;
        }
        // Keep the checked volume and provenance attached to the mesh on every
        // solver promotion. No state is cached on the mutable public Mesh.
        private struct ValidatedSurface
        {
            public readonly IMesh Mesh;
            public readonly double SignedVolume;
            public readonly bool UniqueIndexed;

            public ValidatedSurface(IMesh mesh, double signedVolume, bool uniqueIndexed)
            {
                Mesh = mesh;
                SignedVolume = signedVolume;
                UniqueIndexed = uniqueIndexed;
            }
        }

        private sealed class MeshSolution
        {
            public ValidatedSurface Surface;
            public double Iso, InitialVolume, InitialSeconds, GradientSeconds;
            public int NewtonTrials, FallbackTrials, RejectedTrials;
            public string Status;
        }

        // MESH and HYBRID use the same solver. Only the starting level differs.
        private static MeshSolution SolveMesh(BoundedImplicitFunction3d field, float[] data,
            int nx, int ny, int nz, Point3D gridOrigin, double h, double cube,
            double seed, double target, double offset, double tol, IParam_config p,
            List<string> extractionTrace, List<string> trace)
        {
            var timer = Stopwatch.StartNew();
            double iso = seed;
            int extractions = 1;
            var best = ExtractChecked(field, cube, iso, p, extractionTrace);
            double bestVolume = Math.Abs(best.SignedVolume);
            double initialExtractionSeconds = timer.Elapsed.TotalSeconds;
            double initialVolume = bestVolume;
            double gradientSeconds = 0;
            int newtonTrials = 0, fallbackTrials = 0, rejectedTrials = 0;
            string correctionStatus = p.Sdf_Preserve_Volume ? "already within tolerance" : "disabled";
            if (p.Sdf_Preserve_Volume && Math.Abs(bestVolume-target)/target > tol)
            {
                if (offset == 0)
                    throw new InvalidOperationException("Volume correction requires a nonzero allowed isovalue offset. No STL exported.");

                // One side is measured at the starting isovalue; the other is initially only a
                // permitted bound. Avoid extracting that endpoint unless needed.
                double lo = bestVolume < target ? iso : -offset;
                double hi = bestVolume < target ? offset : iso;
                double vlo = bestVolume < target ? bestVolume : double.NaN;
                double vhi = bestVolume > target ? bestVolume : double.NaN;
                double lastInvalid = double.NaN;
                string lastRejection = null;
                var attempted = new List<double> { iso };
                int unbracketedNewton = 0;
                int sinceBisection = 0;
                // Cache the derivative of the best valid mesh until it changes.
                double derivative = double.NaN;
                bool derivativeComputed = false;
                correctionStatus = "gradient-weighted Newton with bracketed fallback";

                for (int i=0; i<p.Sdf_Max_Iterations && Math.Abs(bestVolume-target)/target > tol; i++)
                {
                    bool bracketed = Finite(vlo) && Finite(vhi);
                    double span = hi-lo;
                    if (!Finite(span) || span <= 0) break;
                    double guard = Math.Max(1e-12, span*1e-8);
                    double trial = double.NaN;
                    string method = null;

                    // After a rejected extraction, try a different point between
                    // the best valid candidate and the failed one. A rejected
                    // mesh provides no trustworthy volume or bracket sign.
                    if (Finite(lastInvalid))
                    {
                        trial = iso + (lastInvalid-iso)/2;
                        method = "rejection midpoint";
                        if (!(trial > lo && trial < hi) || Math.Abs(trial-iso) <= guard)
                            method = null;
                    }
                    else if (iso >= lo && iso <= hi &&
                             ((!bracketed && unbracketedNewton < 3) ||
                              (bracketed && sinceBisection < 2)))
                    {
                        if (!derivativeComputed)
                        {
                            var gradientTimer = Stopwatch.StartNew();
                            derivative = EstimateVolumeDerivative(best.Mesh, data, nx, ny, nz,
                                gridOrigin, h);
                            gradientSeconds += gradientTimer.Elapsed.TotalSeconds;
                            derivativeComputed = true;
                        }
                        if (Finite(derivative) && derivative > 0)
                        {
                            double next = iso + (target-bestVolume)/derivative;
                            // Newton may overshoot or stagnate; never step outside
                            // the measured/allowed interval or repeat a bound.
                            if (Finite(next) && next > lo+guard && next < hi-guard &&
                                Math.Abs(next-iso) > guard)
                            {
                                trial = next;
                                method = "Newton";
                            }
                        }
                    }
                    if (method == null)
                    {
                        if (!bracketed)
                        {
                            // Establish the missing measured endpoint only now.
                            trial = !Finite(vlo) ? lo : hi;
                            method = "bracket endpoint";
                        }
                        else
                        {
                            trial = lo + span/2;
                            method = "bisection";
                            // Interpolation is safe inside the bracket. Force a
                            // true bisection periodically to guarantee progress.
                            if (sinceBisection < 2 && vhi > vlo)
                            {
                                double secant = lo + span*(target-vlo)/(vhi-vlo);
                                if (Finite(secant) && secant > lo+guard && secant < hi-guard)
                                { trial = secant; method = "bracket interpolation"; }
                            }
                            if (!(trial > lo && trial < hi)) break;
                        }
                    }
                    // Avoid repeating an already evaluated or rejected isovalue.
                    // If a proposed value was tried, bisect the largest untested
                    // subinterval, without assigning signs to rejected samples.
                    if (attempted.Any(c => Math.Abs(c-trial) <= guard))
                    {
                        double left = lo, widest = 0;
                        foreach (double right in attempted.Where(c => c > lo && c < hi)
                            .Concat(new[] { hi }).OrderBy(c => c))
                        {
                            if (right-left > widest)
                            { widest = right-left; trial = left+widest/2; }
                            left = right;
                        }
                        if (widest <= 2*guard) break;
                        method = "untested midpoint";
                    }
                    attempted.Add(trial);
                    if (method == "Newton")
                    {
                        newtonTrials++;
                        if (!bracketed) unbracketedNewton++;
                        sinceBisection++;
                    }
                    else
                    {
                        fallbackTrials++;
                        if (method == "bisection") sinceBisection = 0;
                        else sinceBisection++;
                    }

                    extractions++;
                    ValidatedSurface candidate;
                    try { candidate = ExtractChecked(field, cube, trial, p, extractionTrace); }
                    catch (InvalidOperationException ex)
                    {
                        rejectedTrials++;
                        lastInvalid = trial;
                        lastRejection = ex.Message;
                        trace.Add(FormattableString.Invariant($"{method}: c={trial:G8} rejected"));
                        continue;
                    }
                    lastInvalid = double.NaN;
                    double volume = Math.Abs(candidate.SignedVolume);
                    trace.Add(FormattableString.Invariant($"{method}: c={trial:G8} mm, error={100*(volume-target)/target:F5}%"));
                    if (Math.Abs(volume-target) < Math.Abs(bestVolume-target))
                    {
                        best = candidate; bestVolume = volume; iso = trial;
                        derivativeComputed = false;
                    }
                    if (Math.Abs(bestVolume-target)/target <= tol) break;

                    // Update only from a successfully extracted and validated mesh.
                    // If an allowed extreme still has the wrong sign, no measured
                    // bracket exists within the configured offset range.
                    if ((trial == offset && volume < target) || (trial == -offset && volume > target))
                        throw new InvalidOperationException("Target volume is not bracketed by the allowed isovalue offset. No STL exported.");
                    if (volume < target) { lo = trial; vlo = volume; }
                    else { hi = trial; vhi = volume; }
                }
                if (Math.Abs(bestVolume-target)/target > tol)
                    throw new InvalidOperationException(FormattableString.Invariant(
                        $"Volume correction did not converge within tolerance after {extractions-1} correction extractions. Best relative error={100*Math.Abs(bestVolume-target)/target:F5}%, isovalue={iso:G8} mm. No STL exported.") +
                        (lastRejection == null ? "" : " Last rejected candidate: " + lastRejection) +
                        "\nExtraction breakdown:\n" + string.Join("\n", extractionTrace));
            }
            return new MeshSolution { Surface=best, Iso=iso,
                InitialVolume=initialVolume, InitialSeconds=initialExtractionSeconds,
                GradientSeconds=gradientSeconds, NewtonTrials=newtonTrials,
                FallbackTrials=fallbackTrials, RejectedTrials=rejectedTrials, Status=correctionStatus };
        }

        // Coarea derivative: dV/dc = integral_surface 1/|grad(phi)| dA.
        // Use centroid quadrature on the current validated triangle mesh.
        // Differentiate the same trilinear grid interpolant used for extraction;
        // no additional gradient volumes, field copies or mesh extractions needed.
        private static double EstimateVolumeDerivative(IMesh mesh, float[] data,
            int nx, int ny, int nz, Point3D origin, double h)
        {
            double result = 0;
            var positions = mesh.Positions;
            var indices = mesh.TriangleIndices;
            for (int i=0; i<indices.Count; i+=3)
            {
                Point3D a=positions[indices[i]], b=positions[indices[i+1]], c=positions[indices[i+2]];
                double area = 0.5*Vector3D.CrossProduct(b-a,c-a).Length;
                var center = new Point3D((a.X+b.X+c.X)/3, (a.Y+b.Y+c.Y)/3, (a.Z+b.Z+c.Z)/3);
                double magnitude = GradientMagnitude(data,nx,ny,nz,origin,h,center);
                // A near-critical point can make the derivative unreliable.
                // Do not silently clamp it; fall back to measured bracket search.
                if (!Finite(area) || !Finite(magnitude) || magnitude < 1e-6)
                    return double.NaN;
                result += area/magnitude;
            }
            return Finite(result) && result > 0 ? result : double.NaN;
        }

        private static double GradientMagnitude(float[] data, int nx, int ny, int nz,
            Point3D origin, double h, Point3D point)
        {
            double value; Vector3D gradient;
            return TrilinearField.TrySample(data,nx,ny,nz,origin,h,point,out value,out gradient)
                ? gradient.Length : double.NaN;
        }
        // The extraction-only benchmark uses this signature on both builds.
        private static IMesh Extract(BoundedImplicitFunction3d field, double cube, double iso,
            IParam_config p, out double signedVolume, List<string> extractionTrace)
        {
            var result = ExtractChecked(field, cube, iso, p, extractionTrace);
            signedVolume = result.SignedVolume;
            return result.Mesh;
        }

        private static ValidatedSurface ExtractChecked(BoundedImplicitFunction3d field, double cube,
            double iso, IParam_config p, List<string> extractionTrace)
        {
            double signedVolume;
            var sw = Stopwatch.StartNew();
            double generationSeconds = 0, conversionSeconds = 0, preparationSeconds = 0;
            string stage = "Marching Cubes";
            int triangles = 0, removed = 0, holes = 0, welded = 0, split = 0;
            bool success = false;
            string extractor = "indexed", repairInfo = "";
            string reason = null;
            try
            {
                Point3D[] vertices;
                int[] indices, sliceEnds;
                bool generated = FastMarchingCubes.TryGenerate(field, cube, iso, out vertices,
                    out indices, out sliceEnds, out reason);
                generationSeconds = sw.Elapsed.TotalSeconds;
                if (generated)
                {
                    triangles = indices.Length / 3;
                    sw.Restart();
                    stage = "mesh preparation";
                    try
                    {
                        // Check ALL raw edges even when the surface contains tiny
                        // triangles. g3 would reject a third incident face before
                        // cleanup, so a repaired result alone cannot establish parity.
                        EdgeTable edges;
                        bool tiny;
                        signedVolume = CheckArrays(vertices, indices, true, out edges, out tiny);
                        IMesh result = null;
                        if (tiny)
                        {
                            bool serial = p is Param_config settings && settings.Sdf_Mc_Serial_Repair;
                            if (!serial && sliceEnds == null)
                                throw new InvalidOperationException("slice order unavailable");
                            if (!serial && p.Mesh_Auto_Repair && p.Mesh_Weld_Tolerance > 0)
                                CheckShortEdgeOrder(vertices, indices, edges, sliceEnds, p.Mesh_Weld_Tolerance);
                            int[] order = serial ? null : sliceEnds;
                            int candidates;
                            Point3D[] points;
                            int[] faces;
                            if (TryIndexedRepair(vertices, indices, order, field.Bounds(), cube, p,
                                out removed, out welded, out signedVolume, out candidates, out points, out faces))
                            {
                                repairInfo = $"; sparse weld candidates {candidates}/{vertices.Length}";
                                vertices = points;
                                indices = faces;
                            }
                            else
                                result = RepairInvalid(new Mesh(vertices, indices), p, "indexed extraction",
                                    out removed, out holes, out welded, out split, false, out signedVolume,
                                    "Degenerate triangle detected.", edges, order);
                            if (holes != 0)
                                throw new InvalidOperationException("hole triangulation may depend on traversal");
                            reason = "tiny triangles on closed raw surface";
                            extractor = serial ? "indexed serial repair" : "indexed stable repair";
                        }
                        preparationSeconds = sw.Elapsed.TotalSeconds;
                        if (result == null)
                        {
                            // Construct WPF collections only for the validated arrays.
                            stage = "mesh conversion";
                            sw.Restart();
                            result = new Mesh(vertices, indices);
                            conversionSeconds = sw.Elapsed.TotalSeconds;
                        }
                        success = true;
                        return new ValidatedSurface(result, signedVolume, true);
                    }
                    catch (InvalidOperationException ex)
                    {
                        // The indexed result is provisional. Let the original g3
                        // extraction and its independent Prepare decide on failure.
                        reason = ex.Message.Split('\n')[0];
                        repairInfo = "";
                        removed = holes = welded = split = 0;
                    }
                    preparationSeconds = sw.Elapsed.TotalSeconds;
                }

                extractor = "g3 fallback";
                sw.Restart();
                stage = "Marching Cubes";
                var mc = new MarchingCubes { Implicit=field, Bounds=field.Bounds(), CubeSize=cube, IsoValue=iso };
                mc.Generate();
                generationSeconds += sw.Elapsed.TotalSeconds;
                sw.Restart();
                stage = "mesh conversion";
                IMesh raw = ConvertSurface(mc.Mesh);
                triangles = raw.TriangleIndices.Count / 3;
                conversionSeconds += sw.Elapsed.TotalSeconds;
                sw.Restart();
                stage = "mesh preparation";
                IMesh cleaned = Prepare(raw, p, FormattableString.Invariant($"Marching Cubes output at isovalue {iso:G9}"), out removed, out holes, out welded, out split, false, out signedVolume);
                preparationSeconds += sw.Elapsed.TotalSeconds;
                success = true;
                return new ValidatedSurface(cleaned, signedVolume, false);
            }
            finally
            {
                if (!success)
                {
                    if (stage == "Marching Cubes") generationSeconds += sw.Elapsed.TotalSeconds;
                    else if (stage == "mesh conversion") conversionSeconds += sw.Elapsed.TotalSeconds;
                    else preparationSeconds += sw.Elapsed.TotalSeconds;
                }
                string details = success ? $"removed {removed}, welded {welded}, holes {holes}" : $"failed in {stage}";
                string cause = reason == null ? "" : "; reason " + reason;
                extractionTrace.Add(FormattableString.Invariant(
                    $"c={iso:G8}: MC {generationSeconds:F7}s; conversion {conversionSeconds:F7}s; preparation {preparationSeconds:F7}s; triangles {triangles}; {details}; extractor {extractor}{cause}{repairInfo}"));
            }
        }
        internal static IMesh ConvertSurface(DMesh3 mesh)
        {
            var vertices = new Point3D[mesh.VertexCount];
            var indices = new int[checked(3 * mesh.TriangleCount)];
            // Newly generated meshes normally have consecutive vertex IDs.
            // Retain the full remap for sparse IDs and keep face order intact.
            var map = mesh.IsCompactV ? null : new Dictionary<int, int>(vertices.Length);
            int next = 0;
            foreach (int id in mesh.VertexIndices())
            {
                Vector3d v = mesh.GetVertex(id);
                if (map != null) map.Add(id, next);
                vertices[map == null ? id : next] = new Point3D(v.x, v.y, v.z);
                next++;
            }
            int i = 0;
            foreach (int id in mesh.TriangleIndices())
            {
                Index3i t = mesh.GetTriangle(id);
                indices[i++] = map == null ? t.a : map[t.a];
                indices[i++] = map == null ? t.b : map[t.b];
                indices[i++] = map == null ? t.c : map[t.c];
            }
            return new Mesh(vertices, indices);
        }

        // Keep a valid indexed mesh intact; coincident coordinates do not necessarily
        // describe the same topological vertex. Only try welding if validation fails.
        private static IMesh Prepare(IMesh source, IParam_config p, string stage,
            out int removed, out int holes, out int welded, out int split, bool allowSplit, out double signedVolume)
        {
            split = 0;
            holes = 0;
            welded = 0;
            // Most reconstructed meshes are already valid. Validate directly,
            // avoiding a second face pass and WPF collection copies in that case.
            removed = 0;
            string before;
            EdgeTable edges;
            if (TryValidate(source, out before, out signedVolume, out edges)) return source;
            return RepairInvalid(source, p, stage, out removed, out holes, out welded, out split,
                allowSplit, out signedVolume, before, edges, null);
        }

        // Both extractors use the same cleanup, hole, weld and acceptance rules.
        // Only the stable indexed path must prove that welding is order-independent.
        private static IMesh RepairInvalid(IMesh source, IParam_config p, string stage,
            out int removed, out int holes, out int welded, out int split, bool allowSplit,
            out double signedVolume, string before, EdgeTable edges, int[] sliceEnds)
        {
            split = holes = welded = 0;
            IMesh indexed = CleanTriangles(source, out removed);
            if (removed > 0 && TryValidate(indexed, out before, out signedVolume, out edges)) return indexed;

            int originalRemoved = removed;
            if (!p.Mesh_Auto_Repair)
                throw new InvalidOperationException(stage + ": indexed mesh invalid; repair disabled. " + before);

            // A single four-face edge may join two otherwise closed shells.
            // Only accept a split proven by face connectivity and edge validation.
            string splitStatus = "not attempted";
            if (allowSplit)
            {
                IMesh separated;
                if (TrySplitTouchingShells(indexed, out separated, out splitStatus))
                {
                    split = separated.Positions.Count - indexed.Positions.Count;
                    signedVolume = CheckedVolume(separated);
                    return separated;
                }
            }

            // Try bounded hole filling without welding first.
            if (p.Mesh_Fill_Holes)
            {
                int filled;
                IMesh capped = FillSmallHoles(indexed, edges, p.Mesh_Max_Hole_Edges,
                    p.Mesh_Max_Hole_Diameter, out filled);
                if (filled > 0 && sliceEnds != null)
                    throw new InvalidOperationException("hole triangulation may depend on traversal");
                string capError;
                if (filled > 0 && TryValidate(capped, out capError, out signedVolume))
                {
                    holes = filled;
                    return capped;
                }
            }

            IMesh mesh = WeldCore(source, p.Mesh_Weld_Tolerance, sliceEnds);
            welded = source.Positions.Count - mesh.Positions.Count;
            mesh = CleanTriangles(mesh, out removed);
            string afterWeld;
            if (TryValidate(mesh, out afterWeld, out signedVolume, out edges)) return mesh;
            if (p.Mesh_Fill_Holes)
                mesh = FillSmallHoles(mesh, edges, p.Mesh_Max_Hole_Edges,
                    p.Mesh_Max_Hole_Diameter, out holes);
            string finalError = afterWeld;
            if (holes > 0 && TryValidate(mesh, out finalError, out signedVolume)) return mesh;
            throw new InvalidOperationException(stage + ": mesh preparation failed.\n" +
                $"Before welding (removed {originalRemoved} degenerate faces): {before}\n" +
                $"Touching-shell repair: {splitStatus}\n" +
                $"After welding (merged {welded} vertices, removed {removed} degenerate faces): {afterWeld}\n" +
                $"After hole filling ({holes} loops filled): {finalError}");
        }
        // Conservative repair for two closed shells sharing a single four-face edge.
        // No vertex positions or triangles are deleted, moved, or added (only indices).
        internal static bool TrySplitTouchingShells(IMesh mesh, out IMesh result, out string status)
        {
            result = null;
            status = "not applicable";
            var ix = mesh.TriangleIndices;
            int faceCount = ix.Count / 3;
            var incident = new Dictionary<long,List<int>>(EdgeKeyComparer.Instance);
            var counts = new Dictionary<long,int>(EdgeKeyComparer.Instance);
            var balance = new Dictionary<long,int>(EdgeKeyComparer.Instance);
            for (int f = 0; f < faceCount; f++)
            {
                for (int j = 0; j < 3; j++)
                {
                    int a = ix[3*f+j], b = ix[3*f+(j+1)%3];
                    long key = ((long)Math.Min(a,b)<<32) | (uint)Math.Max(a,b);
                    List<int> faces;
                    if (!incident.TryGetValue(key, out faces))
                        incident.Add(key, faces = new List<int>());
                    faces.Add(f);
                    AddEdge(counts, balance, a, b);
                }
            }
            var bad = counts.Where(e => e.Value != 2 || balance[e.Key] != 0).ToArray();
            if (bad.Length != 1 || bad[0].Value != 4 || balance[bad[0].Key] != 0)
            {
                status = "requires exactly one balanced four-face edge and otherwise valid edges";
                return false;
            }
            long seam = bad[0].Key;
            var neighbors = new List<int>[faceCount];
            for (int f = 0; f < faceCount; f++) neighbors[f] = new List<int>(3);
            foreach (var pair in incident)
            {
                if (pair.Key == seam) continue;
                int a = pair.Value[0], b = pair.Value[1];
                neighbors[a].Add(b);
                neighbors[b].Add(a);
            }
            var component = Enumerable.Repeat(-1, faceCount).ToArray();
            int componentCount = 0;
            var queue = new Queue<int>();
            for (int f = 0; f < faceCount; f++)
            {
                if (component[f] >= 0) continue;
                component[f] = componentCount;
                queue.Enqueue(f);
                while (queue.Count > 0)
                {
                    int u = queue.Dequeue();
                    foreach (int v in neighbors[u])
                    {
                        if (component[v] >= 0) continue;
                        component[v] = componentCount;
                        queue.Enqueue(v);
                    }
                }
                componentCount++;
            }
            var groups = incident[seam].GroupBy(f => component[f]).ToArray();
            if (groups.Length != 2 || groups.Any(g => g.Count() != 2))
            {
                status = "four incident faces do not separate into two independent two-face shell groups; group sizes=" +
                    string.Join(",", groups.Select(g => g.Count()));
                return false;
            }
            // Duplicate shared vertex IDs by component, keeping the original
            // positions and face order. All face coordinates remain identical.
            var vertices = new Point3DCollection(mesh.Positions);
            var indices = new Int32Collection();
            var owners = Enumerable.Repeat(-1, mesh.Positions.Count).ToArray();
            var remap = new Dictionary<Tuple<int,int>, int>();
            for (int f = 0; f < faceCount; f++)
            for (int j = 0; j < 3; j++)
            {
                int v = ix[3*f+j], c = component[f];
                if (owners[v] < 0) owners[v] = c;
                if (owners[v] == c) { indices.Add(v); continue; }
                var key = Tuple.Create(v,c);
                int duplicate;
                if (!remap.TryGetValue(key, out duplicate))
                {
                    duplicate = vertices.Count;
                    vertices.Add(mesh.Positions[v]);
                    remap.Add(key,duplicate);
                }
                indices.Add(duplicate);
            }
            var candidate = new Mesh(vertices, indices);
            string error;
            if (!TryValidate(candidate, out error))
            {
                status = "split candidate rejected: " + error;
                return false;
            }
            result = candidate;
            status = "split accepted";
            return true;
        }
        private static bool TryValidate(IMesh mesh, out string error)
        {
            double ignored;
            return TryValidate(mesh, out error, out ignored);
        }
        private static bool TryValidate(IMesh mesh, out string error, out double signedVolume)
        {
            EdgeTable ignored;
            return TryValidate(mesh, out error, out signedVolume, out ignored);
        }
        private static bool TryValidate(IMesh mesh, out string error, out double signedVolume,
            out EdgeTable edges)
        {
            signedVolume = 0;
            edges = null;
            try { signedVolume = CheckedVolume(mesh, out edges); error = null; return true; }
            catch (InvalidOperationException ex) { error = ex.Message; return false; }
        }
        private static IMesh FillSmallHoles(IMesh mesh, EdgeTable edges, int maxEdges, double maxDiameter, out int filled)
        {
            filled=0;
            var ix=mesh.TriangleIndices;
            // A failed topology check leaves complete incidence data in original
            // edge order. Earlier failures (e.g. invalid coordinates) do not.
            if (edges == null)
            {
                edges = new EdgeTable(mesh.Positions.Count, ix.Count);
                for (int i = 0; i < ix.Count; i += 3)
                {
                    edges.Add(ix[i], ix[i+1]);
                    edges.Add(ix[i+1], ix[i+2]);
                    edges.Add(ix[i+2], ix[i]);
                }
            }
            var next=new Dictionary<int,int>(); var incoming=new HashSet<int>();
            for(int i = 0; i < edges.Count; i++)
            {
                EdgeState e = edges.Entries[i];
                if(e.Count>2 || (e.Count==2 && e.Balance!=0)) return mesh;
                if(e.Count!=1) continue;
                int a=e.Low, b=e.High;
                // Reverse existing boundary direction for the cap.
                if(e.Balance>0) { int t=a;a=b;b=t; }
                if(next.ContainsKey(a) || !incoming.Add(b)) return mesh;
                next.Add(a,b);
            }
            if(next.Keys.Any(v=>!incoming.Contains(v))) return mesh;
            Int32Collection indices = null; var seen=new HashSet<int>();
            foreach(int start in next.Keys)
            {
                if(seen.Contains(start)) continue;
                var loop=new List<int>(); int v=start;
                do { if(!seen.Add(v)) return mesh; loop.Add(v); v=next[v]; } while(v!=start);
                if(loop.Count<3 || loop.Count>maxEdges) continue;
                var pts=loop.Select(j=>mesh.Positions[j]).ToArray();
                double diameter=0;
                for(int a=0;a<pts.Length;a++) for(int b=a+1;b<pts.Length;b++) diameter=Math.Max(diameter,(pts[a]-pts[b]).Length);
                if(diameter>maxDiameter) continue;
                Vector3D normal=new Vector3D();
                for(int j=1;j<pts.Length-1;j++) normal+=Vector3D.CrossProduct(pts[j]-pts[0],pts[j+1]-pts[0]);
                if(normal.LengthSquared<=1e-24) continue;
                normal.Normalize();
                // Only cap approximately planar, strictly convex simple polygons.
                if(pts.Any(q=>Math.Abs(Vector3D.DotProduct(q-pts[0],normal))>Math.Min(0.01,diameter*0.02))) continue;
                bool convex=true;
                for(int a=0;a<pts.Length && convex;a++)
                {
                    int b=(a+1)%pts.Length;
                    for(int c=0;c<pts.Length;c++) if(c!=a && c!=b && Vector3D.DotProduct(Vector3D.CrossProduct(pts[b]-pts[a],pts[c]-pts[a]),normal)<=1e-12) {convex=false;break;}
                }
                if(!convex) continue;
                if (indices == null) indices = new Int32Collection(ix);
                for(int j=1;j<loop.Count-1;j++) {indices.Add(loop[0]);indices.Add(loop[j]);indices.Add(loop[j+1]);}
                filled++;
            }
            return indices == null ? mesh : new Mesh(mesh.Positions,indices);
        }
        private struct WeldCell : IEquatable<WeldCell>
        {
            public readonly long X, Y, Z;
            public WeldCell(long x, long y, long z) { X = x; Y = y; Z = z; }
            public bool Equals(WeldCell other) { return X == other.X && Y == other.Y && Z == other.Z; }
            public override bool Equals(object obj) { return obj is WeldCell && Equals((WeldCell)obj); }
            public override int GetHashCode()
            {
                unchecked
                {
                    ulong bits = (ulong)X * 0x9e3779b97f4a7c15UL ^ (ulong)Y * 0xc4ceb9fe1a85ec53UL ^ (ulong)Z;
                    return (int)Mix64(bits);
                }
            }
        }
        // Group 8x8x8 fine cells per block. The original 27-cell neighborhood
        // intersects only one or two blocks per axis. Keep the exact fine cell
        // per vertex to reject other cells even at rounded bin boundaries.
        private sealed class WeldGrid
        {
            private readonly Dictionary<WeldCell,int> heads;
            private readonly WeldCell[] cells;
            private readonly int[] next;

            public WeldGrid(int capacity)
            {
                heads = new Dictionary<WeldCell,int>(capacity);
                cells = new WeldCell[capacity];
                next = new int[capacity];
            }

            private static WeldCell Block(long x, long y, long z)
            {
                return new WeldCell(x >> 3, y >> 3, z >> 3);
            }

            // With expected >= 0 this is a read-only proof query over the
            // completed grid. Reject even a tie with another surviving point.
            public int FindOrAdd(Point3D[] vertices, int count, Point3D v, double tolerance, int expected = -1)
            {
                long x=(long)Math.Floor(v.X/tolerance), y=(long)Math.Floor(v.Y/tolerance), z=(long)Math.Floor(v.Z/tolerance);
                double best = tolerance * tolerance;
                int id = -1, rank = -1;
                WeldCell lo = Block(x-1, y-1, z-1), hi = Block(x+1, y+1, z+1);
                for (int k = 0; k <= (lo.Z == hi.Z ? 0 : 1); k++)
                for (int j = 0; j <= (lo.Y == hi.Y ? 0 : 1); j++)
                for (int i = 0; i <= (lo.X == hi.X ? 0 : 1); i++)
                {
                    var key = new WeldCell(i == 0 ? lo.X : hi.X, j == 0 ? lo.Y : hi.Y, k == 0 ? lo.Z : hi.Z);
                    int link;
                    if (!heads.TryGetValue(key, out link)) continue;
                    while (link != 0)
                    {
                        int index = link - 1;
                        link = next[index];
                        WeldCell cell = cells[index];
                        long dx = cell.X-x, dy = cell.Y-y, dz = cell.Z-z;
                        if (dx < -1 || dx > 1 || dy < -1 || dy > 1 || dz < -1 || dz > 1) continue;
                        double distance = (vertices[index]-v).LengthSquared;
                        if (expected >= 0 && index != expected && distance <= tolerance*tolerance)
                            return -1;
                        // The old <= test picked the last equally near point
                        // in z/y/x cell order, then vertex insertion order.
                        int order = (int)(9*dz + 3*dy + dx + 13);
                        if (distance < best || (distance == best && (order > rank || (order == rank && index > id))))
                        {
                            best = distance;
                            rank = order;
                            id = index;
                        }
                    }
                }
                if (id >= 0 || expected >= 0) return id;
                WeldCell block = Block(x,y,z);
                heads.TryGetValue(block, out next[count]);
                heads[block] = count + 1;
                cells[count] = new WeldCell(x,y,z);
                return count;
            }
        }

        // Reject likely order conflicts before paying for cleanup and a full
        // spatial index. This negative screen alone never authorizes a weld.
        private static void CheckShortEdgeOrder(Point3D[] vertices, int[] indices,
            EdgeTable edges, int[] sliceEnds, double tolerance)
        {
            var first = new int[vertices.Length];
            double limit = tolerance * tolerance;
            for (int i = 0; i < edges.Count; i++)
            {
                EdgeState e = edges.Entries[i];
                if ((vertices[e.Low] - vertices[e.High]).LengthSquared > limit) continue;
                if (first[e.High] == 0 || first[e.High] > e.Low + 1)
                    first[e.High] = e.Low + 1;
            }
            var seen = new int[vertices.Length];
            int cursor = 0;
            for (int z = 0; z < sliceEnds.Length; z++)
                while (cursor < sliceEnds[z])
                {
                    int v = indices[cursor++];
                    if (first[v] != 0 && seen[first[v]-1] != z + 1)
                        throw new InvalidOperationException("short edge order varies between slices");
                    seen[v] = z + 1;
                }
        }

        // Called only for a closed, consistently directed surface from the
        // indexed extractor. It rejects repeated coordinates during generation.
        private static bool TryIndexedRepair(Point3D[] raw, int[] triangles, int[] sliceEnds,
            AxisAlignedBox3d bounds, double cube, IParam_config p, out int removed,
            out int welded, out double signedVolume, out int candidates,
            out Point3D[] points, out int[] faces)
        {
            points = null;
            faces = null;
            signedVolume = double.NaN;
            removed = welded = candidates = 0;
            double tolerance = p.Mesh_Weld_Tolerance;
            if (!p.Mesh_Auto_Repair || !(tolerance > 0) ||
                !IsolatedTinyFaces(raw, triangles)) return false;

            // The first cleanup cannot succeed or cap these isolated holes.
            // Weld the original, unmodified array exactly as RepairInvalid does.
            var near = NearGridNodes(raw, bounds, cube, tolerance);
            if (near == null) return false;
            candidates = near.Count;
            var ids = new int[raw.Length];
            for (int i = 0; i < ids.Length; ++i) ids[i] = i;

            // Only the small subset needs the spatial grid. Insertion order
            // among possible neighbours, including exact ties, is unchanged.
            var grid = new WeldGrid(near.Count);
            var kept = new Point3D[near.Count];
            var owners = new int[near.Count];
            int count = 0;
            foreach (int old in near)
            {
                int id = grid.FindOrAdd(kept, count, raw[old], tolerance);
                if (id == count)
                {
                    owners[count] = old;
                    kept[count++] = raw[old];
                }
                else ids[old] = owners[id];
            }
            welded = near.Count - count;
            if (welded == 0) return false;
            if (sliceEnds != null)
            {
                CheckSliceOrder(triangles, sliceEnds, ids, null);
                foreach (int i in near)
                {
                    if (ids[i] == i) continue;
                    int id = Array.BinarySearch(owners, 0, count, ids[i]);
                    if (id < 0 || grid.FindOrAdd(kept, count, raw[i], tolerance, id) != id)
                        throw new InvalidOperationException("ambiguous weld neighborhood");
                }
            }

            // Representatives always precede their merged vertices. Rewrite
            // the original IDs in place to produce the same compact order.
            points = new Point3D[raw.Length - welded];
            int n = 0;
            for (int i = 0; i < raw.Length; ++i)
            {
                if (ids[i] == i) { ids[i] = n; points[n++] = raw[i]; }
                else ids[i] = ids[ids[i]];
            }
            faces = new int[triangles.Length];
            for (int i = 0; i < faces.Length; ++i) faces[i] = ids[triangles[i]];
            removed = CleanArrays(points, ref faces);
            EdgeTable edges;
            bool tiny;
            try { signedVolume = CheckArrays(points, faces, false, out edges, out tiny); }
            catch (InvalidOperationException) { return false; } // allow ordinary hole handling
            return true;
        }

        // CleanTriangles measures area directly. CheckArrays subtracts a
        // common origin first and can round differently. Match the former
        // here, then check each possible starting vertex of a cap loop.
        private static bool IsolatedTinyFaces(Point3D[] v, int[] ix)
        {
            bool[] used = null;
            for (int i = 0; i < ix.Length; i += 3)
            {
                int a = ix[i], b = ix[i+1], c = ix[i+2];
                if (!TinyFace(ref v[a], ref v[b], ref v[c])) continue;
                if (used == null) used = new bool[v.Length];
                if (used[a] || used[b] || used[c]) return false;
                if (!TinyFace(ref v[b], ref v[c], ref v[a]) ||
                    !TinyFace(ref v[c], ref v[a], ref v[b])) return false;
                used[a] = used[b] = used[c] = true;
            }
            // In a closed raw mesh these removals leave disjoint 3-edge
            // boundaries. Their cap normals fail FillSmallHoles' area test.
            return used != null;
        }

        // Different grid edges closer than a quarter cube must share a
        // lattice node. Both crossings must be close to it on every axis.
        // This is only a broad phase. The unchanged WeldGrid decides every
        // merge in world coordinates. Decline ill-scaled lattices.
        private static List<int> NearGridNodes(Point3D[] points, AxisAlignedBox3d box,
            double cube, double tolerance)
        {
            if (!(cube >= 1e-12 && cube <= 1e12 && tolerance < 0.25 * cube)) return null;
            double limit = 1e8 * cube;
            if (!(box.Min.x >= -limit && box.Min.y >= -limit && box.Min.z >= -limit &&
                  box.Max.x <= limit && box.Max.y <= limit && box.Max.z <= limit)) return null;
            // At most 2e8 lattice steps per axis. The extra 1e-5 cell
            // exceeds roundoff in node construction, interpolation (including
            // the near-iso bias), and conversion back to lattice coordinates.
            double inv = 1.0 / cube, radius = tolerance * inv + 1e-5;
            var result = new List<int>();
            for (int i = 0; i < points.Length; ++i)
            {
                double x = (points[i].X - box.Min.x) * inv;
                if (Math.Abs(x - (int)(x + 0.5)) > radius) continue;
                double y = (points[i].Y - box.Min.y) * inv;
                if (Math.Abs(y - (int)(y + 0.5)) > radius) continue;
                double z = (points[i].Z - box.Min.z) * inv;
                if (Math.Abs(z - (int)(z + 0.5)) <= radius) result.Add(i);
            }
            return result;
        }

        private static void CheckSliceOrder(int[] indices, int[] sliceEnds, int[] ids, int[] owners)
        {
            // g3 1.0.324 can interleave Z slices, but each emits vertices
            // in Y, X, triangle-table order. Every discarded point must
            // follow its owner in EVERY slice that can introduce it.
            // No other owner may be within tolerance. Inductively this
            // fixes every winner for every interleaving of those slices.
            var seen = new int[ids.Length];
            int cursor = 0;
            for (int z = 0; z < sliceEnds.Length; z++)
            {
                while (cursor < sliceEnds[z])
                {
                    int old = indices[cursor++], id = ids[old];
                    if (old == (owners == null ? id : owners[id])) seen[id] = z + 1;
                    else if (seen[id] != z + 1)
                        throw new InvalidOperationException("weld order varies between slices");
                }
            }
            if (cursor != indices.Length)
                throw new InvalidOperationException("incomplete slice order");
        }

        private static IMesh Weld(IMesh input, double tolerance = 0)
        {
            return WeldCore(input, tolerance, null);
        }

        private static IMesh WeldCore(IMesh input, double tolerance, int[] sliceEnds)
        {
            var vertices = new Point3D[input.Positions.Count];
            input.Positions.CopyTo(vertices, 0);
            var ids = new int[vertices.Length];
            var map = new Dictionary<Point3D,int>(vertices.Length, PointKeyComparer.Instance);
            var grid = tolerance > 0 ? new WeldGrid(vertices.Length) : null;
            var owners = sliceEnds == null ? null : new int[vertices.Length];
            int count = 0;
            for (int i = 0; i < ids.Length; i++)
            {
                Point3D v = vertices[i];
                if (!Finite(v.X)||!Finite(v.Y)||!Finite(v.Z)) throw new InvalidOperationException("Invalid vertex.");
                int id;
                if (!map.TryGetValue(v,out id))
                {
                    id = grid == null ? count : grid.FindOrAdd(vertices, count, v, tolerance);
                    // Compact in place. The write cursor never passes the reader.
                    if (id == count)
                    {
                        if (owners != null) owners[count] = i;
                        vertices[count++] = v;
                    }
                    map.Add(v,id);
                }
                ids[i]=id;
            }
            var indices = new int[input.TriangleIndices.Count];
            input.TriangleIndices.CopyTo(indices, 0);
            if (owners != null && count < ids.Length)
            {
                CheckSliceOrder(indices, sliceEnds, ids, owners);
                for (int i = 0; i < ids.Length; ++i)
                {
                    int id = ids[i];
                    if (owners[id] != i && (grid == null ||
                        grid.FindOrAdd(vertices, count, input.Positions[i], tolerance, id) != id))
                        throw new InvalidOperationException("ambiguous weld neighborhood");
                }
            }
            for (int i = 0; i < indices.Length; i++) indices[i] = ids[indices[i]];
            Array.Resize(ref vertices, count);
            return new Mesh(vertices,indices);
        }
        private static IMesh CleanTriangles(IMesh mesh, out int removed)
        {
            var positions = new Point3D[mesh.Positions.Count];
            mesh.Positions.CopyTo(positions, 0);
            var ix = new int[mesh.TriangleIndices.Count];
            mesh.TriangleIndices.CopyTo(ix, 0);
            removed = CleanArrays(positions, ref ix);
            return removed == 0 ? mesh : new Mesh(positions, ix);
        }

        // Preserve the direct cross-product test and arithmetic order while
        // avoiding temporary WPF vectors in both cleanup scans.
        private static bool TinyFace(ref Point3D a, ref Point3D b, ref Point3D c)
        {
            double bx = b.X-a.X, by = b.Y-a.Y, bz = b.Z-a.Z;
            double cx = c.X-a.X, cy = c.Y-a.Y, cz = c.Z-a.Z;
            double x = by*cz - bz*cy, y = bz*cx - bx*cz, z = bx*cy - by*cx;
            return x*x + y*y + z*z <= 1e-24;
        }

        private static int CleanArrays(Point3D[] positions, ref int[] ix)
        {
            int removed = 0;
            if (ix.Length % 3 != 0)
                throw new InvalidOperationException("Malformed triangle indices.");
            for (int i = 0; i < ix.Length; i += 3)
            {
                int a = ix[i], b = ix[i+1], c = ix[i+2];
                if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length ||
                    (uint)c >= (uint)positions.Length)
                    throw new InvalidOperationException("Triangle index out of range.");
                if (a == b || b == c || c == a ||
                    TinyFace(ref positions[a], ref positions[b], ref positions[c]))
                {
                    removed++;
                    continue;
                }
                if (removed != 0)
                {
                    int j = i - 3 * removed;
                    ix[j] = a; ix[j+1] = b; ix[j+2] = c;
                }
            }
            if (removed != 0) Array.Resize(ref ix, ix.Length - 3 * removed);
            return removed;
        }
        // Edge incidence and orientation checks; not a self-intersection or full manifold test.
        // Packed endpoint IDs are unique, but Int64.GetHashCode() XORs the
        // two halves on .NET Framework. Nearby mesh indices collide heavily.
        // MurmurHash3's 64-bit finalizer mixes both endpoint IDs before folding.
        private static ulong Mix64(ulong x)
        {
            unchecked
            {
                x ^= x >> 33; x *= 0xff51afd7ed558ccdUL;
                x ^= x >> 33; x *= 0xc4ceb9fe1a85ec53UL;
                return x ^ (x >> 33);
            }
        }
        internal sealed class EdgeKeyComparer : IEqualityComparer<long>
        {
            public static readonly EdgeKeyComparer Instance = new EdgeKeyComparer();
            public bool Equals(long a, long b) { return a == b; }
            public int GetHashCode(long key)
            {
                unchecked { ulong x = Mix64((ulong)key); return (int)(x ^ (x >> 32)); }
            }
        }
        private sealed class PointKeyComparer : IEqualityComparer<Point3D>
        {
            public static readonly PointKeyComparer Instance = new PointKeyComparer();
            public bool Equals(Point3D a, Point3D b) { return a.Equals(b); }
            private static ulong Bits(double x)
            {
                // Equal signed zeros must produce identical hashes.
                return x == 0 ? 0UL : unchecked((ulong)BitConverter.DoubleToInt64Bits(x));
            }
            public int GetHashCode(Point3D p)
            {
                unchecked
                {
                    ulong x = Mix64(Bits(p.X) + 0x9e3779b97f4a7c15UL);
                    x = Mix64(x ^ Bits(p.Y));
                    x = Mix64(x ^ Bits(p.Z));
                    return (int)(x ^ (x >> 32));
                }
            }
        }
        private struct EdgeState
        {
            public int Low, High, Count, Balance, Next;
        }

        // Index by the smaller vertex, then search its short adjacency list.
        // Entries stay in first-seen order for diagnostics and cap triangulation.
        // Even matched pairs stay in the table so a third or fourth face cannot
        // be mistaken for a new edge.
        private sealed class EdgeTable
        {
            public EdgeState[] Entries;
            public int Count;
            private readonly int[] heads;
            private Dictionary<long,int> overflow;

            public EdgeTable(int vertices, int indices)
            {
                heads = new int[vertices];
                // Closed surfaces have indices/2 edges. Allow a small open seam.
                Entries = new EdgeState[indices/2 + indices/100 + 1];
            }

            public void Add(int a, int b)
            {
                int low = Math.Min(a,b), high = Math.Max(a,b);
                int direction = a < b ? 1 : -1;
                int head = heads[low], steps = 0;
                for (int link = head; link != 0; link = Entries[link-1].Next)
                {
                    int i = link - 1;
                    if (Entries[i].High == high)
                    {
                        Entries[i].Count++;
                        Entries[i].Balance += direction;
                        return;
                    }
                    steps++;
                }
                // Bound work per incidence on fans with many spokes. Only
                // spill new edges after the first 16 neighbors of this vertex.
                if (steps >= 16)
                {
                    if (overflow == null) overflow = new Dictionary<long,int>(EdgeKeyComparer.Instance);
                    long key = ((long)low << 32) | (uint)high;
                    int i;
                    if (overflow.TryGetValue(key, out i))
                    {
                        Entries[i].Count++;
                        Entries[i].Balance += direction;
                        return;
                    }
                    overflow.Add(key, Count);
                }
                else heads[low] = Count + 1;
                if (Count == Entries.Length) Array.Resize(ref Entries, checked(Count * 2));
                Entries[Count++] = new EdgeState { Low=low, High=high, Count=1, Balance=direction, Next=head };
            }
        }
        internal static double CheckedVolume(IMesh mesh)
        {
            EdgeTable ignored;
            return CheckedVolume(mesh, out ignored);
        }
        internal static double CheckedArrayVolume(Point3D[] positions, int[] indices)
        {
            EdgeTable edges;
            bool tiny;
            return CheckArrays(positions, indices, false, out edges, out tiny);
        }
        private static double CheckedVolume(IMesh mesh, out EdgeTable complete)
        {
            complete = null;
            int n = mesh.Positions.Count, m = mesh.TriangleIndices.Count;
            if (n==0 || m==0 || m%3!=0)
                throw new InvalidOperationException("Empty or malformed mesh.");
            // Work on arrays to avoid repeated WPF Freezable access checks.
            var positions = new Point3D[n];
            mesh.Positions.CopyTo(positions, 0);
            var indices = new int[m];
            mesh.TriangleIndices.CopyTo(indices, 0);
            bool tiny;
            return CheckArrays(positions, indices, false, out complete, out tiny);
        }

        // Only an indexed MC candidate can defer a geometric degeneracy.
        // Never accept or use the volume of that provisional surface.
        private static double CheckArrays(Point3D[] positions, int[] indices, bool inspectRaw,
            out EdgeTable complete, out bool tiny)
        {
            complete = null;
            tiny = false;
            int n = positions.Length, m = indices.Length;
            if (n == 0 || m == 0 || m % 3 != 0)
                throw new InvalidOperationException("Empty or malformed mesh.");
            foreach (Point3D point in positions)
                if (!Finite(point.X) || !Finite(point.Y) || !Finite(point.Z))
                    throw new InvalidOperationException("Invalid vertex.");
            var edges = new EdgeTable(n, m);
            Point3D origin = positions[0];
            double sum = 0;
            for (int i=0; i<m; i+=3)
            {
                int a=indices[i], b=indices[i+1], c=indices[i+2];
                if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n)
                    throw new InvalidOperationException("Triangle index out of range.");
                // Preserve the original two subtractions in the area check,
                // since changing the reference point can affect marginal faces.
                double ax = positions[a].X-origin.X, ay = positions[a].Y-origin.Y, az = positions[a].Z-origin.Z;
                double bx = positions[b].X-origin.X, by = positions[b].Y-origin.Y, bz = positions[b].Z-origin.Z;
                double cx = positions[c].X-origin.X, cy = positions[c].Y-origin.Y, cz = positions[c].Z-origin.Z;
                double ux = bx-ax, uy = by-ay, uz = bz-az, vx = cx-ax, vy = cy-ay, vz = cz-az;
                double nx = uy*vz - uz*vy, ny = uz*vx - ux*vz, nz = ux*vy - uy*vx;
                if (a==b || b==c || c==a)
                    throw new InvalidOperationException("Degenerate triangle detected.");
                if (nx*nx + ny*ny + nz*nz <= 1e-24)
                {
                    if (!inspectRaw) throw new InvalidOperationException("Degenerate triangle detected.");
                    tiny = true;
                }
                edges.Add(a,b); edges.Add(b,c); edges.Add(c,a);
                if (!tiny) sum += ax*(by*cz-bz*cy) + ay*(bz*cx-bx*cz) + az*(bx*cy-by*cx);
            }
            complete = edges;
            int open=0, nonmanifold=0, inconsistent=0;
            var badEdges = new List<string>();
            for (int i = 0; i < edges.Count; i++)
            {
                EdgeState e = edges.Entries[i];
                if (e.Count==1) open++;
                else if (e.Count>2)
                {
                    nonmanifold++;
                    if (badEdges.Count<2)
                    {
                        int a=e.Low, b=e.High;
                        Point3D u=positions[a], v=positions[b];
                        badEdges.Add(FormattableString.Invariant(
                            $"edge {a}-{b}: {e.Count} incident faces; ({u.X:G9}, {u.Y:G9}, {u.Z:G9}) to ({v.X:G9}, {v.Y:G9}, {v.Z:G9}) mm"));
                    }
                }
                else if (e.Balance!=0) inconsistent++;
            }
            if (open+nonmanifold+inconsistent>0)
                throw new InvalidOperationException(
                    $"Mesh edge validation failed: open={open}, " +
                    $"nonmanifold={nonmanifold}, inconsistent orientation={inconsistent}; " +
                    $"total unique edges={edges.Count}, triangles={m/3}." +
                    (badEdges.Count>0 ? " " + string.Join("; ",badEdges) : ""));
            if (tiny) return double.NaN;
            if (!Finite(sum)||Math.Abs(sum)<1e-12) throw new InvalidOperationException("Invalid mesh volume.");
            return sum/6;
        }
        private static void AddEdge(Dictionary<long,int> counts,Dictionary<long,int> balance,int a,int b)
        {
            long key=((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
            int n,s; counts.TryGetValue(key,out n); balance.TryGetValue(key,out s);
            counts[key]=n+1; balance[key]=s+(a<b?1:-1);
        }
    }
}
