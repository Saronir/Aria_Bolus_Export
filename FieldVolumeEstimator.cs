using System;
using System.Threading;
using System.Threading.Tasks;

namespace ABE
{
    /// <summary>
    /// Cheap predictor of the volume of { x : psi(x) <= c } on a trilinear grid.
    /// This is quadrature, not the volume of a Marching Cubes mesh. Never use it
    /// to accept an STL or to establish a bracket for the mesh-based solver.
    /// </summary>
    internal sealed class FieldVolumeEstimator
    {
        private readonly float[] band;
        private readonly long fullSamples;
        private readonly double sampleVolume, epsilon, offset;
        public int BandCount { get { return band.Length; } }

        private FieldVolumeEstimator(float[] band, long fullSamples,
            double sampleVolume, double epsilon, double offset)
        {
            this.band = band;
            this.fullSamples = fullSamples;
            this.sampleVolume = sampleVolume;
            this.epsilon = epsilon;
            this.offset = offset;
        }

        private static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

        // Integrate over (nx-1)*(ny-1)*(nz-1) physical cells, not nx*ny*nz nodes.
        // Each cell is subdivided into r^3 equal subcells and sampled at their centers.
        // A trilinear interpolant lies between its eight corner extrema, so saturated
        // cells can be skipped safely even at the largest/smallest permitted c.
        internal static bool TryCreate(float[] data, int nx, int ny, int nz,
            double h, double offset, double epsilonVoxels, int r, int maxBandSamples,
            out FieldVolumeEstimator estimator, out string reason)
        {
            estimator = null;
            reason = "invalid predictor grid/settings";
            if (data == null || nx < 2 || ny < 2 || nz < 2 ||
                (long)nx * ny * nz != data.Length || !Finite(h) || h <= 0 ||
                !Finite(offset) || offset <= 0 || !Finite(epsilonVoxels) ||
                epsilonVoxels < 0.1 || epsilonVoxels > 2 || r < 1 || r > 3 || maxBandSamples < 1)
                return false;
            double eps = epsilonVoxels * h;
            double step = h / r;
            double sampleVolume = step * step * step;
            double lower = -offset - eps, upper = offset + eps;
            if (!Finite(eps) || eps <= 0 || !Finite(sampleVolume) || sampleVolume <= 0 ||
                !Finite(lower) || !Finite(upper)) return false;

            // The regularized interior indicator must vanish at the padded boundary.
            // If not, the mesh algorithm can still work, but skip this predictor.
            int stride = nx * ny;
            for (int z = 0; z < nz; z++)
            for (int y = 0; y < ny; y++)
            {
                int i = z * stride + y * nx;
                if (!(data[i] >= upper) || !(data[i + nx - 1] >= upper))
                { reason = "regularization band reaches grid boundary"; return false; }
            }
            for (int z = 0; z < nz; z++)
            for (int x = 0; x < nx; x++)
            {
                int i = z * stride + x;
                if (!(data[i] >= upper) || !(data[i + (ny - 1) * nx] >= upper))
                { reason = "regularization band reaches grid boundary"; return false; }
            }
            for (int i = 0; i < stride; i++)
                if (!(data[i] >= upper) || !(data[i + (nz - 1) * stride] >= upper))
                { reason = "regularization band reaches grid boundary"; return false; }

            // During validation, identify the interval of cells on either side
            // of any node below upper. Outside the union of a cell row's four
            // such intervals, all eight corners are saturated exterior.
            var spans = new RowSpan[ny * nz];
            var valid = Parallel.For(0, nz, (z, state) =>
            {
                for (int y = 0; y < ny; y++)
                {
                    int row = z * ny + y, start = row * nx;
                    int first = nx, last = -1;
                    for (int x = 0; x < nx; x++)
                    {
                        float value = data[start + x];
                        if (!(value >= -float.MaxValue && value <= float.MaxValue))
                        { state.Stop(); return; }
                        if (value >= upper) continue;
                        if (first == nx) first = x - 1;
                        last = x;
                    }
                    // The boundary check guarantees 1 <= x <= nx-2 for
                    // all nodes below upper, so both incident cells exist.
                    spans[row] = new RowSpan { First = first, Last = last };
                }
            });
            if (!valid.IsCompleted)
            { reason = "non-finite filtered grid sample"; return false; }

            // Count before allocating the band. A prefix sum gives each worker
            // an exclusive output range in original z,y,x,iz,iy,ix order. The
            // floating-point reductions in Evaluate remain strictly serial.
            var fractions = new double[r];
            for (int j = 0; j < r; j++) fractions[j] = (j + 0.5) / r;
            var counts = new int[nz - 1];
            var fullCounts = new long[nz - 1];
            long total = 0;
            var counted = Parallel.For(0, nz - 1, (z, state) =>
            {
                int count = ScanSlice(data, nx, ny, z, spans, lower, upper, fractions,
                    null, 0, maxBandSamples, out fullCounts[z]);
                if (count < 0 || Interlocked.Add(ref total, count) > maxBandSamples)
                { state.Stop(); return; }
                counts[z] = count;
            });
            if (!counted.IsCompleted)
            { reason = "predictor band exceeds sample cap"; return false; }
            long full = 0;
            for (int z = 0; z < counts.Length; z++)
            {
                full += fullCounts[z];
                if (z > 0) counts[z] += counts[z - 1];
            }
            var band = new float[(int)total];
            var filled = Parallel.For(0, nz - 1, (z, state) =>
            {
                int first = z == 0 ? 0 : counts[z - 1];
                if (first == counts[z]) return;
                long ignored;
                int end = ScanSlice(data, nx, ny, z, spans, lower, upper, fractions,
                    band, first, counts[z], out ignored);
                if (end != counts[z]) state.Stop();
            });
            if (!filled.IsCompleted)
            { reason = "predictor sample count changed during construction"; return false; }
            estimator = new FieldVolumeEstimator(band, full, sampleVolume, eps, offset);
            reason = "predictor ready";
            return true;
        }

        private struct RowSpan { public int First, Last; }

        private static int ScanSlice(float[] data, int nx, int ny, int z, RowSpan[] spans,
            double lower, double upper, double[] fractions, float[] band, int cursor,
            int limit, out long full)
        {
            int stride = nx * ny, r = fractions.Length, samplesPerCell = r * r * r;
            full = 0;
            for (int y = 0; y < ny - 1; y++)
            {
                int row = z * ny + y;
                RowSpan p = spans[row], q = spans[row + 1];
                RowSpan s = spans[row + ny], t = spans[row + ny + 1];
                int first = Math.Min(Math.Min(p.First, q.First), Math.Min(s.First, t.First));
                int last = Math.Max(Math.Max(p.Last, q.Last), Math.Max(s.Last, t.Last));
                for (int i = nx * row + first, end = nx * row + last; i <= end; i++)
                {
                    double a = data[i], b = data[i + 1];
                    double c = data[i + nx], d = data[i + nx + 1];
                    double e = data[i + stride], f = data[i + stride + 1];
                    double g = data[i + stride + nx], k = data[i + stride + nx + 1];
                    if (a >= upper && b >= upper && c >= upper && d >= upper &&
                        e >= upper && f >= upper && g >= upper && k >= upper) continue;
                    if (a <= lower && b <= lower && c <= lower && d <= lower &&
                        e <= lower && f <= lower && g <= lower && k <= lower)
                    { full += samplesPerCell; continue; }
                    // Only a cell intersecting the possible transition band needs quadrature.
                    for (int iz = 0; iz < r; iz++)
                    for (int iy = 0; iy < r; iy++)
                    {
                        double v = fractions[iy], w = fractions[iz];
                        double left = Lerp(Lerp(a,c,v), Lerp(e,g,v), w);
                        double right = Lerp(Lerp(b,d,v), Lerp(f,k,v), w);
                        for (int ix = 0; ix < r; ix++)
                        {
                            double value = Lerp(left, right, fractions[ix]);
                            if (value <= lower) { full++; continue; }
                            if (value >= upper) continue;
                            if (cursor >= limit) return -1;
                            if (band != null) band[cursor] = (float)value;
                            cursor++;
                        }
                    }
                }
            }
            return cursor;
        }

        // H_e(s) = 0 for s <= -e; 1 for s >= e;
        // otherwise H_e(s) = 1/2 + 3t/4 - t^3/4, t=s/e.
        // Its continuous derivative is delta_e(s)=3(1-t^2)/(4e) in the band.
        // Evaluate both in the same pass, using doubles for the accumulation.
        internal void Evaluate(double c, out double volume, out double derivative)
        {
            if (!Finite(c) || c < -offset || c > offset)
                throw new ArgumentOutOfRangeException("c");
            double sum = fullSamples, slope = 0;
            for (int i = 0; i < band.Length; i++)
            {
                double t = (c - band[i]) / epsilon;
                if (t <= -1) continue;
                if (t >= 1) { sum += 1; continue; }
                double t2 = t * t;
                sum += 0.5 + t * (0.75 - 0.25 * t2);
                slope += 0.75 * (1 - t2);
            }
            volume = sampleVolume * sum;
            derivative = sampleVolume / epsilon * slope;
        }

        // Safeguarded Newton solve of the approximate volume. Only an interior
        // prediction that converges is returned; otherwise start mesh solve at zero.
        internal bool TryPredict(double target, double tolerance, int maxIterations,
            out double iso, out double volume, out int evaluations, out string reason)
        {
            iso = 0; volume = double.NaN; evaluations = 0;
            reason = "invalid predictor target/settings";
            if (!Finite(target) || target <= 0 || !Finite(tolerance) || tolerance <= 0 ||
                tolerance >= 1 || maxIterations < 1) return false;
            double slope;
            Evaluate(0, out volume, out slope); evaluations++;
            if (!Finite(volume)) { reason = "non-finite field estimate"; return false; }
            if (Math.Abs(volume - target) / target <= tolerance)
            { reason = "field prediction converged at zero"; return true; }
            double lo = -offset, hi = offset, endVolume, ignored;
            // Only evaluate the endpoint on the side needed to bracket the root.
            if (volume < target)
            {
                lo = 0;
                Evaluate(hi, out endVolume, out ignored); evaluations++;
                if (!Finite(endVolume) || endVolume <= target)
                { reason = "field target not strictly bracketed; use mesh solve"; return false; }
            }
            else
            {
                hi = 0;
                Evaluate(lo, out endVolume, out ignored); evaluations++;
                if (!Finite(endVolume) || endVolume >= target)
                { reason = "field target not strictly bracketed; use mesh solve"; return false; }
            }
            for (int i = 0; i < maxIterations; i++)
            {
                double next = double.NaN;
                if (Finite(slope) && slope > 0 && i % 3 != 2)
                    next = iso + (target - volume) / slope;
                double guard = Math.Max(1e-12, (hi - lo) * 1e-8);
                if (!Finite(next) || next <= lo + guard || next >= hi - guard)
                    next = lo + (hi - lo) / 2;
                if (!(next > lo && next < hi)) break;
                iso = next;
                Evaluate(iso, out volume, out slope); evaluations++;
                if (!Finite(volume)) break;
                if (Math.Abs(volume - target) / target <= tolerance)
                { reason = "field prediction converged"; return true; }
                if (volume < target) lo = iso; else hi = iso;
            }
            reason = "field prediction did not converge; use mesh solve";
            return false;
        }
    }
}
