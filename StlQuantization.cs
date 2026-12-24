using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Media.Media3D;

namespace ABE
{
    /// <summary>
    /// Produce the exact coordinates to be written to binary STL. Rounding a very
    /// thin triangle independently can reverse its winding, even on a closed mesh.
    /// Work on shared vertices and return no mesh if a safe rounding is unavailable.
    /// </summary>
    internal static class StlQuantization
    {
        private const double MaxDistance = 0.0001; // mm from the original double position
        private const double MinNormalCosine = 0.998;
        private const int MaxRepairs = 128;

        internal static bool TryRound(Point3D[] original, int[] indices, out Point3D[] rounded,
            out double maxError, out int adjusted, out string reason)
        {
            rounded = null;
            maxError = 0;
            adjusted = 0;
            reason = null;

            // Simplification can leave unused vertices. They will not appear in the STL.
            var used = new bool[original.Length];
            for (int i = 0; i < indices.Length; ++i)
                used[indices[i]] = true;

            var points = new Point3D[original.Length];
            var occupied = new HashSet<Point3D>(original.Length, PositionComparer.Instance);
            double maxSquared = 0;
            for (int i = 0; i < original.Length; ++i)
            {
                if (!used[i]) continue;
                Point3D p = Round(original[i]);
                double squared = (p - original[i]).LengthSquared;
                if (!(squared <= MaxDistance * MaxDistance))
                {
                    reason = "binary STL rounding exceeds 0.0001 mm or is non-finite";
                    return false;
                }
                if (!occupied.Add(p))
                {
                    reason = "binary STL rounding merges distinct vertices";
                    return false;
                }
                points[i] = p;
                if (squared > maxSquared) maxSquared = squared;
            }

            // No adjacency allocation or search unless a face actually needs a repair.
            var issues = new List<int>();
            for (int i = 0; i < indices.Length; i += 3)
            {
                if (FaceOk(original, points, indices, i)) continue;
                if (issues.Count == MaxRepairs)
                {
                    reason = "more than 128 faces require binary STL rounding repair";
                    return false;
                }
                issues.Add(i);
            }

            if (issues.Count != 0)
            {
                // One-based linked lists of corners per vertex, zero marks the end.
                var head = new int[points.Length];
                var next = new int[indices.Length];
                for (int i = 0; i < indices.Length; ++i)
                {
                    int id = indices[i];
                    next[i] = head[id];
                    head[id] = i + 1;
                }

                foreach (int face in issues)
                {
                    if (FaceOk(original, points, indices, face)) continue;
                    if (!TryRepair(original, points, indices, face, head, next, occupied, ref maxSquared))
                    {
                        reason = "binary STL rounding would flatten or rotate a face";
                        return false;
                    }
                    ++adjusted;
                }
            }
            maxError = Math.Sqrt(maxSquared);
            rounded = points;
            return true;
        }

        private static Point3D Round(Point3D p)
        {
            return new Point3D((float)p.X, (float)p.Y, (float)p.Z);
        }

        private static bool FaceOk(Point3D[] original, Point3D[] points, int[] indices, int face)
        {
            int a = indices[face], b = indices[face + 1], c = indices[face + 2];
            Vector3D before = Vector3D.CrossProduct(original[b] - original[a], original[c] - original[a]);
            Vector3D after = Vector3D.CrossProduct(points[b] - points[a], points[c] - points[a]);
            double dot = Vector3D.DotProduct(before, after);
            double squared = after.LengthSquared;
            return squared > 1e-24 && dot > 0 &&
                dot * dot >= MinNormalCosine * MinNormalCosine * before.LengthSquared * squared;
        }

        // Try the six immediate axis neighbours of each nearest float position.
        // Each accepted change must preserve every incident face, including faces
        // already checked. This makes a second global validation pass unnecessary.
        private static bool TryRepair(Point3D[] original, Point3D[] points, int[] indices,
            int face, int[] head, int[] next, HashSet<Point3D> occupied, ref double maxSquared)
        {
            int bestId = -1;
            var best = new Point3D();
            double bestSquared = double.PositiveInfinity;
            for (int i = face; i < face + 3; ++i)
            {
                int id = indices[i];
                Point3D old = points[id];
                if (old != Round(original[id])) continue; // never take a second step
                for (int axis = 0; axis < 3; ++axis)
                {
                    for (int direction = -1; direction <= 1; direction += 2)
                    {
                        Point3D p = old;
                        if (axis == 0) p.X = Adjacent((float)p.X, direction);
                        else if (axis == 1) p.Y = Adjacent((float)p.Y, direction);
                        else p.Z = Adjacent((float)p.Z, direction);

                        double squared = (p - original[id]).LengthSquared;
                        if (!(squared <= MaxDistance * MaxDistance && squared < bestSquared) ||
                            occupied.Contains(p)) continue;

                        points[id] = p;
                        int corner = head[id] - 1;
                        while (corner >= 0 && FaceOk(original, points, indices, corner - corner % 3))
                            corner = next[corner] - 1;
                        points[id] = old;
                        if (corner >= 0) continue;

                        bestSquared = squared;
                        best = p;
                        bestId = id;
                    }
                }
            }

            if (bestId < 0) return false;
            occupied.Remove(points[bestId]);
            occupied.Add(best);
            points[bestId] = best;
            maxSquared = Math.Max(maxSquared, bestSquared);
            return true;
        }

        // .NET Framework lacks Single.BitIncrement and BitDecrement.
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float Value;
            [FieldOffset(0)] public int Bits;
        }

        private static float Adjacent(float value, int direction)
        {
            if (value == 0) return direction > 0 ? float.Epsilon : -float.Epsilon;
            var bits = new FloatBits { Value = value };
            bits.Bits += value > 0 ? direction : -direction;
            return bits.Value;
        }

        // Regular grids have repeated coordinates and low bits. Mix the axes
        // separately and use high bits for the hash. Both signed zeros compare equal.
        private sealed class PositionComparer : IEqualityComparer<Point3D>
        {
            public static readonly PositionComparer Instance = new PositionComparer();

            public bool Equals(Point3D a, Point3D b) { return a == b; }

            private static uint Bits(double v)
            {
                return v == 0 ? 0u : unchecked((uint)new FloatBits { Value = (float)v }.Bits);
            }

            public int GetHashCode(Point3D p)
            {
                unchecked
                {
                    ulong h = Bits(p.X) * 0x9e3779b97f4a7c15UL +
                        Bits(p.Y) * 0xc4ceb9fe1a85ec53UL + Bits(p.Z) * 0xff51afd7ed558ccdUL;
                    return (int)(h >> 32);
                }
            }
        }
    }
}
