using System;
using System.Windows.Media.Media3D;

namespace ABE
{
    internal static class CorrespondenceVolumeCorrector
    {
        private static double Clamp(double v,double lo,double hi) { return Math.Max(lo,Math.Min(v,hi)); }
        // Area-weighted minimum normal displacement for a linearized signed volume change.
        // Intersect each displacement line with its fixed original-vertex ball.
        public static bool TryStep(Point3D[] current,Point3D[] original,int[] faces,
            double radius,double maxStep,double target,out Point3D[] result)
        {
            result=current;
            double volume=MeshVolumeGradient.Volume(current,faces,original[0]),needed=target-volume;
            Vector3D[] grad; double[] weights;
            MeshVolumeGradient.Compute(current,faces,original[0],out grad,out weights);
            int n=current.Length;
            var direction=new Vector3D[n]; var g=new double[n]; var lo=new double[n]; var hi=new double[n]; var slope=new double[n];
            double min=0,max=0,left=0,right=0;
            for(int i=0;i<n;i++)
            {
                double length=grad[i].Length;
                if (!(length>1e-14)||!(weights[i]>1e-14)) continue;
                direction[i]=grad[i]/length; g[i]=length;
                Vector3D r=current[i]-original[i];
                double b=Vector3D.DotProduct(r,direction[i]),c=r.LengthSquared-radius*radius;
                // Small floating-point excess is handled by exact final clamping.
                if(c>1e-12) continue;
                double root=Math.Sqrt(Math.Max(0,b*b-c));
                lo[i]=Math.Max(-maxStep,Math.Min(0,-b-root));
                hi[i]=Math.Min(maxStep,Math.Max(0,-b+root));
                slope[i]=g[i]/weights[i];
                left=Math.Min(left,lo[i]/slope[i]); right=Math.Max(right,hi[i]/slope[i]);
                min+=g[i]*lo[i]; max+=g[i]*hi[i];
            }
            double desired=Clamp(needed,min,max);
            if (!(Math.Abs(desired)>1e-12)||Math.Sign(desired)!=Math.Sign(needed)) return false;
            // Monotone scalar equation sum(g_i clamp(lambda*g_i/w_i,lo_i,hi_i))=desired.
            for(int k=0;k<36;k++)
            {
                double lambda=left+(right-left)*0.5,sum=0;
                for(int i=0;i<n;i++) sum+=g[i]*Clamp(lambda*slope[i],lo[i],hi[i]);
                if(sum<desired) left=lambda; else right=lambda;
            }
            double mu=left+(right-left)*0.5;
            var movement=new double[n];
            for(int i=0;i<n;i++) movement[i]=Clamp(mu*slope[i],lo[i],hi[i]);
            var trial=new Point3D[n];
            for(int k=0;k<12;k++)
            {
                double scale=Math.Pow(0.5,k);
                for(int i=0;i<n;i++) trial[i]=CorrespondenceGeometry.Clamp(original[i],current[i]+direction[i]*(movement[i]*scale),radius);
                if(!CorrespondenceGeometry.SafeFaces(original,trial,faces)) continue;
                double v=MeshVolumeGradient.Volume(trial,faces,original[0]);
                if(Math.Sign(v)==Math.Sign(target)&&Math.Abs(target-v)<Math.Abs(needed))
                { result=trial; return true; }
            }
            return false;
        }
        // Retain as much of the requested candidate as feasible under the fixed limits.
        // If the gradient solve stalls, halve the original smoothing displacement.
        // The baseline is feasible, so near-zero blends normally recover volume.
        public static Point3D[] Correct(Point3D[] original,Point3D[] candidate,int[] faces,
            double radius,double maxStep,double target,double tolerance,int iterations,
            out int steps,out double retained,out bool usedFallback)
        {
            steps=0; retained=1; usedFallback=false;
            var current=candidate;
            if(CorrespondenceGeometry.SafeFaces(original,current,faces))
            {
                for(int i=0;i<iterations;i++)
                {
                    if (Accept(original,current,faces,radius,target,tolerance)) return current;
                    Point3D[] next;
                    if(!TryStep(current,original,faces,radius,maxStep,target,out next)) break;
                    current=next; steps++;
                }
                if(Accept(original,current,faces,radius,target,tolerance)) return current;
            }
            usedFallback=true;
            // Try the original desired candidate at decreasing amplitudes, not the
            // potentially distorted last solver iterate. No monotonicity assumption.
            for(int i=1;i<=16;i++)
            {
                retained=Math.Pow(0.5,i);
                current=CorrespondenceGeometry.Blend(original,candidate,retained);
                if(Accept(original,current,faces,radius,target,tolerance)) return current;
            }
            throw new InvalidOperationException("No nonzero smoothing blend met the volume and face constraints. No STL exported.");
        }
        private static bool Accept(Point3D[] original,Point3D[] current,int[] faces,double radius,double target,double tolerance)
        {
            double v=MeshVolumeGradient.Volume(current,faces,original[0]);
            return Math.Abs(v-target)/Math.Abs(target)<=tolerance &&
                CorrespondenceGeometry.Within(original,current,radius+1e-10) &&
                CorrespondenceGeometry.SafeFaces(original,current,faces) &&
                CorrespondenceGeometry.DistinctUsedVertices(current,faces);
        }
    }
}
