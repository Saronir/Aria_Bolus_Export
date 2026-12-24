using ABE;
using g3;

// Force an actual near-isovalue triangle during extraction, without ever
// modifying a generated vertex or face. This is a scalar-field stress test.
internal static class FallbackField
{
    internal static BoundedImplicitFunction3d Create()
    {
        var grid = new DenseGrid3f(370, 140, 259, 0.25f);
        // The 352 by 8 by 191 inside nodes give 286,300 raw triangles.
        // On the upper 148 nodes of the +X, -Y edge, the crossing rule
        // places two vertices within a micrometre of the same lattice node.
        // The final corner has a third crossing, forming a tiny triangle.
        for (int z = 34; z < 225; z++)
        for (int y = 66; y < 74; y++)
        for (int x = 9; x < 361; x++)
            grid[x,y,z] = x == 360 && y == 66 && z >= 77 ? -1e-6f : -0.25f;
        var dense = new DenseGridTrilinearImplicit(grid, new Vector3d(-92.5,-35,-64.5), 0.5);
        return AlignedExtractionField.Create(dense, 0.5, 9, 66, 34, 360, 73, 224);
    }
}
