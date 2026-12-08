using System.Collections.Generic;

namespace ABE
{
    // Build the unique one-ring vertex neighbors from indexed triangles.
    internal static class MeshAdjacency
    {
        internal static HashSet<int>[] Build(IMesh mesh)
        {
            int count = mesh.Positions.Count;

            var neighbours = new HashSet<int>[count];

            for (int i = 0; i < count; i++)
            {
                neighbours[i] = new HashSet<int>();
            }
            for (int i = 0; i < mesh.TriangleIndices.Count; i += 3)
            {
                int a = mesh.TriangleIndices[i];
                int b = mesh.TriangleIndices[i + 1];
                int c = mesh.TriangleIndices[i + 2];

                neighbours[a].Add(b);
                neighbours[a].Add(c);

                neighbours[b].Add(a);
                neighbours[b].Add(c);

                neighbours[c].Add(a);
                neighbours[c].Add(b);
            }

            return neighbours;
        }
    }
}
