using System;
using System.Collections.Generic;
using System.Windows.Media.Media3D;

namespace ABE
{
    // All displacement constraints refer to the ORIGINAL vertex, never a moving anchor.
    internal static class CorrespondenceGeometry
    {
        public static Vector3D Limit(Vector3D d,double radius)
        {
            double length=d.Length;
            return length>radius ? d*(radius/length) : d;
        }
        public static Point3D Clamp(Point3D anchor,Point3D point,double radius)
        { return anchor+Limit(point-anchor,radius); }
        public static bool Within(Point3D[] original,Point3D[] current,double radius)
        {
            for(int i=0;i<original.Length;i++)
                if (!((current[i]-original[i]).Length<=radius)) return false;
            return true;
        }
        // Conservative endpoint guard relative to original face normals and areas.
        // This is NOT a global triangle-intersection test or a continuous motion proof.
        public static bool SafeFaces(Point3D[] original,Point3D[] candidate,int[] faces)
        {
            for(int k=0;k<faces.Length;k+=3)
            {
                int a=faces[k],b=faces[k+1],c=faces[k+2];
                Vector3D n0=Vector3D.CrossProduct(original[b]-original[a],original[c]-original[a]);
                Vector3D n1=Vector3D.CrossProduct(candidate[b]-candidate[a],candidate[c]-candidate[a]);
                if (!(n1.LengthSquared>1e-24) || !(n1.LengthSquared>=0.01*n0.LengthSquared) ||
                    !(Vector3D.DotProduct(n0,n1)>0)) return false;
            }
            return true;
        }
        public static Point3D[] Blend(Point3D[] original,Point3D[] candidate,double fraction)
        {
            var result=new Point3D[original.Length];
            for(int i=0;i<result.Length;i++) result[i]=original[i]+(candidate[i]-original[i])*fraction;
            return result;
        }
        // Reject coincident used vertices: STL discards indices and reconnects exact seams.
        public static bool DistinctUsedVertices(Point3D[] points,int[] faces)
        {
            var used=new bool[points.Length];
            var unique=new HashSet<Point3D>();
            foreach(int i in faces) if (!used[i]) { used[i]=true; if(!unique.Add(points[i])) return false; }
            return true;
        }
    }
}
