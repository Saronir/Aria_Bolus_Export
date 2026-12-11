using System;
using System.Windows.Media.Media3D;

namespace ABE
{
    // Analytic value and gradient of the same trilinear grid interpolant.
    internal static class TrilinearField
    {
        internal static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        private static double Lerp(double a,double b,double t) { return a+(b-a)*t; }
        public static bool TrySample(float[] data,int nx,int ny,int nz,Point3D origin,double h,
            Point3D point,out double value,out Vector3D gradient)
        {
            value=double.NaN; gradient=new Vector3D();
            double x=(point.X-origin.X)/h,y=(point.Y-origin.Y)/h,z=(point.Z-origin.Z)/h;
            if (!Finite(x)||!Finite(y)||!Finite(z)||nx<2||ny<2||nz<2||
                x<0||y<0||z<0||x>nx-1||y>ny-1||z>nz-1) return false;
            int ix=Math.Min(nx-2,(int)Math.Floor(x)),iy=Math.Min(ny-2,(int)Math.Floor(y)),iz=Math.Min(nz-2,(int)Math.Floor(z));
            double u=x-ix,v=y-iy,w=z-iz;
            int stride=nx*ny,i=ix+nx*iy+stride*iz;
            double a=data[i], b=data[i+1], c=data[i+nx], d=data[i+nx+1];
            double e=data[i+stride], f=data[i+stride+1], g=data[i+stride+nx], j=data[i+stride+nx+1];
            value=Lerp(Lerp(Lerp(a,b,u),Lerp(c,d,u),v),Lerp(Lerp(e,f,u),Lerp(g,j,u),v),w);
            gradient=new Vector3D(
                Lerp(Lerp(b-a,d-c,v),Lerp(f-e,j-g,v),w)/h,
                Lerp(Lerp(c-a,d-b,u),Lerp(g-e,j-f,u),w)/h,
                Lerp(Lerp(e-a,f-b,u),Lerp(g-c,j-d,u),v)/h);
            return Finite(value)&&Finite(gradient.X)&&Finite(gradient.Y)&&Finite(gradient.Z);
        }
    }
}
