using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Media3D;

namespace ABE
{
    // Computes a replacement position collection without changing the input mesh.
    public static class ConstrainedTaubinSmoother
    {
        public static Point3DCollection Smooth(IMesh mesh, int iterations = 20, double lambda = 0.5, double mu = -0.53, double maxDisplacement = 0.5)
        {
            if (iterations < 0 || maxDisplacement < 0)
            {
                throw new ArgumentOutOfRangeException();
            }

            // Preserve the original vertex positions.
            Point3D[] original = mesh.Positions.ToArray();

            Point3D[] vertices = mesh.Positions.ToArray();

            // Mesh connectivity remains unchanged.
            HashSet<int>[] neighbours = MeshAdjacency.Build(mesh);

            for (int i = 0; i < iterations; i++)
            {
                // Contraction pass.
                vertices = LaplacianStep(
                    vertices, neighbours, lambda);

                // Expansion pass.
                vertices = LaplacianStep(
                    vertices, neighbours, mu);

                // Apply cumulative displacement constraint.
                ApplyConstraint(
                    vertices, original, maxDisplacement);
            }

            return new Point3DCollection(vertices);
        }
        private static Point3D[] LaplacianStep(Point3D[] vertices, HashSet<int>[] neighbours, double factor)
        {
            var result = new Point3D[vertices.Length];

            for (int i = 0; i < vertices.Length; i++)
            {
                if (neighbours[i].Count == 0)
                {
                    result[i] = vertices[i];
                    continue;
                }

                Vector3D displacement = new Vector3D();

                foreach (int j in neighbours[i])
                {
                    displacement += vertices[j] - vertices[i];
                }

                displacement /= neighbours[i].Count;

                result[i] = vertices[i] + factor * displacement;
            }

            return result;
        }
        private static void ApplyConstraint(Point3D[] vertices, Point3D[] original, double maxDisplacement)
        {
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3D displacement = vertices[i] - original[i];

                double distance = displacement.Length;

                if (distance > maxDisplacement)
                {
                    displacement *= maxDisplacement / distance;

                    vertices[i] = original[i] + displacement;
                }
            }
        }
    }
}
