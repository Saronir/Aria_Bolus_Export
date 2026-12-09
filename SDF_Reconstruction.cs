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
            var dm = new DMesh3();
            foreach (Point3D v in input.Positions) dm.AppendVertex(new Vector3d(v.X, v.Y, v.Z));
            for (int i = 0; i < input.TriangleIndices.Count; i += 3)
            {
                int a = input.TriangleIndices[i], b = input.TriangleIndices[i+1], c = input.TriangleIndices[i+2];
                if (dm.AppendTriangle(a, signedVolume > 0 ? b : c, signedVolume > 0 ? c : b) < 0)
                    throw new InvalidOperationException("Input triangle rejected by geometry3Sharp.");
            }
            double inputSeconds = timer.Elapsed.TotalSeconds;
            // The exact band covers the filter support plus any requested offset.
            double band = Math.Ceiling((3 * sigma + offset + 2 * Math.Max(h, cube)) / h) + 3;
            if (band > 256) throw new InvalidOperationException("SDF band too large; increase spacing or reduce sigma/offset.");
            int width = Math.Max(3, (int)band);
            var verticesIn = input.Positions;
            // Conservative pre-allocation estimate; library padding is version dependent.
            double nxEst = Math.Ceiling((verticesIn.Max(v => v.X) - verticesIn.Min(v => v.X)) / h) + 2.0 * width + 10;
            double nyEst = Math.Ceiling((verticesIn.Max(v => v.Y) - verticesIn.Min(v => v.Y)) / h) + 2.0 * width + 10;
            double nzEst = Math.Ceiling((verticesIn.Max(v => v.Z) - verticesIn.Min(v => v.Z)) / h) + 2.0 * width + 10;
            if (nxEst * nyEst * nzEst > p.Sdf_Max_Grid_Samples)
                throw new InvalidOperationException("Estimated SDF grid exceeds configured sample limit. Increase voxel spacing.");
            if ((nxEst*h/cube+3)*(nyEst*h/cube+3)*(nzEst*h/cube+3) > p.Sdf_Max_Grid_Samples)
                throw new InvalidOperationException("Estimated marching cubes grid exceeds configured sample limit. Increase cube size.");
            var sdf = new MeshSignedDistanceGrid(dm, (float)h);
            sdf.ExactBandWidth = width;
            timer.Restart();
            sdf.Compute();
            double sdfSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            var grid = sdf.Grid;
            int nx = grid.ni, ny = grid.nj, nz = grid.nk;
            long count = (long)nx * ny * nz;
            if (count > p.Sdf_Max_Grid_Samples) throw new InvalidOperationException("SDF grid exceeds sample limit.");
            var data = new float[(int)count];
            bool inside = false;
            for (int z=0; z<nz; z++)
            for (int y=0; y<ny; y++)
            for (int x=0; x<nx; x++)
            {
                float v = grid[x,y,z];
                if (!Finite(v)) throw new InvalidOperationException("Non-finite SDF sample.");
                data[x+nx*(y+ny*z)] = v;
                inside |= v < 0;
            }
            if (!inside) throw new InvalidOperationException("No interior SDF samples. Check mesh or reduce spacing.");
            GaussianFilter.Smooth(data,nx,ny,nz,sigma/sdf.CellSize);
            double maxIso = p.Sdf_Preserve_Volume ? offset : 0;
            for (int z=0; z<nz; z++)
            for (int y=0; y<ny; y++)
            for (int x=0; x<nx; x++)
            {
                float v = data[x+nx*(y+ny*z)];
                if (!Finite(v)) throw new InvalidOperationException("Non-finite smoothed SDF sample.");
                if ((x==0 || y==0 || z==0 || x==nx-1 || y==ny-1 || z==nz-1) && v <= maxIso)
                    throw new InvalidOperationException("SDF boundary is not outside the requested surface. More padding required.");
                grid[x,y,z] = v;
            }
            double filterSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            var field = new DenseGridTrilinearImplicit(grid,sdf.GridOrigin,sdf.CellSize);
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
                if (FieldVolumeEstimator.TryCreate(data, nx, ny, nz, sdf.CellSize, offset,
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
            var origin = sdf.GridOrigin;
            var gridOrigin = new Point3D(origin.x, origin.y, origin.z);
            MeshSolution solution;
            try
            {
                solution = SolveMesh(field, data, nx, ny, nz, gridOrigin, sdf.CellSize,
                    cube, seed, target, offset, tol, p, extractionTrace, trace);
            }
            catch (InvalidOperationException ex) when (seed != 0)
            {
                // An approximate seed may produce invalid topology or fail correction.
                // Retry the original solver at zero, with an independent mesh bracket.
                // Do not suppress unrelated errors or relax any geometry checks.
                trace.Add("Hybrid mesh solve failed; restarting at c=0: " + ex.Message.Split('\n')[0]);
                meshStart = 0;
                solution = SolveMesh(field, data, nx, ny, nz, gridOrigin, sdf.CellSize,
                    cube, 0, target, offset, tol, p, extractionTrace, trace);
            }
            double meshSeconds = meshTimer.Elapsed.TotalSeconds;
            IMesh best = solution.Mesh;
            double iso = solution.Iso, bestVolume = solution.Volume;
            int extractions = extractionTrace.Count;
            double extractionSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            // STL has no vertex indices: coincident seams would reconnect on import.
            // For a split input, require the final surface to remain valid after
            // exact coordinate welding, rather than exporting the separated seam.
            if (inputSplit > 0)
            {
                IMesh stlTopology = Weld(best, 0);
                string stlError;
                if (!TryValidate(stlTopology, out stlError))
                    throw new InvalidOperationException("SDF output still contains invalid topology after exact STL coordinate welding: " + stlError);
            }
            // Enforce outward aggregate orientation, without altering geometry.
            // Every accepted candidate already passed CheckedVolume in Extract.
            // Preserve the final explicit validation as a safety check.
            double finalSignedVolume = CheckedVolume(best);
            bestVolume = Math.Abs(finalSignedVolume);
            if (p.Sdf_Preserve_Volume && Math.Abs(bestVolume-target)/target > tol)
                throw new InvalidOperationException("Final mesh volume is outside tolerance. No STL exported.");
            if (finalSignedVolume < 0)
                for (int i=0; i<best.TriangleIndices.Count; i+=3)
                { int tmp=best.TriangleIndices[i+1]; best.TriangleIndices[i+1]=best.TriangleIndices[i+2]; best.TriangleIndices[i+2]=tmp; }
            double finalSeconds = timer.Elapsed.TotalSeconds;
            report = FormattableString.Invariant($"Repaired input volume: {target/1000:F4} cm³\nOutput volume: {bestVolume/1000:F4} cm³\nVolume change: {100*(bestVolume-target)/target:F4}%\nIsovalue: {iso:F4} mm\nInput triangles: {source.TriangleIndices.Count/3}\nInput degenerate triangles removed: {inputRemoved}\nInput welded vertices: {inputWelded}\nInput holes filled: {inputHoles}\nInput vertices duplicated for touching-shell repair: {inputSplit}\nOutput triangles: {best.TriangleIndices.Count/3}\nGrid: {nx} x {ny} x {nz}\nTiming: input preparation {inputSeconds:F2} s; SDF grid {sdfSeconds:F2} s; grid copy + Gaussian {filterSeconds:F2} s; field + extraction + correction {extractionSeconds:F2} s ({extractions} extraction attempts); final checks {finalSeconds:F2} s\nVolume solver: {p.Sdf_Volume_Solver}; field predictor {fieldSeconds:F3} s; {fieldStatus}\nMesh solve: {meshSeconds:F3} s; successful solve started at c={meshStart:G8} mm\nInitial extraction of successful solve: {solution.InitialSeconds:F3} s; initial volume error: {100*(solution.InitialVolume-target)/target:F5}%\nOther mesh solve work (including any restart): {Math.Max(0,meshSeconds-solution.InitialSeconds):F3} s; gradient integration in successful solve: {solution.GradientSeconds:F3} s\nCorrection: {solution.Status}; Newton trials {solution.NewtonTrials}; fallback trials {solution.FallbackTrials}; rejected trials {solution.RejectedTrials} (successful solve only)\nPreparation: mixed edge hashing + indexed fast path.\nExperimental only: local thickness and surface accuracy are not validated.");
            if (trace.Count > 0) report += "\nCorrection trace:\n" + string.Join("\n", trace);
            if (extractionTrace.Count > 0) report += "\nExtraction breakdown:\n" + string.Join("\n", extractionTrace);
            return best;
        }
        // The same validated mesh solver is used by both MESH and HYBRID modes.
        // Only the starting isovalue changes; no approximate volume sets a mesh bracket.
        private sealed class MeshSolution
        {
            public IMesh Mesh;
            public double Iso, Volume, InitialVolume, InitialSeconds, GradientSeconds;
            public int NewtonTrials, FallbackTrials, RejectedTrials;
            public string Status;
        }

        private static MeshSolution SolveMesh(DenseGridTrilinearImplicit field, float[] data,
            int nx, int ny, int nz, Point3D gridOrigin, double h, double cube,
            double seed, double target, double offset, double tol, IParam_config p,
            List<string> extractionTrace, List<string> trace)
        {
            var timer = Stopwatch.StartNew();
            double iso = seed;
            int extractions = 1;
            double signedBest;
            IMesh best = Extract(field,cube,iso,p,out signedBest,extractionTrace);
            double bestVolume = Math.Abs(signedBest);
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
                            derivative = EstimateVolumeDerivative(best, data, nx, ny, nz,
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
                    double signedTrial;
                    IMesh candidate;
                    try { candidate = Extract(field,cube,trial,p,out signedTrial,extractionTrace); }
                    catch (InvalidOperationException ex)
                    {
                        rejectedTrials++;
                        lastInvalid = trial;
                        lastRejection = ex.Message;
                        trace.Add(FormattableString.Invariant($"{method}: c={trial:G8} rejected"));
                        continue;
                    }
                    lastInvalid = double.NaN;
                    double volume = Math.Abs(signedTrial);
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
            return new MeshSolution { Mesh=best, Iso=iso, Volume=bestVolume,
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

        private static double Lerp(double a, double b, double t)
        { return a + (b-a)*t; }

        // Analytic partial derivatives of a trilinear cell, in physical units.
        // Flat storage is x + nx*(y + ny*z), matching the smoothed SDF buffer.
        private static double GradientMagnitude(float[] data, int nx, int ny, int nz,
            Point3D origin, double h, Point3D point)
        {
            double x=(point.X-origin.X)/h, y=(point.Y-origin.Y)/h, z=(point.Z-origin.Z)/h;
            if (!Finite(x) || !Finite(y) || !Finite(z) ||
                x<0 || y<0 || z<0 || x>nx-1 || y>ny-1 || z>nz-1 ||
                nx<2 || ny<2 || nz<2) return double.NaN;
            int ix=Math.Min(nx-2,(int)Math.Floor(x));
            int iy=Math.Min(ny-2,(int)Math.Floor(y));
            int iz=Math.Min(nz-2,(int)Math.Floor(z));
            double u=x-ix, v=y-iy, w=z-iz;
            int stride=nx*ny, i=ix+nx*iy+stride*iz;
            double p000=data[i], p100=data[i+1];
            double p010=data[i+nx], p110=data[i+nx+1];
            double p001=data[i+stride], p101=data[i+stride+1];
            double p011=data[i+stride+nx], p111=data[i+stride+nx+1];
            double gx=Lerp(Lerp(p100-p000,p110-p010,v),Lerp(p101-p001,p111-p011,v),w)/h;
            double gy=Lerp(Lerp(p010-p000,p110-p100,u),Lerp(p011-p001,p111-p101,u),w)/h;
            double gz=Lerp(Lerp(p001-p000,p101-p100,u),Lerp(p011-p010,p111-p110,u),v)/h;
            return Math.Sqrt(gx*gx+gy*gy+gz*gz);
        }
        // Profile each stage separately, including failures. No geometry changes.
        private static IMesh Extract(DenseGridTrilinearImplicit field, double cube, double iso,
            IParam_config p, out double signedVolume, List<string> extractionTrace)
        {
            var sw = Stopwatch.StartNew();
            double generationSeconds = 0, conversionSeconds = 0, preparationSeconds = 0;
            string stage = "Marching Cubes";
            int triangles = 0, removed = 0, holes = 0, welded = 0, split = 0;
            bool success = false;
            try
            {
                var mc = new MarchingCubes { Implicit=field, Bounds=field.Bounds(), CubeSize=cube, IsoValue=iso };
                mc.Generate();
                generationSeconds = sw.Elapsed.TotalSeconds;
                sw.Restart();
                stage = "mesh conversion";
                var vertices = new Point3DCollection();
                var indices = new Int32Collection();
                var map = new Dictionary<int,int>();
                foreach (int vid in mc.Mesh.VertexIndices())
                {
                    Vector3d v = mc.Mesh.GetVertex(vid);
                    map.Add(vid,vertices.Count);
                    vertices.Add(new Point3D(v.x,v.y,v.z));
                }
                foreach (int tid in mc.Mesh.TriangleIndices())
                {
                    Index3i t=mc.Mesh.GetTriangle(tid);
                    indices.Add(map[t.a]); indices.Add(map[t.b]); indices.Add(map[t.c]);
                }
                triangles = indices.Count/3;
                IMesh raw = new Mesh(vertices,indices);
                conversionSeconds = sw.Elapsed.TotalSeconds;
                sw.Restart();
                stage = "mesh preparation";
                IMesh cleaned = Prepare(raw, p, FormattableString.Invariant($"Marching Cubes output at isovalue {iso:G9}"), out removed, out holes, out welded, out split, false, out signedVolume);
                preparationSeconds = sw.Elapsed.TotalSeconds;
                success = true;
                return cleaned;
            }
            finally
            {
                if (!success)
                {
                    if (stage == "Marching Cubes") generationSeconds = sw.Elapsed.TotalSeconds;
                    else if (stage == "mesh conversion") conversionSeconds = sw.Elapsed.TotalSeconds;
                    else preparationSeconds = sw.Elapsed.TotalSeconds;
                }
                string details = success ? $"removed {removed}, welded {welded}, holes {holes}" : $"failed in {stage}";
                extractionTrace.Add(FormattableString.Invariant(
                    $"c={iso:G8}: MC {generationSeconds:F3}s; conversion {conversionSeconds:F3}s; preparation {preparationSeconds:F3}s; triangles {triangles}; {details}"));
            }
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
            if (TryValidate(source, out before, out signedVolume)) return source;
            IMesh indexed = CleanTriangles(source, out removed);
            if (removed > 0 && TryValidate(indexed, out before, out signedVolume)) return indexed;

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
                IMesh capped = FillSmallHoles(indexed, p.Mesh_Max_Hole_Edges,
                    p.Mesh_Max_Hole_Diameter, out filled);
                string capError;
                if (filled > 0 && TryValidate(capped, out capError, out signedVolume))
                {
                    holes = filled;
                    return capped;
                }
            }

            IMesh mesh = Weld(source, p.Mesh_Weld_Tolerance);
            welded = source.Positions.Count - mesh.Positions.Count;
            mesh = CleanTriangles(mesh, out removed);
            string afterWeld;
            if (TryValidate(mesh, out afterWeld, out signedVolume)) return mesh;
            if (p.Mesh_Fill_Holes)
                mesh = FillSmallHoles(mesh, p.Mesh_Max_Hole_Edges,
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
        private static bool TrySplitTouchingShells(IMesh mesh, out IMesh result, out string status)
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
            signedVolume = 0;
            try { signedVolume = CheckedVolume(mesh); error = null; return true; }
            catch (InvalidOperationException ex) { error = ex.Message; return false; }
        }
        private static IMesh FillSmallHoles(IMesh mesh, int maxEdges, double maxDiameter, out int filled)
        {
            filled=0;
            var counts=new Dictionary<long,int>(EdgeKeyComparer.Instance); var balance=new Dictionary<long,int>(EdgeKeyComparer.Instance);
            var ix=mesh.TriangleIndices;
            for(int i=0;i<ix.Count;i+=3) { AddEdge(counts,balance,ix[i],ix[i+1]); AddEdge(counts,balance,ix[i+1],ix[i+2]); AddEdge(counts,balance,ix[i+2],ix[i]); }
            var next=new Dictionary<int,int>(); var incoming=new HashSet<int>();
            foreach(var e in counts)
            {
                if(e.Value>2 || (e.Value==2 && balance[e.Key]!=0)) return mesh;
                if(e.Value!=1) continue;
                int a=(int)(e.Key>>32), b=(int)(uint)e.Key;
                // Reverse existing boundary direction for the cap.
                if(balance[e.Key]>0) { int t=a;a=b;b=t; }
                if(next.ContainsKey(a) || !incoming.Add(b)) return mesh;
                next.Add(a,b);
            }
            if(next.Keys.Any(v=>!incoming.Contains(v))) return mesh;
            var indices=new Int32Collection(ix); var seen=new HashSet<int>();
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
                for(int j=1;j<loop.Count-1;j++) {indices.Add(loop[0]);indices.Add(loop[j]);indices.Add(loop[j+1]);}
                filled++;
            }
            return new Mesh(mesh.Positions,indices);
        }
        private static IMesh Weld(IMesh input, double tolerance = 0)
        {
            var vertices=new Point3DCollection(); var indices=new Int32Collection();
            var map=new Dictionary<Point3D,int>(input.Positions.Count, PointKeyComparer.Instance); var bins = new Dictionary<Tuple<long,long,long>, List<int>>(); var ids=new int[input.Positions.Count];
            for (int i=0;i<ids.Length;i++)
            {
                Point3D v=input.Positions[i];
                if (!Finite(v.X)||!Finite(v.Y)||!Finite(v.Z)) throw new InvalidOperationException("Invalid vertex.");
                int id;
                if (!map.TryGetValue(v,out id))
                {
                    id = -1;
                    if (tolerance > 0)
                    {
                        long x=(long)Math.Floor(v.X/tolerance), y=(long)Math.Floor(v.Y/tolerance), z=(long)Math.Floor(v.Z/tolerance);
                        double best=tolerance*tolerance;
                        for(int dz=-1;dz<=1;dz++) for(int dy=-1;dy<=1;dy++) for(int dx=-1;dx<=1;dx++)
                        {
                            List<int> bucket;
                            if (!bins.TryGetValue(Tuple.Create(x+dx,y+dy,z+dz),out bucket)) continue;
                            foreach(int j in bucket) { double d=(vertices[j]-v).LengthSquared; if(d<=best) {best=d;id=j;} }
                        }
                        if(id<0) { id=vertices.Count; vertices.Add(v); var key=Tuple.Create(x,y,z); List<int> bucket; if(!bins.TryGetValue(key,out bucket)) bins[key]=bucket=new List<int>(); bucket.Add(id); }
                    }
                    else { id=vertices.Count; vertices.Add(v); }
                    map.Add(v,id);
                }
                ids[i]=id;
            }
            foreach (int i in input.TriangleIndices) indices.Add(ids[i]);
            return new Mesh(vertices,indices);
        }
        private static IMesh CleanTriangles(IMesh mesh, out int removed)
        {
            removed = 0;
            var positions = new Point3D[mesh.Positions.Count];
            mesh.Positions.CopyTo(positions, 0);
            var ix = new int[mesh.TriangleIndices.Count];
            mesh.TriangleIndices.CopyTo(ix, 0);
            if (ix.Length % 3 != 0)
                throw new InvalidOperationException("Malformed triangle indices.");
            // Allocate replacement indices only on the first degenerate face.
            List<int> kept = null;
            for (int i = 0; i < ix.Length; i += 3)
            {
                int a = ix[i], b = ix[i+1], c = ix[i+2];
                if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length ||
                    (uint)c >= (uint)positions.Length)
                    throw new InvalidOperationException("Triangle index out of range.");
                if (a == b || b == c || c == a ||
                    Vector3D.CrossProduct(positions[b]-positions[a],positions[c]-positions[a]).LengthSquared <= 1e-24)
                {
                    if (kept == null)
                    {
                        kept = new List<int>(ix.Length);
                        for (int j=0; j<i; j++) kept.Add(ix[j]);
                    }
                    removed++;
                    continue;
                }
                if (kept != null) { kept.Add(a); kept.Add(b); kept.Add(c); }
            }
            return kept == null ? mesh : new Mesh(mesh.Positions, new Int32Collection(kept));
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
        private sealed class EdgeKeyComparer : IEqualityComparer<long>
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
            public int Count;
            public int Balance;
        }
        private static void AccumulateEdge(Dictionary<long,EdgeState> edges, int a, int b)
        {
            long key = ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
            EdgeState state;
            edges.TryGetValue(key, out state);
            state.Count++;
            state.Balance += a < b ? 1 : -1;
            edges[key] = state;
        }
        private static double CheckedVolume(IMesh mesh)
        {
            int n = mesh.Positions.Count, m = mesh.TriangleIndices.Count;
            if (n==0 || m==0 || m%3!=0)
                throw new InvalidOperationException("Empty or malformed mesh.");
            // Work on arrays to avoid repeated WPF Freezable access checks.
            var positions = new Point3D[n];
            mesh.Positions.CopyTo(positions, 0);
            var indices = new int[m];
            mesh.TriangleIndices.CopyTo(indices, 0);
            foreach (Point3D point in positions)
                if (!Finite(point.X) || !Finite(point.Y) || !Finite(point.Z))
                    throw new InvalidOperationException("Invalid vertex.");
            // Closed triangular manifold: E = 3F/2 = index count / 2.
            var edges = new Dictionary<long,EdgeState>(m/2, EdgeKeyComparer.Instance);
            Point3D origin = positions[0];
            double sum = 0;
            for (int i=0; i<m; i+=3)
            {
                int a=indices[i], b=indices[i+1], c=indices[i+2];
                if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n)
                    throw new InvalidOperationException("Triangle index out of range.");
                Vector3D u=positions[a]-origin, v=positions[b]-origin, w=positions[c]-origin;
                if (a==b || b==c || c==a || Vector3D.CrossProduct(v-u,w-u).LengthSquared<=1e-24)
                    throw new InvalidOperationException("Degenerate triangle detected.");
                AccumulateEdge(edges,a,b); AccumulateEdge(edges,b,c); AccumulateEdge(edges,c,a);
                sum += Vector3D.DotProduct(u,Vector3D.CrossProduct(v,w));
            }
            int open=0, nonmanifold=0, inconsistent=0;
            var badEdges = new List<string>();
            foreach (var e in edges)
            {
                if (e.Value.Count==1) open++;
                else if (e.Value.Count>2)
                {
                    nonmanifold++;
                    if (badEdges.Count<2)
                    {
                        int a=(int)(e.Key>>32), b=(int)(uint)e.Key;
                        Point3D u=positions[a], v=positions[b];
                        badEdges.Add(FormattableString.Invariant(
                            $"edge {a}-{b}: {e.Value.Count} incident faces; ({u.X:G9}, {u.Y:G9}, {u.Z:G9}) to ({v.X:G9}, {v.Y:G9}, {v.Z:G9}) mm"));
                    }
                }
                else if (e.Value.Balance!=0) inconsistent++;
            }
            if (open+nonmanifold+inconsistent>0)
                throw new InvalidOperationException(
                    $"Mesh edge validation failed: open={open}, " +
                    $"nonmanifold={nonmanifold}, inconsistent orientation={inconsistent}; " +
                    $"total unique edges={edges.Count}, triangles={m/3}." +
                    (badEdges.Count>0 ? " " + string.Join("; ",badEdges) : ""));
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
