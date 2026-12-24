using System;
using VMS.TPS.Common.Model.API;
using System.Windows.Media.Media3D;
using System.Windows.Media;

namespace ABE
{
    public interface IMesh
    {
        Point3DCollection Positions { get; }
        Int32Collection TriangleIndices { get; }
        void LaplacianSmooth(int iterations = 2, double lambda = 0.2);
        void Constrained_Taubin_Smooth( int iterations = 20, double lambda = 0.5, double mu = -0.53, double maxDisplacement = 0.5);
    }
    public class Mesh : IMesh
    {
        public Mesh(Structure structure)
        {
            if (structure == null)
            {
                throw new ArgumentNullException("structure");
            }
            if (!structure.HasSegment)
            {
                throw new ArgumentException("Structure does not have a segment.");
            }
            var mesh = structure.MeshGeometry; //origional mesh from ESAPI
            Positions = new Point3DCollection(mesh.Positions); //copy the positions from the ESAPI mesh to the new mesh to be smoothed
            TriangleIndices = new Int32Collection(mesh.TriangleIndices); //copy the triangle indices from the ESAPI mesh to the new mesh to be smoothed
        }
        public Mesh(Point3DCollection positions, Int32Collection indices)
        {
            Positions = new Point3DCollection(positions);
            TriangleIndices = new Int32Collection(indices);
        }
        // Bulk construction for freshly extracted surfaces. Both WPF collections
        // own their contents, as in the public copying constructor.
        internal Mesh(Point3D[] positions, int[] indices)
        {
            Positions = new Point3DCollection(positions);
            TriangleIndices = new Int32Collection(indices);
        }
        public Point3DCollection Positions { get; private set; }
        public Int32Collection TriangleIndices { get; private set; }

        // Compatibility methods: numerical algorithms live in separate classes.
        public void LaplacianSmooth(int iterations, double lambda)
        {
            LaplacianSmoother.Smooth(this, iterations, lambda);
        }

        public void Constrained_Taubin_Smooth(int iterations, double lambda, double mu, double maxDisplacement)
        {
            Positions = ConstrainedTaubinSmoother.Smooth(this, iterations, lambda, mu, maxDisplacement);
        }
    }
}
