using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Media3D;
using g3;

namespace ABE
{
    // Shared grid construction. The deformation path never constructs Marching Cubes.
    internal sealed class SmoothedDistanceField
    {
        public readonly float[] Data;
        public readonly int Nx, Ny, Nz;
        public readonly Point3D Origin;
        public readonly double Spacing;
        public readonly BoundedImplicitFunction3d Implicit;
        public readonly double ConversionSeconds, SdfSeconds, FilterSeconds;
        public readonly string GridProfile;
        private SmoothedDistanceField(float[] data,int nx,int ny,int nz,Point3D origin,
            double spacing,BoundedImplicitFunction3d field,double conversion,double sdf,double filter,
            string gridProfile)
        {
            Data=data; Nx=nx; Ny=ny; Nz=nz; Origin=origin; Spacing=spacing; Implicit=field;
            ConversionSeconds=conversion; SdfSeconds=sdf; FilterSeconds=filter;
            GridProfile=gridProfile;
        }
        private static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        public bool TrySample(Point3D point,out double value,out Vector3D gradient)
        {
            return TrilinearField.TrySample(Data,Nx,Ny,Nz,Origin,Spacing,point,out value,out gradient);
        }
        internal static void CheckInput(float[] data)
        {
            // Read only ordinary arrays on workers. Raise errors on the caller
            // so that validation failures do not become AggregateExceptions.
            const int block = 65536;
            var inside = new bool[1 + (data.Length - 1) / block];
            var scan = Parallel.For(0, inside.Length, (i, state) =>
            {
                bool negative = false;
                int start = i * block;
                int end = start + Math.Min(block, data.Length - start);
                for (int j = start; j < end; ++j)
                {
                    float v = data[j];
                    if (!(v >= -float.MaxValue && v <= float.MaxValue)) { state.Stop(); return; }
                    negative |= v < 0;
                }
                inside[i] = negative;
            });
            if (!scan.IsCompleted) throw new InvalidOperationException("Non-finite SDF sample.");
            if (Array.IndexOf(inside, true) < 0)
                throw new InvalidOperationException("No interior SDF samples. Check mesh or reduce spacing.");
        }

        internal struct SampleBounds
        {
            public int X0, Y0, Z0, X1, Y1, Z1;
        }

        internal static SampleBounds CheckFiltered(float[] data, int nx, int ny, int nz, double boundaryIso)
        {
            // Reduce integer bounds only, retaining the original z,y,x failure
            // order even when multiple slices have invalid samples.
            var bounds = new SampleBounds { X0 = nx, Y0 = ny, Z0 = nz, X1 = -1, Y1 = -1, Z1 = -1 };
            var slices = new SampleBounds[nz];
            var errors = new string[nz];
            Parallel.For(0, nz, z =>
            {
                var b = bounds;
                for (int y = 0; y < ny; y++)
                {
                    int row = nx * (y + ny*z);
                    bool edge = y == 0 || z == 0 || y == ny-1 || z == nz-1;
                    for (int x = 0; x < nx; x++)
                    {
                        float v = data[row + x];
                        if (!(v >= -float.MaxValue && v <= float.MaxValue))
                        {
                            errors[z] = "Non-finite smoothed SDF sample.";
                            return;
                        }
                        if (v > boundaryIso) continue;
                        if (edge || x == 0 || x == nx-1)
                        {
                            errors[z] = "SDF boundary is not outside the requested surface. More padding required.";
                            return;
                        }
                        b.X0 = Math.Min(b.X0, x); b.X1 = Math.Max(b.X1, x);
                        b.Y0 = Math.Min(b.Y0, y); b.Y1 = y;
                    }
                }
                slices[z] = b;
            });
            for (int z = 0; z < nz; ++z)
            {
                if (errors[z] != null) throw new InvalidOperationException(errors[z]);
                SampleBounds b = slices[z];
                if (b.X1 < 0) continue;
                bounds.X0 = Math.Min(bounds.X0, b.X0); bounds.X1 = Math.Max(bounds.X1, b.X1);
                bounds.Y0 = Math.Min(bounds.Y0, b.Y0); bounds.Y1 = Math.Max(bounds.Y1, b.Y1);
                bounds.Z0 = Math.Min(bounds.Z0, z); bounds.Z1 = z;
            }
            return bounds;
        }

        public static SmoothedDistanceField Create(IMesh input,double signedVolume,IParam_config p,
            double paddingScale,double offset,double boundaryIso,bool checkExtractionGrid)
        {
            var timer=Stopwatch.StartNew();
            double h=p.Sdf_Voxel_Spacing, sigma=p.Sdf_Gaussian_Sigma;
            if (!Finite(h) || h<=0 || !Finite(sigma) || sigma<0 ||
                !Finite(paddingScale) || paddingScale<=0 || !Finite(offset) || offset<0 ||
                !Finite(boundaryIso) || p.Sdf_Max_Grid_Samples<1)
                throw new ArgumentException("Invalid SDF field configuration.");
            var dm = new DMesh3();
            foreach (Point3D v in input.Positions) dm.AppendVertex(new Vector3d(v.X, v.Y, v.Z));
            for (int i = 0; i < input.TriangleIndices.Count; i += 3)
            {
                int a = input.TriangleIndices[i], b = input.TriangleIndices[i+1], c = input.TriangleIndices[i+2];
                if (dm.AppendTriangle(a, signedVolume > 0 ? b : c, signedVolume > 0 ? c : b) < 0)
                    throw new InvalidOperationException("Input triangle rejected by geometry3Sharp.");
            }
            double conversionSeconds = timer.Elapsed.TotalSeconds;
            // The exact band covers the filter support plus any requested offset.
            double band = Math.Ceiling((3 * sigma + offset + 2 * Math.Max(h, paddingScale)) / h) + 3;
            if (band > 256) throw new InvalidOperationException("SDF band too large; increase spacing or reduce sigma/offset.");
            int width = Math.Max(3, (int)band);
            var verticesIn = input.Positions;
            // Conservative pre-allocation estimate; library padding is version dependent.
            double nxEst = Math.Ceiling((verticesIn.Max(v => v.X) - verticesIn.Min(v => v.X)) / h) + 2.0 * width + 10;
            double nyEst = Math.Ceiling((verticesIn.Max(v => v.Y) - verticesIn.Min(v => v.Y)) / h) + 2.0 * width + 10;
            double nzEst = Math.Ceiling((verticesIn.Max(v => v.Z) - verticesIn.Min(v => v.Z)) / h) + 2.0 * width + 10;
            if (nxEst * nyEst * nzEst > p.Sdf_Max_Grid_Samples)
                throw new InvalidOperationException("Estimated SDF grid exceeds configured sample limit. Increase voxel spacing.");
            if (checkExtractionGrid && (nxEst*h/paddingScale+3)*(nyEst*h/paddingScale+3)*(nzEst*h/paddingScale+3) > p.Sdf_Max_Grid_Samples)
                throw new InvalidOperationException("Estimated marching cubes grid exceeds configured sample limit. Increase cube size.");
            timer.Restart();
            var sdf = SdfDistanceGrid.Compute(dm, (float)h, width, p.Sdf_Max_Grid_Samples);
            double sdfSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            var grid = sdf.Grid;
            int nx = grid.ni, ny = grid.nj, nz = grid.nk;
            var data = grid.Buffer;
            CheckInput(data);
            grid.Buffer = data = GaussianFilter.Smooth(data, nx, ny, nz, sigma / sdf.CellSize);
            SampleBounds crop = CheckFiltered(data, nx, ny, nz, boundaryIso);
            var dense = new DenseGridTrilinearImplicit(grid, sdf.GridOrigin, sdf.CellSize);
            var field = checkExtractionGrid
                ? AlignedExtractionField.Create(dense, paddingScale, crop.X0, crop.Y0, crop.Z0, crop.X1, crop.Y1, crop.Z1)
                : dense;
            double filterSeconds = timer.Elapsed.TotalSeconds;
            var o = sdf.GridOrigin;
            return new SmoothedDistanceField(data, nx, ny, nz,
                new Point3D(o.x,o.y,o.z), sdf.CellSize, field,
                conversionSeconds,sdfSeconds,filterSeconds,sdf.GridProfile);
        }
    }
}
