using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed class TextureUvIslands
    {
        internal readonly int[] IslandOf;
        internal readonly int[][] Faces, Vertices;
        private readonly int[] cornerRoots;
        private readonly Dictionary<int,List<int>> linked = new Dictionary<int,List<int>>();

        private static int Root(int[] parent, int index)
        {
            while (parent[index] != index)
            {
                parent[index] = parent[parent[index]];
                index = parent[index];
            }
            return index;
        }

        // Unity can duplicate vertex indices along a hard normal even where the
        // physical edge and its UVs remain continuous. Join only an unambiguous
        // pair of edges with equal 3D+UV endpoints, opposite directions and faces
        // on opposite UV sides. Stacked shells and touching points stay separate.
        private struct Corner : IEquatable<Corner>
        {
            internal Vector3 Pos; internal Vector2 Uv;
            public bool Equals(Corner other){return Pos.Equals(other.Pos)&&Uv.Equals(other.Uv);}
            public override bool Equals(object value){return value is Corner && Equals((Corner)value);}
            public override int GetHashCode(){unchecked{return Pos.GetHashCode()*397^Uv.GetHashCode();}}
        }
        private struct Edge { internal int A,B; internal float Side; internal int Count; }
        private void JoinSplitEdges(Vector3[] positions,Vector2[] uv,int[] triangles,int[] parent)
        {
            var signatures=new Dictionary<Corner,int>();
            var ids=new int[uv.Length];
            for(int i=0;i<uv.Length;i++)
            {
                Corner corner=new Corner{Pos=positions[i],Uv=uv[i]};
                if(!signatures.TryGetValue(corner,out ids[i])){ids[i]=signatures.Count;signatures.Add(corner,ids[i]);}
            }
            var edges=new Dictionary<ulong,Edge>();
            for(int i=0;i<triangles.Length;i+=3)
            {
                for(int k=0;k<3;k++)
                {
                    int a=triangles[i+k],b=triangles[i+(k+1)%3],na=ids[a],nb=ids[b];
                    if(na==nb)continue;
                    ulong key=((ulong)(uint)Math.Min(na,nb)<<32)|(uint)Math.Max(na,nb);
                    Edge edge; edges.TryGetValue(key,out edge);
                    if(edge.Count==0)
                    {
                        Vector2 ab=uv[b]-uv[a],ac=uv[triangles[i+(k+2)%3]]-uv[a];
                        edge.A=a;edge.B=b;edge.Side=ab.x*ac.y-ab.y*ac.x;
                    }
                    edge.Count++;edges[key]=edge;
                }
            }
            for(int i=0;i<triangles.Length;i+=3) for(int k=0;k<3;k++)
            {
                int a=triangles[i+k],b=triangles[i+(k+1)%3],na=ids[a],nb=ids[b];
                if(na==nb)continue;
                Edge e=edges[((ulong)(uint)Math.Min(na,nb)<<32)|(uint)Math.Max(na,nb)];
                if(e.Count!=2||ids[e.A]!=nb||ids[e.B]!=na||(a==e.B&&b==e.A))continue;
                Vector2 ab=uv[b]-uv[a],ac=uv[triangles[i+(k+2)%3]]-uv[a];
                // With reversed edge direction, same winding means opposite physical sides.
                if(e.Side*(ab.x*ac.y-ab.y*ac.x)<=0f)continue;
                parent[Root(parent,a)]=Root(parent,e.B);
                cornerRoots[Root(cornerRoots,a)]=Root(cornerRoots,e.B);
                cornerRoots[Root(cornerRoots,b)]=Root(cornerRoots,e.A);
            }
        }
        internal int CornerKey(int index){return cornerRoots[index];}

        private TextureUvIslands(int[] islandOf,int[][] faces,int[][] vertices,int[] roots)
        {IslandOf=islandOf;Faces=faces;Vertices=vertices;cornerRoots=roots;}

        // By Claude (0.38.0): joins the islands of several meshes into one list
        // whose vertex indices are shifted by each mesh's offset.
        internal static TextureUvIslands Combine(IList<TextureUvIslands> parts,IList<int> offsets,int count)
        {
            var islandOf=new int[count];var roots=new int[count];
            for(int i=0;i<count;i++){islandOf[i]=-1;roots[i]=i;}
            var faces=new List<int[]>();var vertices=new List<int[]>();
            for(int p=0;p<parts.Count;p++)
            {
                var part=parts[p];int offset=offsets[p],first=faces.Count;
                for(int i=0;i<part.IslandOf.Length;i++)
                {
                    islandOf[offset+i]=part.IslandOf[i]<0?-1:part.IslandOf[i]+first;
                    roots[offset+i]=part.cornerRoots[i]+offset;
                }
                foreach(var list in part.Faces){var shifted=new int[list.Length];for(int i=0;i<list.Length;i++)shifted[i]=list[i]+offset;faces.Add(shifted);}
                foreach(var list in part.Vertices){var shifted=new int[list.Length];for(int i=0;i<list.Length;i++)shifted[i]=list[i]+offset;vertices.Add(shifted);}
            }
            var result=new TextureUvIslands(islandOf,faces.ToArray(),vertices.ToArray(),roots);
            for(int p=0;p<parts.Count;p++)
            {
                int offset=offsets[p];
                foreach(var pair in parts[p].linked)result.linked.Add(pair.Key+offset,pair.Value.ConvertAll(x=>x+offset));
            }
            return result;
        }

        internal void SelectCorner(HashSet<int> selection,int index,bool add)
        {
            List<int> group;
            if(!linked.TryGetValue(cornerRoots[index],out group))
            {if(add)selection.Add(index);else selection.Remove(index);return;}
            foreach(int id in group){if(add)selection.Add(id);else selection.Remove(id);}
        }

        internal TextureUvIslands(int count, int[] triangles,Vector3[] positions=null,Vector2[] uv=null)
        {
            if (count <= 0 || triangles == null || triangles.Length == 0 || triangles.Length % 3 != 0)
                throw new ArgumentException("This material slot has no triangular surface to edit.");
            int[] parent = new int[count];
            cornerRoots=new int[count];
            for (int i = 0; i < count; i++) parent[i]=cornerRoots[i]=i;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i+1], c = triangles[i+2];
                if (a < 0 || b < 0 || c < 0 || a >= count || b >= count || c >= count)
                    throw new ArgumentException("This material slot contains an invalid vertex index.");
                int root = Root(parent, a);
                parent[Root(parent,b)] = root;
                parent[Root(parent,c)] = root;
            }
            if(positions!=null && uv!=null && positions.Length==count && uv.Length==count)
                JoinSplitEdges(positions,uv,triangles,parent);
            for(int i=0;i<count;i++)
            {
                int root=Root(cornerRoots,i);cornerRoots[i]=root;
                if(root==i)continue;
                List<int> group;
                if(!linked.TryGetValue(root,out group)){group=new List<int>{root};linked.Add(root,group);}
                group.Add(i);
            }
            IslandOf = new int[count];
            for (int i = 0; i < count; i++) IslandOf[i] = -1;
            var ids = new Dictionary<int,int>();
            var fs = new List<List<int>>();
            var vs = new List<List<int>>();
            foreach (int vertex in triangles)
            {
                int island = IslandOf[vertex];
                if (island < 0)
                {
                    int root = Root(parent,vertex);
                    if (!ids.TryGetValue(root,out island))
                    {
                        island = fs.Count; ids.Add(root,island); fs.Add(new List<int>()); vs.Add(new List<int>());
                    }
                    IslandOf[vertex] = island;
                    vs[island].Add(vertex);
                }
                fs[island].Add(vertex);
            }
            Faces = fs.ConvertAll(x=>x.ToArray()).ToArray();
            Vertices = vs.ConvertAll(x=>x.ToArray()).ToArray();
        }
    }
}
