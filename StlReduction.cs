using System;
using System.Windows.Media.Media3D;

namespace ABE
{
    // Export-only reduction. Keep a subset of the original (already rounded)
    // coordinates. Each replacement covers the same polygon in projection.
    // No vertex moves and no SDF, solver or correspondence settings change.
    internal sealed class StlReduction
    {
        private const int MaxValence = 12;
        private readonly Point3D[] points;
        private readonly int[] head, next, output;
        private readonly bool[] locked, removed;
        private readonly int[] ring = new int[MaxValence];
        private readonly int[] ends = new int[MaxValence];

        private StlReduction(Point3D[] points, int count)
        {
            this.points = points;
            head = new int[points.Length];
            locked = new bool[points.Length];
            removed = new bool[count / 3];
            next = new int[count];
            output = new int[count];
        }

        // Within a pass no two removed vertices can share a face. The
        // per-pass bounds add by the triangle inequality across passes.
        internal static int[] Reduce(Point3D[] points, int[] original, double budget, double maxEdge,
            out double bound)
        {
            bound = 0;
            if (!(budget > 0 && maxEdge > 0)) return original;
            const int passes = 2;
            var reducer = new StlReduction(points, original.Length);
            int[] current = original;
            for (int pass = 0; pass < passes; ++pass)
            {
                double used;
                int[] result = reducer.Pass(current, (budget - bound) / (passes - pass), maxEdge, out used);
                if (result == current) break;
                bound += used;
                current = result;
            }
            return current;
        }

        // Index each directed triangle corner in the list of the faces at
        // its vertex. Store corner+1 so zero terminates an incidence list.
        private int[] Pass(int[] faces, double budget, double maxEdge, out double bound)
        {
            Array.Clear(head, 0, head.Length);
            Array.Clear(locked, 0, locked.Length);
            Array.Clear(removed, 0, faces.Length / 3);
            for (int i = 0; i < faces.Length; ++i)
            {
                int v = faces[i];
                next[i] = head[v];
                head[v] = i + 1;
            }
            bound = 0;
            int count = 0;
            for (int v = 0; v < head.Length; ++v)
            {
                if (locked[v] || head[v] == 0) continue;
                int n = OrderedRing(faces, v);
                Vector3D normal;
                double height;
                if (n < 4 || !Project(v, n, budget, out normal, out height)) continue;
                int anchor = FindFan(faces, n, normal, maxEdge * maxEdge);
                if (anchor < 0 || TouchesFold(faces, n, normal)) continue;

                bound = Math.Max(bound, height);
                // Mark all original faces at v for removal. Their boundary
                // vertices stay fixed until the next pass.
                for (int i = head[v] - 1; i >= 0; i = next[i] - 1)
                    removed[i / 3] = true;
                for (int i = 0; i < n; ++i) locked[ring[i]] = true;
                for (int i = 1; i < n - 1; ++i)
                {
                    output[count++] = ring[anchor];
                    output[count++] = ring[(anchor + i) % n];
                    output[count++] = ring[(anchor + i + 1) % n];
                }
            }
            if (count == 0) return faces;
            for (int i = 0; i < faces.Length; i += 3)
            {
                if (removed[i / 3]) continue;
                output[count++] = faces[i];
                output[count++] = faces[i+1];
                output[count++] = faces[i+2];
            }
            var result = new int[count];
            Array.Copy(output, result, count);
            return result;
        }

        private int OrderedRing(int[] faces, int v)
        {
            int n = 0;
            for (int i = head[v]-1; i >= 0; i = next[i]-1)
            {
                if (n == MaxValence) return 0;
                ring[n] = faces[i % 3 == 2 ? i-2 : i+1];
                ends[n] = faces[i % 3 == 0 ? i+2 : i-1];
                ++n;
            }
            if (n < 4) return 0;
            for (int i = 1; i < n; ++i)
            {
                int j = i;
                while (j < n && ring[j] != ends[i-1]) ++j;
                if (j == n) return 0;
                int value = ring[j];
                for (int k = 0; k < i; ++k) if (value == ring[k]) return 0;
                ring[j] = ring[i]; ring[i] = value;
                value = ends[j]; ends[j] = ends[i]; ends[i] = value;
            }
            return ends[n-1] == ring[0] ? n : 0;
        }

        // The area-weighted normal defines a local projection. A full turn
        // of positive projected wedges makes the original fan a single graph.
        // Both fans lie inside the slab spanned by these same vertices, so
        // the height range bounds distance in BOTH directions on the patch.
        private bool Project(int center, int n, double budget, out Vector3D normal, out double height)
        {
            Point3D o = points[center];
            Vector3D a = points[ring[n-1]] - o;
            normal = new Vector3D();
            for (int i = 0; i < n; ++i)
            {
                Vector3D b = points[ring[i]] - o;
                normal += Vector3D.CrossProduct(a, b);
                a = b;
            }
            height = 0;
            double len = normal.Length;
            if (!(len > 1e-12)) return false;
            normal /= len;
            double low = 0, high = 0;
            int turns = 0;
            Vector3D ray = points[ring[0]] - o;
            Vector3D side = Vector3D.CrossProduct(normal, ray);
            bool above = Vector3D.DotProduct(side, a) > 0;
            for (int i = 0; i < n; ++i)
            {
                Vector3D b = points[ring[i]] - o;
                double h = Vector3D.DotProduct(normal, b);
                low = Math.Min(low, h); high = Math.Max(high, h);
                if (high - low > budget) return false;
                if (!FacesForward(Vector3D.CrossProduct(a, b), normal)) return false;
                bool now = i != 0 && Vector3D.DotProduct(side, b) > 0;
                if (!above && now) ++turns;
                above = now;
                a = b;
            }
            height = high - low;
            return turns == 1 && height <= budget;
        }

        private static bool FacesForward(Vector3D cross, Vector3D normal)
        {
            double dot = Vector3D.DotProduct(cross, normal);
            double area2 = cross.LengthSquared;
            return area2 > 1e-24 && dot > 0 && dot * dot >= 0.81 * area2;
        }

        // A very thin triangle on the other side of the patch boundary
        // can point almost back into the patch. Retriangulating up to that
        // edge can fold the new surface onto it even with a tiny height change.
        // Keep the original patch near a turn of more than 120 degrees.
        private bool TouchesFold(int[] faces, int n, Vector3D normal)
        {
            int a = ring[n-1];
            for (int k = 0; k < n; ++k)
            {
                int b = ring[k];
                // The checked mesh is closed, so the outside face uses b -> a.
                for (int j = head[b]-1; j >= 0; j = next[j]-1)
                {
                    if (faces[j % 3 == 2 ? j-2 : j+1] != a) continue;
                    int c = faces[j % 3 == 0 ? j+2 : j-1];
                    var other = Vector3D.CrossProduct(points[a] - points[b], points[c] - points[b]);
                    double dot = Vector3D.DotProduct(normal, other);
                    if (dot < 0 && dot * dot > 0.25 * other.LengthSquared) return true;
                    break;
                }
                a = b;
            }
            return false;
        }

        private int FindFan(int[] faces, int n, Vector3D normal, double maxEdge2)
        {
            for (int k = 0; k < n; ++k)
            {
                int a = ring[k];
                Point3D origin = points[a];
                Vector3D prev = points[ring[(k+1) % n]] - origin;
                bool ok = true;
                for (int i = 2; i < n; ++i)
                {
                    int b = ring[(k+i) % n];
                    Vector3D delta = points[b] - origin;
                    var cross = Vector3D.CrossProduct(prev, delta);
                    // Reject new slivers. Normalized quality 4 sqrt(3) A /
                    // sum(edge^2) must be >= 0.02 (equilateral = 1).
                    double sum = prev.LengthSquared + delta.LengthSquared + (delta - prev).LengthSquared;
                    if (12 * cross.LengthSquared < 0.0004 * sum * sum ||
                        !FacesForward(cross, normal) ||
                        (i < n-1 && (delta.LengthSquared > maxEdge2 || Connected(faces,a,b))))
                    { ok = false; break; }
                    prev = delta;
                }
                if (ok) return k;
            }
            return -1;
        }

        private bool Connected(int[] faces, int a, int b)
        {
            for (int i = head[a]-1; i >= 0; i = next[i]-1)
                if (faces[i % 3 == 2 ? i-2 : i+1] == b) return true;
            return false;
        }
    }
}
