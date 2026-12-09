// Standalone tests: compile together with FieldVolumeEstimator.cs (no ESAPI/WPF).
using System;
using ABE;

internal static class FieldVolumeEstimatorTests
{
    private static void Require(bool ok, string message)
    { if (!ok) throw new Exception(message); }

    public static void Main()
    {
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
        grid[0]=0;
        Require(!FieldVolumeEstimator.TryCreate(grid,n,n,n,h,offset,0.5,1,1000000,
            out failed,out reason) && reason.Contains("boundary"),"Boundary not rejected");
        Console.WriteLine("All field predictor tests passed.");
    }
}
