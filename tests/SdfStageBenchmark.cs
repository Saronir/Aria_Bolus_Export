using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using ABE;
using g3;
using IMesh = ABE.IMesh;

// Compile this same test against both builds. Every timed operation runs on
// the production implementation. All setup, serialization and checks are untimed.
internal static class SdfStageBenchmark
{
    private static readonly MethodInfo Prepare = typeof(SDF_Reconstruction).GetMethod(
        "Prepare", BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo Weld = typeof(SDF_Reconstruction).GetMethod(
        "Weld", BindingFlags.NonPublic | BindingFlags.Static);

    private static float[] RawGrid(IMesh input)
    {
        var dm = new DMesh3();
        foreach (var p in input.Positions) dm.AppendVertex(new Vector3d(p.X, p.Y, p.Z));
        var f = input.TriangleIndices;
        for (int i = 0; i < f.Count; i += 3)
            if (dm.AppendTriangle(f[i], f[i+1], f[i+2]) < 0) throw new Exception("Invalid slab.");
        var g = SdfDistanceGrid.Compute(dm, 0.5f, 9, 30000000).Grid;
        if (g.ni != 370 || g.nj != 140 || g.nk != 259) throw new Exception("Grid dimensions changed.");
        return g.Buffer;
    }

    internal static void Run(IParam_config config, int rounds, string folder, bool mixed)
    {
        if (config.Mesh_Weld_Tolerance != 0.001 || !config.Mesh_Fill_Holes || !config.Mesh_Auto_Repair)
            throw new Exception("The repair benchmark requires the supplied mesh settings.");
        Directory.CreateDirectory(folder);
        var input = MediumBolus.Create();
        double target = SDF_Reconstruction.CheckedVolume(input);
        if (Math.Abs(target - MediumBolus.Volume) > 1e-6) throw new Exception("Incorrect fixture volume.");
        IMesh expected;
        var damaged = MediumBolus.RepairCase(mixed, out expected);
        double expectedVolume = SDF_Reconstruction.CheckedVolume(expected);
        Console.WriteLine("fixture,run,gaussian_s,band_s,prediction_s,predictor_s,repair_s,validation_s,stl_recheck_s,band_count,evaluations,isovalue,volume_mm3,removed,welded,holes,repaired_faces,repaired_mm3");
        float[] raw = null;
        byte[] bytes = null;
        for (int r = 0; r <= rounds; r++)
        {
            if (Console.ReadLine() != "go") throw new Exception("Missing round request.");
            if (r == 0)
            {
                raw = RawGrid(input);
                bytes = new byte[raw.Length * sizeof(float)];
                Buffer.BlockCopy(raw, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes(Path.Combine(folder, "raw.f32"), bytes);
            }
            var data = (float[])raw.Clone();
            var timer = Stopwatch.StartNew();
            var filtered = GaussianFilter.Smooth(data, 370, 140, 259, 1);
            double gaussian = timer.Elapsed.TotalSeconds;

            FieldVolumeEstimator estimator;
            string reason;
            double iso, prediction;
            int evaluations;
            timer.Restart();
            if (!FieldVolumeEstimator.TryCreate(filtered, 370, 140, 259, 0.5, 0.5, 1, 1, 30000000,
                out estimator, out reason)) throw new Exception(reason);
            double band = timer.Elapsed.TotalSeconds;
            if (!estimator.TryPredict(target, 0.0001, 12, out iso, out prediction, out evaluations, out reason))
                throw new Exception(reason);
            double predictor = timer.Elapsed.TotalSeconds;

            // Use the same private entry points as the output preparation and
            // exact STL topology check, without exposing them in production.
            object[] args = { damaged, config, "synthetic repair", 0, 0, 0, 0, false, 0.0 };
            timer.Restart();
            var mesh = (IMesh)Prepare.Invoke(null, args);
            double repair = timer.Elapsed.TotalSeconds;
            timer.Restart();
            double volume = SDF_Reconstruction.CheckedVolume(mesh);
            double validation = timer.Elapsed.TotalSeconds;
            timer.Restart();
            var stl = (IMesh)Weld.Invoke(null, new object[] { mesh, 0.0 });
            double weldedVolume = SDF_Reconstruction.CheckedVolume(stl);
            double recheck = timer.Elapsed.TotalSeconds;

            if ((int)args[3] != 298 || (int)args[4] != 0 || (int)args[5] != 149 || (int)args[6] != 0 ||
                (double)args[8] != expectedVolume || volume != expectedVolume || weldedVolume != expectedVolume ||
                !mesh.Positions.SequenceEqual(expected.Positions) ||
                !mesh.TriangleIndices.SequenceEqual(expected.TriangleIndices))
                throw new Exception("Repair or signed volume changed.");
            Buffer.BlockCopy(filtered, 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(Path.Combine(folder, "filtered.f32"), bytes);
            // Both the old list and the new array implement ICollection<float>.
            // Compare every stored quadrature sample, including signed zero.
            var samples = (ICollection<float>)typeof(FieldVolumeEstimator)
                .GetField("band", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(estimator);
            var ordered = new float[samples.Count];
            samples.CopyTo(ordered, 0);
            var bandBytes = new byte[ordered.Length * sizeof(float)];
            Buffer.BlockCopy(ordered, 0, bandBytes, 0, bandBytes.Length);
            File.WriteAllBytes(Path.Combine(folder, "band.f32"), bandBytes);
            Console.WriteLine(string.Join(",", "medium", r, gaussian, band, predictor-band, predictor,
                repair, validation, recheck, estimator.BandCount, evaluations, iso.ToString("R"),
                prediction.ToString("R"), args[3], args[5], args[4], mesh.TriangleIndices.Count/3,
                volume.ToString("R")));
        }
    }
}
