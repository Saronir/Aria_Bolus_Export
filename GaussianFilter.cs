using System;
using System.Threading.Tasks;

namespace ABE
{
    internal static class GaussianFilter
    {
        // In-place result, with a single reusable scratch buffer.
        public static void Smooth(float[] data, int nx, int ny, int nz, double sigmaVoxels)
        {
            if (sigmaVoxels == 0) return;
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
            for (int axis = 0; axis < 3; axis++)
            {
                int a = axis;
                Parallel.For(0, nz, z =>
                {
                    for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        double sum = 0;
                        for (int k = -r; k <= r; k++)
                        {
                            int i = a == 0 ? Clamp(x + k, nx) : x;
                            int j = a == 1 ? Clamp(y + k, ny) : y;
                            int l = a == 2 ? Clamp(z + k, nz) : z;
                            sum += kernel[k + r] * data[i + nx * (j + ny * l)];
                        }
                        scratch[x + nx * (y + ny * z)] = (float)sum;
                    }
                });
                Array.Copy(scratch, data, data.Length);
            }
        }
        private static int Clamp(int i, int n) { return Math.Max(0, Math.Min(i, n - 1)); }
    }
}
