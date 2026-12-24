// Standalone tests: compile together with FieldVolumeEstimator.cs (no ESAPI/WPF).
using System;
using ABE;

internal static class FieldVolumeEstimatorTests
{
    private static void Require(bool ok, string message)
    { if (!ok) throw new Exception(message); }

    // A dense, serial center-sample oracle. Dyadic inputs make the mean
    // of eight corners exact. Include empty slices, disjoint intervals,
    // nodes beside the boundary and corners exactly on the upper limit.
    private static void CheckBandOrdering()
    {
        const int nx = 11, ny = 7, nz = 17, stride = nx * ny;
        const double c = 0.07123;
        var grid = new float[stride * nz];
        for (int i = 0; i < grid.Length; i++) grid[i] = 1;
        for (int z = 1; z < nz - 1; z++)
        for (int y = 1; y < ny - 1; y++)
        for (int x = 1; x < nx - 1; x++)
        {
            if ((z >= 4 && z <= 9) || (x >= 4 && x <= 6)) continue;
            grid[x + nx * y + stride * z] = x <= 3 && y <= 2 && z <= 2
                ? -1.125f : ((13 * x + 17 * y + 31 * z) % 43 - 28) / 16f;
        }
        grid[1 + nx + stride] = -0.125f; // First interior center equals -1 exactly.
        int full = 0;
        var band = new System.Collections.Generic.List<double>();
        for (int z = 0; z < nz - 1; z++)
        for (int y = 0; y < ny - 1; y++)
        for (int x = 0; x < nx - 1; x++)
        {
            int i = x + nx * y + stride * z;
            double center = (grid[i] + grid[i+1] + grid[i+nx] + grid[i+nx+1]
                + grid[i+stride] + grid[i+stride+1] + grid[i+stride+nx] + grid[i+stride+nx+1]) / 8;
            if (center <= -1) full++;
            else if (center < 1) band.Add(center);
        }
        double sum = full, slope = 0;
        foreach (double value in band)
        {
            double t = (c - value) / 0.5;
            if (t <= -1) continue;
            if (t >= 1) { sum += 1; continue; }
            double t2 = t * t;
            sum += 0.5 + t * (0.75 - 0.25 * t2);
            slope += 0.75 * (1 - t2);
        }
        FieldVolumeEstimator f;
        string reason;
        Require(FieldVolumeEstimator.TryCreate(grid,nx,ny,nz,0.5,0.5,1,1,band.Count,
            out f,out reason), reason);
        double volume, derivative;
        f.Evaluate(c, out volume, out derivative);
        Require(f.BandCount == band.Count && volume == sum * 0.125 && derivative == slope * 0.25,
            "Parallel band differs from dense serial quadrature");
        Require(!FieldVolumeEstimator.TryCreate(grid,nx,ny,nz,0.5,0.5,1,1,band.Count-1,
            out f,out reason) && f == null && reason.Contains("cap"), "Multi-slice cap ignored");
    }

    public static void Main()
    {
        CheckBandOrdering();
        const int n = 41;
        const double h = 0.5, offset = 0.5, radius = 5;
        var grid = new float[n*n*n];
        for (int z=0; z<n; z++)
        for (int y=0; y<n; y++)
        for (int x=0; x<n; x++)
        {
            double a=(x-20)*h, b=(y-20)*h, c=(z-20)*h;
            grid[x+n*(y+n*z)] = (float)(Math.Sqrt(a*a+b*b+c*c)-radius);
        }
        foreach (int r in new[] {1, 2, 3})
        {
            FieldVolumeEstimator f;
            string why;
            Require(FieldVolumeEstimator.TryCreate(grid,n,n,n,h,offset,0.5,r,
                1000000,out f,out why), why);
            double v, slope, vPlus, vMinus, ignored;
            f.Evaluate(0.12,out v,out slope);
            f.Evaluate(0.120001,out vPlus,out ignored);
            f.Evaluate(0.119999,out vMinus,out ignored);
            Require(slope>0 && Math.Abs((vPlus-vMinus)/0.000002-slope)/slope<1e-6,
                "Derivative disagrees with centered finite difference");
            double exact=4*Math.PI*Math.Pow(radius+0.12,3)/3;
            Require(Math.Abs(v-exact)/exact<0.03,"Sphere quadrature outside test envelope");
            double iso, estimate;
            int count;
            Require(f.TryPredict(v,1e-8,50,out iso,out estimate,out count,out why),why);
            Require(Math.Abs(iso-0.12)<1e-6,"Positive root not recovered");
            f.Evaluate(-0.2,out v,out ignored);
            Require(f.TryPredict(v,1e-8,50,out iso,out estimate,out count,out why),why);
            Require(Math.Abs(iso+0.2)<1e-6,"Negative root not recovered");
            f.Evaluate(0,out v,out ignored);
            Require(f.TryPredict(v,1e-8,50,out iso,out estimate,out count,out why) && iso==0,
                "Exact zero root not recovered");
            f.Evaluate(offset,out v,out ignored);
            Require(!f.TryPredict(v*2,1e-8,50,out iso,out estimate,out count,out why),
                "Unbracketed prediction accepted");
            Console.WriteLine("r={0}: sphere, derivative, positive/negative/zero roots and bounds passed",r);
        }
        FieldVolumeEstimator failed;
        string reason;
        Require(!FieldVolumeEstimator.TryCreate(grid,n,n,n,h,offset,0.5,3,1,
            out failed,out reason) && reason.Contains("cap"),"Sample cap not enforced");
        int center = grid.Length / 2;
        float original = grid[center];
        foreach (float invalid in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
        {
            grid[center] = invalid;
            Require(!FieldVolumeEstimator.TryCreate(grid,n,n,n,h,offset,0.5,1,1000000,
                out failed,out reason) && reason.Contains("non-finite"),"Non-finite sample accepted");
        }
        grid[center] = original;
        grid[0]=float.PositiveInfinity;
        Require(!FieldVolumeEstimator.TryCreate(grid,n,n,n,h,offset,0.5,1,1000000,
            out failed,out reason) && reason.Contains("non-finite"),"Infinite boundary accepted");
        grid[0]=0;
        Require(!FieldVolumeEstimator.TryCreate(grid,n,n,n,h,offset,0.5,1,1000000,
            out failed,out reason) && reason.Contains("boundary"),"Boundary not rejected");
        Console.WriteLine("All field predictor tests passed.");
    }
}
