using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using ABE;
#if ASCII_BASELINE
using AsciiExporter = ABE.Legacy.STL_Exporter;
#else
using AsciiExporter = ABE.STL_Exporter;
#endif

// Run the production exporters repeatedly on one reconstructed surface.
// The first round warms all paths. Validation and reading files are untimed.
internal static class ExportBenchmark
{
    [STAThread]
    private static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var config = new Param_config();
        var source = SdfBenchmark.Fixture(args[0], 1, false);
        string report;
        double target, volume;
        var mesh = SDF_Reconstruction.ReconstructForExport(source, config, out report, out target, out volume);
        var exporter = new SdfStlExport(mesh, config, target, volume);
        var folder = args[1];
        SdfBenchmark.WriteSurface(Path.Combine(folder, "reference.xyz64"), mesh);
        int rounds = int.Parse(args[2]);
        string[] names = { "ascii", "full", "compact010", "compact025", "compact050", "compact100" };
        double[] errors = { 0, 0, 0.010, 0.025, 0.050, 0.100 };
        Console.Error.WriteLine("Input {0:R} mm3, reconstructed {1:R} mm3, {2} faces, {3} CPUs",
            target, volume, mesh.TriangleIndices.Count / 3, Environment.ProcessorCount);
        Console.WriteLine("round,mode,format,faces,bytes,prep_ms,write_ms,export_ms,volume_mm3,bound_mm,adjusted,fallback");
        for (int r = 0; r <= rounds; ++r)
        for (int k = 0; k < names.Length; ++k)
        {
            int i = (r % 2 == 0 ? k : names.Length - 1 - k);
            string path = Path.Combine(folder, names[i] + ".stl");
            SdfStlExport.Result result;
            var sw = Stopwatch.StartNew();
            if (i == 0)
            {
                new AsciiExporter(path, mesh).ExportMeshToSTL();
                sw.Stop();
                result = new SdfStlExport.Result { Format = "ASCII", Volume = volume,
                    Bytes = new FileInfo(path).Length, Triangles = mesh.TriangleIndices.Count / 3,
                    WriteSeconds = sw.Elapsed.TotalSeconds };
            }
            else
            {
                result = exporter.Write(path, "BINARY", errors[i]);
                sw.Stop();
            }
            if (result.Bytes != new FileInfo(path).Length ||
                (result.Format == "BINARY" && result.Bytes != 84L + 50L * result.Triangles))
                throw new Exception("STL length mismatch.");
            if (r == 0) { Console.Error.WriteLine(names[i] + " " + result); continue; }
            Console.WriteLine("{0},{1},{2},{3},{4},{5:F4},{6:F4},{7:F4},{8:R},{9:R},{10},\"{11}\"",
                r, names[i], result.Format, result.Triangles, result.Bytes, result.PrepareSeconds * 1000,
                result.WriteSeconds * 1000, sw.Elapsed.TotalMilliseconds, result.Volume, result.Bound,
                result.Adjusted, result.Fallback);
        }
    }
}
