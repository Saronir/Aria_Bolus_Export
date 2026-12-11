using System;
using System.Windows.Media.Media3D;

namespace ABE
{
    internal static class MeshVolumeGradient
    {
        // A fixed origin improves numerical conditioning. Signed volume preserves winding.
        public static double Volume(Point3D[] v,int[] faces,Point3D origin)
        {
            double sum=0,compensation=0;
            for(int k=0;k<faces.Length;k+=3)
            {
                double term=Vector3D.DotProduct(v[faces[k]]-origin,
                    Vector3D.CrossProduct(v[faces[k+1]]-origin,v[faces[k+2]]-origin))/6;
                double y=term-compensation,t=sum+y;
                compensation=(t-sum)-y; sum=t;
            }
            return sum;
        }
        public static void Compute(Point3D[] v,int[] faces,Point3D origin,
            out Vector3D[] gradient,out double[] weights)
        {
            gradient=new Vector3D[v.Length]; weights=new double[v.Length];
            for(int k=0;k<faces.Length;k+=3)
            {
                int i=faces[k],j=faces[k+1],l=faces[k+2];
                Vector3D a=v[i]-origin,b=v[j]-origin,c=v[l]-origin;
                gradient[i]+=Vector3D.CrossProduct(b,c)/6;
                gradient[j]+=Vector3D.CrossProduct(c,a)/6;
                gradient[l]+=Vector3D.CrossProduct(a,b)/6;
                double w=Vector3D.CrossProduct(b-a,c-a).Length/6;
                weights[i]+=w; weights[j]+=w; weights[l]+=w;
            }
        }
    }
}
