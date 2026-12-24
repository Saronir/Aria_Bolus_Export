using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Media3D;
using ABE;
using g3;

// Use the actual geometry3Sharp extractor as the oracle. Exact coordinates
// identify vertices even if the two builds schedule cells in different orders.
internal static class MarchingCubesTests
{
    private sealed class Samples : BoundedImplicitFunction3d
    {
        public AxisAlignedBox3d Box;
        public Func<Vector3d, double> Sample;
        public AxisAlignedBox3d Bounds() { return Box; }
        public double Value(ref Vector3d p) { return Sample(p); }
    }

    private static Tuple<int,int,int> Face(int a, int b, int c)
    {
        // Rotate to the smallest ID, preserving winding.
        if (b < a && b < c) return Tuple.Create(b, c, a);
        if (c < a && c < b) return Tuple.Create(c, a, b);
        return Tuple.Create(a, b, c);
    }

    private static bool Compare(string name, BoundedImplicitFunction3d field, double cube,
        double iso, bool allowFallback = false)
    {
        var original = new MarchingCubes { Implicit = field, Bounds = field.Bounds(),
            CubeSize = cube, IsoValue = iso, ParallelCompute = false };
        original.Generate();
        var expected = original.Mesh;
        Point3D[] vertices;
        int[] indices;
        if (!FastMarchingCubes.TryGenerate(field, cube, iso, out vertices, out indices))
        {
            if (allowFallback) return false;
            throw new Exception(name + " unexpectedly declined fast extraction.");
        }
        if (vertices.Length != expected.VertexCount || indices.Length != 3 * expected.TriangleCount)
            throw new Exception(name + " changed the vertex or triangle count.");

        var points = new Dictionary<Point3D, int>();
        foreach (int id in expected.VertexIndices())
        {
            var p = expected.GetVertex(id);
            points.Add(new Point3D(p.x, p.y, p.z), id);
        }
        int[] map = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            if (!points.TryGetValue(vertices[i], out map[i]))
                throw new Exception(name + " moved or duplicated vertex " + i);
            points.Remove(vertices[i]);
        }
        var faces = new HashSet<Tuple<int,int,int>>();
        foreach (int id in expected.TriangleIndices())
        {
            var f = expected.GetTriangle(id);
            if (!faces.Add(Face(f.a, f.b, f.c))) throw new Exception(name + " duplicate reference face.");
        }
        for (int i = 0; i < indices.Length; i += 3)
            if (!faces.Remove(Face(map[indices[i]], map[indices[i+1]], map[indices[i+2]])))
                throw new Exception(name + " changed connectivity or winding at face " + i/3);
        return true;
    }

    internal static void CompareFixture(ABE.IMesh input, IParam_config config, string name)
    {
        double signedVolume = SDF_Reconstruction.CheckedVolume(input);
        double h = config.Sdf_Cube_Size, limit = config.Sdf_Max_Iso_Offset;
        var field = SmoothedDistanceField.Create(input, signedVolume, config, h, limit, limit, true);
        // A zero isovalue on a flat region can have direction-sensitive ties.
        // In that case the caller must use geometry3Sharp for this extraction.
        bool zero = Compare(name, field.Implicit, h, 0, true);
        if (config.Sdf_Preserve_Volume && config.Sdf_Volume_Solver == "HYBRID" && limit > 0)
        {
            FieldVolumeEstimator estimator;
            string reason;
            double seed, estimate;
            int count;
            if (!FieldVolumeEstimator.TryCreate(field.Data, field.Nx, field.Ny, field.Nz,
                    field.Spacing, limit, config.Sdf_Field_Epsilon_Voxels,
                    config.Sdf_Field_Subsamples, config.Sdf_Max_Grid_Samples, out estimator, out reason) ||
                !estimator.TryPredict(Math.Abs(signedVolume), Math.Min(config.Sdf_Volume_Tolerance, 0.0001),
                    config.Sdf_Field_Max_Iterations, out seed, out estimate, out count, out reason))
                throw new Exception(name + " fixture prediction failed: " + reason);
            Compare(name + " predicted", field.Implicit, h, seed);
            Console.WriteLine(name + " exactly matches g3 at predicted level " + seed.ToString("G9"));
        }
        Console.WriteLine(name + (zero ? " matched g3 exactly at zero." : " uses g3 fallback at zero."));
    }

    private static void CheckSamples(DenseGridTrilinearImplicit field, double cube)
    {
        var box = field.Bounds();
        int nx = (int)(box.Width / cube) + 2, ny = (int)(box.Height / cube) + 2;
        int nz = (int)(box.Depth / cube) + 2;
        var plane = new double[nx * ny];
        for (int z = 0; z < nz; z++)
        {
            FastMarchingCubes.SampleDense(field, cube, nx, ny, z, plane, 0);
            for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
            {
                var p = new Vector3d(box.Min.x + cube*x, box.Min.y + cube*y, box.Min.z + cube*z);
                if (BitConverter.DoubleToInt64Bits(plane[x + y*nx]) !=
                    BitConverter.DoubleToInt64Bits(field.Value(ref p)))
                    throw new Exception("Inexact trilinear sample at " + p);
            }
        }
    }

    // Hide the alignment from the extractor to force the full sampling path.
    // The traversal order and slice ends matter to the serial weld, so compare
    // them directly rather than normalizing triangle order.
    private static void CompareRows(DenseGridTrilinearImplicit dense, int lastZ, bool direct)
    {
        var aligned = (AlignedExtractionField)AlignedExtractionField.Create(dense, 0.5, 3, 2, 2, 18, 10, lastZ);
        var box = aligned.Bounds();
        int nz = (int)(box.Depth / 0.5) + 2;
        DenseGrid3f grid;
        int offset;
        if (aligned.TryGetGrid(0.5, 19, 12, 0, nz, out grid, out offset) != direct)
            throw new Exception("Aligned lattice domain check failed.");
        var sampled = new Samples { Box = box, Sample = p => aligned.Value(ref p) };
        Point3D[] a, b;
        int[] ia, ib, za, zb;
        string reason;
        if (!FastMarchingCubes.TryGenerate(aligned, 0.5, 0, out a, out ia, out za, out reason) ||
            !FastMarchingCubes.TryGenerate(sampled, 0.5, 0, out b, out ib, out zb, out reason))
            throw new Exception("Row traversal failed. " + reason);
        if (a.Length != b.Length || !ia.SequenceEqual(ib) || !za.SequenceEqual(zb))
            throw new Exception("Row traversal changed the ordered mesh or slice ends.");
        for (int i = 0; i < a.Length; ++i)
            if (BitConverter.DoubleToInt64Bits(a[i].X) != BitConverter.DoubleToInt64Bits(b[i].X) ||
                BitConverter.DoubleToInt64Bits(a[i].Y) != BitConverter.DoubleToInt64Bits(b[i].Y) ||
                BitConverter.DoubleToInt64Bits(a[i].Z) != BitConverter.DoubleToInt64Bits(b[i].Z))
                throw new Exception("Row traversal moved vertex " + i);
    }

    private static void CheckRows()
    {
        var grid = new DenseGrid3f(22, 14, 17, 1);
        var field = new DenseGridTrilinearImplicit(grid, new Vector3d(-5, 1, -3), 0.5);
        CompareRows(field, 13, true); // no active cells
        // Reuse the same slots across empty slices and hit both ends of the
        // crop. Equal samples are outside according to the strict threshold.
        foreach (int z in new[] { 1, 3, 7, 11, 15 })
        {
            grid[2, 1, z] = -1;
            grid[20, 12, z] = -1;
            grid[4, 7, z] = grid[18, 7, z] = -0.5f;
            grid[12, 7, z] = 0;
        }
        CompareRows(field, 13, true);
        CompareRows(field, 14, false); // final node touches g3's high boundary
        Compare("sparse crop", AlignedExtractionField.Create(field, 0.5, 3, 2, 2, 18, 10, 13), 0.5, 0);
    }

    public static void Run()
    {
        CheckRows();
        // An extent below one cube produces exactly one cell in g3.
        var field = new Samples { Box = new AxisAlignedBox3d(0, 0, 0, 0.5, 0.5, 0.5) };
        for (int mask = 0; mask < 256; mask++)
        {
            int bits = mask;
            field.Sample = p => {
                int i = (int)p.x + 2 * (int)p.y + 4 * (int)p.z;
                return (bits & (1 << i)) == 0 ? 1.3 + i : -0.7 - i;
            };
            Compare("cube " + mask, field, 1, 0.125);
        }

        field.Box = new AxisAlignedBox3d(0, 0, 0, 6, 4, 7);
        field.Sample = p => (((int)(p.x+p.y+p.z) & 1) == 0) ? -2 : 1;
        Compare("adjacent ambiguous faces", field, 1, 0);
        field.Sample = p => p.x - 3;
        foreach (double iso in new[] { 0.0, -1e-6, 1e-6, -1.1e-5, 1.1e-5 })
            Compare("near node " + iso, field, 1, iso);
        field.Sample = p => (p.x - 2.5) * 4e-6;
        Compare("midpoint rule", field, 1, 0);
        // Both endpoints near the level but their difference exceeds 1e-5.
        // g3 can select a different endpoint when a shared edge is reversed.
        field.Sample = p => (p.x - 2.5) * 14e-6;
        if (Compare("directional tie", field, 1, 0, true))
            throw new Exception("Expected the g3 fallback on a direction-sensitive tie.");

        // Force three crossings to round onto the same corner. Edge-indexed
        // vertices alone would miss g3's exact-coordinate merge.
        field.Box = new AxisAlignedBox3d(0, 0, 0, .5, .5, .5);
        field.Sample = p => p.x + p.y + p.z == 0 ? 0.01 : -1e20;
        Point3D[] ignoredVertices;
        int[] ignoredFaces;
        if (FastMarchingCubes.TryGenerate(field, 1, 0, out ignoredVertices, out ignoredFaces))
            throw new Exception("Coincident crossings must use g3.");
        field.Box = new AxisAlignedBox3d(0, 0, 0, 2000, 2000, 1);
        field.Sample = p => { throw new Exception("Scratch cap checked too late."); };
        if (FastMarchingCubes.TryGenerate(field, 1, 0, out ignoredVertices, out ignoredFaces))
            throw new Exception("Rolling buffer cap was ignored.");

        var grid = new DenseGrid3f(27, 19, 23, 0);
        for (int z = 0; z < grid.nk; z++)
        for (int y = 0; y < grid.nj; y++)
        for (int x = 0; x < grid.ni; x++)
        {
            double a = (x-13.2)/9, b = (y-8.7)/5, c = (z-11.1)/7;
            grid[x,y,z] = (float)(a*a + b*b + c*c - 1);
        }
        var dense = new DenseGridTrilinearImplicit(grid, new Vector3d(-93.25, 12.125, -0.75), 0.5);
        foreach (double cube in new[] { 0.25, 0.37, 0.4, 0.5, 0.71 }) CheckSamples(dense, cube);
        var aligned = AlignedExtractionField.Create(dense, 0.5, 2, 2, 2, 24, 16, 20);
        foreach (double iso in new[] { -0.11, 0, 0.12 })
        {
            Compare("aligned ellipsoid " + iso, aligned, 0.5, iso);
            Compare("finer ellipsoid " + iso, dense, 0.37, iso);
            Compare("coarser ellipsoid " + iso, dense, 0.71, iso);
        }
        Console.WriteLine("Marching Cubes passed all 256 masks, row bounds, shared edges, threshold and ellipsoid tests.");
    }
}
