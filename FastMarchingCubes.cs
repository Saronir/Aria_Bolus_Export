using System;
using System.Collections.Generic;
using System.Windows.Media.Media3D;
using g3;

namespace ABE
{
    // Same cells and SingleLerp crossings as geometry3Sharp 1.0.324.
    // A vertex belongs to an edge starting at a lattice node, along X, Y or Z.
    // Two XY planes suffice because the next layer can only reuse the top face.
    internal static class FastMarchingCubes
    {
        internal static bool TryGenerate(BoundedImplicitFunction3d field, double cube, double iso,
            out Point3D[] vertices, out int[] indices)
        {
            int[] ends;
            string reason;
            return TryGenerate(field, cube, iso, out vertices, out indices, out ends, out reason);
        }

        internal static bool TryGenerate(BoundedImplicitFunction3d field, double cube, double iso,
            out Point3D[] vertices, out int[] indices, out int[] sliceEnds, out string reason)
        {
            vertices = null;
            indices = null;
            sliceEnds = null;
            reason = "invalid lattice or rolling buffer limit";
            AxisAlignedBox3d box = field.Bounds();
            // g3 visits floor(extent/cube)+1 cells and one further node per axis.
            int nx = (int)(box.Width / cube) + 2;
            int ny = (int)(box.Height / cube) + 2;
            int nz = (int)(box.Depth / cube) + 2;
            // At most 64 MiB of rolling scratch, independent of surface size.
            const int bytesPerNode = 2 * (sizeof(double) + 3 * sizeof(int));
            if (nx < 2 || ny < 2 || nz < 2 || (long)nx * ny > 64 * 1024 * 1024 / bytesPerNode)
                return false;

            // g3 schedules whole Z slices. Retain the end of each slice's
            // index stream so repair can check weld order independently of
            // scheduling. A very deep field can still take the clean path.
            if (nz - 1 <= 1024 * 1024) sliceEnds = new int[nz - 1];
            // For aligned extraction the cropped domain is already sampled.
            // Only use it when every node is inside g3's half-open domain.
            var aligned = field as AlignedExtractionField;
            DenseGrid3f grid = null;
            int first = 0;
            if (aligned != null) aligned.TryGetGrid(cube, nx, ny, 0, nz, out grid, out first);
            var low = new Plane(nx, ny, grid, first);
            var high = new Plane(nx, ny, grid, first);

            // Estimate two layers on the largest projected face. Cap initial
            // reservations so tall or sparse volumes don't dominate memory.
            long largest = Math.Max((long)nx * ny, (long)Math.Max(nx, ny) * nz);
            int hint = (int)Math.Min(196608, 2 * largest);
            var points = new List<Point3D>(hint);
            var faces = new List<int>(6 * hint);
            var seen = new HashSet<Vector3d>(hint, PositionComparer.Instance);
            low.Load(field, box.Min, cube, iso, 0, 0);

            for (int z = 0; z < nz - 1; z++)
            {
                high.Load(field, box.Min, cube, iso, z + 1, points.Count);
                for (int y = 0; y < ny - 1; ++y)
                {
                    // Any intersected cell has at least one inside node in its
                    // four X rows. Include the cell just left of the first one.
                    int begin = 0, end = nx - 2;
                    if (grid != null)
                    {
                        begin = Math.Max(0, Math.Min(low.First(y), high.First(y)) - 1);
                        end = Math.Min(end, Math.Max(low.Last(y), high.Last(y)));
                        if (begin > end) continue;
                    }
                    int left = low.Column(begin, y, iso) | (high.Column(begin, y, iso) << 4);
                    for (int x = begin; x <= end; ++x)
                    {
                        int right = low.Column(x + 1, y, iso) | (high.Column(x + 1, y, iso) << 4);
                        int mask = left | (right << 1);
                        left = right;
                        if (mask == 0 || mask == 255) continue;

                        foreach (byte edge in MarchingCubesCases.Triangles[mask])
                        {
                            int corner = edge / 3, axis = edge % 3;
                            var start = corner < 4 ? low : high;
                            int node = (y + ((corner >> 1) & 1)) * nx + x + (corner & 1);
                            int slot = 3 * node + axis;
                            int id = start.EdgeIds[slot] - 1;
                            if (id < start.FirstVertex)
                            {
                                int other = corner + (1 << axis);
                                var finish = other < 4 ? low : high;
                                Vector3d a = Position(box.Min, cube, x, y, z, corner);
                                Vector3d b = Position(box.Min, cube, x, y, z, other);
                                double fa = start.Value(x, y, corner);
                                double fb = finish.Value(x, y, other);
                                Vector3d p;
                                if (!Crossing(a, b, fa, fb, iso, out p))
                                {
                                    reason = "direction-sensitive crossing";
                                    return false;
                                }
                                // Different edges may round to the exact same position.
                                // Leave welding and any triangle rejection to g3 in that case.
                                if (!seen.Add(p))
                                {
                                    reason = "coincident crossings on distinct edges";
                                    return false;
                                }
                                id = points.Count;
                                points.Add(new Point3D(p.x, p.y, p.z));
                                start.EdgeIds[slot] = id + 1;
                            }
                            faces.Add(id);
                        }
                    }
                }
                if (sliceEnds != null) sliceEnds[z] = faces.Count;
                var old = low; low = high; high = old;
            }
            reason = null;
            vertices = points.ToArray();
            indices = faces.ToArray();
            return true;
        }

        // Regular lattices repeat many bits in their coordinates. Spread them
        // across buckets while retaining exact Vector3d equality, including ±0.
        private sealed class PositionComparer : IEqualityComparer<Vector3d>
        {
            internal static readonly PositionComparer Instance = new PositionComparer();
            public bool Equals(Vector3d a, Vector3d b) { return a.Equals(b); }
            private static ulong Bits(double d)
            {
                ulong bits = d == 0 ? 0 : unchecked((ulong)BitConverter.DoubleToInt64Bits(d));
                return bits ^ (bits >> 33);
            }
            public int GetHashCode(Vector3d v)
            {
                unchecked
                {
                    ulong x = Bits(v.x) * 0x9e3779b97f4a7c15UL;
                    x += Bits(v.y) * 0xc4ceb9fe1a85ec53UL;
                    x += Bits(v.z) * 0xff51afd7ed558ccdUL;
                    return (int)(x >> 32);
                }
            }
        }

        // Each plane owns the three outgoing edge IDs at each lattice node.
        // In aligned mode two ints per row replace the double sample buffer,
        // staying within the same rolling memory budget even for nx == 2.
        private sealed class Plane
        {
            private readonly int nx, ny, stride, first, step;
            private readonly double[] values;
            private readonly float[] grid;
            private readonly int[] starts, stops;
            private int offset;

            internal readonly int[] EdgeIds;
            internal int FirstVertex { get; private set; }

            internal Plane(int nx, int ny, DenseGrid3f source, int first)
            {
                this.nx = nx;
                this.ny = ny;
                this.first = first;
                EdgeIds = new int[3 * nx * ny];
                if (source == null)
                {
                    stride = nx;
                    values = new double[nx * ny];
                    return;
                }
                grid = source.Buffer;
                stride = source.ni;
                step = stride * source.nj;
                starts = new int[ny];
                stops = new int[ny];
            }

            internal void Load(BoundedImplicitFunction3d field, Vector3d origin, double cube,
                double iso, int z, int pointCount)
            {
                // IDs increase monotonically. Any nonempty slot left from the
                // previous use predates this plane and is therefore stale.
                FirstVertex = pointCount;
                if (grid == null)
                {
                    Sample(field, origin, cube, nx, ny, z, values, 0);
                    return;
                }
                offset = first + z * step;
                int row = offset;
                for (int y = 0; y < ny; ++y, row += stride)
                {
                    int i = 0, j = nx - 1;
                    while (i < nx && !(grid[row + i] < iso)) ++i;
                    if (i == nx) j = -1;
                    else while (j > i && !(grid[row + j] < iso)) --j;
                    starts[y] = i;
                    stops[y] = j;
                }
            }

            internal int First(int y) { return Math.Min(starts[y], starts[y + 1]); }
            internal int Last(int y) { return Math.Max(stops[y], stops[y + 1]); }

            // Corner numbering is x + 2*y + 4*z. An X column contributes
            // bits 0 and 2. The caller shifts these for the upper plane.
            internal int Column(int x, int y, double iso)
            {
                int i = offset + x + y * stride;
                if (grid != null)
                    return (grid[i] < iso ? 1 : 0) | (grid[i + stride] < iso ? 4 : 0);
                return (values[i] < iso ? 1 : 0) | (values[i + stride] < iso ? 4 : 0);
            }

            internal double Value(int x, int y, int corner)
            {
                int i = offset + x + (corner & 1) + (y + ((corner >> 1) & 1)) * stride;
                return grid != null ? grid[i] : values[i];
            }
        }

        private static void Sample(BoundedImplicitFunction3d field, Vector3d origin, double cube,
            int nx, int ny, int z, double[] values, int offset)
        {
            // A crop touching the high domain boundary can still have some
            // planes that were fully covered by the interior grid.
            var aligned = field as AlignedExtractionField;
            DenseGrid3f grid;
            int row;
            if (aligned != null && aligned.TryGetGrid(cube, nx, ny, z, 1, out grid, out row))
            {
                for (int y = 0; y < ny; ++y, row += grid.ni)
                    for (int x = 0; x < nx; ++x) values[offset++] = grid.Buffer[row + x];
                return;
            }
            var dense = field as DenseGridTrilinearImplicit;
            if (dense != null)
            {
                SampleDense(dense, cube, nx, ny, z, values, offset);
                return;
            }
            double pz = origin.z + cube * z;
            for (int y = 0; y < ny; ++y)
            {
                double py = origin.y + cube * y;
                for (int x = 0; x < nx; ++x)
                {
                    var p = new Vector3d(origin.x + cube * x, py, pz);
                    values[offset++] = field.Value(ref p);
                }
            }
        }

        // Off-grid extraction. The four YZ weights are constant over each row.
        // Keep the coordinate arithmetic, half-open domain and accumulation order
        // of DenseGridTrilinearImplicit.Value, including its high-side sentinel.
        internal static void SampleDense(DenseGridTrilinearImplicit field, double cube,
            int nx, int ny, int z, double[] values, int offset)
        {
            var origin = field.GridOrigin; // also field.Bounds().Min
            double h = field.CellSize;
            var grid = field.Grid;
            float[] data = grid.Buffer;
            int stride = grid.ni, plane = stride * grid.nj;
            double gz = ((origin.z + cube * z) - origin.z) / h;
            int k = (int)gz;
            double w = gz - k;
            for (int y = 0; y < ny; ++y)
            {
                double gy = ((origin.y + cube * y) - origin.y) / h;
                int j = (int)gy;
                if (k < 0 || k >= grid.nk - 1 || j < 0 || j >= grid.nj - 1)
                {
                    for (int x = 0; x < nx; ++x) values[offset++] = field.Outside;
                    continue;
                }
                int row = j * stride + k * plane;
                double v = gy - j;
                double a = (1 - v) * (1 - w), b = (1 - v) * w, c = v * (1 - w), d = v * w;
                for (int x = 0; x < nx; ++x)
                {
                    double gx = ((origin.x + cube * x) - origin.x) / h;
                    int i = (int)gx;
                    if (i < 0 || i >= grid.ni - 1) { values[offset++] = field.Outside; continue; }
                    double u = gx - i, t = 1 - u;
                    int lo = row + i, hi = lo + plane;
                    double sum = (t * data[lo] + u * data[lo+1]) * a;
                    sum += (t * data[hi] + u * data[hi+1]) * b;
                    lo += stride; hi += stride;
                    sum += (t * data[lo] + u * data[lo+1]) * c;
                    sum += (t * data[hi] + u * data[hi+1]) * d;
                    values[offset++] = sum;
                }
            }
        }

        private static Vector3d Position(Vector3d origin, double h, int x, int y, int z, int corner)
        {
            return new Vector3d(origin.x + h * (x + (corner & 1)),
                                origin.y + h * (y + ((corner >> 1) & 1)),
                                origin.z + h * (z + (corner >> 2)));
        }

        private static bool Crossing(Vector3d a, Vector3d b, double fa, double fb, double iso, out Vector3d p)
        {
            const double epsilon = 1e-5, bias = 0.999999;
            if (Math.Abs(fa - fb) < epsilon)
            {
                p = (a + b) * 0.5;
                return true;
            }
            bool nearA = Math.Abs(iso - fa) < epsilon, nearB = Math.Abs(iso - fb) < epsilon;
            if (nearA || nearB)
            {
                // If both endpoints qualify, g3 picks the first. Adjacent cells
                // can reverse that order, so a shared edge ID would be unsafe.
                p = nearA ? bias * a + (1 - bias) * b : bias * b + (1 - bias) * a;
                return !(nearA && nearB);
            }
            // Always interpolate in ascending scalar order, as g3 does.
            if (fb < fa)
            {
                var point = a; a = b; b = point;
                double value = fa; fa = fb; fb = value;
            }
            double t = (iso - fa) / (fb - fa);
            p = new Vector3d(a.x + t * (b.x - a.x), a.y + t * (b.y - a.y), a.z + t * (b.z - a.z));
            return true;
        }
    }
}
