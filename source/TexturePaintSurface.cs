using System;
using System.Collections.Generic;
using UnityEngine;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    internal static class TexturePaintGeometryNormals
    {
        internal static Vector3 Unit(Vector3 value)
        {
            // A valid small face can have a cross product below Unity's
            // absolute Normalize threshold. Normalize by its actual length;
            // do not discard the face merely because it is small in world space.
            double length = Math.Sqrt((double)value.x * value.x +
                (double)value.y * value.y + (double)value.z * value.z);
            if (length == 0 || double.IsNaN(length) || double.IsInfinity(length))
                return Vector3.zero;
            return new Vector3((float)(value.x / length), (float)(value.y / length),
                (float)(value.z / length));
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        internal Vector3[] Positions;
        internal Vector2[] UV;
        internal int UvChannel;
        internal bool MissingHairGlossUvs;
        internal int[] Triangles;
        internal int[] SourceFaces = null;
        internal BrushSurface Surface;
        internal Bounds Bounds;
        internal HashSet<int> SelectedFaces = new HashSet<int>();
        private uint[] stamped;
        private readonly List<int> touchedStampWords = new List<int>();
        private readonly List<int> candidateFaces = new List<int>();
        private FaceCoefficients[] coefficients;
        private Vector3[] coefficientPositions;
        private Vector2[] coefficientUv;
        private int[] coefficientTriangles;
        private BrushSurface coefficientSurface;
        private int coefficientRevision;
        private Vector2 coefficientScale, coefficientOffset;
        private struct FaceCoefficients
        {
            internal bool Ready;
            internal Vector2 A, B, C;
            internal float Gram, Det, GradientU, GradientV;
        }
        private int[] lookupTriangles;
        private Dictionary<TriangleKey, int> faceLookup;
        private struct TriangleKey : IEquatable<TriangleKey>
        {
            private readonly int a, b, c;
            internal TriangleKey(int first, int second, int third) { a=first; b=second; c=third; }
            public bool Equals(TriangleKey other) { return a==other.a && b==other.b && c==other.c; }
            public override bool Equals(object other) { return other is TriangleKey && Equals((TriangleKey)other); }
            public override int GetHashCode() { unchecked { return ((a*397)^b)*397^c; } }
        }
        internal void ClearStamp(int count)
        {
            int words=(count+31)/32;
            if(stamped==null||stamped.Length!=words)stamped=new uint[words];
            else foreach (int word in touchedStampWords) stamped[word]=0;
            touchedStampWords.Clear();
        }
        private bool IsMarked(int pixel) { return (stamped[pixel>>5] & (1u<<(pixel&31))) != 0; }
        private bool Mark(int pixel)
        {
            uint bit=1u<<(pixel&31);int word=pixel>>5;if((stamped[word]&bit)!=0)return false;
            if(stamped[word]==0)touchedStampWords.Add(word);stamped[word]|=bit;return true;
        }
        internal bool Restrict;
        internal Vector2 Scale = Vector2.one, Offset;
        internal bool Repeat = true;
        internal struct Hit { internal Vector3 Point, Normal; internal Vector2 UV; internal int Face; }

        internal sealed class MissingSecondaryUvsException : InvalidOperationException
        {
            internal MissingSecondaryUvsException() : base("This mesh has no Secondary UVs.") { }
        }

        internal void Capture(Renderer renderer, int slot)
        {
            Capture(renderer, slot, null);
        }
        internal void Capture(Renderer renderer, int slot, Action<MeshData> adjust)
        {
            // Always capture the current held pose. Reuse is decided from the
            // captured coordinates, never from the time since the last click.
            MeshData data = RuntimeCapture.CaptureMesh(renderer, slot);
            if (adjust != null) adjust(data);
            CaptureData(data);
            RememberUvIslandRenderer(renderer);
        }
        // By Claude (0.43.40): held by the background Brush-selection worker while it
        // reads this surface; a re-capture waits for the current batch.
        internal readonly object SelectionSync = new object();
        internal void CaptureData(MeshData data)
        {
            lock (SelectionSync) CaptureDataLocked(data);
        }
        private void CaptureDataLocked(MeshData data)
        {
            if (data == null || data.Positions == null || data.Positions.Length == 0 || data.Triangles == null || data.Triangles.Length < 3)
                throw new InvalidOperationException("The selected material slot has no paintable faces.");
            if (data.UV0 == null || data.UV0.Length != data.Positions.Length)
                throw new InvalidOperationException("This mesh has no usable primary texture coordinates.");
            if (UvChannel == 1 && (data.UV1 == null || data.UV1.Length != data.Positions.Length))
                throw new MissingSecondaryUvsException();
            bool sameCount = Positions != null && Positions.Length == data.Positions.Length;
            bool sameTopology = sameCount && Triangles != null && Triangles.Length == data.Triangles.Length;
            if (sameTopology) for (int i = 0; i < Triangles.Length; i++)
                if (Triangles[i] != data.Triangles[i]) { sameTopology = false; break; }
            bool samePositions = sameCount;
            if (samePositions) for (int i = 0; i < Positions.Length; i++)
            {
                V3 point = data.Positions[i]; Vector3 previous = Positions[i];
                if (previous.x != point.X || previous.y != point.Y || previous.z != point.Z)
                { samePositions = false; break; }
            }
            V2[] capturedUv = UvChannel == 1 ? data.UV1 : data.UV0;
            bool sameUv = UV != null && UV.Length == capturedUv.Length;
            if (sameUv) for (int i = 0; i < UV.Length; i++)
                if (UV[i].x != capturedUv[i].X || UV[i].y != capturedUv[i].Y) { sameUv = false; break; }
            if (!samePositions)
            {
                if (!sameCount) Positions = new Vector3[data.Positions.Length];
                for (int i = 0; i < Positions.Length; i++)
                { V3 point = data.Positions[i]; Positions[i] = new Vector3(point.X, point.Y, point.Z); }
                Bounds = new Bounds(Positions[0], Vector3.zero); foreach (var point in Positions) Bounds.Encapsulate(point);
            }
            if (!sameUv)
            {
                // GPU packets and face coefficients also key on this array.
                // A UV-only change must invalidate them without moving picking.
                UV = new Vector2[capturedUv.Length];
                for (int i = 0; i < UV.Length; i++) UV[i] = new Vector2(capturedUv[i].X, capturedUv[i].Y);
            }
            if (!sameTopology) Triangles = (int[])data.Triangles.Clone();
            if (!sameTopology || Surface == null) Surface = new BrushSurface(Positions, Triangles);
            else if (!samePositions) Surface.Refit(Positions);
            if (!samePositions || !sameUv || !sameTopology) coefficients = null;
            if (!sameTopology) SelectedFaces = new HashSet<int>();
        }
        internal bool Raycast(Ray ray, out Hit hit) { return RaycastWithin(ray, float.PositiveInfinity, out hit); }
        internal bool RaycastWithin(Ray ray, float reach, out Hit hit)
        { return RaycastWithin(ray, reach, Surface == null ? null : Surface.Cutout, null, out hit); }

        internal bool RaycastWithin(Ray ray, float reach, PaintCutout mask, BrushSurface.FaceVisibility visible, out Hit hit)
        {
            hit = new Hit(); BrushSurface.Hit raw;
            if (Surface == null || !Surface.Raycast(ray, reach, mask, visible, out raw)) return false;
            if (lookupTriangles != Triangles)
            {
                faceLookup = new Dictionary<TriangleKey,int>(); lookupTriangles=Triangles;
                for (int t=0;t<Triangles.Length;t+=3) { var key=new TriangleKey(Triangles[t],Triangles[t+1],Triangles[t+2]); if(!faceLookup.ContainsKey(key))faceLookup.Add(key,t/3); }
            }
            int face; if(!faceLookup.TryGetValue(new TriangleKey(raw.A,raw.B,raw.C),out face))return false;
            Vector3 a = Positions[raw.A], b = Positions[raw.B], c = Positions[raw.C];
            Vector3 normal = TexturePaintGeometryNormals.Unit(Vector3.Cross(b - a, c - a));
            if (Vector3.Dot(normal, ray.direction) > 0) normal = -normal;
            Vector3 bary = Barycentric(raw.Point, a, b, c);
            hit = new Hit { Point = raw.Point, Normal = normal, Face = face, UV = UV[raw.A] * bary.x + UV[raw.B] * bary.y + UV[raw.C] * bary.z };
            return true;
        }
        internal static bool TryPlaceMultiCenter(Ray ray, TexturePaintSurface.Hit anchor, float radius, out TexturePaintSurface.Hit center)
        {
            center=anchor;
            float denom=Vector3.Dot(ray.direction,anchor.Normal);
            if(Math.Abs(denom)<.00001f)return false;
            float d=Vector3.Dot(anchor.Point-ray.origin,anchor.Normal)/denom;
            if(d<=0)return false;
            center.Point=ray.GetPoint(d);
            return (center.Point-anchor.Point).sqrMagnitude<=2*radius*radius;
        }

        internal static Vector3 ReflectPoint(Vector3 point, Vector3 origin, Vector3 normal) { return point - 2 * Vector3.Dot(point - origin, normal) * normal; }
        internal static Vector3 ReflectDirection(Vector3 direction, Vector3 normal) { return direction - 2 * Vector3.Dot(direction, normal) * normal; }

        // Both rays are short LOCAL segments. A miss never falls back to a
        // character-wide ray or nearest arbitrary triangle on the far side.
        internal bool MirrorHit(Hit original, Vector3 origin, Vector3 planeNormal, float radius, out Hit mirrored)
        {
            mirrored = new Hit(); Vector3 expected = ReflectPoint(original.Point, origin, planeNormal);
            Vector3 normal = ReflectDirection(original.Normal, planeNormal).normalized;
            float tolerance = Mathf.Clamp(radius * .12f, .0005f, .006f);
            Hit candidate;
            if (!RaycastWithin(new Ray(expected + normal * tolerance, -normal), 2f * tolerance + 1e-5f, out candidate)) return false;
            if ((candidate.Point - expected).magnitude > tolerance || Vector3.Dot(candidate.Normal, normal) < .5f) return false;
            mirrored = candidate; return true;
        }
        // A posed body can look symmetric while its two surfaces differ in depth
        // by a few millimetres. Keep the precise match first; for brush strokes
        // only, probe both directions from the reflected contact for the nearest
        // compatible face. Starting here avoids picking the outermost of two folds.
        internal bool MirrorBrushHit(Hit original, Vector3 origin, Vector3 planeNormal, float radius,
            out Hit mirrored, TexturePaintSurface brushSource)
        {
            if (MirrorHit(original, origin, planeNormal, radius, out mirrored)) return true;
            if (brushSource == null || Surface == null || original.Face < 0 ||
                original.Face >= brushSource.Triangles.Length / 3) return false;
            Vector3 expected = ReflectPoint(original.Point, origin, planeNormal);
            Vector3 outward = ReflectDirection(original.Normal, planeNormal).normalized;
            float sourceSide = Vector3.Dot(original.Point - origin, planeNormal);
            float reach = Mathf.Clamp(radius * .6f, .003f, .008f);
            float side = Vector3.Dot(brushSource.FaceWindingNormal(original.Face), original.Normal) < 0 ? -1f : 1f;
            bool found = false;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Hit candidate;
                if (!RaycastWithin(new Ray(expected, sign * outward), reach, out candidate)) continue;
                if (sourceSide * Vector3.Dot(candidate.Point - origin, planeNormal) >= 0f) continue;
                candidate.Normal = side * FaceWindingNormal(candidate.Face);
                if (Vector3.Dot(candidate.Normal, outward) < .5f) continue;
                reach = (candidate.Point - expected).magnitude;
                mirrored = candidate;
                found = true;
            }
            return found;
        }

        private Vector3 FaceWindingNormal(int face)
        {
            int i = face * 3;
            Vector3 a = Positions[Triangles[i]];
            return TexturePaintGeometryNormals.Unit(Vector3.Cross(Positions[Triangles[i+1]] - a, Positions[Triangles[i+2]] - a));
        }

        private struct VisibilityKey : IEquatable<VisibilityKey>
        {
            internal int Face,X,Y;
            internal VisibilityKey(int face,int x,int y){Face=face;X=x;Y=y;}
            public bool Equals(VisibilityKey other){return Face==other.Face && X==other.X && Y==other.Y;}
            public override bool Equals(object obj){return obj is VisibilityKey && Equals((VisibilityKey)obj);}
            public override int GetHashCode(){unchecked{return (Face*397^X)*397^Y;}}
        }
        private sealed class VisibilityTile
        {
            internal readonly uint[] Seen=new uint[32];
            internal readonly float[] Error=new float[1024];
        }
        private sealed class VisibilityCache
        {
            internal Vector3 View;
            internal readonly Dictionary<VisibilityKey,VisibilityTile> Tiles=new Dictionary<VisibilityKey,VisibilityTile>();
            // By Claude (0.43.32): insertion order, so an overflowing cache can drop
            // its oldest tile instead of wiping everything. Stays 1:1 with Tiles.
            internal readonly Queue<VisibilityKey> Order=new Queue<VisibilityKey>();
            internal VisibilityKey LastKey; internal VisibilityTile LastTile;
        }
        // Each tile is ~4.2 KB; at most two views are kept, so this caps selection
        // visibility memory near 35 MB. It is reused across strokes and released on
        // mesh re-capture or a resolution change.
        private const int VisibilityTileCap=4096;
        private readonly List<VisibilityCache> visibilityCaches=new List<VisibilityCache>();
        private int visibilityWidth,visibilityHeight;
        internal long VisibilityQueries,VisibilityReuses;
        internal long VisibilityCacheBytes { get { long bytes=0;foreach(var cache in visibilityCaches)bytes+=cache.Tiles.Count*4224L;return bytes; } }
        private VisibilityCache VisibilityFor(Vector3 view,int width,int height)
        {
            if(width!=visibilityWidth || height!=visibilityHeight){visibilityCaches.Clear();visibilityWidth=width;visibilityHeight=height;}
            foreach(var cache in visibilityCaches)if(cache.View.Equals(view))return cache;
            // Main and reflected camera views are both reused. Moving the camera
            // replaces old views; cached geometry is discarded on capture/refit.
            if(visibilityCaches.Count==2)visibilityCaches.RemoveAt(0);
            var added=new VisibilityCache{View=view};visibilityCaches.Add(added);return added;
        }
        private float VisibilityError(VisibilityCache cache,int face,int x,int y,Vector3 point)
        {
            var key=new VisibilityKey(face,x>>5,y>>5);VisibilityTile tile;
            if(cache.LastTile!=null && key.Equals(cache.LastKey))tile=cache.LastTile;
            else
            {
                if(!cache.Tiles.TryGetValue(key,out tile))
                {
                    // A bounded, sparse cache: no full texture or triangle copy.
                    // By Claude (0.43.32): evict the oldest tile when full instead of
                    // clearing the whole cache. The old full wipe turned a large
                    // selection into repeated raycast storms (400 ms frames); dropping
                    // one tile at a time keeps memory bounded without that stall.
                    while(cache.Order.Count>=VisibilityTileCap)
                    {
                        VisibilityKey oldest=cache.Order.Dequeue();
                        cache.Tiles.Remove(oldest);
                        if(cache.LastTile!=null && oldest.Equals(cache.LastKey)){cache.LastKey=default(VisibilityKey);cache.LastTile=null;}
                    }
                    tile=new VisibilityTile();cache.Tiles.Add(key,tile);cache.Order.Enqueue(key);
                }
                cache.LastKey=key;cache.LastTile=tile;
            }
            int index=(y&31)*32+(x&31),word=index>>5;uint bit=1u<<(index&31);
            if((tile.Seen[word]&bit)!=0){VisibilityReuses++;return tile.Error[index];}
            Vector3 direction=point-cache.View;float length=direction.magnitude,error=float.PositiveInfinity;BrushSurface.Hit visible;
            VisibilityQueries++;
            if(length>=.000001f && Surface.Raycast(new Ray(cache.View,direction/length),out visible))error=Mathf.Abs(visible.Distance-length);
            tile.Seen[word]|=bit;tile.Error[index]=error;return error;
        }
        internal IEnumerable<int> Stamp(TexturePaintDocument document, Hit hit, Vector3 viewOrigin, float radius, Color color, int channels, float flow, float opacity, float softness, bool erase)
        { return Stamp(document,hit,viewOrigin,radius,color,channels,flow,opacity,softness,erase,null,Vector3.right,Vector3.up,Vector3.zero,false); }
        internal delegate bool TexelBlocked(Vector3 point, ref BrushSurface.TexelFootprint footprint);

        internal IEnumerable<int> Stamp(TexturePaintDocument document, Hit hit, Vector3 viewOrigin, float radius, Color color, int channels, float flow, float opacity, float softness, bool erase, TextureBrushShape shape, Vector3 right, Vector3 up, Vector3 smearDelta, bool smear, bool wrap = false, float wrapMaximumBend = TexturePaintWrapPatch.DefaultMaximumBend, bool useOriginalColors = false, TexturePaintSurface sharedMarks = null, TexelBlocked blocked = null, ITexturePaintWrapMap wrapMap = null, int blurRadius = 0)
        {
            return StampWithCoverage(document, hit, viewOrigin, radius, color, channels, flow, opacity, softness, erase,
                shape, right, up, smearDelta, smear, wrap, wrapMaximumBend, useOriginalColors, sharedMarks, blocked, wrapMap, blurRadius, false);
        }

        internal IEnumerable<int> StampWithCoverage(TexturePaintDocument document, Hit hit, Vector3 viewOrigin, float radius,
            Color color, int channels, float flow, float opacity, float softness, bool erase, TextureBrushShape shape,
            Vector3 right, Vector3 up, Vector3 smearDelta, bool smear, bool wrap, float wrapMaximumBend, bool useOriginalColors,
            TexturePaintSurface sharedMarks, TexelBlocked blocked, ITexturePaintWrapMap wrapMap, int blurRadius, bool stableRound,
            GroupedSmearDab groupedSmear = null)
        {
            return StampLiningCoverage(document,hit,viewOrigin,radius,color,channels,flow,opacity,softness,erase,shape,
                right,up,smearDelta,smear,wrap,wrapMaximumBend,useOriginalColors,sharedMarks,blocked,wrapMap,blurRadius,stableRound,null,groupedSmear);
        }

        internal IEnumerable<int> StampLiningCoverage(TexturePaintDocument document, Hit hit, Vector3 viewOrigin, float radius,
            Color color, int channels, float flow, float opacity, float softness, bool erase, TextureBrushShape shape,
            Vector3 right, Vector3 up, Vector3 smearDelta, bool smear, bool wrap, float wrapMaximumBend, bool useOriginalColors,
            TexturePaintSurface sharedMarks, TexelBlocked blocked, ITexturePaintWrapMap wrapMap, int blurRadius, bool stableRound, PaintLining lining,
            GroupedSmearDab groupedSmear = null)
        {
            if (radius <= 0 || Surface == null) yield break;
            // By Claude (0.43.55): blurRadius > 0 = Blur; it reads the same per-mark snapshot as Smear.
            TexturePaintDocument.SmearSnapshot smearSource = groupedSmear == null && (smear || blurRadius > 0) ? document.CaptureSmear() : null;
            if (blurRadius > 0) { blurPixels.Clear(); blurStrengths.Clear(); }
            CloneSampler clone = smear || blurRadius > 0 || erase ? null : ActiveClone; // By Claude (0.50.77): Clone tool
            Vector3 healCorrection = Vector3.zero;
            int healBlend = 0;
            bool heal = clone != null && ActiveHeal != null;
            if (heal && !ActiveHeal(document, hit.Point, radius, out healCorrection, out healBlend)) yield break;
            Color32 value = color;
            var marks=sharedMarks??this;
            if(sharedMarks==null) ClearStamp(document.Width*document.Height);
            int work = 0;
            float searchRadius=shape==null?radius:radius*1.414214f;
            EnsureCoefficients();
            PaintCutout cutout=Surface.Cutout;
            ITexturePaintWrapMap patch=wrapMap??(wrap?TexturePaintWrapPatch.Create(this,hit,radius,right,up,wrapMaximumBend,null,shape==null?TexturePaintWrapMode.DistanceRound:TexturePaintWrapMode.Legacy):null);
            ITexturePaintWrapMap smearChart = groupedSmear == null ? null : groupedSmear.DonorChart(this);
            bool distanceRound=patch!=null && patch.Mode==TexturePaintWrapMode.DistanceRound;
            bool flexible=patch!=null && patch.Mode==TexturePaintWrapMode.FlexibleImage;
            VisibilityCache visibility=patch!=null?null:VisibilityFor(viewOrigin,document.Width,document.Height);
            if(patch==null)Surface.QuerySphere(hit.Point, searchRadius, candidateFaces);
            IEnumerable<int> faces=patch==null?(IEnumerable<int>)candidateFaces:patch.Faces;
            foreach (int face in faces)
            {
                if (++work % 32 == 0) yield return work;
                if (Restrict && !SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face])) continue;
                int at = face * 3, ia = Triangles[at], ib = Triangles[at + 1], ic = Triangles[at + 2];
                Vector3 a = Positions[ia], b = Positions[ib], c = Positions[ic];
                Vector3 normal = TexturePaintGeometryNormals.Unit(Vector3.Cross(b - a, c - a));
                if (patch==null && Mathf.Abs(Vector3.Dot(normal, hit.Normal)) < .2f) continue;
                if (patch==null && (Closest(hit.Point, a, b, c) - hit.Point).sqrMagnitude > searchRadius * searchRadius) continue;
                FaceCoefficients cached = GetCoefficients(face, ia, ib, ic, a, b, c);
                Vector2 ua = cached.A, ub = cached.B, uc = cached.C;
                float det = cached.Det; if (Mathf.Abs(cached.Gram) < 1e-18f || Mathf.Abs(det) < 1e-12f) continue;
                Vector3 centerBary = Barycentric(hit.Point, a, b, c);
                Vector2 centerUV = ua * centerBary.x + ub * centerBary.y + uc * centerBary.z;
                float umin = Mathf.Max(Mathf.Min(ua.x, Mathf.Min(ub.x, uc.x)), centerUV.x - searchRadius * cached.GradientU);
                float umax = Mathf.Min(Mathf.Max(ua.x, Mathf.Max(ub.x, uc.x)), centerUV.x + searchRadius * cached.GradientU);
                float vmin = Mathf.Max(Mathf.Min(ua.y, Mathf.Min(ub.y, uc.y)), centerUV.y - searchRadius * cached.GradientV);
                float vmax = Mathf.Min(Mathf.Max(ua.y, Mathf.Max(ub.y, uc.y)), centerUV.y + searchRadius * cached.GradientV);
                Vector2 pa=Vector2.zero,pb=Vector2.zero,pc=Vector2.zero;
                Vector2 smearA=Vector2.zero,smearB=Vector2.zero,smearC=Vector2.zero;
                bool smearFace = smearChart != null && smearChart.TryGetTriangle(face,out smearA,out smearB,out smearC);
                Vector3 squaredArrivals=Vector3.zero,squaredEdges=Vector3.zero;
                if(patch!=null)
                {
                    if(!patch.TryGetTriangle(face,out pa,out pb,out pc))continue;
                    float da,db,dc;
                    if(!patch.TryGetSurfaceDistances(face,out da,out db,out dc))
                        throw new TexturePaintWrapException("The wrapped surface is missing its distance information. No paint was applied for this impression.");
                    squaredArrivals=new Vector3(da*da,db*db,dc*dc);
                    squaredEdges=new Vector3((b-a).sqrMagnitude,(c-b).sqrMagnitude,(a-c).sqrMagnitude);
                    if(patch.Mode==TexturePaintWrapMode.Legacy)
                    {
                    float pd=Cross(pb-pa,pc-pa);if(Mathf.Abs(pd)<1e-18f)continue;
                    float bv=Cross(-pa,pc-pa)/pd,bw=Cross(pb-pa,-pa)/pd;
                    centerUV=ua*(1-bv-bw)+ub*bv+uc*bw;
                    Vector2 gu=new Vector2((ub.x-ua.x)*(pc.y-pa.y)-(uc.x-ua.x)*(pb.y-pa.y),-(ub.x-ua.x)*(pc.x-pa.x)+(uc.x-ua.x)*(pb.x-pa.x))/pd;
                    Vector2 gv=new Vector2((ub.y-ua.y)*(pc.y-pa.y)-(uc.y-ua.y)*(pb.y-pa.y),-(ub.y-ua.y)*(pc.x-pa.x)+(uc.y-ua.y)*(pb.x-pa.x))/pd;
                    umin=Mathf.Max(Mathf.Min(ua.x,Mathf.Min(ub.x,uc.x)),centerUV.x-searchRadius*gu.magnitude);
                    umax=Mathf.Min(Mathf.Max(ua.x,Mathf.Max(ub.x,uc.x)),centerUV.x+searchRadius*gu.magnitude);
                    vmin=Mathf.Max(Mathf.Min(ua.y,Mathf.Min(ub.y,uc.y)),centerUV.y-searchRadius*gv.magnitude);
                    vmax=Mathf.Min(Mathf.Max(ua.y,Mathf.Max(ub.y,uc.y)),centerUV.y+searchRadius*gv.magnitude);
                    }
                }
                // By Claude (0.43.34): a round brush's edge is anti-aliased over about one
                // texel (texel size in brush units), like image editors. Same as the GPU helper.
                var fine = new FineRoundCoverage();
                bool useFine = stableRound && shape == null && !document.IsNormalMap && !smear && blurRadius == 0 &&
                    (patch == null || distanceRound) && fine.Configure(b - a, c - a, ub - ua, uc - ua, det,
                        document.Width, document.Height, radius, softness, hit.Normal, patch != null, squaredArrivals, squaredEdges);
                float edgeWidth = 0;
                if (!useFine && shape == null && PaintEdgePreferences.Smooth)
                {
                    Vector2 cx,cy;
                    if (patch == null)
                    {
                        cx = new Vector2((((b-a)*(uc.y-ua.y)-(c-a)*(ub.y-ua.y))/(det*document.Width)).magnitude, 0);
                        cy = new Vector2((((c-a)*(ub.x-ua.x)-(b-a)*(uc.x-ua.x))/(det*document.Height)).magnitude, 0);
                    }
                    else
                    {
                        cx = ((pb-pa)*(uc.y-ua.y)-(pc-pa)*(ub.y-ua.y))/(det*document.Width);
                        cy = ((pc-pa)*(ub.x-ua.x)-(pb-pa)*(uc.x-ua.x))/(det*document.Height);
                    }
                    edgeWidth = Mathf.Max(cx.magnitude, cy.magnitude) / radius;
                }
                float edgeLimit = 1 + .5f * edgeWidth;
                var footprint = new BrushSurface.TexelFootprint();
                if (cutout != null || blocked != null || (shape != null && patch == null))
                {
                    footprint = new BrushSurface.TexelFootprint(a,b,c,
                        ((b-a)*(uc.y-ua.y)-(c-a)*(ub.y-ua.y))/(det*document.Width),
                        ((c-a)*(ub.x-ua.x)-(b-a)*(uc.x-ua.x))/(det*document.Height));
                    footprint.Receiver = Surface;
                    footprint.ReceiverFace = face;
                }
                Vector2 rawPixelX=Vector2.zero,rawPixelY=Vector2.zero;
                float shapeFootprint=1;
                if(shape!=null)
                {
                    Vector2 dx,dy;
                    if(patch==null)
                    {
                        Vector3 worldX=footprint.Dx, worldY=footprint.Dy;
                        dx=new Vector2(Vector3.Dot(worldX,right),Vector3.Dot(worldX,up));dy=new Vector2(Vector3.Dot(worldY,right),Vector3.Dot(worldY,up));
                    }
                    else {dx=((pb-pa)*(uc.y-ua.y)-(pc-pa)*(ub.y-ua.y))/(det*document.Width);dy=((pc-pa)*(ub.x-ua.x)-(pb-pa)*(uc.x-ua.x))/(det*document.Height);}
                    rawPixelX=dx;rawPixelY=dy;
                    dx=Vector2.Scale(dx,new Vector2(shape.Side,shape.Side))/(2*radius);dy=Vector2.Scale(dy,new Vector2(shape.Side,shape.Side))/(2*radius);
                    shapeFootprint=Mathf.Max(dx.magnitude,dy.magnitude);
                }
                TextureBrushShape.Filter shapeFilter=shape==null?new TextureBrushShape.Filter():shape.PrepareFilter(shapeFootprint);
                int x0 = Mathf.FloorToInt(umin * document.Width), x1 = Mathf.CeilToInt(umax * document.Width);
                int y0 = Mathf.FloorToInt(vmin * document.Height), y1 = Mathf.CeilToInt(vmax * document.Height);
                if (!Repeat) { x0 = Mathf.Max(0, x0); x1 = Mathf.Min(document.Width - 1, x1); y0 = Mathf.Max(0, y0); y1 = Mathf.Min(document.Height - 1, y1); }
                // A face outside the impression has empty bounds. Two negative
                // spans must not multiply into a fictitious enormous area.
                if (x1 < x0 || y1 < y0) continue;
                long spanX = (long)x1 - x0 + 1, spanY = (long)y1 - y0 + 1;
                // Division also avoids overflow at the extreme Int32 bounds.
                if (spanX > 16000000L / spanY) throw new InvalidOperationException("This brush covers too much repeated texture space. Reduce brush size or texture tiling.");
                // These texture sizes have exact binary texel centres. For other
                // sizes, retain the old loop: rounded float centres can disagree
                // with the double interval at the edge of a thin triangle.
                bool trimRows=(document.Width & (document.Width-1))==0 &&
                    (document.Height & (document.Height-1))==0 &&
                    ((long)x1-x0+1)*((long)y1-y0+1)>64;
                for (int y = y0; y <= y1; y++)
                {
                    // Empty trimmed rows still offer coroutine/cancel checkpoints.
                    if(trimRows && ++work % 32 == 0) yield return work;
                    int rowMin=x0,rowMax=x1;
                    if (trimRows && !GetTriangleRowBounds(ua,ub,uc,document.Width,document.Height,y,ref rowMin,ref rowMax)) continue;
                    for (int x = rowMin; x <= rowMax; x++)
                {
                    if (++work % 256 == 0) yield return work;
                    Vector2 uv = new Vector2((x + .5f) / document.Width, (y + .5f) / document.Height);
                    float v = Cross(uv - ua, uc - ua) / det, w = Cross(ub - ua, uv - ua) / det, u = 1 - v - w;
                    if (u < -.00001f || v < -.00001f || w < -.00001f) continue;
                    Vector3 point = a * u + b * v + c * w, delta = point - hit.Point;
                    float depth = Vector3.Dot(delta, hit.Normal);
                    if (!useFine && patch==null && Mathf.Abs(depth) > radius * .45f) continue;
                    Vector2 brushLocal=patch==null?new Vector2(Vector3.Dot(delta,right),Vector3.Dot(delta,up)):pa*u+pb*v+pc*w;
                    Vector2 rawLocal=brushLocal;
                    if(flexible)brushLocal=TexturePaintWrapMetric.TransformChart(rawLocal,patch.Mode,patch.DiskCenter,patch.DiskRotation,radius);
                    float distance = shape==null ? (patch==null?delta.magnitude:brushLocal.magnitude)/radius : Mathf.Max(Mathf.Abs(brushLocal.x/radius),Mathf.Abs(brushLocal.y/radius));
                    if(patch!=null)
                    {
                        float alongSquared=TexturePaintWrapMetric.DistanceSquared(u,v,w,squaredArrivals,squaredEdges,delta.sqrMagnitude);
                        if(shape==null)distance=distanceRound?(float)Math.Sqrt(alongSquared)/radius:Math.Max(distance,(float)Math.Sqrt(alongSquared)/radius);
                        else if(alongSquared>2f*radius*radius)continue;
                    }
                    if (!useFine && distance > edgeLimit) continue;
                    int px = Mod(x, document.Width), py = Mod(y, document.Height), pixel = py * document.Width + px;
                    // An already accepted texel keeps its first face/stamp contribution.
                    // Never mark before visibility: a hidden duplicate must not block a visible one.
                    if (marks.IsMarked(pixel)) continue;
                    if (erase && !document.CanErasePixel(px,py,channels)) continue;
                    float feather, coverageLimit = 1f;
                    if (useFine)
                        feather = fine.At(v, w, delta, Vector2.Scale(centerUV - uv, new Vector2(document.Width, document.Height)), out coverageLimit);
                    else if (edgeWidth > 0)
                    {
                        float t = Mathf.Clamp01((distance - .5f * edgeWidth - (1 - softness)) / Mathf.Max(softness, 1e-20f));
                        feather = Mathf.Min(softness <= .001f ? 1 : shape == null && BrushFalloff.Custom ? BrushFalloff.Weight(t) : 1 - (3 * t * t - 2 * t * t * t), Mathf.Clamp01((1 - distance) / Mathf.Max(edgeWidth, 1e-6f) + .5f));
                    }
                    else feather = softness <= .001f ? 1 : shape == null && BrushFalloff.Custom ? BrushFalloff.Weight(Mathf.Clamp01((distance - (1 - softness)) / softness)) : 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01((distance - (1 - softness)) / softness));
                    if(flexible && shape!=null)
                    {
                        Vector2 fdx=TexturePaintWrapMetric.TransformDifferential(rawLocal,rawPixelX,patch.Mode,patch.DiskCenter,patch.DiskRotation,radius);
                        Vector2 fdy=TexturePaintWrapMetric.TransformDifferential(rawLocal,rawPixelY,patch.Mode,patch.DiskCenter,patch.DiskRotation,radius);
                        fdx=Vector2.Scale(fdx,new Vector2(shape.Side,shape.Side))/(2*radius);
                        fdy=Vector2.Scale(fdy,new Vector2(shape.Side,shape.Side))/(2*radius);
                        shapeFootprint=Mathf.Max(fdx.magnitude,fdy.magnitude);shapeFilter=shape.PrepareFilter(shapeFootprint);
                    }
                    if (useOriginalColors)
                        feather *= shapeFilter.SampleColor(brushLocal.x/radius,brushLocal.y/radius,out value.r,out value.g,out value.b);
                    else if (shape != null) feather *= shapeFilter.Sample(brushLocal.x/radius,brushLocal.y/radius);
                    if (feather <= 0) continue;
                    // A hidden receiving texel may borrow a tiny filtering
                    // fringe from its visible alpha edge. Reproject witnesses to
                    // the real surface: an affine probe across a curved face
                    // boundary is not itself a valid camera-depth sample.
                    if (lining != null)
                    {
                        if ((cutout!=null && !cutout.IsVisible(ia,ib,ic,v,w)) || !lining.Accept(face, point, ref footprint)) continue;
                    }
                    else if (cutout!=null && !cutout.IsVisible(ia,ib,ic,v,w))
                    {
                        if (!HasAlphaEdgeSupport(face,point,uv,viewOrigin,document.Width,document.Height,ref footprint,blocked,patch!=null)) continue;
                    }
                    else
                    {
                        if(patch==null && VisibilityError(visibility,face,x,y,point)>Mathf.Max(.000015f,radius*.001f))continue;
                        if (blocked!=null && blocked(point,ref footprint)) continue;
                    }
                    // A grouped Smear receiver needs a valid donor before it claims a shared texel.
                    if (groupedSmear != null)
                    {
                        Vector2 donorPoint = smearFace ? smearA*u+smearB*v+smearC*w : Vector2.zero;
                        if (groupedSmear.Apply(this, document, px, py, point, smearFace, donorPoint, smearDelta, hit.Normal, radius,
                            channels, flow * opacity * feather)) marks.Mark(pixel);
                        continue;
                    }
                    if (!marks.Mark(pixel)) continue;
                    if (blurRadius > 0) { blurPixels.Add(py * document.Width + px); blurStrengths.Add(flow * opacity * feather); }
                    else if (smear)
                    {
                        if (smearDelta.sqrMagnitude < 1e-14f) continue;
                        Hit donor; Vector3 expected=point-smearDelta;
                        float tolerance=Mathf.Max(.0005f,radius*.5f);
                        if (!Raycast(new Ray(expected+hit.Normal*tolerance,-hit.Normal),out donor) || (donor.Point-expected).sqrMagnitude>tolerance*tolerance) continue;
                        if(Restrict&&!SelectedFaces.Contains(SourceFaces == null ? donor.Face : SourceFaces[donor.Face]))continue;
                        Vector2 donorUV=Transform(donor.UV);
                        document.SmearPixel(px,py,donorUV.x*document.Width-.5f,donorUV.y*document.Height-.5f,channels,flow*opacity*feather,Repeat,smearSource);
                    }
                    else {
                        if (clone != null)
                        {
                            // By Claude (0.50.77): the copied color and how much of it is there.
                            Color32 copied; float amount;
                            if (!clone(point, px, py, out copied, out amount) || amount <= 0) continue;
                            value = heal ? CloneHealTones.BlendAt(document, px, py, CloneHealTones.Correct(copied, healCorrection), healBlend) : copied;
                            feather *= Mathf.Min(1f, amount);
                        }
                        float bumpHeight=-1;
                        if(document.IsNormalMap&&!erase){
                            // By Claude (0.43.34): this dab's bump height at the texel; a round
                            // brush uses the same distance that shaped its edge.
                            if(document.NormalAction<2)
                                bumpHeight=NormalPaintMath.Height(shape==null?new Vector2(distance,0):brushLocal/radius,shape,shapeFootprint,softness,document.RoundedRelief,document.ImageRelief,true); // By Claude (0.43.69): outline key for signed relief
                            Vector2 la=patch==null?new Vector2(Vector3.Dot(a-hit.Point,right),Vector3.Dot(a-hit.Point,up)):pa;
                            Vector2 lb=patch==null?new Vector2(Vector3.Dot(b-hit.Point,right),Vector3.Dot(b-hit.Point,up)):pb;
                            Vector2 lc=patch==null?new Vector2(Vector3.Dot(c-hit.Point,right),Vector3.Dot(c-hit.Point,up)):pc;
                            Vector2 dx=((lb-la)*(uc.y-ua.y)-(lc-la)*(ub.y-ua.y))/det;
                            Vector2 dy=((lc-la)*(ub.x-ua.x)-(lb-la)*(uc.x-ua.x))/det;
                            Vector2? intrinsicGradient=null;
                            if(distanceRound)
                            {
                                Vector3 worldX=((b-a)*(uc.y-ua.y)-(c-a)*(ub.y-ua.y))/det;
                                Vector3 worldY=((c-a)*(ub.x-ua.x)-(b-a)*(uc.x-ua.x))/det;
                                intrinsicGradient=TexturePaintWrapMetric.RoundHeightGradient(u,v,w,squaredArrivals,squaredEdges,delta,b-a,c-a,worldX,worldY,radius,softness,document.RoundedRelief);
                            }
                            else if(flexible)
                            {
                                dx=TexturePaintWrapMetric.TransformDifferential(rawLocal,dx*.001f,patch.Mode,patch.DiskCenter,patch.DiskRotation,radius);
                                dy=TexturePaintWrapMetric.TransformDifferential(rawLocal,dy*.001f,patch.Mode,patch.DiskCenter,patch.DiskRotation,radius);
                            }
                            Vector2 axisX=flexible?TexturePaintWrapMetric.NormalizeChartDirection(dx,new Vector2(1,0)):dx.normalized;
                            Vector2 axisY=flexible?TexturePaintWrapMetric.NormalizeChartDirection(dy,new Vector2(0,1)):dy.normalized;
                            value=NormalPaintMath.Color(document,pixel,brushLocal/radius,axisX,axisY,shape,shapeFootprint,softness,intrinsicGradient);
                        }
                        document.PaintPixelWithCoverage(px, py, value.r, value.g, value.b, value.a, channels, flow * feather, opacity, erase, bumpHeight, coverageLimit);
                    }
                }
                }
            }
            if (blurRadius > 0 && blurPixels.Count > 0)
                document.ApplyBlur(blurPixels, blurStrengths, blurRadius, channels, smearSource, PaintedTexelMask(document.Width, document.Height));
        }

        private bool HasAlphaEdgeSupport(int face, Vector3 center, Vector2 centerUv, Vector3 view,
            int width, int height, ref BrushSurface.TexelFootprint footprint, TexelBlocked blocked, bool wrapped)
        {
            for (int sample=0;sample<25;sample++)
            {
                if (sample==12) continue;
                Vector3 probe;
                if (!footprint.Witness(center,sample,out probe)) continue;
                if (wrapped)
                {
                    // Wrapped paint deliberately reaches around its connected
                    // surface. Match the GPU's small local cutout fringe;
                    // camera visibility of the receiving sheet is not required.
                    // Unrelated occluders remain strict at the witness point.
                    Vector3 bary=Barycentric(probe,footprint.A,footprint.B,footprint.C);
                    int at=face*3;
                    if (Surface.Cutout!=null && !Surface.Cutout.IsVisible(Triangles[at],Triangles[at+1],Triangles[at+2],bary.y,bary.z)) continue;
                    var strict=footprint;strict.Strict=true;
                    if (blocked!=null && blocked(probe,ref strict)) continue;
                    return true;
                }
                Vector3 direction=probe-view;
                float length=direction.magnitude;
                if (length<.000001f) continue;
                Hit visible;
                if (!Raycast(new Ray(view,direction/length),out visible) ||
                    (visible.Point-center).sqrMagnitude>.005f*.005f ||
                    !Surface.SharesPaintEdge(face,visible.Face)) continue;
                Vector2 actualUv=Transform(visible.UV);
                // Half a texel allows for filtering and reprojection rounding;
                // a separate UV island cannot lend distant texture coverage.
                if (Mathf.Abs(actualUv.x-centerUv.x)*width>2.5f ||
                    Mathf.Abs(actualUv.y-centerUv.y)*height>2.5f) continue;
                // Body and unselected occluders remain strict at this actual
                // visible surface point. Try another witness if one is blocked.
                var strictFootprint=footprint;
                strictFootprint.Strict=true;
                if (blocked!=null && blocked(visible.Point,ref strictFootprint)) continue;
                return true;
            }
            return false;
        }
        private static bool GetTriangleRowBounds(Vector2 a,Vector2 b,Vector2 c,int width,int height,int y,ref int first,ref int last)
        {
            // Use doubles and a deliberately loose halo. Original float tests
            // still decide the accepted texels, including shared-edge handling.
            double bx=(double)b.x-a.x,by=(double)b.y-a.y,cx=(double)c.x-a.x,cy=(double)c.y-a.y;
            double det=bx*cy-by*cx;
            double extent=Math.Max(Math.Max(Math.Abs(bx),Math.Abs(by)),Math.Max(Math.Abs(cx),Math.Abs(cy)));
            double magnitude=Math.Max(Math.Max(Math.Abs(a.x),Math.Abs(a.y)),Math.Max(Math.Max(Math.Abs(b.x),Math.Abs(b.y)),Math.Max(Math.Abs(c.x),Math.Abs(c.y))));
            // Fall back on extremely thin or far-repeated UVs, where float
            // containment noise could exceed the conservative halo.
            if (Math.Abs(det)<1e-20 || Math.Abs(det)<extent*extent*1e-4 || magnitude>16) return true;
            double px=.5/width-a.x,py=(y+.5)/height-a.y;
            double v=(px*cy-py*cx)/det,w=(bx*py-by*px)/det;
            double dv=cy/(det*width),dw=-by/(det*width),lo=first,hi=last;
            if (!ClipTriangleRow(dv,v,ref lo,ref hi)||!ClipTriangleRow(dw,w,ref lo,ref hi)||!ClipTriangleRow(-dv-dw,1-v-w,ref lo,ref hi)) return false;
            first=Math.Max(first,(int)Math.Floor(lo)-1);last=Math.Min(last,(int)Math.Ceiling(hi)+1);
            return first<=last;
        }
        private static bool ClipTriangleRow(double slope,double origin,ref double low,ref double high)
        {
            const double halo=.0001;
            if(Math.Abs(slope)<1e-20)return origin>=-halo;
            double crossing=(-halo-origin)/slope;
            if(slope>0)low=Math.Max(low,crossing);else high=Math.Min(high,crossing);
            return low<=high;
        }
        private void EnsureCoefficients()
        {
            if (coefficients != null && coefficientPositions == Positions && coefficientUv == UV && coefficientTriangles == Triangles &&
                coefficientSurface == Surface && coefficientRevision == Surface.Revision && coefficientScale.Equals(Scale) && coefficientOffset.Equals(Offset)) return;
            visibilityCaches.Clear();
            coefficients = new FaceCoefficients[Triangles.Length/3]; coefficientPositions=Positions; coefficientUv=UV;
            coefficientTriangles=Triangles; coefficientSurface=Surface; coefficientRevision=Surface.Revision; coefficientScale=Scale; coefficientOffset=Offset;
        }
        private FaceCoefficients GetCoefficients(int face, int ia, int ib, int ic, Vector3 a, Vector3 b, Vector3 c)
        {
            FaceCoefficients cached=coefficients[face]; if(cached.Ready)return cached;
            Vector2 ua=Transform(UV[ia]), ub=Transform(UV[ib]), uc=Transform(UV[ic]);
            Vector3 ab=b-a, ac=c-a;
            float aa=Vector3.Dot(ab,ab), bb=Vector3.Dot(ab,ac), cc=Vector3.Dot(ac,ac), gram=aa*cc-bb*bb;
            cached.A=ua;cached.B=ub;cached.C=uc;cached.Gram=gram;cached.Det=Cross(ub-ua,uc-ua);
            if(Mathf.Abs(gram)>=1e-18f)
            {
                Vector3 gu=(ab*((ub.x-ua.x)*cc-(uc.x-ua.x)*bb)+ac*((uc.x-ua.x)*aa-(ub.x-ua.x)*bb))/gram;
                Vector3 gv=(ab*((ub.y-ua.y)*cc-(uc.y-ua.y)*bb)+ac*((uc.y-ua.y)*aa-(ub.y-ua.y)*bb))/gram;
                cached.GradientU=gu.magnitude;cached.GradientV=gv.magnitude;
            }
            cached.Ready=true;coefficients[face]=cached;return cached;
        }
        internal IEnumerable<int> Fill(TexturePaintDocument document, Color color, int channels, float opacity, float preserveDetail = 0f)
        {
            Color32 value = color;
            uint packed=(uint)(value.r|value.g<<8|value.b<<16|value.a<<24);
            byte[] detailSource=preserveDetail>0?document.Composite:null;
            ClearStamp(document.Width*document.Height); int work = 0;
            {
                for (int face = 0; face < Triangles.Length / 3; face++)
                {
                    if (Restrict && !SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face])) continue;
                    int t = face * 3; Vector2 a = Transform(UV[Triangles[t]]), b = Transform(UV[Triangles[t + 1]]), c = Transform(UV[Triangles[t + 2]]);
                    float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                    int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * document.Width), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * document.Width);
                    int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * document.Height), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * document.Height);
                    if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) throw new InvalidOperationException("Reduce repeated texture tiling before filling this area.");
                    for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                    {
                        if (!Repeat && (x < 0 || y < 0 || x >= document.Width || y >= document.Height)) continue;
                        if (++work % 512 == 0) yield return work;
                        Vector2 p = new Vector2((x + .5f) / document.Width, (y + .5f) / document.Height);
                        float v = Cross(p - a, c - a) / det, w = Cross(b - a, p - a) / det;
                        if (v < 0 || w < 0 || v + w > 1) continue;
                        int px = Mod(x, document.Width), py = Mod(y, document.Height); if (!Mark(py * document.Width + px)) continue;
                        if(!document.ColorAllowsPixel(px,py))continue;
                        uint incoming=packed;
                        if(detailSource!=null)
                        {
                            int pixel=(py*document.Width+px)*4;
                            uint backdrop=(uint)(detailSource[pixel]|detailSource[pixel+1]<<8|detailSource[pixel+2]<<16|detailSource[pixel+3]<<24);
                            incoming=TextureFillDetail.Blend(packed,backdrop,preserveDetail);
                        }
                        document.PaintPixel(px, py, (byte)incoming, (byte)(incoming>>8), (byte)(incoming>>16), value.a, channels, 1, opacity, false);
                    }
                }

            }

        }
        internal Color Sample(TexturePaintDocument document, Vector2 uv)
        {
            uv = Transform(uv); int x = Mathf.FloorToInt(uv.x * document.Width), y = Mathf.FloorToInt(uv.y * document.Height);
            x = Repeat ? Mod(x, document.Width) : Mathf.Clamp(x, 0, document.Width - 1); y = Repeat ? Mod(y, document.Height) : Mathf.Clamp(y, 0, document.Height - 1);
            int at = (y * document.Width + x) * 4; byte[] p = document.Composite; return new Color32(p[at], p[at + 1], p[at + 2], p[at + 3]);
        }
        internal Vector2 Transform(Vector2 uv)
        {
            Vector2 result = Vector2.Scale(uv, Scale) + Offset;
            if (float.IsNaN(result.x) || float.IsNaN(result.y) || float.IsInfinity(result.x) || float.IsInfinity(result.y) || Mathf.Abs(result.x) > 10000 || Mathf.Abs(result.y) > 10000)
                throw new InvalidOperationException("This texture uses unsupported coordinates or extreme tiling.");
            return result;
        }
        private static int Mod(int value, int size) { int mod = value % size; return mod < 0 ? mod + size : mod; }
        private static float Cross(Vector2 a, Vector2 b) { return a.x * b.y - a.y * b.x; }
        private static Vector3 Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a; float aa = Vector3.Dot(ab, ab), bb = Vector3.Dot(ab, ac), cc = Vector3.Dot(ac, ac);
            float det = aa * cc - bb * bb; if (Mathf.Abs(det) < 1e-18f) return new Vector3(1, 0, 0);
            float v = (cc * Vector3.Dot(ap, ab) - bb * Vector3.Dot(ap, ac)) / det;
            float w = (aa * Vector3.Dot(ap, ac) - bb * Vector3.Dot(ap, ab)) / det; return new Vector3(1 - v - w, v, w);
        }
        private static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0 && d2 <= 0) return a;
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0 && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + d1 / (d1 - d3) * ab;
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0 && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + d2 / (d2 - d6) * ac;
            float va = d3 * d6 - d5 * d4; if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (d4 - d3) / ((d4 - d3) + (d5 - d6)) * (c - b);
            float denom = 1 / (va + vb + vc); return a + vb * denom * ab + vc * denom * ac;
        }
    }
}



