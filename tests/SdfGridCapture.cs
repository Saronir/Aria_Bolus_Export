using System;
using System.IO;
using ABE;

// Compiled into --verify-grid only. One capture per reconstruction, including
// the warm-up. The runner deletes both snapshots after each comparison.
internal static class SdfGridCapture
{
    private static int capture;

    private static Stream Open(string stage)
    {
        string name = typeof(SdfGridCapture).Assembly.Location + "." + capture + "." + stage;
        return File.Open(name, FileMode.CreateNew, FileAccess.Write);
    }

    private static void Samples(string stage, float[] data)
    {
        // Limit extra memory even on the largest supported grids.
        var block = new byte[65536];
        using (var output = Open(stage))
        {
            int bytes = Buffer.ByteLength(data);
            for (int offset = 0; offset < bytes;)
            {
                int n = Math.Min(block.Length, bytes - offset);
                Buffer.BlockCopy(data, offset, block, 0, n);
                output.Write(block, 0, n);
                offset += n;
            }
        }
    }

    internal static void Raw(float[] data, int nx, int ny, int nz, g3.Vector3d origin, double spacing)
    {
        using (var writer = new BinaryWriter(Open("lattice")))
        {
            writer.Write(nx); writer.Write(ny); writer.Write(nz);
            writer.Write(origin.x); writer.Write(origin.y); writer.Write(origin.z);
            writer.Write(spacing);
        }
        Samples("raw", data);
    }

    internal static void Filtered(float[] data) { Samples("filtered", data); }

    internal static void Mesh(IMesh mesh)
    {
        using (var writer = new BinaryWriter(Open("vertices")))
        foreach (var p in mesh.Positions)
        {
            writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z);
        }
        using (var writer = new BinaryWriter(Open("indices")))
        foreach (int index in mesh.TriangleIndices) writer.Write(index);
#if SDF_CHECK_EXPORT
        string path = typeof(SdfGridCapture).Assembly.Location + "." + capture + ".stl";
        new STL_Exporter(path, mesh).ExportMeshToSTL();
#endif
        capture++;
    }
}
