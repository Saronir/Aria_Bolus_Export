using System;
using System.Threading.Tasks;

namespace ABE
{
    internal static partial class GaussianFilter
    {
        // Takes ownership of the input. Use the returned buffer after the third pass.
        public static float[] Smooth(float[] data, int nx, int ny, int nz, double sigmaVoxels)
        {
            if (sigmaVoxels == 0) return data;
            int r = (int)Math.Ceiling(3 * sigmaVoxels);
            var kernel = new double[2 * r + 1];
            double total = 0;
            for (int k = -r; k <= r; k++)
            {
                double u = k / sigmaVoxels;
                total += kernel[k + r] = Math.Exp(-0.5 * u * u);
            }
            for (int k = 0; k < kernel.Length; k++) kernel[k] /= total;

            var scratch = new float[data.Length];

            // The g3 far field is constant. Reuse it only if this kernel
            // reproduces that exact float. Exclude zeros of either sign.
            // Limit the two arrays of row bounds to 1/8 of a float grid.
            float far = data.Length == 0 ? 0 : data[0];
            double value = 0;
            for (int k = 0; k < kernel.Length; k++) value += kernel[k] * far;
            bool skip = nx >= 32 && far != 0 && !float.IsInfinity(far) && (float)value == far;
            var spans = skip ? new RowBounds[ny * nz] : null;
            Parallel.For(0, nz, z =>
            {
                for (int y = 0; y < ny; y++)
                {
                    int id = y + ny * z, row = nx * id;
                    int begin = 0, end = nx;
                    if (skip)
                    {
                        while (begin < nx && data[row + begin] == far) begin++;
                        if (begin < nx)
                        {
                            while (data[row + end - 1] == far) end--;
                            begin = Math.Max(0, begin - r);
                            end = Math.Min(nx, end + r);
                            spans[id] = new RowBounds(begin, end);
                        }
                        // Both buffers must contain the constant outside the
                        // active interval before the next two passes.
                        if (begin > 0) Array.Copy(data, row, scratch, row, begin);
                        if (end < nx) Array.Copy(data, row + end, scratch, row + end, nx - end);
                    }
                    for (int x = begin; x < end; x++)
                    {
                        double sum = 0;
                        if (x >= r && x < nx - r)
                        {
                            int p = row + x - r;
                            if (r == 3)
                            {
                                int count = Math.Min(nx - r, end) - x;
                                Filter7(data, scratch, kernel, row + x, count,
                                    p, p + 1, p + 2, p + 3, p + 4, p + 5, p + 6);
                                x += count - 1;
                                continue;
                            }
                            for (int k = 0; k < kernel.Length; k++)
                                sum += kernel[k] * data[p + k];
                        }
                        else
                        {
                            for (int k = -r; k <= r; k++)
                                sum += kernel[k + r] * data[row + Clamp(x + k, nx)];
                        }
                        scratch[row + x] = (float)sum;
                    }
                }
            });
            var filtered = skip ? new RowBounds[spans.Length] : null;
            Rows(scratch, data, nx, ny, nz, kernel, false, spans, filtered);
            Rows(data, scratch, nx, ny, nz, kernel, true, filtered, null);
            return scratch;
        }

        // Half-open. An all-constant row has the default interval [0, 0).
        private struct RowBounds
        {
            public readonly int Begin, End;
            public RowBounds(int begin, int end) { Begin = begin; End = end; }
        }

        private static void Rows(float[] src, float[] dst, int nx, int ny, int nz,
            double[] kernel, bool alongZ, RowBounds[] spans, RowBounds[] output)
        {
            int rows = alongZ ? ny : 1, stride = rows * nx;
            int length = alongZ ? nz : ny;
            int r = kernel.Length / 2;
            Parallel.For(0, nz, () => r == 3 ? null : new double[nx], (z, state, sums) =>
            {
                for (int y = 0; y < ny; y++)
                {
                    int id = y + ny * z, row = id * nx;
                    int pos = alongZ ? z : y;
                    int begin = 0, end = nx;
                    if (spans != null)
                    {
                        // Include all support rows. The center row is among
                        // them, so the active interval can only grow.
                        begin = nx; end = 0;
                        int lo = Math.Max(0, pos - r), hi = Math.Min(length - 1, pos + r);
                        for (int k = lo; k <= hi; k++)
                        {
                            RowBounds span = spans[id + (k - pos) * rows];
                            if (span.End == 0) continue;
                            begin = Math.Min(begin, span.Begin);
                            end = Math.Max(end, span.End);
                        }
                        if (end == 0) continue;
                        if (output != null) output[id] = new RowBounds(begin, end);
                    }
                    if (r == 3)
                    {
                        int p = row + begin;
                        Filter7(src, dst, kernel, p, end - begin,
                            p - Math.Min(pos, 3) * stride,
                            p - Math.Min(pos, 2) * stride,
                            p - Math.Min(pos, 1) * stride, p,
                            p + Math.Min(length - 1 - pos, 1) * stride,
                            p + Math.Min(length - 1 - pos, 2) * stride,
                            p + Math.Min(length - 1 - pos, 3) * stride);
                        continue;
                    }
                    Array.Clear(sums, begin, end - begin);
                    for (int k = -r; k <= r; k++)
                    {
                        int start = row + (Clamp(pos + k, length) - pos) * stride;
                        double weight = kernel[k + r];
                        for (int x = begin; x < end; x++)
                            sums[x] += weight * src[start + x];
                    }
                    for (int x = begin; x < end; x++) dst[row + x] = (float)sums[x];
                }
                return sums;
            }, sums => { });
        }

        // The default sigma/spacing ratio gives seven taps. Evaluate
        // contiguous streams directly without a temporary accumulation row.
        // Preserve the tap order and the single rounding to float per axis.
        // Even the initial +0.0 matters for negative-zero samples.
        private static void Filter7(float[] src, float[] dst, double[] kernel, int row, int count,
            int a, int b, int c, int d, int e, int f, int g)
        {
            double w0 = kernel[0], w1 = kernel[1], w2 = kernel[2], w3 = kernel[3];
            double w4 = kernel[4], w5 = kernel[5], w6 = kernel[6];
            int x = 0;
            FilterBlocks(src, dst, kernel, row, count, a, b, c, d, e, f, g, ref x);
            for (; x < count; x++)
            {
                double sum = 0;
                sum += w0 * src[a + x];
                sum += w1 * src[b + x];
                sum += w2 * src[c + x];
                sum += w3 * src[d + x];
                sum += w4 * src[e + x];
                sum += w5 * src[f + x];
                sum += w6 * src[g + x];
                dst[row + x] = (float)sum;
            }
        }

        // Optional vector prefix. The compiler removes this call entirely
        // when no implementation is linked, as in the .NET Framework build.
        static partial void FilterBlocks(float[] src, float[] dst, double[] kernel, int row, int count,
            int a, int b, int c, int d, int e, int f, int g, ref int x);

        private static int Clamp(int i, int n) { return Math.Max(0, Math.Min(i, n - 1)); }
    }
}
