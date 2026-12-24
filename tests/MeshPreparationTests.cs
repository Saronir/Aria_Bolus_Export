using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Media.Media3D;
using ABE;

// Exercise both acceptance and rejection paths. A correct volume alone cannot
// detect balanced edges reused by four faces, or a changed welding tie break.
internal static class MeshPreparationTests
{
    private static void Check(bool pass, string label)
    {
        if (!pass) throw new Exception("Mesh preparation failed " + label);
    }

    private static void Reject(Point3D[] vertices, int[] indices, string expected)
    {
        try { SDF_Reconstruction.CheckedVolume(new Mesh(vertices,indices)); }
        catch (InvalidOperationException e) when (e.Message.Contains(expected)) { return; }
        throw new Exception("Mesh validation accepted " + expected);
    }

    private static void Fan()
    {
        // Force the high-valence overflow path at both poles.
        const int n = 64;
        var v = new List<Point3D> { new Point3D(0,0,1), new Point3D(0,0,-1) };
        var f = new List<int>();
        for (int i = 0; i < n; ++i)
        {
            double angle = 2*Math.PI*i/n;
            v.Add(new Point3D(Math.Cos(angle),Math.Sin(angle),0));
            int a = 2+i, b = 2+(i+1)%n;
            f.AddRange(new[] { 0,a,b, 1,b,a });
        }
        double volume = SDF_Reconstruction.CheckedVolume(new Mesh(v.ToArray(),f.ToArray()));
        Check(Math.Abs(volume - n*Math.Sin(2*Math.PI/n)/3) < 1e-12, "high valence");
        Reject(v.ToArray(), f.Concat(f).ToArray(), "nonmanifold=192");
    }

    private static void Weld(Point3D[] vertices, double tolerance, params int[] expected)
    {
        var indices = Enumerable.Range(0, vertices.Length).ToArray();
        var mesh = new Mesh(vertices, indices);
        var method = typeof(SDF_Reconstruction).GetMethod("Weld", BindingFlags.NonPublic | BindingFlags.Static);
        var result = (IMesh)method.Invoke(null, new object[] { mesh, tolerance });
        Check(result.TriangleIndices.SequenceEqual(expected), "weld mapping");
        for (int i = 0; i < result.Positions.Count; ++i)
            Check(result.Positions[i] == vertices[Array.IndexOf(expected,i)], "representative moved");
        Check(mesh.Positions.SequenceEqual(vertices) && mesh.TriangleIndices.SequenceEqual(indices), "source mutated");
    }

    private static void Cap(int[] faces)
    {
        // Clean a repeated-index face first. The failed validation then provides
        // the ordered boundary for a triangular cap without any welding.
        var vertices = new[] { new Point3D(), new Point3D(0.125,0,0), new Point3D(0,0.125,0), new Point3D(0,0,0.125) };
        var raw = new Mesh(vertices, new[] { 1,1,0 }.Concat(faces.Take(9)).ToArray());
        var p = new Param_config();
        typeof(Param_config).GetProperty("Mesh_Auto_Repair").SetValue(p,true);
        typeof(Param_config).GetProperty("Mesh_Fill_Holes").SetValue(p,true);
        typeof(Param_config).GetProperty("Mesh_Max_Hole_Diameter").SetValue(p,0.5);
        var method = typeof(SDF_Reconstruction).GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static);
        object[] args = { raw, p, "test", 0, 0, 0, 0, false, 0.0 };
        var result = (IMesh)method.Invoke(null, args);
        Check(result.TriangleIndices.SequenceEqual(faces) && result.Positions.SequenceEqual(vertices), "cap geometry");
        Check((int)args[3] == 1 && (int)args[4] == 1 && (int)args[5] == 0 && (int)args[6] == 0, "repair counts");
    }

    public static void Run()
    {
        var v = new[] { new Point3D(42,-9,6), new Point3D(43,-9,6), new Point3D(42,-8,6), new Point3D(42,-9,7) };
        int[] f = { 0,2,1, 0,1,3, 0,3,2, 1,2,3 };
        Check(SDF_Reconstruction.CheckedVolume(new Mesh(v,f)) == 1.0/6, "translated volume");
        Check(SDF_Reconstruction.CheckedVolume(new Mesh(v,f.Reverse().ToArray())) == -1.0/6, "winding");
        Reject(v, f.Take(9).ToArray(), "open=3");
        Reject(v, new[] { 0,1,2 }.Concat(f.Skip(3)).ToArray(), "inconsistent orientation=3");
        Reject(v, f.Concat(f).ToArray(), "nonmanifold=6");
        Reject(v, new[] { 0,0,1 }, "Degenerate");
        Reject(v, new[] { -1,0,1 }, "out of range");
        Reject(v, new[] { 0,1,4 }, "out of range");
        Reject(v.Concat(new[] { new Point3D(double.NaN,0,0) }).ToArray(), f, "Invalid vertex");
        Fan();
        Cap(f);

        const double t = 1.0/128;
        // Equal distance across cells selects the last cell in z/y/x order,
        // even when its representative was inserted first.
        Weld(new[] { new Point3D(0,0,t), new Point3D(0,0,-t), new Point3D() }, t, 0,1,0);
        // Equal distance inside a single cell selects its newest representative.
        Weld(new[] { new Point3D(), new Point3D(.75*t,.75*t,0), new Point3D(.375*t,.375*t,0) }, t, 0,1,1);
        Weld(new[] { new Point3D(-8.25*t,0,0), new Point3D(-7.5*t,0,0), new Point3D(-7*t,0,0) }, t, 0,0,1);
        Weld(new[] { new Point3D(0,0,0), new Point3D(-0.0,0,0), new Point3D(double.Epsilon,0,0) }, 0, 0,0,1);
        Console.WriteLine("Mesh preparation, incidence, caps and weld ties passed.");
    }
}
