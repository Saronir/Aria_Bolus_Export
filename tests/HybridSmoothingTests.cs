using System;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ABE;

// Optional native test: include temporarily in the project and call Run()
// on a non-clinical installation. Not part of the production entry point.
internal static class HybridSmoothingTests
{
    static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
    static void Equal(Point3D[] a, Point3D[] b, string label)
    {
        Check(a.Length == b.Length && a.Zip(b,(x,y)=>(x-y).Length).All(d=>d<1e-12),label);
    }
    public static void Run()
    {
        var anchors = new[] { new Point3D(50,-110,-25), new Point3D(52,-110,-25),
            new Point3D(50.1,-109,-25), new Point3D(50,-110,-24) };
        int[] faces = {0,2,1,0,1,3,0,3,2,1,2,3};
        var mesh = new Mesh(new Point3DCollection(anchors),new Int32Collection(faces));
        const double r=0.30;
        var initial=anchors.Select(x=>x+new Vector3D(.25,0,0)).ToArray();
        var snapshot=(Point3D[])initial.Clone();
        var zero=ConstrainedTaubinSmoother.SmoothFrom(mesh,initial,0,.30,-.31,r).ToArray();
        Equal(zero,initial,"zero pairs must preserve seed");
        var baseResult=ConstrainedTaubinSmoother.Smooth(mesh,20,.30,-.31,r).ToArray();
        var zeroWeight=ConstrainedTaubinSmoother.SmoothFrom(mesh,anchors,20,.30,-.31,r).ToArray();
        Equal(baseResult,zeroWeight,"zero-weight endpoint");
        var moved=ConstrainedTaubinSmoother.SmoothFrom(mesh,initial,20,.30,-.31,r).ToArray();
        Check(CorrespondenceGeometry.Within(anchors,moved,r+1e-12),"fixed anchor bound");
        Check(moved.Zip(baseResult,(x,y)=>(x-y).Length).Any(d=>d>1e-5),"relaxation used seed, not anchors");
        Equal(mesh.Positions.ToArray(),anchors,"reference unchanged");
        Equal(initial,snapshot,"seed unchanged");
        var outside=anchors.Select(x=>x+new Vector3D(.6,0,0)).ToArray();
        Check(CorrespondenceGeometry.Within(anchors,ConstrainedTaubinSmoother.SmoothFrom(mesh,outside,0,.30,-.31,r).ToArray(),r+1e-12),"zero-pair initial clamp");
        Check(mesh.TriangleIndices.SequenceEqual(faces),"topology unchanged");
        Console.WriteLine("Hybrid anchored Taubin tests passed.");
    }
}
