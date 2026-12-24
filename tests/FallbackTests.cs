using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Media.Media3D;
using ABE;
using g3;
using IMesh = ABE.IMesh;

internal static class FallbackTests
{
    private static MethodInfo Method(string name)
    {
        return typeof(SDF_Reconstruction).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Set(Param_config config, string name, object value)
    {
        typeof(Param_config).GetProperty(name).SetValue(config, value);
    }

    private static void ExpectFailure(Action action, string reason)
    {
        try { action(); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException
            && ex.InnerException.Message.Contains(reason)) { return; }
        throw new Exception("Expected rejection for " + reason);
    }

    private static void CheckOrderGuards()
    {
        // The discarded point must follow its representative in each slice,
        // even if an earlier slice in serial order already emitted the pair.
        var points = new[] { new Point3D(), new Point3D(.00025,0,0), new Point3D(1,0,0) };
        var weld = Method("WeldCore");
        var input = new Mesh(points, new[] { 0,1,2, 1,0,2 });
        ExpectFailure(() => weld.Invoke(null, new object[] { input, .001, new[] { 3,6 } }),
            "weld order varies");
        // A point near two different surviving representatives is unsafe
        // even if both appear in the same slice in ascending ID order.
        points[1] = new Point3D(.0015,0,0);
        points[2] = new Point3D(.00075,0,0);
        input = new Mesh(points, new[] { 0,1,2 });
        ExpectFailure(() => weld.Invoke(null, new object[] { input, .001, new[] { 3 } }),
            "ambiguous weld");
        // A tiny face must never hide a third or fourth edge incidence.
        var v = new[] { new Point3D(), new Point3D(5e-7,0,0), new Point3D(0,5e-7,0), new Point3D(0,0,1) };
        int[] f = { 0,2,1, 0,1,3, 0,3,2, 1,2,3 };
        ExpectFailure(() => Method("CheckArrays").Invoke(null,
            new object[] { v, f.Concat(f).ToArray(), true, null, false }), "nonmanifold");
    }

    private static void CheckSparseRepair()
    {
        var config = new Param_config();
        Set(config, "Sdf_Mc_Serial_Repair", true);
        var tiny = Method("IsolatedTinyFaces");
        var v = new[] { new Point3D(), new Point3D(1e-7,0,0), new Point3D(0,1e-7,0),
            new Point3D(0,0,1e-7) };
        Require(!(bool)tiny.Invoke(null, new object[] { v, new[] { 0,1,2, 0,1,3 } }),
            "Shared tiny boundaries must use general repair.");
        var box = new AxisAlignedBox3d(Vector3d.Zero, Vector3d.One);
        Require(Method("NearGridNodes").Invoke(null, new object[] { v, box, 0.004, 0.001 }) == null,
            "Large relative weld radius must use general repair.");
        Require(Method("NearGridNodes").Invoke(null, new object[] { v, box, 1e-10, 1e-12 }) == null,
            "Ill-scaled lattice must use general repair.");

        // One corner triggers the isolated-face path. A second corner has
        // unequal crossings. Vary which two can merge, down to exact ties.
        int cases = 0;
        foreach (double h in new[] { 0.125, 0.25, 0.35, 0.5, 0.70 })
        foreach (double shift in new[] { -91.5, 12345.25 })
        foreach (float outside in new[] { 0.14f, 0.175f, 0.30f })
        {
            var grid = new DenseGrid3f(18, 17, 16, 0.25f);
            for (int z = 3; z <= 12; ++z)
            for (int y = 3; y <= 13; ++y)
            for (int x = 3; x <= 14; ++x) grid[x,y,z] = -0.25f;
            grid[3,3,3] = -1e-6f;
            grid[14,13,12] = (float)(-0.000125 / h);
            grid[15,13,12] = 0.175f;
            grid[14,14,12] = 0.30f;
            grid[14,13,13] = outside;
            var field = new DenseGridTrilinearImplicit(grid, new Vector3d(shift, -shift, 0), h);
            Point3D[] points;
            int[] indices;
            Require(FastMarchingCubes.TryGenerate(field, h, 0, out points, out indices),
                "Expected an indexed fixture.");
            var args = new object[] { new Mesh(points, indices), config, "full weld", 0,0,0,0,false,0d };
            var reference = (IMesh)Method("Prepare").Invoke(null, args);
            var trace = new List<string>();
            var call = new object[] { field, h, 0d, config, 0d, trace };
            var actual = (IMesh)Method("Extract").Invoke(null, call);
            Require(trace.Single().Contains("sparse weld candidates"), "Expected sparse repair. " + trace.Single());
            Require(reference.Positions.SequenceEqual(actual.Positions) &&
                reference.TriangleIndices.SequenceEqual(actual.TriangleIndices) &&
                (double)args[8] == (double)call[4], "Sparse repair differs from the full weld.");
            cases++;
        }
        Console.WriteLine($"Sparse repair matched full weld in {cases} translated and scaled fields.");
    }

    private static void CheckBox(Param_config config, bool swap, bool serial)
    {
        Set(config, "Sdf_Mc_Serial_Repair", serial);
        var source = swap ? MediumBolus.Box(24.3,19.4,36.3270015) : MediumBolus.Box(19.4,24.3,36.3270015);
        string report;
        var output = SDF_Reconstruction.Reconstruct(source, config, out report);
        string expected = serial ? "indexed serial repair" : swap ? "g3 fallback" : "indexed stable repair";
        Require(report.Contains("extractor " + expected), "Wrong extraction path " + report);
        Require(!swap || serial || report.Contains("order varies between slices"), "Missing order diagnostic");
        Require(report.Contains("removed 4, welded 2, holes 0") && output.TriangleIndices.Count == 3*33248
            && SDF_Reconstruction.CheckedVolume(output) > 0, "Incorrect box repair.");
    }

    internal static void Run()
    {
        CheckOrderGuards();
        CheckSparseRepair();
        var config = new Param_config();
        Set(config, "Sdf_Mc_Serial_Repair", false);
        Set(config, "Sdf_Cube_Size", 0.50);
        var field = FallbackField.Create();
        var reference = new MarchingCubes { Implicit=field, Bounds=field.Bounds(), CubeSize=0.5,
            IsoValue=0, ParallelCompute=false };
        reference.Generate();
        var raw = SDF_Reconstruction.ConvertSurface(reference.Mesh);
        Point3D[] positions;
        int[] indices;
        Require(FastMarchingCubes.TryGenerate(field, .5, 0, out positions, out indices)
            && raw.Positions.SequenceEqual(positions) && raw.TriangleIndices.SequenceEqual(indices)
            && indices.Length == 3*286300, "Indexed raw arrays differ from serial g3.");

        var args = new object[] { raw, config, "oracle", 0, 0, 0, 0, false, 0.0 };
        var oracle = (IMesh)Method("Prepare").Invoke(null, args);
        var trace = new List<string>();
        var extraction = new object[] { field, .5, 0d, config, 0d, trace };
        var result = (IMesh)Method("Extract").Invoke(null, extraction);
        Require(trace.Single().Contains("removed 298, welded 149, holes 0; extractor indexed stable repair")
            && result.TriangleIndices.Count == 3*286002, "Expected stable repair of the controlled field.");
        Require(result.Positions.SequenceEqual(oracle.Positions)
            && result.TriangleIndices.SequenceEqual(oracle.TriangleIndices)
            && (double)args[8] == (double)extraction[4], "Repaired mesh differs from serial g3.");

        Set(config, "Mesh_Auto_Repair", false);
        trace.Clear();
        ExpectFailure(() => Method("Extract").Invoke(null, extraction), "repair disabled");
        Require(trace.Single().Contains("extractor g3 fallback"), "Unsafe acceptance with repair disabled.");
        Set(config, "Mesh_Auto_Repair", true);
        CheckBox(config, false, false);
        CheckBox(config, true, false);
        CheckBox(config, true, true);
        Console.WriteLine("Fallback guards, repair settings, raw and repaired g3 arrays and HYBRID boxes passed.");
    }
}
