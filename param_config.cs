using System;
using System.IO;
using System.Globalization;
using System.Reflection;
using System.Xml.Linq;

namespace ABE
{
    public interface IParam_config
    {
        string Export_Path { get; }
        string Smoothing_Method { get; }
        int Smoothing_Iterations { get; }
        double Smoothing_Strength { get; }
        double Expansion_Strength { get; }
        double Max_Displacement { get; }
        double Hybrid_Sdf_Weight { get; }
        int Deformation_Projection_Iterations { get; }
        int Deformation_Volume_Iterations { get; }
        double Deformation_Max_Step { get; }
        double Sdf_Voxel_Spacing { get; }
        double Sdf_Cube_Size { get; }
        double Sdf_Gaussian_Sigma { get; }
        bool Sdf_Preserve_Volume { get; }
        double Sdf_Volume_Tolerance { get; }
        double Sdf_Max_Iso_Offset { get; }
        int Sdf_Max_Iterations { get; }
        string Sdf_Volume_Solver { get; }
        double Sdf_Field_Epsilon_Voxels { get; }
        int Sdf_Field_Subsamples { get; }
        int Sdf_Field_Max_Iterations { get; }
        bool Mesh_Auto_Repair { get; }
        double Mesh_Weld_Tolerance { get; }
        bool Mesh_Fill_Holes { get; }
        int Mesh_Max_Hole_Edges { get; }
        double Mesh_Max_Hole_Diameter { get; }
        bool Mesh_Refinement_Enabled { get; }
        double Mesh_Max_Edge_Length { get; }
        int Mesh_Max_Refinement_Passes { get; }
        int Mesh_Max_Triangles { get; }
        bool Mesh_Repair_Nonmanifold { get; }
        int Sdf_Max_Grid_Samples { get; }
    }
    public class Param_config : IParam_config
    {
        public string Export_Path { get; private set; }
        public string Smoothing_Method { get; private set; }
        public int Smoothing_Iterations { get; private set; }
        public double Smoothing_Strength { get; private set; }
        public double Expansion_Strength { get; private set; }
        public double Max_Displacement { get; private set; }
        public double Hybrid_Sdf_Weight { get; private set; }
        public int Deformation_Projection_Iterations { get; private set; }
        public int Deformation_Volume_Iterations { get; private set; }
        public double Deformation_Max_Step { get; private set; }
        public double Sdf_Voxel_Spacing { get; private set; }
        public double Sdf_Cube_Size { get; private set; }
        public double Sdf_Gaussian_Sigma { get; private set; }
        public bool Sdf_Preserve_Volume { get; private set; }
        public double Sdf_Volume_Tolerance { get; private set; }
        public string Sdf_Stl_Format { get; private set; }
        public double Sdf_Stl_Max_Error { get; private set; }
        public double Sdf_Max_Iso_Offset { get; private set; }
        public int Sdf_Max_Iterations { get; private set; }
        public string Sdf_Volume_Solver { get; private set; }
        public double Sdf_Field_Epsilon_Voxels { get; private set; }
        public int Sdf_Field_Subsamples { get; private set; }
        public int Sdf_Field_Max_Iterations { get; private set; }
        // Optional extraction policy. Other IParam_config implementations
        // retain the order-independent default without an interface change.
        public bool Sdf_Mc_Serial_Repair { get; private set; }
        public bool Mesh_Auto_Repair { get; private set; }
        public double Mesh_Weld_Tolerance { get; private set; }
        public bool Mesh_Fill_Holes { get; private set; }
        public int Mesh_Max_Hole_Edges { get; private set; }
        public double Mesh_Max_Hole_Diameter { get; private set; }
        public bool Mesh_Refinement_Enabled { get; private set; }
        public double Mesh_Max_Edge_Length { get; private set; }
        public int Mesh_Max_Refinement_Passes { get; private set; }
        public int Mesh_Max_Triangles { get; private set; }
        public bool Mesh_Repair_Nonmanifold { get; private set; }
        public int Sdf_Max_Grid_Samples { get; private set; }
        public Param_config()
        {
            var path = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "param_config.xml");
            var root = XDocument.Load(path).Root;
            if (root == null || root.Name != "params") throw new InvalidDataException("Expected params root.");
            Export_Path = Get(root, "export_path", null);
            Smoothing_Method = Get(root, "smoothing_method", "SDF");
            Smoothing_Iterations = int.Parse(Get(root, "smoothing_iterations", "100"), CultureInfo.InvariantCulture);
            Smoothing_Strength = double.Parse(Get(root, "smoothing_strength", "0.30"), CultureInfo.InvariantCulture);
            Expansion_Strength = double.Parse(Get(root, "expansion_strength", "-0.31"), CultureInfo.InvariantCulture);
            Max_Displacement = double.Parse(Get(root, "max_displacement", "0.30"), CultureInfo.InvariantCulture);
            Hybrid_Sdf_Weight = double.Parse(Get(root, "hybrid_sdf_weight", "0.25"), CultureInfo.InvariantCulture);
            if (!(Hybrid_Sdf_Weight >= 0 && Hybrid_Sdf_Weight <= 1))
                throw new InvalidDataException("hybrid_sdf_weight must be between 0 and 1.");
            Deformation_Projection_Iterations = int.Parse(Get(root, "deformation_projection_iterations", "8"), CultureInfo.InvariantCulture);
            Deformation_Volume_Iterations = int.Parse(Get(root, "deformation_volume_iterations", "12"), CultureInfo.InvariantCulture);
            Deformation_Max_Step = double.Parse(Get(root, "deformation_max_step", "0.10"), CultureInfo.InvariantCulture);
            if (Deformation_Projection_Iterations < 1 || Deformation_Projection_Iterations > 100 ||
                Deformation_Volume_Iterations < 1 || Deformation_Volume_Iterations > 100 ||
                !(Deformation_Max_Step > 0) || double.IsInfinity(Deformation_Max_Step))
                throw new InvalidDataException("Invalid correspondence deformation settings.");
            Mesh_Refinement_Enabled = bool.Parse(Get(root, "mesh_refinement_enabled", "true"));
            Mesh_Max_Edge_Length = double.Parse(Get(root, "mesh_max_edge_length", "0.5"), CultureInfo.InvariantCulture);
            Mesh_Max_Refinement_Passes = int.Parse(Get(root, "mesh_max_refinement_passes", "6"), CultureInfo.InvariantCulture);
            Mesh_Max_Triangles = int.Parse(Get(root, "mesh_max_triangles", "150000"), CultureInfo.InvariantCulture);
            Mesh_Repair_Nonmanifold = bool.Parse(Get(root, "mesh_repair_nonmanifold", "true"));
            if (!(Mesh_Max_Edge_Length > 0) || double.IsInfinity(Mesh_Max_Edge_Length) ||
                Mesh_Max_Refinement_Passes < 1 || Mesh_Max_Refinement_Passes > 20 ||
                Mesh_Max_Triangles < 4 || Mesh_Max_Triangles > 1000000)
                throw new InvalidDataException("Invalid correspondence mesh refinement settings.");
            Sdf_Voxel_Spacing = double.Parse(Get(root, "sdf_voxel_spacing", "0.50"), CultureInfo.InvariantCulture);
            Sdf_Cube_Size = double.Parse(Get(root, "sdf_cube_size", "0.50"), CultureInfo.InvariantCulture);
            Sdf_Gaussian_Sigma = double.Parse(Get(root, "sdf_gaussian_sigma", "0.50"), CultureInfo.InvariantCulture);
            Sdf_Preserve_Volume = bool.Parse(Get(root, "sdf_preserve_volume", "true"));
            Sdf_Volume_Tolerance = double.Parse(Get(root, "sdf_volume_tolerance", "0.001"), CultureInfo.InvariantCulture);
            // Old deployments without the format setting retain their ASCII output.
            Sdf_Stl_Format = Get(root, "sdf_stl_format", "ASCII").ToUpperInvariant();
            Sdf_Stl_Max_Error = double.Parse(Get(root, "sdf_stl_max_error_mm", "0"), CultureInfo.InvariantCulture);
            if (Sdf_Stl_Format != "ASCII" && Sdf_Stl_Format != "BINARY")
                throw new InvalidDataException("sdf_stl_format must be ASCII or BINARY.");
            if (!(Sdf_Stl_Max_Error >= 0 && Sdf_Stl_Max_Error <= 0.5))
                throw new InvalidDataException("sdf_stl_max_error_mm must be between 0 and 0.5.");
            Sdf_Max_Iso_Offset = double.Parse(Get(root, "sdf_max_iso_offset", "0.50"), CultureInfo.InvariantCulture);
            Sdf_Max_Iterations = int.Parse(Get(root, "sdf_max_iterations", "20"), CultureInfo.InvariantCulture);
            // Legacy configurations retain the original solver unless explicitly enabled.
            Sdf_Volume_Solver = Get(root, "sdf_volume_solver", "MESH").ToUpperInvariant();
            Sdf_Field_Epsilon_Voxels = double.Parse(Get(root, "sdf_field_epsilon_voxels", "1.0"), CultureInfo.InvariantCulture);
            Sdf_Field_Subsamples = int.Parse(Get(root, "sdf_field_subsamples", "1"), CultureInfo.InvariantCulture);
            Sdf_Field_Max_Iterations = int.Parse(Get(root, "sdf_field_max_iterations", "12"), CultureInfo.InvariantCulture);
            if ((Sdf_Volume_Solver != "MESH" && Sdf_Volume_Solver != "HYBRID") ||
                !(Sdf_Field_Epsilon_Voxels >= 0.1 && Sdf_Field_Epsilon_Voxels <= 2.0) ||
                Sdf_Field_Subsamples < 1 || Sdf_Field_Subsamples > 3 ||
                Sdf_Field_Max_Iterations < 1 || Sdf_Field_Max_Iterations > 100)
                throw new InvalidDataException("Invalid SDF field volume solver settings.");
            Sdf_Max_Grid_Samples = int.Parse(Get(root, "sdf_max_grid_samples", "30000000"), CultureInfo.InvariantCulture);
            Sdf_Mc_Serial_Repair = bool.Parse(Get(root, "sdf_mc_serial_repair", "false"));
            Mesh_Auto_Repair = bool.Parse(Get(root, "mesh_auto_repair", "true"));
            Mesh_Weld_Tolerance = double.Parse(Get(root, "mesh_weld_tolerance", "0.0001"), CultureInfo.InvariantCulture);
            Mesh_Fill_Holes = bool.Parse(Get(root, "mesh_fill_holes", "true"));
            Mesh_Max_Hole_Edges = int.Parse(Get(root, "mesh_max_hole_edges", "10"), CultureInfo.InvariantCulture);
            Mesh_Max_Hole_Diameter = double.Parse(Get(root, "mesh_max_hole_diameter", "0.5"), CultureInfo.InvariantCulture);
            if (!(Mesh_Weld_Tolerance >= 0 && Mesh_Weld_Tolerance <= 0.01) ||
                Mesh_Max_Hole_Edges < 3 || !(Mesh_Max_Hole_Diameter > 0) || double.IsInfinity(Mesh_Max_Hole_Diameter))
                throw new InvalidDataException("Invalid mesh repair settings.");
            if (!(Sdf_Volume_Tolerance > 0 && Sdf_Volume_Tolerance < 1))
                throw new InvalidDataException("sdf_volume_tolerance must be between 0 and 1.");
            if (!Directory.Exists(Export_Path)) throw new DirectoryNotFoundException(Export_Path);
            if (Smoothing_Iterations < 0 || !(Smoothing_Strength >= 0 && Smoothing_Strength <= 1) ||
                !(Expansion_Strength <= 0 && Expansion_Strength >= -1) || !(Max_Displacement >= 0) ||
                double.IsInfinity(Max_Displacement)) throw new InvalidDataException("Invalid mesh smoothing parameters.");
        }
        private static string Get(XElement root, string name, string fallback)
        {
            string value = (string)root.Element(name);
            if (string.IsNullOrWhiteSpace(value)) value = fallback;
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Missing parameter: " + name);
            return value.Trim();
        }
    }
}
