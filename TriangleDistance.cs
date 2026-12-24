using System;
using System.Runtime.CompilerServices;
using g3;

namespace ABE
{
    // The projected-point and edge selection rules of geometry3Sharp 1.0.324.
    // Cache only the terms that do not depend on the grid sample. Keep the
    // double precision operation order down to the two segment divisions.
    internal struct TriangleDistance
    {
        private Vector3d a, b, c, ac, bc, ab;
        private readonly double aa, bb, cross, ab2, invDet;
        private readonly bool useLibrary;

        internal TriangleDistance(Vector3d a, Vector3d b, Vector3d c)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            ac = a - c;
            bc = b - c;
            ab = b - a;
            aa = ac.LengthSquared;
            bb = bc.LengthSquared;
            cross = ac.Dot(bc);
            ab2 = ab.LengthSquared;
            double det = aa * bb - cross * cross;
            // Leave pathological and near-degenerate inputs to the reference.
            useLibrary = !(det > 1e-30 && det < double.PositiveInfinity && ab2 > 0);
            invDet = useLibrary ? 0 : 1.0 / det;
        }

        internal double Distance(double x, double y, double z)
        {
            if (useLibrary)
            {
                var p = new Vector3d(x, y, z);
                return MeshSignedDistanceGrid.point_triangle_distance(ref p, ref a, ref b, ref c);
            }

            double dx = x - c.x, dy = y - c.y, dz = z - c.z;
            double u = ac.x * dx + ac.y * dy + ac.z * dz;
            double v = bc.x * dx + bc.y * dy + bc.z * dz;
            double wa = invDet * (bb * u - cross * v);
            double wb = invDet * (aa * v - cross * u);
            double wc = 1.0 - wa - wb;
            if (wa >= 0 && wb >= 0 && wc >= 0)
            {
                dx = wa * a.x + wb * b.x + wc * c.x - x;
                dy = wa * a.y + wb * b.y + wc * c.y - y;
                dz = wa * a.z + wb * b.z + wc * c.z - z;
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }

            // AC and BC reuse u and v: reversing both vectors in each dot
            // product preserves its value. For AB retain the original origin.
            double d1, d2;
            if (wa > 0 || wb > 0)
            {
                double w = ab.x * (b.x - x) + ab.y * (b.y - y) + ab.z * (b.z - z);
                d1 = SegmentSquared(x, y, z, w / ab2, ref a, ref b);
                d2 = wa > 0 ? SegmentSquared(x, y, z, u / aa, ref a, ref c)
                            : SegmentSquared(x, y, z, v / bb, ref b, ref c);
            }
            else
            {
                d1 = SegmentSquared(x, y, z, u / aa, ref a, ref c);
                d2 = SegmentSquared(x, y, z, v / bb, ref b, ref c);
            }
            // Both arguments are nonnegative. Sqrt is monotone.
            return Math.Sqrt(Math.Min(d1, d2));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SegmentSquared(double x, double y, double z, double t, ref Vector3d a, ref Vector3d b)
        {
            if (t <= 0) return Squared(b.x - x, b.y - y, b.z - z);
            if (t >= 1) return Squared(a.x - x, a.y - y, a.z - z);
            double s = 1.0 - t;
            double dx = t * a.x + s * b.x - x;
            double dy = t * a.y + s * b.y - y;
            double dz = t * a.z + s * b.z - z;
            return Squared(dx, dy, dz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Squared(double dx, double dy, double dz)
        {
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
