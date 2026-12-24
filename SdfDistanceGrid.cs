using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using g3;

namespace ABE
{
    // geometry3Sharp 1.0.324 narrow band. Each worker owns a complete XY
    // plane, including the intersections used to determine the sign.
    internal sealed class SdfDistanceGrid
    {
        internal readonly DenseGrid3f Grid;
        internal readonly Vector3f GridOrigin;
        internal readonly float CellSize;
        internal Vector3i Dimensions => new Vector3i(Grid.ni, Grid.nj, Grid.nk);
        private long setupTicks, parallelTicks, workerTicks;
        private int peakSlices, workerCount;
        private const int SlabDepth = 16;

        // The slice times overlap and include descheduling. Their sum divided
        // by parallel wall time measures concurrency, not CPU utilization.
        internal string GridProfile
        {
            get
            {
#if DEBUG
                const string build = "Debug";
#else
                const string build = "Release";
#endif
                string runtime = Type.GetType("Mono.Runtime") == null ? "CLR" : "Mono CLR";
                double hz = Stopwatch.Frequency;
                double mean = parallelTicks > 0 ? (double)workerTicks / parallelTicks : 0;
                return FormattableString.Invariant(
                    $"Build {build}, {IntPtr.Size * 8}-bit, {runtime} {Environment.Version}, {Environment.ProcessorCount} logical CPUs\nGrid setup {setupTicks / hz:F3} s, slices {parallelTicks / hz:F3} s wall, {workerTicks / hz:F3} s summed, {mean:F2} mean active, {peakSlices} peak\nGrid workers {workerCount}, distance kernel scalar");
            }
        }

        private SdfDistanceGrid(Vector3f origin, float h, int nx, int ny, int nz)
        {
            GridOrigin = origin;
            CellSize = h;
            Grid = new DenseGrid3f();
            Grid.resize(nx, ny, nz);
        }

        private struct Axis
        {
            public readonly int First, Last, RayFirst, RayLast;
            private readonly double min, max;

            public Axis(double a, double b, double c, float origin, double invH, int n, int width)
            {
                double lo = Math.Min(a, Math.Min(b, c)), hi = Math.Max(a, Math.Max(b, c));
                double left = (lo - origin) * invH, right = (hi - origin) * invH;
                First = MathUtil.Clamp((int)left - width, 0, n - 1);
                Last = MathUtil.Clamp((int)right + width + 1, 0, n - 1);
                RayFirst = MathUtil.Clamp((int)Math.Ceiling(left), 0, n - 1);
                RayLast = MathUtil.Clamp((int)Math.Floor(right), 0, n - 1);
                // Keep Phase 4's outward rounding for closest-point arithmetic.
                double guard = 1e-13 * Math.Max(1, Math.Max(Math.Abs(lo), Math.Abs(hi)));
                min = lo - guard;
                max = hi + guard;
            }

            public double Gap(double p) { return p < min ? min - p : p > max ? p - max : 0; }
        }

        private struct Face
        {
            public Axis X, Y, Z;
            public TriangleDistance Kernel;
            // Projected coordinates are in grid units. The distance kernel
            // retains the original double-precision world coordinates.
            public Vector3d A, B, C;
            public int Crossing;

            public void AddIntersections(int z, int nx, int[] hits)
            {
                if (z < Z.RayFirst || z > Z.RayLast) return;
                for (int y = Y.RayFirst; y <= Y.RayLast; ++y)
                {
                    // Use g3's own shared-edge tie rule and barycentric weights.
                    double wa, wb, wc;
                    if (!MeshSignedDistanceGrid.point_in_triangle_2d(y, z, A.y, A.z, B.y, B.z,
                        C.y, C.z, out wa, out wb, out wc)) continue;
                    int x = (int)Math.Ceiling(wa * A.x + wb * B.x + wc * C.x);
                    if (x < nx) hits[Math.Max(x, 0) + nx * y] += Crossing;
                }
            }
        }

        private sealed class Slice
        {
            public readonly int[] Hits, Heads, Next;
            public readonly double[] XGapSquared;
            public long ElapsedTicks;
            public int Peak;

            public Slice(int nx, int ny, int width, int capacity)
            {
                Hits = new int[nx * ny];
                XGapSquared = new double[nx];
                Heads = new int[width + 2];
                Next = new int[capacity];
            }
        }

        internal static SdfDistanceGrid Compute(DMesh3 mesh, float h, int width, int maxSamples)
        {
            long start = Stopwatch.GetTimestamp();
            if (!(h > 0) || float.IsInfinity(h))
                throw new ArgumentException("SDF spacing must be representable as a positive finite float.");
            // The original lattice uses float arithmetic before conversion to int.
            var bounds = mesh.CachedBounds;
            var pad = (2 * width * h) * Vector3f.One;
            var origin = (Vector3f)bounds.Min - pad;
            var extent = ((Vector3f)bounds.Max + pad) - origin;
            int nx = (int)(extent.x / h) + 1, ny = (int)(extent.y / h) + 1, nz = (int)(extent.z / h) + 1;
            if (nx <= 0 || ny <= 0 || nz <= 0 || (long)nx * ny > maxSamples / nz)
                throw new InvalidOperationException("SDF grid exceeds sample limit.");

            var result = new SdfDistanceGrid(origin, h, nx, ny, nz);
            var faces = new Face[mesh.TriangleCount];
            double invH = 1.0 / h;
            var bins = new List<int>[(nz + SlabDepth - 1) / SlabDepth];
            for (int i = 0; i < bins.Length; ++i) bins[i] = new List<int>();
            int id = 0;
            foreach (int tid in mesh.TriangleIndices())
            {
                Vector3d a = new Vector3d(), b = new Vector3d(), c = new Vector3d();
                mesh.GetTriVertices(tid, ref a, ref b, ref c);
                faces[id] = new Face
                {
                    Kernel = new TriangleDistance(a, b, c),
                    X = new Axis(a.x, b.x, c.x, origin.x, invH, nx, width),
                    Y = new Axis(a.y, b.y, c.y, origin.y, invH, ny, width),
                    Z = new Axis(a.z, b.z, c.z, origin.z, invH, nz, width),
                    A = (a - (Vector3d)origin) * invH,
                    B = (b - (Vector3d)origin) * invH,
                    C = (c - (Vector3d)origin) * invH,
                    Crossing = MathUtil.FastNormalDirection(ref a, ref b, ref c).x > 0 ? -1 : 1
                };
                for (int s = faces[id].Z.First / SlabDepth; s <= faces[id].Z.Last / SlabDepth; ++s)
                    bins[s].Add(id);
                id++;
            }

            // Scatter equal-priority faces across the slice as in Phase 4.
            var random = new Random(1);
            int capacity = 0;
            foreach (var bin in bins)
            {
                capacity = Math.Max(capacity, bin.Count);
                for (int i = bin.Count - 1; i > 0; --i)
                {
                    int j = random.Next(i + 1);
                    int tmp = bin[i]; bin[i] = bin[j]; bin[j] = tmp;
                }
            }

            var xs = new double[nx];
            for (int x = 0; x < nx; x++) xs[x] = x * h + origin.x;
            result.setupTicks = Stopwatch.GetTimestamp() - start;
            result.RunSlices(faces, bins, xs, width, capacity);
            return result;
        }

        // Each worker owns its scratch arrays and claims one whole XY plane
        // at a time. Slices near the middle of a bolus can be much busier than
        // the outer ones. The next claim balances that work without changing
        // the face order or sharing writes to any grid sample.
        private void RunSlices(Face[] faces, List<int>[] bins, double[] xs, int width, int capacity)
        {
            int nz = Grid.nk;
            workerCount = Math.Min(nz, Environment.ProcessorCount);
            int active = 0, nextSlice = -1;
            long parallelStart = Stopwatch.GetTimestamp();
            Parallel.For(0, workerCount, worker =>
            {
                var slice = new Slice(Grid.ni, Grid.nj, width, capacity);
                int z;
                while ((z = Interlocked.Increment(ref nextSlice)) < nz)
                {
                    slice.Peak = Math.Max(slice.Peak, Interlocked.Increment(ref active));
                    long entered = Stopwatch.GetTimestamp();
                    FillPlane(z, faces, bins[z / SlabDepth], xs, slice);
                    slice.ElapsedTicks += Stopwatch.GetTimestamp() - entered;
                    Interlocked.Decrement(ref active);
                }

                // The grid is still private to Compute. Merge once per worker.
                lock (this)
                {
                    workerTicks += slice.ElapsedTicks;
                    peakSlices = Math.Max(peakSlices, slice.Peak);
                }
            });
            parallelTicks = Stopwatch.GetTimestamp() - parallelStart;
        }

        private void FillPlane(int z, Face[] faces, List<int> bin, double[] xs, Slice slice)
        {
            int nx = Grid.ni, ny = Grid.nj, start = z * nx * ny;
            float[] data = Grid.Buffer;
            float far = (nx + ny + Grid.nk) * CellSize;
            for (int i = start; i < start + nx * ny; ++i) data[i] = far;
            double pz = z * CellSize + GridOrigin.z;
            double invH = 1.0 / CellSize;
            var hits = slice.Hits;
            var heads = slice.Heads;
            var next = slice.Next;
            Array.Clear(hits, 0, hits.Length);
            Array.Clear(heads, 0, heads.Length);

            // Visit nearby faces first to establish a tight upper bound. The
            // buckets only affect order. Zero means end of list, indices use +1.
            for (int i = 0; i < bin.Count; ++i)
            {
                ref Face face = ref faces[bin[i]];
                if (z < face.Z.First || z > face.Z.Last) continue;
                face.AddIntersections(z, nx, hits);
                int bucket = (int)Math.Min(heads.Length - 1, face.Z.Gap(pz) * invH);
                next[i] = heads[bucket];
                heads[bucket] = i + 1;
            }

            var gaps = slice.XGapSquared;
            foreach (int head in heads)
            for (int i = head - 1; i >= 0; i = next[i] - 1)
            {
                ref Face face = ref faces[bin[i]];
                double dz = face.Z.Gap(pz);
                // The X part of the distance to the box is shared by all Y rows.
                for (int x = face.X.First; x <= face.X.Last; ++x)
                {
                    double dx = face.X.Gap(xs[x]);
                    gaps[x] = dx * dx;
                }
                for (int y = face.Y.First; y <= face.Y.Last; ++y)
                {
                    double py = y * CellSize + GridOrigin.y;
                    double dy = face.Y.Gap(py);
                    double yz2 = dy * dy + dz * dz;
                    int row = start + y * nx;
                    for (int x = face.X.First; x <= face.X.Last; ++x)
                    {
                        float current = data[row + x];
                        if (gaps[x] + yz2 > (double)current * current) continue;
                        float d = (float)face.Kernel.Distance(xs[x], py, pz);
                        if (d < current) data[row + x] = d;
                    }
                }
            }

            // Apply the original positive winding rule after the unsigned
            // reduction, including interior sentinel values and negative zero.
            int offset = 0;
            for (int y = 0; y < ny; y++)
            {
                int winding = 0;
                for (int end = offset + nx; offset < end; ++offset)
                {
                    winding += hits[offset];
                    if (winding > 0) data[start + offset] = -data[start + offset];
                }
            }
        }
    }
}
