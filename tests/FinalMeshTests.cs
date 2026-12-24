using System;
using System.Linq;
using System.Windows.Media.Media3D;
using ABE;

internal static class FinalMeshTests
{
    private static void Set(Param_config config, string name, object value)
    {
        typeof(Param_config).GetProperty(name).SetValue(config, value);
    }

    // Two boxes meet along the Z edge through the origin. Share its endpoint
    // IDs and reverse both shells for the input requiring topology repair.
    private static IMesh Boxes(bool joined)
    {
        var box = MediumBolus.Box(5, 4, 3);
        var points = box.Positions.ToList();
        var faces = box.TriangleIndices.ToList();
        var second = new int[points.Count];
        for (int i = 0; i < second.Length; ++i)
        {
            var p = points[i];
            if (joined && p.X == 0 && p.Y == 0) second[i] = i;
            else
            {
                second[i] = points.Count;
                points.Add(new Point3D(-p.X, -p.Y, p.Z));
            }
        }
        foreach (int i in box.TriangleIndices) faces.Add(second[i]);
        if (joined)
            for (int i = 0; i < faces.Count; i += 3)
            {
                int tmp = faces[i + 1]; faces[i + 1] = faces[i + 2]; faces[i + 2] = tmp;
            }
        return new Mesh(points.ToArray(), faces.ToArray());
    }

    private static void Compare(IMesh expected, IMesh actual, double target, double tolerance)
    {
        // Revalidate the returned mesh independently of any saved solver state.
        double volume = SDF_Reconstruction.CheckedVolume(actual);
        if (!(volume > 0 && Math.Abs(volume - target) <= tolerance * target))
            throw new Exception("Returned mesh has incorrect orientation or volume.");
        if (!actual.Positions.SequenceEqual(expected.Positions) ||
            !actual.TriangleIndices.SequenceEqual(expected.TriangleIndices))
            throw new Exception("Final geometry differs from the reference solve.");
    }

    internal static void Run()
    {
        var p = new Param_config();
        Set(p, "Sdf_Cube_Size", 0.5);
        Set(p, "Sdf_Mc_Serial_Repair", true);
        Set(p, "Sdf_Volume_Solver", "MESH");
        Set(p, "Sdf_Volume_Tolerance", 0.001);
        Set(p, "Sdf_Max_Iterations", 20);
        string report;
        var separate = SDF_Reconstruction.Reconstruct(Boxes(false), p, out report);
        var repaired = SDF_Reconstruction.Reconstruct(Boxes(true), p, out report);
        if (!report.Contains("duplicated for touching-shell repair: 2"))
            throw new Exception("Expected a two-vertex touching-shell split.");
        Compare(separate, repaired, 2 * 5 * 4 * 3, p.Sdf_Volume_Tolerance);

        // A single correction is insufficient for the boxes. Never accept a
        // valid intermediate mesh whose volume is still outside tolerance.
        Set(p, "Sdf_Max_Iterations", 1);
        bool rejected = false;
        try { SDF_Reconstruction.Reconstruct(Boxes(true), p, out report); }
        catch (InvalidOperationException e) when (e.Message.Contains("did not converge")) { rejected = true; }
        if (!rejected) throw new Exception("An unconverged solve returned a mesh.");

        // Here a single Newton step succeeds from zero but misses tolerance
        // from the predicted level. The restart must use its own winner.
        var cube = MediumBolus.Box(8, 8, 8);
        Set(p, "Sdf_Volume_Tolerance", 0.00017);
        Set(p, "Sdf_Field_Epsilon_Voxels", 1.5);
        var direct = SDF_Reconstruction.Reconstruct(cube, p, out report);
        Set(p, "Sdf_Volume_Solver", "HYBRID");
        var restarted = SDF_Reconstruction.Reconstruct(cube, p, out report);
        if (!report.Contains("restarting at c=0")) throw new Exception("Expected HYBRID restart.");
        Compare(direct, restarted, 8 * 8 * 8, p.Sdf_Volume_Tolerance);
        Console.WriteLine("Final mesh winding, touching shells, correction rejection and HYBRID restart passed.");
    }
}
