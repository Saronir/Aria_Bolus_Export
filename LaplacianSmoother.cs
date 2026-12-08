using System.Windows.Media.Media3D;

namespace ABE
{
    // Updates the supplied mesh positions; triangle connectivity is unchanged.
    public static class LaplacianSmoother
    {
        public static void Smooth(IMesh mesh, int iterations = 2, double lambda = 0.2)
        {
            int n = mesh.Positions.Count;
            var neighbors = MeshAdjacency.Build(mesh);

            // Iterative Laplacian smoothing
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                var newPositions = new Point3D[n];

                for (int i = 0; i < n; i++)
                {
                    Point3D p = mesh.Positions[i];

                    if (neighbors[i].Count == 0)
                    {
                        newPositions[i] = p;
                        continue;
                    }

                    double x = 0, y = 0, z = 0;

                    foreach (int j in neighbors[i])
                    {
                        x += mesh.Positions[j].X;
                        y += mesh.Positions[j].Y;
                        z += mesh.Positions[j].Z;
                    }

                    double count = neighbors[i].Count;

                    newPositions[i] = new Point3D(
                        p.X + lambda * (x / count - p.X),
                        p.Y + lambda * (y / count - p.Y),
                        p.Z + lambda * (z / count - p.Z)
                    );
                }

                for (int i = 0; i < n; i++)
                    mesh.Positions[i] = newPositions[i];
            }
        }
    }
}
