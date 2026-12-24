using System;
using System.Linq;
using System.IO;
using System.Windows.Media.Media3D;
using ABE;

internal static class StlExportTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("STL export: " + message);
    }

    private static void ExpectFallback(Point3D[] points, int[] faces, string test)
    {
        Point3D[] result;
        double error;
        int adjusted;
        string reason;
        bool ok = StlQuantization.TryRound(points, faces, out result, out error, out adjusted, out reason);
        Check(!ok && result == null && !string.IsNullOrEmpty(reason), test + " should request fallback.");
    }

    private static void Rounding(double sign)
    {
        // At x = 0 the line through 0 and 1 moves from +0.01 to +0.50
        // float spacings above 1.5. Nearest rounding moves vertex 2 from
        // +0.40 to 0, inverting the first face. Mirror to test negative floats.
        const double step = 1.0 / (1 << 23);
        var p = new[] {
            new Point3D(-1, sign * (1.5 + 0.51 * step), 0),
            new Point3D( 1, sign * (1.5 - 0.49 * step), 0),
            new Point3D( 0, sign * (1.5 + 0.40 * step), 0),
            new Point3D( 0, sign * 2, 0),
            new Point3D( 0, sign * (1.5 + step), 0) // unused, must not block repair
        };
        int[] faces = { 0,1,2, 1,3,2, 3,0,2 };
        var saved = (Point3D[])p.Clone();
        Point3D[] result;
        double error;
        int adjusted;
        string reason;
        Check(StlQuantization.TryRound(p, faces, out result, out error, out adjusted, out reason),
            "Repair failed. " + reason);
        Check(p.SequenceEqual(saved), "Rounding modified source coordinates.");
        Check(adjusted == 1 && result[2] == p[4], "Expected a single one-step repair.");
        Check(error == (result[2] - p[2]).Length && error <= 0.0001, "Incorrect rounding error.");
        for (int i = 0; i < faces.Length; i += 3)
        {
            Point3D a = result[faces[i]], b = result[faces[i+1]], c = result[faces[i+2]];
            Check(sign * Vector3D.CrossProduct(b - a, c - a).Z > 0, "Rounding inverted a face.");
        }

        // This different neighbour would become collinear if the same repair
        // were accepted. Its face precedes the face requiring repair.
        p[3] = new Point3D(2, sign * (1.5 - 1.4 * step), 0);
        ExpectFallback(p, new[] { 2,3,1, 0,1,2 }, "Damage to an incident face");
    }

    private static void RoundingLimits()
    {
        var a = new Point3D(0,0,0);
        var b = new Point3D(1,0,0);
        int[] face = { 0,1,2 };
        ExpectFallback(new[] { new Point3D(0,1,0), b, new Point3D(1 + 1e-9,0,0) }, face, "Vertex collision");
        ExpectFallback(new[] { a, b, new Point3D(0, 100000.001, 0) }, face, "Excess displacement");
        ExpectFallback(new[] { a, b, new Point3D(0, double.NaN, 0) }, face, "Non-finite input");

        // 129 separate triangles that all flatten at single precision.
        var points = new Point3D[129 * 3];
        for (int i = 0; i < points.Length; i += 3)
        {
            points[i]   = new Point3D( 3, 1, i);
            points[i+1] = new Point3D( 0, 1 + 1e-8, i);
            points[i+2] = new Point3D(-3, 1, i);
        }
        Point3D[] result;
        double error;
        int adjusted;
        string reason;
        int[] atLimit = Enumerable.Range(0, 128 * 3).ToArray();
        Check(StlQuantization.TryRound(points, atLimit, out result, out error, out adjusted, out reason)
            && adjusted == 128, "Failed to repair at the limit.");
        ExpectFallback(points, Enumerable.Range(0, points.Length).ToArray(), "Repair limit");
    }

    // A closed pyramid with two adjacent interior vertices on its square cap.
    // Removing vertex 0 creates the four-face ring needed to remove 1 next.
    private static double Reduce(double height, double budget, double edgeLimit, int expectedFaces)
    {
        var p = new[] {
            new Point3D(-0.5,0,-height), new Point3D(0.5,0,height),
            new Point3D(-1,-1,0), new Point3D(1,-1,0),
            new Point3D(1,1,0), new Point3D(-1,1,0), new Point3D(0,0,-2)
        };
        int[] faces = {
            0,2,3, 0,3,1, 0,4,5, 0,5,2, 0,1,4, 1,3,4,
            6,3,2, 6,4,3, 6,5,4, 6,2,5
        };
        var savedPoints = (Point3D[])p.Clone();
        var savedFaces = (int[])faces.Clone();
        double bound;
        int[] result = StlReduction.Reduce(p, faces, budget, edgeLimit, out bound);
        Check(p.SequenceEqual(savedPoints) && faces.SequenceEqual(savedFaces), "Reduction modified its input.");
        Check(result.Length == 3 * expectedFaces, "Unexpected triangle count after reduction.");
        Check(bound >= 0 && bound <= budget, "Reduction exceeded its displacement budget.");

        var edges = new bool[p.Length,p.Length];
        var interior = new Point3D(0,0,-0.5);
        for (int i = 0; i < result.Length; i += 3)
        {
            Point3D a = p[result[i]], b = p[result[i+1]], c = p[result[i+2]];
            var normal = Vector3D.CrossProduct(b - a, c - a);
            Check(Vector3D.DotProduct(normal, a - interior) > 0, "Inverted or degenerate output face.");
            for (int j = 0; j < 3; ++j)
            {
                int u = result[i+j], v = result[i+(j+1)%3];
                Check(!edges[u,v], "Repeated directed edge.");
                edges[u,v] = true;
            }
        }
        for (int i = 0; i < p.Length; ++i)
            for (int j = i+1; j < p.Length; ++j)
                Check(edges[i,j] == edges[j,i], "Open edge after reduction.");
        return bound;
    }

    private static IMesh Pyramid(double height, double depth)
    {
        return new Mesh(new[] {
            new Point3D(0,0,height), new Point3D(-1,-1,0), new Point3D(1,-1,0),
            new Point3D(1,1,0), new Point3D(-1,1,0), new Point3D(0,0,-depth)
        }, new[] {
            0,1,2, 0,2,3, 0,3,4, 0,4,1,
            5,2,1, 5,3,2, 5,4,3, 5,1,4
        });
    }

    private static SdfStlExport Exporter(IMesh mesh)
    {
        var config = new Param_config();
        typeof(Param_config).GetProperty("Sdf_Cube_Size").SetValue(config, 1.0);
        typeof(Param_config).GetProperty("Sdf_Volume_Tolerance").SetValue(config, 0.001);
        double volume = SDF_Reconstruction.CheckedVolume(mesh);
        return new SdfStlExport(mesh, config, volume, volume);
    }

    private static void TestFiles()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "mesh.stl");
            var pyramid = Pyramid(0, 2);
            var exporter = Exporter(pyramid);
            var result = exporter.Write(path, "BINARY", 0.025);
            Check(result.Format == "BINARY" && result.Triangles == 6 && result.Bound == 0 &&
                  result.Bytes == 84 + 6 * 50, "Planar binary export failed.");
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                reader.BaseStream.Position = 80;
                Check(reader.ReadUInt32() == 6, "Triangle count in binary header.");
                for (int i = 0; i < 6; ++i)
                {
                    var n = new Vector3D(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var p = new Point3D[3];
                    for (int j = 0; j < 3; ++j)
                        p[j] = new Point3D(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var cross = Vector3D.CrossProduct(p[1]-p[0], p[2]-p[0]);
                    Check(Math.Abs(n.Length - 1) < 1e-6 &&
                        Vector3D.DotProduct(n, cross) > 0.999999 * cross.Length && reader.ReadUInt16() == 0,
                        "Invalid binary STL record.");
                }
            }
            Check(pyramid.TriangleIndices.Count == 24, "Reduction changed the solver mesh.");
            // Nearly opposite normals on the other side of all four edges.
            result = Exporter(Pyramid(0, 0.01)).Write(path, "BINARY", 0.05);
            Check(result.Triangles == 8 && result.Format == "BINARY" && result.Fallback != null,
                "Fold guard did not preserve the thin patch.");

            // Removing the raised point is allowed by height but violates the volume limit.
            result = Exporter(Pyramid(0.0078125, 2)).Write(path, "BINARY", 0.05);
            Check(result.Triangles == 8 && result.Format == "BINARY" && result.Fallback.Contains("volume"),
                "Excess volume change should restore full binary.");

            var large = MediumBolus.Box(100000.001, 1, 1);
            string legacy = Path.Combine(folder, "original.stl");
            new STL_Exporter(legacy, large).ExportMeshToSTL();
            result = Exporter(large).Write(path, "BINARY", 0);
            Check(result.Format == "ASCII" && result.Fallback != null &&
                  File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(legacy)), "ASCII fallback changed bytes.");
            result = Exporter(large).Write(path, "ASCII", 0);
            Check(result.Format == "ASCII" && result.Fallback == null &&
                  File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(legacy)), "Explicit ASCII changed bytes.");

            // A directory cannot be replaced by the file. Do not leave a temporary file.
            string blocked = Path.Combine(folder, "blocked.stl");
            Directory.CreateDirectory(blocked);
            bool failed = false;
            try { exporter.Write(blocked, "BINARY", 0); }
            catch (IOException) { failed = true; }
            catch (UnauthorizedAccessException) { failed = true; }
            Check(failed && Directory.GetFiles(folder).Length == 2, "Failure cleanup.");
        }
        finally { Directory.Delete(folder, true); }
    }

    internal static void Run()
    {
        Rounding(1);
        Rounding(-1);
        RoundingLimits();
        TestFiles();
        Check(Reduce(0, 0.05, 3, 6) == 0, "Planar reduction should be exact.");
        const double h = 1.0 / 128;
        Check(Reduce(h, 0.01, 3, 10) == 0, "Height guard failed.");
        Check(Reduce(h, 0.05, 1.75, 10) == 0, "New diagonal length guard failed.");
        // A 2.1 mm edge limit permits the first fan but blocks the square's
        // diagonal. Allow it in the next run to check accumulation across passes.
        double first = Reduce(h, 0.05, 2.1, 8);
        double both = Reduce(h, 0.05, 3, 6);
        Check(first > 0 && Math.Abs(both - first - h) < 1e-12, "Second pass lost a displacement bound.");
        Console.WriteLine("STL rounding, fallback and bounded reduction tests passed.");
    }
}
