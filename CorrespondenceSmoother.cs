using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ABE
{
    // Shared acceptance path for SDF_DEFORMATION, VOLUME_CONSTRAINED_TAUBIN and SDF_VCF_HYBRID.
    // Geometry-preserving preparation establishes fixed anchors before smoothing.
    public static class CorrespondenceSmoother
    {
        public static IMesh Smooth(IMesh source,IParam_config p,bool useSdf,out string report)
        {
            return Smooth(source,p,useSdf?"SDF_DEFORMATION":"VOLUME_CONSTRAINED_TAUBIN",out report);
        }

        public static IMesh Smooth(IMesh source,IParam_config p,string method,out string report)
        {
            method=method.ToUpperInvariant();
            bool hybrid=method=="SDF_VCF_HYBRID";
            bool useSdf=method=="SDF_DEFORMATION" || hybrid;
            bool useTaubin=method=="VOLUME_CONSTRAINED_TAUBIN" || hybrid;
            if(!useSdf && !useTaubin) throw new ArgumentException("Unknown correspondence mode.");
            double sdfWeight=hybrid?p.Hybrid_Sdf_Weight:1.0;
            if(!(sdfWeight>=0 && sdfWeight<=1)) throw new ArgumentException("Invalid hybrid SDF weight.");
            var timer=Stopwatch.StartNew();
            var prep=MeshRefiner.Prepare(source,p);
            double target=prep.TargetVolume;
            var reference=prep.Refined;
            var original=reference.Positions.ToArray(); var faces=reference.TriangleIndices.ToArray();
            double limit=p.Max_Displacement;
            // Leave numerical headroom below the hard, physical maximum; no sampled SDF margin.
            double radius=Math.Max(0,limit-Math.Min(1e-8,limit*1e-5));
            if(!TrilinearField.Finite(limit)||limit<0 || !TrilinearField.Finite(p.Sdf_Volume_Tolerance) ||
                p.Sdf_Volume_Tolerance<=0||p.Sdf_Volume_Tolerance>=1)
                throw new InvalidOperationException("Invalid correspondence constraints.");
            double inputSeconds=timer.Elapsed.TotalSeconds;
            timer.Restart();
            double sdfSeconds=0,filterSeconds=0,conversionSeconds=0; string grid="not used";
            int stalled=0;
            Point3D[] desired=(Point3D[])original.Clone();
            double seedVolume=target, seedRms=0, taubinSeconds=0;
            bool runSdf=radius>0 && useSdf && sdfWeight>0 && p.Sdf_Gaussian_Sigma!=0;
            bool runTaubin=radius>0 && useTaubin && p.Smoothing_Iterations>0;
            if(runSdf)
            {
                // One field from the coarse geometry; project the refined vertices.
                var field=SmoothedDistanceField.Create(prep.Coarse,target,p,p.Sdf_Voxel_Spacing,radius,0,false);
                sdfSeconds=field.SdfSeconds; filterSeconds=field.FilterSeconds; conversionSeconds=field.ConversionSeconds;
                grid=$"{field.Nx} x {field.Ny} x {field.Nz}";
                desired=SdfVertexDeformation.Smooth(original,faces,field,radius,
                    p.Deformation_Max_Step,p.Deformation_Projection_Iterations,out stalled);
                if(hybrid && sdfWeight!=1.0)
                    desired=CorrespondenceGeometry.Blend(original,desired,sdfWeight);
            }
            if(hybrid)
            {
                seedVolume=MeshVolumeGradient.Volume(desired,faces,original[0]);
                seedRms=Rms(original,desired);
            }
            if(runTaubin)
            {
                var relaxTimer=Stopwatch.StartNew();
                // Relax the CURRENT positions, but clamp to the pre-SDF reference.
                desired=ConstrainedTaubinSmoother.SmoothFrom(reference,desired,p.Smoothing_Iterations,
                    p.Smoothing_Strength,p.Expansion_Strength,radius).ToArray();
                taubinSeconds=relaxTimer.Elapsed.TotalSeconds;
            }
            for(int i=0;i<desired.Length;i++) desired[i]=CorrespondenceGeometry.Clamp(original[i],desired[i],radius);
            double smoothingSeconds=timer.Elapsed.TotalSeconds;
            double desiredVolume=MeshVolumeGradient.Volume(desired,faces,original[0]);
            double requestedRms=Rms(original,desired);
            timer.Restart();
            int steps; double retained; bool fallback;
            var result=CorrespondenceVolumeCorrector.Correct(original,desired,faces,radius,
                p.Deformation_Max_Step,target,p.Sdf_Volume_Tolerance,p.Deformation_Volume_Iterations,
                out steps,out retained,out fallback);
            double volumeSeconds=timer.Elapsed.TotalSeconds;
            timer.Restart();
            // Connectivity is exactly the same; only a global winding reversal may be needed.
            if(!CorrespondenceGeometry.Within(original,result,limit)||
               !CorrespondenceGeometry.SafeFaces(original,result,faces)||
               !CorrespondenceGeometry.DistinctUsedVertices(result,faces))
                throw new InvalidOperationException("Final correspondence constraints failed. No STL exported.");
            IMesh output=new Mesh(new Point3DCollection(result),new Int32Collection(faces));
            double finalVolume=SDF_Reconstruction.CheckedVolume(output);
            if(Math.Abs(finalVolume-target)/Math.Abs(target)>p.Sdf_Volume_Tolerance || Math.Sign(finalVolume)!=Math.Sign(target))
                throw new InvalidOperationException("Final volume outside tolerance. No STL exported.");
            if(finalVolume<0)
                for(int k=0;k<output.TriangleIndices.Count;k+=3)
                { int t=output.TriangleIndices[k+1]; output.TriangleIndices[k+1]=output.TriangleIndices[k+2]; output.TriangleIndices[k+2]=t; }
            double max=0; int moved=0;
            for(int i=0;i<result.Length;i++)
            { double d=(result[i]-original[i]).Length; max=Math.Max(max,d); if(d>1e-8) moved++; }
            double rms=Rms(original,result);
            double finalSeconds=timer.Elapsed.TotalSeconds;
            report=FormattableString.Invariant($"Correspondence solver v3: {method}\nRaw triangles: {source.TriangleIndices.Count/3}; reference vertices: {original.Length}; triangles: {faces.Length/3} (fixed after preparation)\nRefinement: {prep.Passes} passes; {prep.Stop}; max edge {prep.MaxEdgeBefore:F4} -> {prep.MaxEdgeAfter:F4} mm; min triangle quality {prep.MinQualityBefore:F5} -> {prep.MinQualityAfter:F5}\nShell separation: {prep.DuplicatedVertices} duplicated vertex IDs\nOriginal volume: {Math.Abs(target)/1000:F6} cm³; output: {Math.Abs(finalVolume)/1000:F6} cm³\nInitial desired volume error: {100*(desiredVolume-target)/target:F6}%; final: {100*(finalVolume-target)/target:F6}%\nMaximum corresponding vertex displacement: {max:G9} mm; hard limit: {limit:G9} mm\nSymmetric Hausdorff upper bound: {max:G9} mm (corresponding triangles, not a sampled estimate)\nMoved vertices: {moved}; RMS displacement: {rms:G6} mm (desired {requestedRms:G6} mm)\nVolume gradient steps: {steps}; blend fallback: {fallback}; retained blend fraction: {retained:G6} (1 if no fallback)\nSDF grid: {grid}; projection stops at constraint / small gradient / no improvement: {stalled}\nTiming: input {inputSeconds:F3}s; candidate {smoothingSeconds:F3}s (DMesh conversion {conversionSeconds:F3}s; grid {sdfSeconds:F3}s; Gaussian + grid copy {filterSeconds:F3}s); volume {volumeSeconds:F3}s; final {finalSeconds:F3}s\nMarching Cubes extractions: 0; no nearest-triangle correction; subdivision performed once before smoothing.\nExperimental: local thickness, contact and global self-intersections are not validated.");
            if(hybrid)
                report+=FormattableString.Invariant($"\nHybrid: SDF weight {sdfWeight:G6}; SDF stage active: {runSdf}; Taubin pairs: {(runTaubin?p.Smoothing_Iterations:0)}; Taubin time {taubinSeconds:F3}s\nWeighted SDF seed: volume error {100*(seedVolume-target)/target:F6}%; RMS displacement {seedRms:G6} mm\nVolume correction occurs once after both stages; all displacements use the same refined anchors.");
            if(p.Mesh_Refinement_Enabled && prep.Stop!="edge target reached") report+="\nWARNING: Refinement stopped at a budget cap before reaching the requested edge length.";
            if(prep.DuplicatedVertices>0) report+="\nWARNING: Indexed shells were separated without changing geometry; inspect physical separation and intersections independently.";
            if(moved==0) report+="\nWARNING: No meaningful vertex movement; smoothing did not change the mesh.";
            if(fallback) report+="\nWARNING: Smoothing amplitude reduced to satisfy the constraints; inspect the resulting geometry.";
            return output;
        }
        private static double Rms(Point3D[] original,Point3D[] current)
        {
            double sum=0; for(int i=0;i<original.Length;i++) sum+=(current[i]-original[i]).LengthSquared;
            return Math.Sqrt(sum/original.Length);
        }
    }
}
