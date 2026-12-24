// Optional maintenance tool. Compile with geometry3Sharp 1.0.324 and redirect
// stdout to MarchingCubesCases.cs. No private API or reflection is required.
using System;
using System.Collections.Generic;
using g3;

internal sealed class GenerateCubeCases : ImplicitFunction3d
{
    private int mask;
    public double Value(ref Vector3d p)
    {
        int corner = (int)p.x + 2 * (int)p.y + 4 * (int)p.z;
        return (mask & (1 << corner)) != 0 ? -1 : 1;
    }

    private static int Edge(Vector3d p)
    {
        // With +/-1 samples, all intersections are at edge midpoints.
        int axis = p.x == .5 ? 0 : p.y == .5 ? 1 : p.z == .5 ? 2 : -1;
        if (axis < 0) throw new Exception("Expected an edge midpoint.");
        return 3 * ((int)p.x + 2 * (int)p.y + 4 * (int)p.z) + axis;
    }

    public static void Main()
    {
        var field = new GenerateCubeCases();
        var mc = new MarchingCubes { Implicit = field, Bounds = new AxisAlignedBox3d(0,0,0,.5,.5,.5),
                                     CubeSize = 1, ParallelCompute = false };
        Console.WriteLine(@"// Generated from geometry3Sharp 1.0.324 by tests/GenerateCubeCases.cs.
// Each case lists wound triangle triples. Corner = x + 2*y + 4*z.
// Edge code = 3*lowerCorner + axis (X=0, Y=1, Z=2).
namespace ABE
{
    internal static class MarchingCubesCases
    {
        internal static readonly byte[][] Triangles =
        {");
        for (int i = 0; i < 256; ++i)
        {
            field.mask = i;
            mc.Generate();
            var codes = new List<int>();
            foreach (int id in mc.Mesh.TriangleIndices())
            {
                Index3i tri = mc.Mesh.GetTriangle(id);
                codes.Add(Edge(mc.Mesh.GetVertex(tri.a)));
                codes.Add(Edge(mc.Mesh.GetVertex(tri.b)));
                codes.Add(Edge(mc.Mesh.GetVertex(tri.c)));
            }
            Console.WriteLine("            new byte[] {{ {0} }}, // {1:X2}", string.Join(", ", codes), i);
        }
        Console.WriteLine(@"        };
    }
}");
    }
}
