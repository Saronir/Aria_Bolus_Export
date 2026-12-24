#if SDF_SIMD
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using g3;
using D = System.Numerics.Vector<double>;
using F = System.Numerics.Vector<float>;

namespace ABE
{
    // Compare complete blocks along a grid row. A position's contributions
    // still arrive in the same triangle order. The caller handles short tails
    // and preserves the original library fallback for degenerate triangles.
    internal partial struct TriangleDistance
    {
        // Optional Phase 7 diagnostic for hosts exposing two doubles per vector.
        // Preserve the accelerated four-lane path and scalar software fallback.
        internal static bool WideVectors => Vector.IsHardwareAccelerated && D.Count >= 2;

        internal int UpdateBlocks(int first, int last, double[] xs, double[] gaps,
            double y, double z, double yz2, float[] data, int row, ref long batches)
        {
            // Count only calls that actually evaluated a vector of distances.
            // A full block can reject both halves before any distance work.
            if (useLibrary) return first;
            int x = first;
            for (; x <= last + 1 - F.Count; x += F.Count)
            {
                var current = new F(data, row + x);
                D lo, hi;
                Vector.Widen(current, out lo, out hi);
                // The strict bounding box rejection is applied independently
                // to each lane, including lanes adjacent to a closer triangle.
                var skipLo = Vector.GreaterThan(new D(gaps, x) + new D(yz2), lo * lo);
                var skipHi = Vector.GreaterThan(new D(gaps, x + D.Count) + new D(yz2), hi * hi);
                if (Vector.EqualsAll(skipLo & skipHi, new Vector<long>(-1))) continue;
                if (!Vector.EqualsAll(skipLo, new Vector<long>(-1)))
                {
                    lo = Vector.ConditionalSelect(skipLo, lo, Distances(new D(xs, x), new D(y), new D(z)));
                    ++batches;
                }
                if (!Vector.EqualsAll(skipHi, new Vector<long>(-1)))
                {
                    hi = Vector.ConditionalSelect(skipHi, hi, Distances(new D(xs, x + D.Count), new D(y), new D(z)));
                    ++batches;
                }

                // Round the distance before comparison, as in the scalar loop.
                var d = Vector.Narrow(lo, hi);
                Vector.ConditionalSelect(Vector.LessThan(d, current), d, current).CopyTo(data, row + x);
            }
            return x;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal D Distances(D x, D y, D z)
        {
            D dx = x - new D(c.x), dy = y - new D(c.y), dz = z - new D(c.z);
            D u = ac.x * dx + ac.y * dy + ac.z * dz;
            D v = bc.x * dx + bc.y * dy + bc.z * dz;
            D wa = invDet * (bb * u - cross * v);
            D wb = invDet * (aa * v - cross * u);
            D wc = D.One - wa - wb;
            var inside = Vector.GreaterThanOrEqual(wa, D.Zero) & Vector.GreaterThanOrEqual(wb, D.Zero) &
                         Vector.GreaterThanOrEqual(wc, D.Zero);
            D projected = D.Zero;
            if (!Vector.EqualsAll(inside, Vector<long>.Zero))
            {
                dx = wa * a.x + wb * b.x + wc * c.x - x;
                dy = wa * a.y + wb * b.y + wc * c.y - y;
                dz = wa * a.z + wb * b.z + wc * c.z - z;
                projected = dx * dx + dy * dy + dz * dz;
                if (Vector.EqualsAll(inside, new Vector<long>(-1)))
                    return Vector.SquareRoot(projected);
            }

            // Keep the same two segment choices in every lane. Evaluating
            // all three, then taking an unconditional minimum, can change
            // the result near an endpoint.
            var posA = Vector.GreaterThan(wa, D.Zero);
            var posB = Vector.GreaterThan(wb, D.Zero);
            D w = ab.x * (new D(b.x) - x) + ab.y * (new D(b.y) - y) + ab.z * (new D(b.z) - z);
            D alongAB = SegmentSquared(x, y, z, w / new D(ab2), ref a, ref b);
            D alongAC = SegmentSquared(x, y, z, u / new D(aa), ref a, ref c);
            D alongBC = SegmentSquared(x, y, z, v / new D(bb), ref b, ref c);
            D first = Vector.ConditionalSelect(posA | posB, alongAB, alongAC);
            D second = Vector.ConditionalSelect(posA, alongAC, alongBC);
            return Vector.SquareRoot(Vector.ConditionalSelect(inside, projected, Vector.Min(first, second)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static D SegmentSquared(D x, D y, D z, D t, ref Vector3d a, ref Vector3d b)
        {
            t = Vector.Min(D.One, Vector.Max(D.Zero, t));
            D s = D.One - t;
            D dx = t * a.x + s * b.x - x;
            D dy = t * a.y + s * b.y - y;
            D dz = t * a.z + s * b.z - z;
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
#endif
