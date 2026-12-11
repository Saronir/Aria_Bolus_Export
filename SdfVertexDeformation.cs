using System;
using System.Windows.Media.Media3D;

namespace ABE
{
    internal static class SdfVertexDeformation
    {
        // Guide existing vertices toward the zero isosurface, without changing connectivity.
        // A residual-decreasing line search handles changes in trilinear cell gradients.
        public static Point3D[] Smooth(Point3D[] original,int[] faces,
            SmoothedDistanceField field,double radius,double maxStep,int iterations,out int stalled)
        {
            var used=new bool[original.Length]; foreach(int i in faces) used[i]=true;
            var result=(Point3D[])original.Clone(); stalled=0;
            for(int i=0;i<result.Length;i++)
            {
                if(!used[i]) continue;
                Point3D anchor=original[i], point=anchor;
                for(int k=0;k<iterations;k++)
                {
                    double value; Vector3D gradient;
                    if(!field.TrySample(point,out value,out gradient))
                        throw new InvalidOperationException("Original vertex outside the sampled SDF field. No STL exported.");
                    if(Math.Abs(value)<=1e-6) break;
                    double norm2=gradient.LengthSquared;
                    if(!(norm2>1e-12)) { stalled++; break; }
                    Vector3D step=CorrespondenceGeometry.Limit(gradient*(-value/norm2),maxStep);
                    bool accepted=false;
                    for(int j=0;j<10;j++)
                    {
                        Point3D trial=CorrespondenceGeometry.Clamp(anchor,point+step*Math.Pow(0.5,j),radius);
                        if((trial-point).LengthSquared<1e-20) break;
                        double next; Vector3D unused;
                        if(field.TrySample(trial,out next,out unused)&&Math.Abs(next)<Math.Abs(value))
                        { point=trial; accepted=true; break; }
                    }
                    if(!accepted) { stalled++; break; }
                }
                result[i]=point;
            }
            return result;
        }
    }
}
