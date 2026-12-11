using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ABE
{
    // Conforming edge subdivision only: every child is contained in its parent face.
    // No welding, vertex relocation, hole filling, or flips across original faces.
    internal static class MeshRefiner
    {
        internal sealed class Result
        {
            public IMesh Coarse, Refined;
            public double TargetVolume, MaxEdgeBefore, MaxEdgeAfter, MinQualityBefore, MinQualityAfter;
            public int Passes, DuplicatedVertices;
            public string Stop;
        }
        private static long Key(int a,int b) { return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b); }
        private static bool Finite(double x) { return !double.IsNaN(x)&&!double.IsInfinity(x); }
        public static Result Prepare(IMesh source,IParam_config p)
        {
            var v=source.Positions.ToArray(); var f=source.TriangleIndices.ToArray();
            ValidateBasic(v,f);
            if(!CorrespondenceGeometry.DistinctUsedVertices(v,f))
                throw new InvalidOperationException("Raw mesh has coincident used vertices; not repaired by correspondence preparation.");
            double target=MeshVolumeGradient.Volume(v,f,v[0]);
            if(!Finite(target)||Math.Abs(target)<1e-12) throw new InvalidOperationException("Invalid original signed volume.");
            IMesh coarse=source; int duplicated=0;
            try { SDF_Reconstruction.CheckedVolume(source); }
            catch(InvalidOperationException ex)
            {
                if(!p.Mesh_Repair_Nonmanifold) throw;
                string status;
                if(!SDF_Reconstruction.TrySplitTouchingShells(source,out coarse,out status))
                    throw new InvalidOperationException(ex.Message+" Geometry-preserving shell separation refused: "+status);
                duplicated=coarse.Positions.Count-source.Positions.Count;
                // The existing splitter must preserve EVERY face corner and winding.
                if(coarse.TriangleIndices.Count!=f.Length) throw new InvalidOperationException("Shell separation changed face count.");
                for(int i=0;i<f.Length;i++)
                    if(coarse.Positions[coarse.TriangleIndices[i]]!=v[f[i]])
                        throw new InvalidOperationException("Shell separation changed face geometry.");
            }
            var cv=coarse.Positions.ToArray(); var cf=coarse.TriangleIndices.ToArray();
            ValidateVertexFans(cv.Length,cf);
            var result=new Result {Coarse=coarse,Refined=coarse,TargetVolume=target,DuplicatedVertices=duplicated,
                MaxEdgeBefore=MaxEdge(cv,cf),MinQualityBefore=MinQuality(cv,cf),Stop="disabled"};
            if(p.Mesh_Refinement_Enabled)
            {
                if(cf.Length/3>p.Mesh_Max_Triangles) throw new InvalidOperationException("Input exceeds correspondence refinement triangle cap.");
                Point3D[] nextV; int[] nextF;
                result.Stop="pass cap reached";
                for(int i=0;i<p.Mesh_Max_Refinement_Passes;i++)
                {
                    string stop;
                    if(!TryPass(cv,cf,p.Mesh_Max_Edge_Length,p.Mesh_Max_Triangles,out nextV,out nextF,out stop))
                    { result.Stop=stop; break; }
                    cv=nextV; cf=nextF; result.Passes++;
                }
                if(MaxEdge(cv,cf)<=p.Mesh_Max_Edge_Length*(1+1e-12)) result.Stop="edge target reached";
                if(result.Passes>0) result.Refined=new Mesh(new Point3DCollection(cv),new Int32Collection(cf));
            }
            ValidateVertexFans(cv.Length,cf);
            double checkedVolume=SDF_Reconstruction.CheckedVolume(result.Refined);
            double refinedVolume=MeshVolumeGradient.Volume(cv,cf,v[0]);
            // Roundoff check, not a permissive geometry/volume error allowance.
            double epsilon=1e-9*Math.Max(1,Math.Abs(target));
            if(!Finite(refinedVolume)||Math.Abs(checkedVolume-target)>epsilon || Math.Abs(refinedVolume-target)>epsilon)
                throw new InvalidOperationException("Preparation failed geometry-preserving volume consistency check.");
            result.MaxEdgeAfter=MaxEdge(cv,cf); result.MinQualityAfter=MinQuality(cv,cf);
            return result;
        }
        private static void ValidateBasic(Point3D[] v,int[] f)
        {
            if(v.Length==0||f.Length==0||f.Length%3!=0) throw new InvalidOperationException("Empty or malformed mesh.");
            foreach(var p in v) if(!Finite(p.X)||!Finite(p.Y)||!Finite(p.Z)) throw new InvalidOperationException("Invalid vertex.");
            for(int i=0;i<f.Length;i+=3)
            {
                int a=f[i],b=f[i+1],c=f[i+2];
                if((uint)a>=(uint)v.Length||(uint)b>=(uint)v.Length||(uint)c>=(uint)v.Length||a==b||b==c||c==a||
                   !(Vector3D.CrossProduct(v[b]-v[a],v[c]-v[a]).LengthSquared>1e-24))
                    throw new InvalidOperationException("Malformed or degenerate original face; no geometry-changing repair allowed.");
            }
        }
        // Closed edge checks alone do not detect a vertex with two disconnected fans.
        internal static void ValidateVertexFans(int count,int[] faces)
        {
            var links=new Dictionary<int,int>[count];
            for(int k=0;k<faces.Length;k+=3) for(int j=0;j<3;j++)
            {
                int a=faces[k+j],b=faces[k+(j+1)%3],c=faces[k+(j+2)%3];
                if(links[a]==null) links[a]=new Dictionary<int,int>();
                if(links[a].ContainsKey(b)) throw new InvalidOperationException("Invalid oriented vertex fan at "+a);
                links[a].Add(b,c);
            }
            for(int i=0;i<count;i++)
            {
                var link=links[i]; if(link==null) continue;
                int start=link.Keys.First(), current=start, visited=0;
                do
                {
                    int next;
                    if(!link.TryGetValue(current,out next)||++visited>link.Count)
                        throw new InvalidOperationException("Open or branched vertex fan at "+i);
                    current=next;
                } while(current!=start);
                if(visited!=link.Count) throw new InvalidOperationException("Disconnected vertex fans at "+i);
            }
        }
        // All marked edges receive exactly one shared midpoint. A pass is atomic:
        // never partially split when the triangle budget is exhausted.
        internal static bool TryPass(Point3D[] v,int[] f,double maxEdge,int maxFaces,
            out Point3D[] outputV,out int[] outputF,out string stop)
        {
            outputV=v; outputF=f;
            var mid=new Dictionary<long,int>(SDF_Reconstruction.EdgeKeyComparer.Instance); double threshold=maxEdge*(1+1e-12);
            for(int k=0;k<f.Length;k+=3) for(int j=0;j<3;j++)
            {
                int a=f[k+j],b=f[k+(j+1)%3];
                if((v[a]-v[b]).Length>threshold) mid[Key(a,b)]=-1;
            }
            if(mid.Count==0) { stop="edge target reached"; return false; }
            long newFaces=f.Length/3;
            for(int k=0;k<f.Length;k+=3) for(int j=0;j<3;j++)
                if(mid.ContainsKey(Key(f[k+j],f[k+(j+1)%3]))) newFaces++;
            if(newFaces>maxFaces || newFaces>int.MaxValue/3)
            { stop="triangle cap would be exceeded by next complete pass"; return false; }
            var points=new List<Point3D>(v.Length+mid.Count); points.AddRange(v);
            // Sorted keys give deterministic midpoint IDs, independent of dictionary ordering.
            foreach(long key in mid.Keys.OrderBy(x=>x).ToArray())
            {
                int a=(int)(key>>32),b=(int)(uint)key;
                mid[key]=points.Count; points.Add(v[a]+(v[b]-v[a])*0.5);
            }
            var indices=new List<int>((int)newFaces*3);
            for(int k=0;k<f.Length;k+=3)
            {
                int a=f[k],b=f[k+1],c=f[k+2];
                int x=Mid(mid,a,b),y=Mid(mid,b,c),z=Mid(mid,c,a);
                int mask=(x>=0?1:0)|(y>=0?2:0)|(z>=0?4:0);
                switch(mask)
                {
                    case 0: Add(indices,a,b,c); break;
                    case 1: One(indices,a,b,c,x); break;
                    case 2: One(indices,b,c,a,y); break;
                    case 4: One(indices,c,a,b,z); break;
                    case 3: Two(indices,points,a,b,c,x,y); break;
                    case 6: Two(indices,points,b,c,a,y,z); break;
                    case 5: Two(indices,points,c,a,b,z,x); break;
                    case 7: Add(indices,a,x,z);Add(indices,x,b,y);Add(indices,z,y,c);Add(indices,x,y,z);break;
                }
            }
            if(indices.Count!=newFaces*3) throw new InvalidOperationException("Refinement count mismatch.");
            outputV=points.ToArray();outputF=indices.ToArray();stop="pass completed";
            return true;
        }
        private static int Mid(Dictionary<long,int> mid,int a,int b) { int x;return mid.TryGetValue(Key(a,b),out x)?x:-1; }
        private static void Add(List<int> f,int a,int b,int c) {f.Add(a);f.Add(b);f.Add(c);}
        private static void One(List<int> f,int a,int b,int c,int x) {Add(f,a,x,c);Add(f,x,b,c);}
        // Two adjacent marked edges. Both diagonals lie in the original face.
        // Choose the one maximizing the worst child mean-ratio quality.
        private static void Two(List<int> f,List<Point3D> v,int a,int b,int c,int x,int y)
        {
            Add(f,x,b,y);
            double q1=Math.Min(Quality(v[a],v[x],v[y]),Quality(v[a],v[y],v[c]));
            double q2=Math.Min(Quality(v[a],v[x],v[c]),Quality(v[x],v[y],v[c]));
            if(q1>=q2) {Add(f,a,x,y);Add(f,a,y,c);}
            else {Add(f,a,x,c);Add(f,x,y,c);}
        }
        private static double Quality(Point3D a,Point3D b,Point3D c)
        {
            double sum=(a-b).LengthSquared+(b-c).LengthSquared+(c-a).LengthSquared;
            return sum>0?2*Math.Sqrt(3)*Vector3D.CrossProduct(b-a,c-a).Length/sum:0;
        }
        private static double MinQuality(Point3D[] v,int[] f)
        { double q=1;for(int i=0;i<f.Length;i+=3) q=Math.Min(q,Quality(v[f[i]],v[f[i+1]],v[f[i+2]]));return q; }
        private static double MaxEdge(Point3D[] v,int[] f)
        { double m=0;for(int i=0;i<f.Length;i+=3)for(int j=0;j<3;j++)m=Math.Max(m,(v[f[i+j]]-v[f[i+(j+1)%3]]).LengthSquared);return Math.Sqrt(m); }
    }
}
