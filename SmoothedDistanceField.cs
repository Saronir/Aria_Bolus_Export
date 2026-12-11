using System;
using System.Diagnostics;
using System.Linq;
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
        public readonly DenseGridTrilinearImplicit Implicit;
        public readonly double ConversionSeconds, SdfSeconds, FilterSeconds;
        private SmoothedDistanceField(float[] data,int nx,int ny,int nz,Point3D origin,
            double spacing,DenseGridTrilinearImplicit field,double conversion,double sdf,double filter)
        {
            Data=data; Nx=nx; Ny=ny; Nz=nz; Origin=origin; Spacing=spacing; Implicit=field;
            ConversionSeconds=conversion; SdfSeconds=sdf; FilterSeconds=filter;
        }
        private static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        public bool TrySample(Point3D point,out double value,out Vector3D gradient)
        {
            return TrilinearField.TrySample(Data,Nx,Ny,Nz,Origin,Spacing,point,out value,out gradient);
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
            var sdf = new MeshSignedDistanceGrid(dm, (float)h);
            sdf.ExactBandWidth = width;
            timer.Restart();
            sdf.Compute();
            double sdfSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            var grid = sdf.Grid;
            int nx = grid.ni, ny = grid.nj, nz = grid.nk;
            long count = (long)nx * ny * nz;
            if (count > p.Sdf_Max_Grid_Samples) throw new InvalidOperationException("SDF grid exceeds sample limit.");
            var data = new float[(int)count];
            bool inside = false;
            for (int z=0; z<nz; z++)
            for (int y=0; y<ny; y++)
            for (int x=0; x<nx; x++)
            {
                float v = grid[x,y,z];
                if (!Finite(v)) throw new InvalidOperationException("Non-finite SDF sample.");
                data[x+nx*(y+ny*z)] = v;
                inside |= v < 0;
            }
            if (!inside) throw new InvalidOperationException("No interior SDF samples. Check mesh or reduce spacing.");
            GaussianFilter.Smooth(data,nx,ny,nz,sigma/sdf.CellSize);
            double maxIso = boundaryIso;
            for (int z=0; z<nz; z++)
            for (int y=0; y<ny; y++)
            for (int x=0; x<nx; x++)
            {
                float v = data[x+nx*(y+ny*z)];
                if (!Finite(v)) throw new InvalidOperationException("Non-finite smoothed SDF sample.");
                if ((x==0 || y==0 || z==0 || x==nx-1 || y==ny-1 || z==nz-1) && v <= maxIso)
                    throw new InvalidOperationException("SDF boundary is not outside the requested surface. More padding required.");
                grid[x,y,z] = v;
            }
            double filterSeconds = timer.Elapsed.TotalSeconds;
            timer.Restart();
            var field = new DenseGridTrilinearImplicit(grid,sdf.GridOrigin,sdf.CellSize);
            var o = sdf.GridOrigin;
            return new SmoothedDistanceField(data, nx, ny, nz,
                new Point3D(o.x,o.y,o.z), sdf.CellSize, field,
                conversionSeconds,sdfSeconds,filterSeconds);
        }
    }
}
