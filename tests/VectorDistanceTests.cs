using System;
using System.Numerics;
using ABE;
using g3;
using D = System.Numerics.Vector<double>;
using F = System.Numerics.Vector<float>;

// Test the vector path before the final float conversion can hide a disagreement.
// The scalar path is separately checked against geometry3Sharp in SdfGridTests.
internal static class VectorDistanceTests
{
    internal static void Run()
    {
        int points = 0, rows = 0;
        var random = new Random(1324);
        foreach (double scale in new[] { 0.001, 0.125, 0.35, 1, 10000 })
        {
            var a = new Vector3d(-37.25, 4.125, 64.0) * scale;
            var b = a + new Vector3d(3, 1.5, -1) * scale;
            var c = a + new Vector3d(-1, 3, 0.125) * scale;
            var vertices = new[] { a, b, c };
            for (int k = 0; k < 3; ++k)
            {
                var kernel = new TriangleDistance(vertices[k], vertices[(k+1)%3], vertices[(k+2)%3]);
                var xs = new double[D.Count];
                var ys = new double[D.Count];
                var zs = new double[D.Count];
                for (int j = 0; j < 4096; j += D.Count)
                {
                    for (int lane = 0; lane < D.Count; ++lane)
                    {
                        int i = j + lane;
                        var p = i < 3 ? vertices[i] : i == 3 ? (a + b + c) / 3 :
                            i < 7 ? (vertices[i-4] + vertices[(i-3)%3]) * 0.5 :
                            a + new Vector3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5,
                                random.NextDouble() - 0.5) * (10 * scale);
                        xs[lane] = p.x; ys[lane] = p.y; zs[lane] = p.z;
                    }
                    var actual = kernel.Distances(new D(xs), new D(ys), new D(zs));
                    for (int lane = 0; lane < D.Count; ++lane)
                    {
                        double d = kernel.Distance(xs[lane], ys[lane], zs[lane]);
                        if (BitConverter.DoubleToInt64Bits(d) != BitConverter.DoubleToInt64Bits(actual[lane]))
                            throw new Exception($"Distance mismatch at lane {lane}, sample {points}.");
                        ++points;
                    }
                }

                for (int length = 1; length <= 3 * F.Count + 1; ++length)
                {
                    CheckRow(kernel, length, scale, a, false);
                    CheckRow(new TriangleDistance(a,b,a), length, scale, a, true);
                    rows += 2;
                }
            }
        }
        Console.WriteLine($"SIMD {D.Count} double lanes, hardware {Vector.IsHardwareAccelerated}, " +
            $"{points} distances and {rows} masked rows with tails passed.");
    }

    private static void CheckRow(TriangleDistance kernel, int length, double scale, Vector3d p, bool fallback)
    {
        const int first = 3, row = 5;
        int last = first + length - 1;
        var xs = new double[last+1];
        var gaps = new double[xs.Length];
        var actual = new float[row + xs.Length];
        for (int i = first; i <= last; ++i)
        {
            xs[i] = p.x + scale * (i - 6) / 3;
            gaps[i] = i % 4 == 0 || (i-first) / D.Count == 1 ? 1e18 : 0;
            actual[row+i] = i % 5 == 0 ? 0 : (float)(100 * scale);
        }
        var expected = (float[])actual.Clone();
        long batches = 0;
        int tail = kernel.UpdateBlocks(first, last, xs, gaps, p.y, p.z, 0, actual, row, ref batches);
        int count = fallback ? 0 : length / F.Count * F.Count;
        if (tail != first + count) throw new Exception("Wrong number of vector blocks.");
        int expectedBatches = 0;
        for (int i = first; i < tail; i += D.Count)
        {
            bool active = false;
            for (int j = i; j < i + D.Count; ++j)
                active |= gaps[j] <= (double)expected[row+j] * expected[row+j];
            if (active) ++expectedBatches;
        }
        if (batches != expectedBatches) throw new Exception("Wrong SIMD distance batch count.");
        for (int i = first; i < tail; ++i)
        {
            float current = expected[row+i];
            if (gaps[i] > (double)current * current) continue;
            float d = (float)kernel.Distance(xs[i], p.y, p.z);
            if (d < current) expected[row+i] = d;
        }
        for (int i = 0; i < actual.Length; ++i)
            if (actual[i] != expected[i]) throw new Exception("SIMD changed a masked row or its tail.");
    }
}
