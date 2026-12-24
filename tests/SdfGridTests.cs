using System;
using ABE;
using g3;

// Compare the unfiltered, signed samples against the original geometry3Sharp path.
internal static class SdfGridTests
{
    private static void AddTetrahedron(DMesh3 mesh, Vector3d o, Vector3d x, Vector3d y, Vector3d z)
    {
        int a = mesh.AppendVertex(o), b = mesh.AppendVertex(o+x);
        int c = mesh.AppendVertex(o+y), d = mesh.AppendVertex(o+z);
        if (mesh.AppendTriangle(a,c,b) < 0 || mesh.AppendTriangle(a,b,d) < 0 ||
            mesh.AppendTriangle(a,d,c) < 0 || mesh.AppendTriangle(b,c,d) < 0)
            throw new Exception("Invalid grid test fixture.");
    }

    private static int[] Bits(float[] values)
    {
        var bits = new int[values.Length];
        Buffer.BlockCopy(values, 0, bits, 0, values.Length * sizeof(float));
        return bits;
    }

    private static int Compare(string name, DMesh3 mesh, float h, int width, bool checkZeros = false)
    {
        var expected = new MeshSignedDistanceGrid(mesh, h) { ExactBandWidth = width };
        expected.Compute();
        int count = expected.Grid.Buffer.Length;
        var actual = SdfDistanceGrid.Compute(mesh, h, width, count);
        if (!actual.Dimensions.Equals(expected.Dimensions) || actual.CellSize != expected.CellSize ||
            !actual.GridOrigin.Equals(expected.GridOrigin) || actual.Grid.Buffer.Length != count)
            throw new Exception(name + " grid geometry changed.");

        // Include the sign bit of zero and every far-field sentinel.
        int[] a = Bits(expected.Grid.Buffer), b = Bits(actual.Grid.Buffer);
        for (int i = 0; i < count; i++)
            if (a[i] != b[i])
                throw new Exception($"{name} sample {i} expected 0x{a[i]:X8}, got 0x{b[i]:X8}.");
        if (checkZeros && (Array.IndexOf(a, 0) < 0 || Array.IndexOf(a, int.MinValue) < 0))
            throw new Exception("Aligned fixture must exercise both signs of zero.");

        try { SdfDistanceGrid.Compute(mesh, h, width, count - 1); }
        catch (InvalidOperationException e) when (e.Message.Contains("sample limit")) { return count; }
        throw new Exception(name + " accepted a grid over the sample cap.");
    }

    // Compare distances before the float cast or reduction over faces can
    // hide a changed edge decision. Exercise the three vertex orderings.
    private static void DistanceTests()
    {
        var random = new Random(324);
        int count = 0;
        foreach (double scale in new[] { 1e-9, 0.125, 1.0, 1000.0 })
        {
            var a = new Vector3d(-37.25, 4.125, 64.0) * scale;
            var b = a + new Vector3d(3, 1.5, -1) * scale;
            var mid = (a + b) * 0.5;
            foreach (var c in new[] { a + new Vector3d(-1, 3, 0.125) * scale,
                         mid + new Vector3d(0, 0, 1e-7) * scale, mid, a })
            {
                var vertices = new[] { a, b, c };
                for (int k = 0; k < 3; ++k)
                {
                    var x = vertices[k];
                    var y = vertices[(k + 1) % 3];
                    var z = vertices[(k + 2) % 3];
                    var distance = new TriangleDistance(x, y, z);
                    for (int i = 0; i < 1028; ++i)
                    {
                        var p = i == 0 ? a : i == 1 ? mid : i == 2 ? (a + b + c) / 3 : i == 3 ? c :
                            a + new Vector3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5,
                                random.NextDouble() - 0.5) * (10 * scale);
                        double expected = MeshSignedDistanceGrid.point_triangle_distance(ref p, ref x, ref y, ref z);
                        double actual = distance.Distance(p.x, p.y, p.z);
                        if (BitConverter.DoubleToInt64Bits(expected) != BitConverter.DoubleToInt64Bits(actual))
                            throw new Exception($"Triangle distance {count} changed from {expected:R} to {actual:R}.");
                        ++count;
                    }
                }
            }
        }
        Console.WriteLine($"Triangle distances passed ({count} bitwise double comparisons).");
    }

    // Nested, coincident and oppositely oriented components distinguish
    // positive winding from an odd/even count. Translate them off-grid as well.
    private static int WindingTests()
    {
        int samples = 0;
        var x = new Vector3d(4,0,0);
        var y = new Vector3d(0,4,0);
        var z = new Vector3d(0,0,4);
        for (int i = 0; i < 24; ++i)
        {
            var mesh = new DMesh3();
            var origin = i < 12 ? Vector3d.Zero : new Vector3d(-123.745,5.4,782.14);
            int spare = mesh.AppendVertex(origin);
            bool reverse = i % 3 == 0;
            AddTetrahedron(mesh, origin, reverse ? y : x, reverse ? x : y, z);
            mesh.RemoveVertex(spare);
            if (i % 3 != 0)
            {
                double scale = i % 3 == 1 ? 1 : 0.5;
                Vector3d second = scale == 1 ? origin : origin + new Vector3d(0.25,0.25,0.25);
                AddTetrahedron(mesh, second, (i % 2 == 0 ? y : x) * scale,
                    (i % 2 == 0 ? x : y) * scale, z * scale);
            }
            samples += Compare("winding " + i, mesh, (i / 6) % 2 == 0 ? 0.5f : 0.29f, i % 5);
        }
        return samples;
    }

    // Direct separable convolution from the original filter. Exercise small
    // non-cubic grids and radii that overrun both ends of an axis.
    private static void FilterTests()
    {
        var rng = new Random(77);
        var dense = new float[11 * 7 * 3];
        for (int i = 0; i < dense.Length; ++i) dense[i] = (float)(rng.NextDouble() * 100 - 50);
        CheckFilter(dense, 11, 7, 3);

        // Exercise completely constant rows, thin active intervals, disjoint
        // intervals in adjacent rows and support that crosses both boundaries.
        const int nx = 65, ny = 11, nz = 9;
        var sparse = new float[nx * ny * nz];
        for (int i = 0; i < sparse.Length; i++) sparse[i] = 384.5f;
        CheckFilter(sparse, nx, ny, nz);
        sparse[1] = -4;
        sparse[nx * (4 + ny * 5) + 47] = 7;
        sparse[nx * (5 + ny * 5) + 20] = -1;
        sparse[sparse.Length - 1] = 0;
        CheckFilter(sparse, nx, ny, nz);

        var line = new float[32];
        for (int i = 0; i < line.Length; i++) line[i] = -0.0f;
        CheckFilter(line, line.Length, 1, 1);
        line[0] = -8;
        line[line.Length - 1] = float.Epsilon;
        CheckFilter(line, 1, line.Length, 1);
        CheckFilter(line, 1, 1, line.Length);
        CheckFilter(line, line.Length, 1, 1);
    }

    private static void CheckFilter(float[] source, int nx, int ny, int nz)
    {
        foreach (double sigma in new[] { 0.0, 0.24, 0.67, 1.0, 1.35, 4.0 })
        {
            float[] a = source;
            float[] result = GaussianFilter.Smooth((float[])a.Clone(), nx, ny, nz, sigma);
            if (sigma > 0)
            {
                int r = (int)Math.Ceiling(3 * sigma);
                var kernel = new double[2 * r + 1];
                double total = 0;
                for (int k = -r; k <= r; k++)
                {
                    double u = k / sigma;
                    total += kernel[k+r] = Math.Exp(-0.5 * u * u);
                }
                for (int k = 0; k < kernel.Length; ++k) kernel[k] /= total;
                for (int axis = 0; axis < 3; axis++)
                {
                    int stride = axis == 0 ? 1 : axis == 1 ? nx : nx * ny;
                    int n = axis == 0 ? nx : axis == 1 ? ny : nz;
                    float[] b = new float[a.Length];
                    for (int i = 0; i < a.Length; i++)
                    {
                        int pos = (i / stride) % n;
                        double sum = 0;
                        for (int k = -r; k <= r; k++)
                            sum += kernel[k+r] * a[i + stride * (Math.Max(0, Math.Min(n-1, pos+k)) - pos)];
                        b[i] = (float)sum;
                    }
                    a = b;
                }
            }
            if (!System.Linq.Enumerable.SequenceEqual(Bits(a), Bits(result)))
                throw new Exception($"Gaussian mismatch on {nx}x{ny}x{nz} at sigma {sigma}.");
        }
    }

    private static void ExtractionTests()
    {
        // Compare a cropped grid to the original full g3 extraction in serial
        // mode so both runs enumerate identical intersections in the same order.
        var grid = new DenseGrid3f(15, 13, 11, 3);
        var origin = new Vector3d(-97.25, 0.125, 0);
        var field = new DenseGridTrilinearImplicit(grid, origin, 0.5);
        for (int k = 2; k < 9; k++)
        for (int j = 3; j < 10; j++)
        for (int i = 4; i < 11; i++)
            grid[i,j,k] = (float)(Math.Sqrt((i-7)*(i-7)+(j-6)*(j-6)+(k-5)*(k-5))-2.7);
        var fast = AlignedExtractionField.Create(field, 0.5, 4, 3, 2, 10, 9, 8);
        if (fast == field || AlignedExtractionField.Create(field, 0.25, 4, 3, 2, 10, 9, 8) != field ||
            AlignedExtractionField.Create(field, 0.5, 15, 13, 11, -1, -1, -1) != field)
            throw new Exception("Unexpected lattice selection.");
        foreach (double iso in new[] { -0.5, 0, 0.5 })
        {
            var a = new MarchingCubes { Implicit = field, Bounds = field.Bounds(), CubeSize = 0.5,
                                        IsoValue = iso, ParallelCompute = false };
            var b = new MarchingCubes { Implicit = fast, Bounds = fast.Bounds(), CubeSize = 0.5,
                                        IsoValue = iso, ParallelCompute = false };
            a.Generate(); b.Generate();
            if (a.Mesh.VertexCount != b.Mesh.VertexCount || a.Mesh.TriangleCount != b.Mesh.TriangleCount)
                throw new Exception("Cropped mesh size mismatch.");
            foreach (int i in a.Mesh.VertexIndices())
                if (!a.Mesh.GetVertex(i).Equals(b.Mesh.GetVertex(i))) throw new Exception("Vertex mismatch.");
            foreach (int i in a.Mesh.TriangleIndices())
                if (!a.Mesh.GetTriangle(i).Equals(b.Mesh.GetTriangle(i))) throw new Exception("Face mismatch.");
        }
        var mesh = new DMesh3();
        int spare = mesh.AppendVertex(Vector3d.Zero);
        AddTetrahedron(mesh, Vector3d.Zero, new Vector3d(1,0,0), new Vector3d(0,1,0), new Vector3d(0,0,1));
        mesh.RemoveVertex(spare);
        if (mesh.IsCompactV || SDF_Reconstruction.CheckedVolume(SDF_Reconstruction.ConvertSurface(mesh)) != 1.0 / 6)
            throw new Exception("Sparse vertex conversion failed.");
    }

    // Long, thin oblique faces overlap in XZ. Cover both signs of slope,
    // a translated grid and a projected edge aligned with a lattice axis.
    private static int ThinFaceTests()
    {
        int samples = 0;
        foreach (double shift in new[] { 0.0, 16927.375, -38142.75 })
        foreach (double slope in new[] { 1.0, -1.0, 0.0 })
        {
            var mesh = new DMesh3();
            var start = new Vector3d(shift + 0.0625, 2.125, -shift);
            for (int i = -1; i <= 1; ++i)
                AddTetrahedron(mesh, start + new Vector3d(0, 1.25 * i, 0.125 * i),
                    new Vector3d(6, 0, 4 * slope), new Vector3d(0, 0.5, 0),
                    new Vector3d(3, 0.125, 2 * slope + 0.03125));
            samples += Compare("thin triangles " + shift + "/" + slope, mesh, 0.25f, 4);
        }
        return samples;
    }

    public static void Run(ABE.IMesh reference)
    {
        var mesh = new DMesh3();
        AddTetrahedron(mesh, Vector3d.Zero, new Vector3d(6,0,0), new Vector3d(0,4,0), new Vector3d(0,0,5));
        int samples = Compare("aligned", mesh, 0.5f, 3, true);
        AddTetrahedron(mesh, new Vector3d(-7.1,-3.2,1.5), new Vector3d(5,2,3),
            new Vector3d(-1,4,0.6), new Vector3d(0.2,-1,3));
        samples += Compare("disjoint shells", mesh, 0.3f, 7);

        var random = new Random(324);
        for (int i = 0; i < 8; i++)
        {
            mesh = new DMesh3();
            var origin = new Vector3d(-179.4 + random.NextDouble(), 38.75, -0.33);
            AddTetrahedron(mesh, origin, new Vector3d(5,2,random.NextDouble()),
                new Vector3d(-1,3,random.NextDouble()), new Vector3d(0.9,-1,0.2 + i));
            samples += Compare("skewed " + i, mesh, i % 2 == 0 ? 0.35f : 0.7f, 3+i);
        }

        mesh = new DMesh3();
        foreach (var p in reference.Positions) mesh.AppendVertex(new Vector3d(p.X,p.Y,p.Z));
        var ids = reference.TriangleIndices;
        for (int i = 0; i < ids.Count; i += 3)
            if (mesh.AppendTriangle(ids[i], ids[i+1], ids[i+2]) < 0)
                throw new Exception("Invalid reference mesh.");
        samples += Compare("reference", mesh, 0.5f, 9);
        samples += WindingTests();
        samples += ThinFaceTests();
        DistanceTests();
        FilterTests();
        ExtractionTests();
        Console.WriteLine("Gaussian, extraction and sparse vertex tests passed.");
        Console.WriteLine($"SDF grids passed (44 cases, {samples} bitwise sample comparisons).");
    }
}
