using System;
using System.Windows.Media.Media3D;
using ABE;

// Compile with the four numerical classes listed in CORRESPONDENCE_MODES.md.
internal static class CorrespondenceTests
{
    static void Check(bool yes,string label) { if(!yes) throw new Exception(label); }
    static double Volume(Point3D[] v,int[] f,Point3D origin) { return MeshVolumeGradient.Volume(v,f,origin); }
    public static void Main()
    {
        var original=new[]{new Point3D(50,-110,-25),new Point3D(51,-110,-25),new Point3D(50,-109,-25),new Point3D(50,-110,-24)};
        int[] faces={0,2,1,0,1,3,0,3,2,1,2,3};
        var center=new Point3D(50.25,-109.75,-24.75);
        foreach(bool reverse in new[]{false,true})
        {
            if(reverse) for(int i=0;i<faces.Length;i+=3) {int t=faces[i+1];faces[i+1]=faces[i+2];faces[i+2]=t;}
            double target=Volume(original,faces,original[0]);
            Check(Math.Abs(target-(reverse?-1:1)/6.0)<1e-12,"signed tetrahedron volume");
            Vector3D[] gradient; double[] weights;
            MeshVolumeGradient.Compute(original,faces,original[0],out gradient,out weights);
            for(int i=0;i<original.Length;i++) for(int axis=0;axis<3;axis++)
            {
                var d=axis==0?new Vector3D(1e-5,0,0):axis==1?new Vector3D(0,1e-5,0):new Vector3D(0,0,1e-5);
                var a=(Point3D[])original.Clone();var b=(Point3D[])original.Clone();a[i]+=d;b[i]-=d;
                double fd=(Volume(a,faces,original[0])-Volume(b,faces,original[0]))/2e-5;
                double exact=axis==0?gradient[i].X:axis==1?gradient[i].Y:gradient[i].Z;
                Check(Math.Abs(fd-exact)<2e-9,"gradient finite differences");
            }
            foreach(double scale in new[]{0.9,1.1})
            {
                var desired=new Point3D[4];for(int i=0;i<4;i++) desired[i]=center+(original[i]-center)*scale;
                int steps;double retained;bool fallback;
                var v=CorrespondenceVolumeCorrector.Correct(original,desired,faces,0.29999999,0.05,target,0.001,12,out steps,out retained,out fallback);
                Check(Math.Abs(Volume(v,faces,original[0])-target)/Math.Abs(target)<=0.001,"volume correction");
                Check(CorrespondenceGeometry.Within(original,v,0.3),"fixed anchors");
                Check(CorrespondenceGeometry.SafeFaces(original,v,faces),"face guard");
                Check(!fallback,"expected gradient correction");
                var blended=CorrespondenceVolumeCorrector.Correct(original,desired,faces,0.29999999,0.05,target,0.001,0,out steps,out retained,out fallback);
                Check(fallback && retained<1 && retained>0,"fallback");
                Check(Math.Abs(Volume(blended,faces,original[0])-target)/Math.Abs(target)<=0.001,"fallback volume");
            }
        }
        var data=new float[8];
        for(int z=0;z<2;z++)for(int y=0;y<2;y++)for(int x=0;x<2;x++)data[x+2*(y+2*z)]=2*x-3*y+4*z+1;
        double value;Vector3D g;
        Check(TrilinearField.TrySample(data,2,2,2,new Point3D(),0.5,new Point3D(0.1,0.2,0.3),out value,out g),"field sample");
        Check(Math.Abs(value-2.6)<1e-10 && (g-new Vector3D(4,-6,8)).Length<1e-10,"field value/gradient");
        Console.WriteLine("Correspondence numerical tests passed.");
    }
}
