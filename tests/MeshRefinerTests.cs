using System;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ABE;

// Optional native integration tests: temporarily compile this file in the actual
// project and invoke MeshRefinerTests.Run() on a NON-CLINICAL test installation.
// Not part of the production script entry point or the csproj compile list.
internal static class MeshRefinerTests
{
    static void Check(bool ok,string label) { if(!ok) throw new Exception(label); }
    public static void Run()
    {
        var v=new[]{new Point3D(50,-110,-25),new Point3D(52,-110,-25),new Point3D(50.1,-109,-25),new Point3D(50,-110,-24)};
        int[] f={0,2,1,0,1,3,0,3,2,1,2,3};
        double target=MeshVolumeGradient.Volume(v,f,v[0]);
        Point3D[] p=v; int[] t=f; string stop;
        for(int i=0;i<6;i++)
        {
            Point3D[] next; int[] faces;
            if(!MeshRefiner.TryPass(p,t,0.5,150000,out next,out faces,out stop))break;
            p=next;t=faces;
            MeshRefiner.ValidateVertexFans(p.Length,t);
            Check(Math.Abs(SDF_Reconstruction.CheckedVolume(new Mesh(new Point3DCollection(p),new Int32Collection(t)))-target)<1e-10,"preserved volume");
        }
        Check(t.Length>f.Length,"refinement grew mesh");
        for(int k=0;k<t.Length;k+=3)for(int j=0;j<3;j++)
            Check((p[t[k+j]]-p[t[k+(j+1)%3]]).Length<=0.500000000001,"edge target");
        Point3D[] cappedV;int[] cappedF;
        Check(!MeshRefiner.TryPass(v,f,0.01,15,out cappedV,out cappedF,out stop) && ReferenceEquals(v,cappedV)&&ReferenceEquals(f,cappedF),"atomic cap");
        var touchV=v.Concat(new[]{new Point3D(50,-111,-25),new Point3D(50,-110,-26)}).ToArray();
        int[] map={0,1,4,5}; int[] touchF=f.Concat(f.Select(i=>map[i])).ToArray();
        var touch=new Mesh(new Point3DCollection(touchV),new Int32Collection(touchF));
        IMesh separated;
        Check(SDF_Reconstruction.TrySplitTouchingShells(touch,out separated,out stop),"touching shell split: "+stop);
        Check(separated.Positions.Count==touchV.Length+2,"duplicate endpoints");
        for(int k=0;k<touchF.Length;k++) Check(separated.Positions[separated.TriangleIndices[k]]==touchV[touchF[k]],"unchanged triangle corners");
        MeshRefiner.ValidateVertexFans(separated.Positions.Count,separated.TriangleIndices.ToArray());
        Check(Math.Abs(SDF_Reconstruction.CheckedVolume(separated)-MeshVolumeGradient.Volume(touchV,touchF,touchV[0]))<1e-10,"split volume");
    }
}
