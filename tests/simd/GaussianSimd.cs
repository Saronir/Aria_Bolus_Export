using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Separate benchmark target. This partial implementation is never compiled
// into the ESAPI project. Both paths share all row bounds and scalar tails.
namespace ABE
{
    internal static partial class GaussianFilter
    {
        internal static bool UseSimd;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Tap(float[] src, int offset, double weight,
            ref Vector<double> first, ref Vector<double> second)
        {
            Vector.Widen(new Vector<float>(src, offset), out Vector<double> lo, out Vector<double> hi);
            var w = new Vector<double>(weight);
            first += w * lo;
            second += w * hi;
        }

        static partial void FilterBlocks(float[] src, float[] dst, double[] kernel, int row, int count,
            int a, int b, int c, int d, int e, int f, int g, ref int x)
        {
            if (!UseSimd) return;
            int width = Vector<float>.Count;
            for (; x <= count - width; x += width)
            {
                Vector<double> first = Vector<double>.Zero, second = Vector<double>.Zero;
                Tap(src, a + x, kernel[0], ref first, ref second);
                Tap(src, b + x, kernel[1], ref first, ref second);
                Tap(src, c + x, kernel[2], ref first, ref second);
                Tap(src, d + x, kernel[3], ref first, ref second);
                Tap(src, e + x, kernel[4], ref first, ref second);
                Tap(src, f + x, kernel[5], ref first, ref second);
                Tap(src, g + x, kernel[6], ref first, ref second);
                Vector.Narrow(first, second).CopyTo(dst, row + x);
            }
        }
    }

    internal static class GaussianSimd
    {
        private static double Median(double[] samples)
        {
            Array.Sort(samples);
            return 0.5 * (samples[(samples.Length - 1) / 2] + samples[samples.Length / 2]);
        }

        public static void Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length != 2 || !int.TryParse(args[1], out int rounds) || rounds < 1)
                throw new ArgumentException("Pass the medium.f32 path and a positive repeat count.");
            if (!Vector.IsHardwareAccelerated || !BitConverter.IsLittleEndian)
                throw new PlatformNotSupportedException("This experiment needs hardware SIMD and a little-endian runtime.");
            const int nx = 370, ny = 140, nz = 259;
            var raw = new float[nx * ny * nz];
            using (var file = File.OpenRead(args[0]))
            {
                if (file.Length != raw.Length * sizeof(float))
                    throw new InvalidDataException("Expected a 370 x 140 x 259 float32 grid.");
                file.ReadExactly(MemoryMarshal.AsBytes(raw.AsSpan()));
            }

            Console.Error.WriteLine($"{RuntimeInformation.FrameworkDescription}, {Environment.ProcessorCount} CPUs, " +
                $"{Vector<float>.Count} float lanes, {Vector<double>.Count} double lanes.");
            var scalar = new double[rounds];
            var simd = new double[rounds];
            float[] expected = null;
            var data = new float[raw.Length];
            Console.WriteLine("round,scalar_ms,simd_ms,matching_samples");
            for (int i = -2; i < rounds; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    bool vector = ((i + j) & 1) != 0;
                    Array.Copy(raw, data, raw.Length);
                    GaussianFilter.UseSimd = vector;
                    long start = Stopwatch.GetTimestamp();
                    float[] output = GaussianFilter.Smooth(data, nx, ny, nz, 1.0);
                    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (expected == null) expected = (float[])output.Clone();
                    if (!MemoryMarshal.AsBytes(output.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(expected.AsSpan())))
                        throw new InvalidOperationException($"Filter mismatch at round {i + 1}, SIMD enabled = {vector}.");
                    if (i >= 0) (vector ? simd : scalar)[i] = ms;
                }
                if (i >= 0) Console.WriteLine($"{i + 1},{scalar[i]:F4},{simd[i]:F4},{raw.Length}");
            }
            double a = Median(scalar), b = Median(simd);
            Console.Error.WriteLine($"Median scalar {a:F3} ms, SIMD {b:F3} ms, speedup {a/b:F2}x.");
        }
    }
}
