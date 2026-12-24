using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Media3D;

namespace ABE
{
    // Only used for a final, checked, outward-oriented SDF mesh. The solver
    // and all non-SDF modes continue to operate at the original precision.
    internal sealed class SdfStlExport
    {
        internal sealed class Result
        {
            internal string Format, Fallback;
            internal int Triangles, Adjusted;
            internal long Bytes;
            internal double Volume, Rounding, Bound, PrepareSeconds, WriteSeconds;
            public override string ToString()
            {
                string text = FormattableString.Invariant($"STL {Format}, {Triangles} triangles, {Bytes / 1e6:F2} MB, {Volume / 1000:F5} cm³\nExport {PrepareSeconds + WriteSeconds:F3} s (prepare {PrepareSeconds:F3} s, write {WriteSeconds:F3} s)");
                if (Format == "BINARY")
                    text += FormattableString.Invariant($"\nRounding {Rounding:G4} mm, adjusted {Adjusted}, total error bound {Bound:G5} mm");
                if (Fallback != null) text += "\nExport fallback: " + Fallback;
                return text;
            }
        }

        private readonly IMesh mesh;
        private readonly IParam_config config;
        private readonly double target, originalVolume;

        internal SdfStlExport(IMesh mesh, IParam_config config, double target, double originalVolume)
        {
            this.mesh = mesh;
            this.config = config;
            this.target = target;
            this.originalVolume = originalVolume;
        }

        internal Result Write(string path, string format, double errorMm)
        {
            var timer = Stopwatch.StartNew();
            var result = new Result { Format = "ASCII", Triangles = mesh.TriangleIndices.Count / 3, Volume = originalVolume };
            Point3D[] points = null;
            int[] faces = null;
            if (format == "BINARY") PrepareBinary(errorMm, result, out points, out faces);
            else if (format != "ASCII") throw new ArgumentException("Invalid STL format.");
            result.PrepareSeconds = timer.Elapsed.TotalSeconds;

            // Write beside the destination. A failed write must not truncate
            // an existing export or leave a partially written .stl to import.
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
            try
            {
                using (stream)
                {
                    if (result.Format == "BINARY")
                        WriteBinary(stream, points, faces);
                    else
                        new STL_Exporter(path, mesh).WriteAscii(stream);
                    result.Bytes = stream.Position;
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
            result.WriteSeconds = timer.Elapsed.TotalSeconds - result.PrepareSeconds;
            return result;
        }

        private void PrepareBinary(double errorMm, Result result, out Point3D[] points, out int[] faces)
        {
            var original = new Point3D[mesh.Positions.Count];
            mesh.Positions.CopyTo(original, 0);
            faces = new int[mesh.TriangleIndices.Count];
            mesh.TriangleIndices.CopyTo(faces, 0);
            if (!StlQuantization.TryRound(original, faces, out points, out result.Rounding,
                out result.Adjusted, out result.Fallback)) return;
            if (errorMm > 0 && result.Rounding > errorMm)
            {
                result.Fallback = "binary rounding alone exceeds the requested error";
                return;
            }
            // The checked mesh has identical indices. TryRound verifies unique
            // XYZ, nondegenerate faces and winding, so incidence is unchanged.
            double volume = MeshVolumeGradient.Volume(points, faces, points[faces[0]]);
            if (!AcceptVolume(volume, out result.Fallback)) return;
            result.Format = "BINARY";
            result.Volume = volume;
            result.Bound = result.Rounding;
            if (errorMm == 0) return;

            double reductionBound;
            int[] reduced = StlReduction.Reduce(points, faces, errorMm - result.Rounding,
                3 * config.Sdf_Cube_Size, out reductionBound);
            if (reduced == faces)
            {
                result.Fallback = "no eligible patches, kept all faces";
                return;
            }
            // New diagonals can conflict across independent patches. Recheck
            // every edge and face. Keep the full binary if anything fails.
            try { volume = SDF_Reconstruction.CheckedArrayVolume(points, reduced); }
            catch (InvalidOperationException ex)
            {
                result.Fallback = ex.Message;
                return;
            }
            if (!AcceptVolume(volume, out result.Fallback)) return;
            result.Bound += reductionBound;
            result.Volume = volume;
            result.Triangles = reduced.Length / 3;
            faces = reduced;
        }

        private bool AcceptVolume(double volume, out string reason)
        {
            // Keep the same relative limit against BOTH the reconstructed
            // mesh and (when volume correction is enabled) the repaired input.
            double tol = config.Sdf_Volume_Tolerance;
            if (!(volume > 0 && Math.Abs(volume - originalVolume) <= tol * originalVolume &&
                 (!config.Sdf_Preserve_Volume || Math.Abs(volume - target) <= tol * target)))
            {
                reason = "STL volume outside tolerance";
                return false;
            }
            reason = null;
            return true;
        }

        // STL has an 80-byte header, a little-endian uint count, then 50
        // bytes per face. Batch the writes to avoid millions of small calls.
        private static void WriteBinary(Stream stream, Point3D[] points, int[] faces)
        {
            byte[] block = new byte[1024 * 50];
            Encoding.ASCII.GetBytes("ABE binary STL, mm").CopyTo(block, 0);
            Put32(block, 80, (uint)(faces.Length / 3));
            stream.Write(block, 0, 84);
            int offset = 0;
            for (int i = 0; i < faces.Length; i += 3)
            {
                var a = points[faces[i]];
                var b = points[faces[i+1]];
                var c = points[faces[i+2]];
                var cross = Vector3D.CrossProduct(b - a, c - a);
                var n = cross / cross.Length;
                PutXYZ(block, offset, n.X, n.Y, n.Z);
                PutXYZ(block, offset + 12, a.X, a.Y, a.Z);
                PutXYZ(block, offset + 24, b.X, b.Y, b.Z);
                PutXYZ(block, offset + 36, c.X, c.Y, c.Z);
                block[offset + 48] = block[offset + 49] = 0;
                offset += 50;
                if (offset == block.Length)
                {
                    stream.Write(block, 0, offset);
                    offset = 0;
                }
            }
            if (offset != 0) stream.Write(block, 0, offset);
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct SingleBits
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal uint Bits;
        }

        private static void PutXYZ(byte[] buffer, int i, double x, double y, double z)
        {
            Put32(buffer, i, new SingleBits { Value = (float)x }.Bits);
            Put32(buffer, i + 4, new SingleBits { Value = (float)y }.Bits);
            Put32(buffer, i + 8, new SingleBits { Value = (float)z }.Bits);
        }

        private static void Put32(byte[] bytes, int i, uint value)
        {
            unchecked
            {
                bytes[i] = (byte)value;
                bytes[i+1] = (byte)(value >> 8);
                bytes[i+2] = (byte)(value >> 16);
                bytes[i+3] = (byte)(value >> 24);
            }
        }
    }
}
