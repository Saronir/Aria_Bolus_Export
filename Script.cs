using ABE;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    public class Script // This is the script that will be called by Eclipse.
    {
        public Script()
        {

        }

        public void Execute(ScriptContext context)
        {
            if (context.StructureSet == null)
            {
                throw new InvalidOperationException("No structure set selected.");
            }

            var paramConfig = new Param_config(); //Load the parameter configuration from the param_config.xml file

            string patientId = context.Patient.Id; //Get the patient ID
            string bolusId = patientId.Substring(Math.Max(0, patientId.Length - 3));

            foreach (var structure in context.StructureSet.Structures) //Go through all structures in the structure set
            {
                if (!structure.HasSegment) //Check if the structure has a segment, if not, skip it
                {
                    continue;
                }

                var text = structure.Id; // Get the structure ID
                bool proc = text.IndexOf("bolus", StringComparison.OrdinalIgnoreCase) >= 0; //Check if the structure ID contains the word "bolus" (case insensitive)

                if (proc)
                {
                    //extract bolus geometry from ESAPI structure and expose it through the IMesh interface
                    //the mesh properties are copied from the original ESAPI mesh as to not operate on the original mesh, but rather on a copy of it
                    IMesh mesh = new Mesh(structure);

                    string sdfReport = null;
                    double target = 0, volume = 0;
                    switch (paramConfig.Smoothing_Method.ToUpperInvariant())
                    {
                        case "NONE": break;
                        case "LAPLACIAN":
                            mesh.LaplacianSmooth(paramConfig.Smoothing_Iterations, paramConfig.Smoothing_Strength);
                            break;
                        case "TAUBIN":
                            mesh.Constrained_Taubin_Smooth(paramConfig.Smoothing_Iterations, paramConfig.Smoothing_Strength,
                                paramConfig.Expansion_Strength, paramConfig.Max_Displacement);
                            break;
                        case "SDF_DEFORMATION":
                        case "VOLUME_CONSTRAINED_TAUBIN":
                        case "SDF_VCF_HYBRID":
                            string correspondenceReport;
                            try { mesh = CorrespondenceSmoother.Smooth(mesh, paramConfig,
                                paramConfig.Smoothing_Method, out correspondenceReport); }
                            catch (Exception ex) { throw new InvalidOperationException("Structure " + structure.Id + ": " + ex.Message, ex); }
                            System.Windows.MessageBox.Show(structure.Id + "\n" + correspondenceReport, "Experimental correspondence smoothing");
                            break;
                        case "SDF":
                            try { mesh = SDF_Reconstruction.ReconstructForExport(mesh, paramConfig,
                                out sdfReport, out target, out volume); }
                            catch (Exception ex) { throw new InvalidOperationException("Structure " + structure.Id + ": " + ex.Message, ex); }
                            break;
                        default: throw new InvalidDataException("Unknown smoothing_method.");
                    }

                    //prepare the export path by creating a new folder with the current date in the export path specified in the param_config.xml file
                    string basePath = paramConfig.Export_Path;
                    string dateFolder = DateTime.Today.ToString("yyyy-MM-dd");
                    string folderPath = Path.Combine(basePath, dateFolder);
                    Directory.CreateDirectory(folderPath);

                    string path = Path.Combine(folderPath, structure.Id + "_" + bolusId + ".stl");
                    if (sdfReport == null)
                        new STL_Exporter(path, mesh).ExportMeshToSTL();
                    else
                    {
                        var exporter = new SdfStlExport(mesh, paramConfig, target, volume);
                        var written = exporter.Write(path, paramConfig.Sdf_Stl_Format, paramConfig.Sdf_Stl_Max_Error);
                        System.Windows.MessageBox.Show(structure.Id + "\n" + written + "\nSDF before export\n" + sdfReport,
                            "Experimental SDF reconstruction");
                    }
                }
            }
        }
    }
}
