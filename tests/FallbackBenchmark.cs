using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using ABE;

// Run the actual extraction, including any retry, conversion, repair and
// validation. The synthetic field is created outside the timed region.
internal static class FallbackBenchmark
{
    private delegate IMesh Extract(g3.BoundedImplicitFunction3d field, double cube, double iso,
        IParam_config config, out double volume, List<string> trace);

    internal static void Run(IParam_config config, int rounds, string destination)
    {
        if (!config.Mesh_Auto_Repair || !config.Mesh_Fill_Holes || config.Mesh_Weld_Tolerance != 0.001)
            throw new Exception("This benchmark requires the supplied mesh repair settings.");
        // Keep the production API private. Resolve once, outside the timing loop.
        var method = typeof(SDF_Reconstruction).GetMethod("Extract", BindingFlags.NonPublic | BindingFlags.Static);
        var extract = (Extract)Delegate.CreateDelegate(typeof(Extract), method);
        var field = FallbackField.Create();
        Console.WriteLine("fixture,run,seconds,mc_s,conversion_s,preparation_s,extractor,fallbacks,raw_faces,removed,welded,holes,output_vertices,output_faces,signed_volume_mm3");
        for (int r = 0; r <= rounds; ++r)
        {
            if (Console.ReadLine() != "go") throw new Exception("Missing round request.");
            var trace = new List<string>();
            double signedVolume;
            var timer = Stopwatch.StartNew();
            IMesh mesh = extract(field, 0.5, 0.0, config, out signedVolume, trace);
            timer.Stop();

            if (trace.Count != 1) throw new Exception("Expected one extraction report.");
            if (SDF_Reconstruction.CheckedVolume(mesh) != signedVolume)
                throw new Exception("Returned mesh and signed volume disagree.");
            var stages = SdfBenchmark.ExtractionStages(trace[0], 1);
            var details = SdfBenchmark.LastExtraction(trace[0]);
            string extractor = details.Groups[5].Value;
            if (r == 0)
            {
                Console.Error.WriteLine(trace[0]);
                Console.WriteLine("warmup");
                continue;
            }
            if (destination != null)
                SdfBenchmark.WriteSurface(Path.Combine(destination, $"fallback-{r:D4}.xyz64"), mesh);
            Console.WriteLine(string.Join(",", "fallback", r, timer.Elapsed.TotalSeconds,
                stages[0], stages[1], stages[2], extractor,
                extractor.StartsWith("g3 fallback", StringComparison.Ordinal) ? 1 : 0,
                details.Groups[1].Value, details.Groups[2].Value, details.Groups[3].Value,
                details.Groups[4].Value, mesh.Positions.Count, mesh.TriangleIndices.Count / 3,
                signedVolume.ToString("R")));
        }
    }
}
