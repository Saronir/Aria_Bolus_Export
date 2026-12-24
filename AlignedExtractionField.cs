using g3;

namespace ABE
{
    // Optional fast path when the Marching Cubes and SDF lattices coincide.
    // Keep the same global lattice for every solver attempt, including restarts.
    internal sealed class AlignedExtractionField : BoundedImplicitFunction3d
    {
        private readonly DenseGridTrilinearImplicit field;
        private readonly AxisAlignedBox3d bounds;

        private AlignedExtractionField(DenseGridTrilinearImplicit field, AxisAlignedBox3d bounds)
        {
            this.field = field;
            this.bounds = bounds;
        }

        public AxisAlignedBox3d Bounds() { return bounds; }

        public double Value(ref Vector3d point)
        {
            double x = (point.x - field.GridOrigin.x) / field.CellSize;
            double y = (point.y - field.GridOrigin.y) / field.CellSize;
            double z = (point.z - field.GridOrigin.z) / field.CellSize;
            int i = (int)x, j = (int)y, k = (int)z;
            var grid = field.Grid;
            // Match g3's half-open trilinear domain, including the high boundary.
            if (x == i && y == j && z == k && (uint)i < grid.ni - 1 &&
                (uint)j < grid.nj - 1 && (uint)k < grid.nk - 1)
                return grid.Buffer[i + grid.ni * (j + grid.nj * k)];
            return field.Value(ref point);
        }

        // Read directly only if the requested planes of the cropped lattice
        // lie inside the half-open trilinear domain. The caller never writes it.
        internal bool TryGetGrid(double cube, int nx, int ny, int z, int nz,
            out DenseGrid3f grid, out int first)
        {
            grid = null;
            first = 0;
            if (cube != field.CellSize) return false;
            int i = (int)((bounds.Min.x - field.GridOrigin.x) / cube);
            int j = (int)((bounds.Min.y - field.GridOrigin.y) / cube);
            int k = (int)((bounds.Min.z - field.GridOrigin.z) / cube) + z;
            var source = field.Grid;
            if (i < 0 || j < 0 || k < 0 || nx >= source.ni - i || ny >= source.nj - j || nz >= source.nk - k)
                return false;
            first = i + source.ni * (j + source.nj * k);
            grid = source;
            return true;
        }

        private static bool Aligned(double origin, double h, int first, int last)
        {
            double start = origin + h * first;
            for (int i = first; i <= last + 1; ++i)
            {
                double p = start + h * (i - first);
                if (p != origin + h * i || (p - origin) / h != i) return false;
            }
            return true;
        }

        // Every crossing has at least one sample <= the maximum allowed iso.
        // Include the adjacent cells on both sides of all such samples. If
        // shifting the box changes any sample coordinate, use g3's full box.
        internal static BoundedImplicitFunction3d Create(DenseGridTrilinearImplicit field,
            double cube, int x0, int y0, int z0, int x1, int y1, int z1)
        {
            var o = field.GridOrigin;
            if (cube != field.CellSize || x0 > x1 ||
                !Aligned(o.x, cube, x0 - 1, x1 + 1) ||
                !Aligned(o.y, cube, y0 - 1, y1 + 1) ||
                !Aligned(o.z, cube, z0 - 1, z1 + 1)) return field;
            var box = new AxisAlignedBox3d(
                o.x + cube * (x0 - 1), o.y + cube * (y0 - 1), o.z + cube * (z0 - 1),
                o.x + cube * (x1 + 1), o.y + cube * (y1 + 1), o.z + cube * (z1 + 1));
            return new AlignedExtractionField(field, box);
        }
    }
}
