using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintSurface
    {
        private TexturePaintWrapTopology wrapTopology;
        internal TexturePaintWrapTopology GetWrapTopology()
        {
            if(wrapTopology==null||!wrapTopology.Matches(this))wrapTopology=new TexturePaintWrapTopology(this);
            return wrapTopology;
        }
    }

    internal sealed class TexturePaintWrapException : InvalidOperationException { internal TexturePaintWrapException(string message) : base(message) { } }

    // A shared patch can be partitioned into local face lists for several
    // painting targets without generating a different brush on each target.
    internal enum TexturePaintWrapMode { Legacy, DistanceRound, FlexibleImage, AutoImage, Drawing }

    internal interface ITexturePaintWrapMap
    {
        IEnumerable<int> Faces { get; }
        TexturePaintWrapMode Mode { get; }
        Vector2 DiskCenter { get; }
        Vector2 DiskRotation { get; }
        bool TryGetTriangle(int face, out Vector2 a, out Vector2 b, out Vector2 c);
        bool TryGetSurfaceDistances(int face, out float a, out float b, out float c);
    }

    // Surface distance chooses a connected neighbourhood independently of the
    // artwork. A shared, nonoverlapping chart then grows through that region;
    // difficult closures stop locally instead of invalidating the whole dab.
    internal sealed partial class TexturePaintWrapPatch : ITexturePaintWrapMap
    {
        internal struct MappedFace { internal int Face; internal Vector2 A,B,C; }
        private readonly TexturePaintSurface source;
        private readonly Dictionary<int,MappedFace> mapped=new Dictionary<int,MappedFace>();
        private readonly List<int> faces=new List<int>();
        internal IList<int> Faces {get{return faces;}}
        IEnumerable<int> ITexturePaintWrapMap.Faces { get { return faces; } }
        bool ITexturePaintWrapMap.TryGetTriangle(int face, out Vector2 a, out Vector2 b, out Vector2 c)
        { return TryGetTriangle(face, out a, out b, out c); }
        bool ITexturePaintWrapMap.TryGetSurfaceDistances(int face,out float a,out float b,out float c)
        { return TryGetSurfaceDistances(face,out a,out b,out c); }
        public TexturePaintWrapMode Mode { get; private set; }
        public Vector2 DiskCenter { get; private set; }
        public Vector2 DiskRotation { get; private set; }
        internal bool FlexibleChartFailed { get; private set; }
        internal float MissingCoverage { get; private set; }
        internal int Count {get{return faces.Count;}}
        internal int OriginalFaceCount {get;private set;}
        private const int MaximumFaces=12000;
        internal const float DefaultMaximumBend=2.35619449f;
        private readonly float MaximumBend;
        private TexturePaintWrapPatch(TexturePaintSurface source,float maximumBend){this.source=source;MaximumBend=maximumBend;}
        internal static TexturePaintWrapPatch Create(TexturePaintSurface source,TexturePaintSurface.Hit seed,float radius,Vector3 right,Vector3 up,float maximumBend=DefaultMaximumBend,TexturePaintWrapTopology topology=null,TexturePaintWrapMode mode=TexturePaintWrapMode.Legacy,Func<int,Vector3,bool> receiver=null)
        {
            return CreateCore(source,seed,radius,right,up,maximumBend,topology,mode,receiver,null);
        }
        internal static TexturePaintWrapPatch CreateCore(TexturePaintSurface source,TexturePaintSurface.Hit seed,float radius,Vector3 right,Vector3 up,float maximumBend,TexturePaintWrapTopology topology,TexturePaintWrapMode mode,Func<int,Vector3,bool> receiver, TexturePaintStampFitRequest stampFit)
        {
            if(float.IsNaN(maximumBend)||maximumBend<=0||(!float.IsPositiveInfinity(maximumBend)&&maximumBend>Mathf.PI*4f))
                throw new ArgumentOutOfRangeException("maximumBend", "The wrap bend limit must be between 0 and 720 degrees, or disabled.");
            if(source==null||source.Triangles==null||seed.Face<0||seed.Face>=source.Triangles.Length/3||radius<=0||float.IsNaN(radius)||float.IsInfinity(radius))
                throw new TexturePaintWrapException("Choose a valid surface point and brush size for wrapping.");
            var patch=new TexturePaintWrapPatch(source,maximumBend);TexturePaintWrapTopology graph=topology??source.GetWrapTopology();
            Vector3 normal=graph.Normals[seed.Face];Vector3 x=right-normal*Vector3.Dot(right,normal);
            if(x.sqrMagnitude<1e-10f)x=Vector3.Cross(up,normal);x.Normalize();
            if(normal.sqrMagnitude<.5f||x.sqrMagnitude<.5f||float.IsNaN(x.sqrMagnitude)||float.IsInfinity(x.sqrMagnitude))throw new TexturePaintWrapException("This surface point has no usable painting direction. Move the brush slightly.");
            Vector3 y=Vector3.Cross(normal,x).normalized;if(Vector3.Dot(y,up)<0)y=-y;
            int at=seed.Face*3;var first=new MappedFace{Face=seed.Face};
            first.A=Project(source.Positions[source.Triangles[at]]-seed.Point,x,y);
            first.B=Project(source.Positions[source.Triangles[at+1]]-seed.Point,x,y);
            first.C=Project(source.Positions[source.Triangles[at+2]]-seed.Point,x,y);
            patch.fitCapture=stampFit;
            patch.BuildCoverageChart(graph,first,seed.Point,radius,x,y,mode,receiver);
            patch.fitCapture=null;
            patch.OriginalFaceCount=patch.Count;
            return patch;
        }
        private void Add(MappedFace face){mapped.Add(face.Face,face);faces.Add(face.Face);}
        internal bool TryGetTriangle(int face,out Vector2 a,out Vector2 b,out Vector2 c)
        {MappedFace m;if(!mapped.TryGetValue(face,out m)){a=b=c=Vector2.zero;return false;}a=m.A;b=m.B;c=m.C;return true;}
        internal bool TryMap(int face,Vector3 world,out Vector2 point)
        {
            MappedFace m;if(!mapped.TryGetValue(face,out m)){point=Vector2.zero;return false;}
            int t=face*3;Vector3 a=source.Positions[source.Triangles[t]],ab=source.Positions[source.Triangles[t+1]]-a,ac=source.Positions[source.Triangles[t+2]]-a,d=world-a;
            float aa=Vector3.Dot(ab,ab),bb=Vector3.Dot(ab,ac),cc=Vector3.Dot(ac,ac),denom=aa*cc-bb*bb;
            if(Mathf.Abs(denom)<1e-20f){point=Vector2.zero;return false;}
            float v=(Vector3.Dot(d,ab)*cc-Vector3.Dot(d,ac)*bb)/denom,w=(Vector3.Dot(d,ac)*aa-Vector3.Dot(d,ab)*bb)/denom;
            point=m.A+(m.B-m.A)*v+(m.C-m.A)*w;return true;
        }
        internal static float TriangleDistanceSquared(Vector2 a,Vector2 b,Vector2 c)
        {
            float x=Cross(b-a,-a),y=Cross(c-b,-b),z=Cross(a-c,-c);
            if((x>=0&&y>=0&&z>=0)||(x<=0&&y<=0&&z<=0))return 0;
            return Math.Min(SegmentDistanceSquared(a,b),Math.Min(SegmentDistanceSquared(b,c),SegmentDistanceSquared(c,a)));
        }
        private static float SegmentDistanceSquared(Vector2 a,Vector2 b){Vector2 d=b-a;float t=d.sqrMagnitude<1e-20f?0:Mathf.Clamp01(-Vector2.Dot(a,d)/d.sqrMagnitude);return (a+d*t).sqrMagnitude;}
        private static Vector2 Project(Vector3 p,Vector3 x,Vector3 y){return new Vector2(Vector3.Dot(p,x),Vector3.Dot(p,y));}
        private static float Cross(Vector2 a,Vector2 b){return a.x*b.y-a.y*b.x;}
        private static Vector2 Corner(MappedFace f,int c){return c==0?f.A:c==1?f.B:f.C;}
        private static void SetCorner(ref MappedFace f,int c,Vector2 p){if(c==0)f.A=p;else if(c==1)f.B=p;else f.C=p;}
    }
}
