using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ABE;

// A curved, tapered slab in millimetres. This uses only aggregate dimensions
// and counts. No external surface or clinical data is needed.
internal static class MediumBolus
{
    internal const double Volume = 64754.2;
    internal static IMesh Create() { return Slab(45, 25); }

    // This extent puts a grid sample within 1e-5 of the HYBRID seed.
    internal static IMesh Box(double width, double height, double depth)
    {
        var p = new Point3D[8];
        for (int i = 0; i < p.Length; ++i)
            p[i] = new Point3D((i & 1)*width, ((i >> 1) & 1)*height, ((i >> 2) & 1)*depth);
        var f = new[] { 0,2,3, 0,3,1, 4,5,7, 4,7,6, 0,1,5, 0,5,4,
                        2,6,7, 2,7,3, 0,4,6, 0,6,2, 1,3,7, 1,7,5 };
        return new Mesh(new Point3DCollection(p), new Int32Collection(f));
    }

    private static IMesh Slab(int nx, int nz)
    {
        const double width = 166.6, length = 111.1, height = 51.6;
        int n = nx * nz;
        var p = new Point3D[2*n];
        var f = new List<int>();
        var spans = new double[nx];
        double area = 0;
        for (int i = 0; i < nx; ++i)
        {
            double u = 2.0 * i / (nx-1) - 1;
            spans[i] = length * (1 - 0.90*u*u);
            if (i > 0) area += (spans[i] + spans[i-1]) * 0.5 * width / (nx-1);
        }
        double thickness = Volume / area;
        for (int j = 0; j < nz; ++j)
        for (int i = 0; i < nx; ++i)
        {
            double u = 2.0 * i / (nx-1) - 1;
            double y = (height-thickness) * (0.5*u + 0.13*(1-u*u));
            double z = spans[i] * ((double)j / (nz-1) - 0.5);
            int a = j*nx + i;
            p[a] = new Point3D(width*u/2, y + thickness/2, z);
            p[a+n] = new Point3D(width*u/2, y - thickness/2, z);
            if (i == nx-1 || j == nz-1) continue;
            int b = a+nx, c = b+1, d = a+1;
            f.AddRange(new[] { a,b,c, a,c,d, a+n,c+n,b+n, a+n,d+n,c+n });
            if (i == 0) Wall(f, a, b, n);
            if (j == nz-2) Wall(f, b, c, n);
            if (i == nx-2) Wall(f, c, d, n);
            if (j == 0) Wall(f, d, a, n);
        }
        return new Mesh(new Point3DCollection(p), new Int32Collection(f));
    }

    private static void Wall(List<int> f, int a, int b, int n)
    {
        f.AddRange(new[] { b,a,a+n, b,a+n,b+n });
    }

    // Subdivide three faces and add 149 collapsed or very short edges.
    // The original mesh gives a known answer for every coordinate and index.
    // In the mixed case, 74 require a nonzero tolerance to close.
    internal static IMesh RepairCase(bool mixed, out IMesh expected)
    {
        var mesh = Slab(325, 220);
        var points = new List<Point3D>(mesh.Positions);
        var ids = new List<int>(mesh.TriangleIndices);
        for (int i = 0; i < 9; i += 3)
        {
            int a = ids[i], b = ids[i+1], c = ids[i+2], center = points.Count;
            points.Add(points[a] + ((points[b]-points[a]) + (points[c]-points[a])) / 3);
            ids[i+2] = center;
            ids.AddRange(new[] { b,c,center, c,a,center });
        }
        expected = new Mesh(new Point3DCollection(points), new Int32Collection(ids));
        for (int k = 0; k < 149; k++)
        {
            int i = 3 * (500 + 1900*k);
            int a = ids[i], b = ids[i+1], c = ids[i+2], copy = points.Count;
            // After welding, both added triangles have zero area.
            var point = points[a];
            if (mixed && (k & 1) != 0) point.X += 0.00025;
            points.Add(point);
            ids[i] = copy;
            ids.AddRange(new[] { a,b,copy, a,copy,c });
        }
        if (ids.Count != 3*286300) throw new Exception("Bad repair fixture.");
        return new Mesh(new Point3DCollection(points), new Int32Collection(ids));
    }
}
