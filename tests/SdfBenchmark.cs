using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ABE;

// Compile unchanged against either checkout. Exclude I/O, fixture creation,
// warm-up and independent checks on the returned surface from the timings.
internal static class SdfBenchmark
{
    private static string[] Words(StreamReader input)
    {
        string line;
        while ((line = input.ReadLine()) != null)
            if (!string.IsNullOrWhiteSpace(line))
                return line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        return new string[0];
    }

    private static void Expect(string[] words, params string[] prefix)
    {
        if (words.Length < prefix.Length || !prefix.SequenceEqual(words.Take(prefix.Length), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Malformed STL. Expected " + string.Join(" ", prefix));
    }

    private static IEnumerable<Point3D> ReadStl(string path)
    {
        // The script exports ASCII with round-trip doubles. Binary STL files
        // may also start with 'solid', so check their record length first.
        using (var input = new BinaryReader(File.OpenRead(path)))
        {
            if (input.BaseStream.Length >= 84)
            {
                input.ReadBytes(80);
                int n = input.ReadInt32();
                if (n > 0 && input.BaseStream.Length == 84L + 50L*n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        input.ReadBytes(12);
                        for (int j = 0; j < 3; ++j)
                            yield return new Point3D(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                        input.ReadUInt16();
                    }
                    yield break;
                }
            }
        }
        using (var input = File.OpenText(path))
        {
            Expect(Words(input), "solid");
            while (true)
            {
                var line = Words(input);
                if (line.Length > 0 && line[0].Equals("endsolid", StringComparison.OrdinalIgnoreCase)) break;
                Expect(line, "facet", "normal");
                Expect(Words(input), "outer", "loop");
                for (int j = 0; j < 3; j++)
                {
                    line = Words(input);
                    Expect(line, "vertex");
                    if (line.Length != 4) throw new InvalidDataException("Invalid STL vertex.");
                    yield return new Point3D(double.Parse(line[1], NumberStyles.Float, CultureInfo.InvariantCulture),
                        double.Parse(line[2], NumberStyles.Float, CultureInfo.InvariantCulture),
                        double.Parse(line[3], NumberStyles.Float, CultureInfo.InvariantCulture));
                }
                Expect(Words(input), "endloop");
                Expect(Words(input), "endfacet");
            }
            if (Words(input).Length != 0) throw new InvalidDataException("Expected one ASCII solid.");
        }
    }

    internal static IMesh Fixture(string path, int scale, bool subdivide)
    {
        var ids = new Dictionary<Point3D, int>();
        var vertices = new List<Point3D>();
        var faces = new List<int>();
        foreach (var q in ReadStl(path))
        {
            var p = new Point3D(q.X * scale, q.Y * scale, q.Z * scale);
            int index;
            if (!ids.TryGetValue(p, out index))
            {
                index = vertices.Count;
                ids.Add(p, index);
                vertices.Add(p);
            }
            faces.Add(index);
        }
        Point3D[] v = vertices.ToArray();
        int[] f = faces.ToArray();
        if (subdivide)
        {
            string reason;
            if (!MeshRefiner.TryPass(v, f, 0.01, 100000, out v, out f, out reason))
                throw new Exception(reason);
        }
        return new Mesh(new Point3DCollection(v), new Int32Collection(f));
    }

    // Local STL import restores identical-coordinate IDs, so an otherwise
    // valid pair of touching shells may need splitting. Use the same input
    // preparation as Reconstruct for the independent target check. Do not
    // feed the prepared copy to the timed call.
    private static double LocalTarget(IMesh mesh, IParam_config config)
    {
        var prepare = typeof(SDF_Reconstruction).GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static);
        object[] args = { mesh, config, "local input", 0, 0, 0, 0, true, 0d };
        var prepared = (IMesh)prepare.Invoke(null, args);
        return Math.Abs(SDF_Reconstruction.CheckedVolume(prepared));
    }

    private static string Extract(string text, string pattern)
    {
        var match = Regex.Match(text, pattern);
        if (!match.Success) throw new Exception("Missing report field " + pattern);
        return match.Groups[1].Value;
    }

    // Include every attempt, including rejected trials and solver restarts.
    internal static double[] ExtractionStages(string report, int attempts)
    {
        var rows = Regex.Matches(report,
            @"MC ([\d.eE+-]+)s; conversion ([\d.eE+-]+)s; preparation ([\d.eE+-]+)s");
        if (rows.Count != attempts) throw new Exception("Missing per-extraction timings.");
        var stages = new double[3];
        foreach (Match row in rows)
            for (int j = 0; j < stages.Length; ++j)
                stages[j] += double.Parse(row.Groups[j+1].Value, CultureInfo.InvariantCulture);
        return stages;
    }

    // The targeted fixtures use one attempt. If the solver retries, report
    // details of the last successful extraction alongside overall timings.
    internal static Match LastExtraction(string report)
    {
        var matches = Regex.Matches(report,
            @"triangles (\d+); removed (\d+), welded (\d+), holes (\d+); extractor ([^;,\r\n]+)");
        if (matches.Count == 0) throw new Exception("Missing extraction details in " + report);
        return matches[matches.Count - 1];
    }

    // Save oriented triangles as triples of XYZ doubles for order-independent comparison.
    internal static void WriteSurface(string path, IMesh mesh)
    {
        using (var output = new BinaryWriter(File.Open(path, FileMode.CreateNew)))
        foreach (int id in mesh.TriangleIndices)
        {
            Point3D p = mesh.Positions[id];
            output.Write(p.X); output.Write(p.Y); output.Write(p.Z);
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var config = new Param_config();
        string suite = args.Length > 3 ? args[3] : "standard";
#if SDF_STAGES
        if (suite == "mixed" || suite == "coincident")
        {
            SdfStageBenchmark.Run(config, int.Parse(args[1]), args[2], suite == "mixed");
            return;
        }
#endif
#if SDF_TESTS
        if (args.Length > 1 && args[1] == "test")
        {
            var reference = Fixture(args[0], 1, false);
            SdfGridTests.Run(reference);
            GridValidationTests.Run();
            MeshPreparationTests.Run();
            MarchingCubesTests.Run();
            FallbackTests.Run();
            FinalMeshTests.Run();
#if STL_EXPORT_TESTS
            StlExportTests.Run();
#endif
            MarchingCubesTests.CompareFixture(reference, config, "reference");
            MarchingCubesTests.CompareFixture(Fixture(args[0], 4, true), config, "dense4");
            MarchingCubesTests.CompareFixture(Fixture(args[0], 8, false), config, "large8");
            FieldVolumeEstimatorTests.Main();
            CorrespondenceTests.Main();
            MeshRefinerTests.Run();
            HybridSmoothingTests.Run();
            return;
        }
#endif
        int repeats = args.Length > 1 ? int.Parse(args[1]) : 5;
        if (repeats < 1) throw new ArgumentException("Expected a positive repeat count.");
        string destination = args.Length > 2 && args[2].Length > 0 ? args[2] : null;
        if (destination != null) Directory.CreateDirectory(destination);
#if SDF_FALLBACK
        if (suite == "fallback")
        {
            FallbackBenchmark.Run(config, repeats, destination);
            return;
        }
#endif
        IMesh[] cases;
        string[] names;
        bool targeted = suite == "near_node" || suite == "tilted" || suite == "box" || suite == "local_stl";
        double localTarget = 0;
        if (suite == "local_stl")
        {
            cases = new[] { Fixture(args[0], 1, false) };
            names = new[] { suite };
            localTarget = LocalTarget(cases[0], config);
        }
        else if (suite == "box")
        {
            cases = new[] { MediumBolus.Box(140.4, 4.25, 119.358168) };
            names = new[] { suite };
        }
        else if (suite == "medium" || targeted)
        {
            var slab = MediumBolus.Create();
            if (targeted)
            {
                // Apply each change to the original slab independently.
                for (int i = 0; i < slab.Positions.Count; ++i)
                {
                    Point3D p = slab.Positions[i];
                    if (suite == "near_node") p.Y *= 1.000001;
                    else p.Y += 0.12 * p.Z * (1 - p.X * p.X / (83.3 * 83.3));
                    slab.Positions[i] = p;
                }
            }
            cases = new[] { slab };
            names = new[] { suite };
        }
        else
        {
            cases = new[] { Fixture(args[0], 1, false), Fixture(args[0], 4, true), Fixture(args[0], 8, false) };
            names = new[] { "reference", "dense4", "large8" };
        }
        Console.Error.WriteLine("Processors {0}, h {1}, cube {2}, sigma {3}, tolerance {4}, solver {5}",
            Environment.ProcessorCount, config.Sdf_Voxel_Spacing, config.Sdf_Cube_Size,
            config.Sdf_Gaussian_Sigma, config.Sdf_Volume_Tolerance, config.Sdf_Volume_Solver);
        Console.WriteLine("fixture,run,seconds,grid_s,filter_s,predictor_s,mesh_s,final_s,mc_s,conversion_s,mc_conversion_s,preparation_s,attempts,fallbacks,input_faces,output_vertices,output_faces,target_mm3,volume_mm3,error_pct"
            + (targeted ? ",extractor,raw_faces,removed,welded,holes" : "")
            + ",grid_setup_s,slices_wall_s,slices_sum_s,mean_active,peak_active,weld_candidates");
        for (int round = 0; round <= repeats; round++)
        for (int k = 0; k < cases.Length; k++)
        {
            if (k == 0 && Console.ReadLine() != "go") throw new Exception("Missing round request.");
            IMesh source = cases[k];
            double target = suite == "local_stl" ? localTarget : Math.Abs(SDF_Reconstruction.CheckedVolume(source));
            string report;
            var timer = Stopwatch.StartNew();
            IMesh mesh = SDF_Reconstruction.Reconstruct(source, config, out report);
            timer.Stop();
            double volume = SDF_Reconstruction.CheckedVolume(mesh);
            double error = (volume - target) / target;
            if (volume <= 0 || (config.Sdf_Preserve_Volume && Math.Abs(error) > config.Sdf_Volume_Tolerance))
                throw new Exception("Output orientation or volume failed.");
            if (round == 0)
            {
                if (suite == "medium" || targeted) Console.Error.WriteLine(report);
                Console.WriteLine("warmup");
                continue;
            }
            if (destination != null)
                WriteSurface(Path.Combine(destination, $"{names[k]}-{round:D4}.xyz64"), mesh);
            int attempts = int.Parse(Extract(report, @"(\d+) extraction attempts"));
            var stages = ExtractionStages(report, attempts);
            string row = string.Join(",", names[k], round, timer.Elapsed.TotalSeconds,
                Extract(report, @"SDF grid ([\d.]+) s"), Extract(report, @"Gaussian ([\d.]+) s"),
                Extract(report, @"field predictor ([\d.]+) s"), Extract(report, @"Mesh solve: ([\d.]+) s"),
                Extract(report, @"final checks ([\d.]+) s"), stages[0], stages[1], stages[0] + stages[1], stages[2], attempts,
                Regex.Matches(report, @"; extractor g3 fallback").Count, source.TriangleIndices.Count / 3,
                mesh.Positions.Count, mesh.TriangleIndices.Count / 3,
                target.ToString("R"), volume.ToString("R"), error * 100);
            if (targeted)
            {
                var details = LastExtraction(report).Groups;
                row += "," + string.Join(",", details[5].Value, details[1].Value, details[2].Value,
                    details[3].Value, details[4].Value);
            }
            // Older baselines omit these fields. Parse the report after the timed call.
            var profile = Regex.Match(report, @"Grid setup ([\d.]+) s, slices ([\d.]+) s wall, ([\d.]+) s summed, ([\d.]+) mean active, (\d+) peak");
            for (int j = 1; j <= 5; ++j) row += "," + profile.Groups[j].Value;
            row += "," + Regex.Match(report, @"sparse weld candidates (\d+)/").Groups[1].Value;
            Console.WriteLine(row);
        }
    }
}
