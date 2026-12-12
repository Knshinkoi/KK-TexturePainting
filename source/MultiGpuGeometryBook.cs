using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // A single scene supplies visibility to every texture. Dab candidates come
    // only from checked slots contributing to that image, in CPU stroke order.
    internal sealed partial class MultiGpuGeometryBook
    {
        internal struct Target
        {
            internal readonly TexturePaintDocument Document;
            internal readonly TexturePaintSurface Surface;
            internal readonly bool ProtectLining;
            internal Target(TexturePaintDocument doc, TexturePaintSurface surface, bool protectLining=false)
            { Document=doc; Surface=surface; ProtectLining=protectLining; }
        }

        private sealed class Part
        {
            internal Target Target;
            internal int Offset, Owner, Width, Height;
            internal Vector2[] UV;
            internal Vector2 Scale, Shift;
            internal bool Repeat;
            internal HashSet<int> Faces; // By Claude (0.43.89): the selected faces when this mesh is limited to them
        }

        private readonly List<Part> parts=new List<Part>();
        private readonly Dictionary<TexturePaintDocument,List<Part>> groups=new Dictionary<TexturePaintDocument,List<Part>>();
        private readonly BrushSurface[] trees;
        private readonly int[] revisions;
        private readonly List<Bounds> closed;
        private static readonly int[] BoxFaces={
            0,2,6, 0,6,4, 1,5,7, 1,7,3, 0,4,5, 0,5,1,
            2,3,7, 2,7,6, 0,1,3, 0,3,2, 4,6,7, 4,7,5
        };
        // By Claude (0.43.46): replaced by Refresh when only positions or alpha masks change.
        internal TexturePaintGpuNative.SurfaceTriangle[] Scene { get; private set; }
        internal PaintGpuScene PaintScene { get; private set; }
        private TexturePaintGpuNative.SurfaceTriangle[] spare;
        private readonly PaintCutout[] cutouts;
        private readonly float bodyContact, meshContact;
        private readonly int[] faceCounts;
        internal MultiWrapGeometry WrapGeometry { get; private set; } // By Claude (0.43.47): replaced by Refresh when the wrap groups are the same
        internal IEnumerable<TexturePaintDocument> Documents { get { return groups.Keys; } }
        internal TexturePaintGpuNative.CloneFace[] CloneFaces(Dictionary<TexturePaintDocument,int> ids, TexturePaintSurface donor = null)
        {
            return CloneFacesForSource(ids, donor, null);
        }

        internal TexturePaintGpuNative.CloneFace[] CloneFacesForSource(Dictionary<TexturePaintDocument,int> ids,
            TexturePaintSurface donor, TexturePaintDocument donorDocument)
        {
            Part last = parts[parts.Count-1];
            var faces = new TexturePaintGpuNative.CloneFace[last.Offset + last.Target.Surface.Surface.FaceCount];
            foreach (Part part in parts)
                // Leave every other face in the scene for depth testing. Document ID
                // zero is the GPU locator's existing "no donor" address.
                if ((donor == null || part.Target.Surface == donor) && (donorDocument == null || part.Target.Document == donorDocument))
                    part.Target.Surface.CopyCloneFaces(faces, part.Offset, part.Target.Document, ids[part.Target.Document]);
            return faces;
        }

        internal bool Repeat(TexturePaintDocument doc) { return groups[doc][0].Repeat; }
        internal int StartFace(TexturePaintSurface surface)
        {
            foreach(var part in parts) if(part.Target.Surface==surface) return part.Offset;
            throw new InvalidOperationException("The checked lining geometry changed during the stroke.");
        }
        private static readonly TexturePaintGpuNative.Triangle[] Empty = new TexturePaintGpuNative.Triangle[0];

        // By Claude (0.43.89): the same face restriction as when the scene was built.
        private static bool SameFaces(Part p,TexturePaintSurface s)
        {
            if(!s.Restrict) return p.Faces==null;
            return p.Faces!=null && p.Faces.SetEquals(s.SelectedFaces);
        }

        internal MultiGpuGeometryBook(IList<Target> targets,IList<BrushSurface> blockers,IList<Bounds> closedBounds=null,MultiWrapGeometry wrapGeometry=null)
        {
            WrapGeometry=wrapGeometry;
            if (targets.Count==0) throw new NotSupportedException("No checked mesh is visible to this camera.");
            trees=new BrushSurface[targets.Count+blockers.Count];
            revisions=new int[trees.Length];
            int count=0;
            for (int i=0;i<trees.Length;i++)
            {
                bool receiver=i<targets.Count;
                var tree=receiver ? targets[i].Surface.Surface : blockers[i-targets.Count];
                if(tree==null) throw new NotSupportedException("A mesh has no captured surface.");
                trees[i]=tree; revisions[i]=tree.Revision;
                if(receiver)
                {
                    var doc=targets[i].Document;
                    var s=targets[i].Surface;
                    // By Claude (0.43.89): selected faces are supported (only they take paint).
                    string reason;
                    if(!s.CheckGpuSupport(doc.Width,doc.Height,out reason)) throw new NotSupportedException(reason);
                    List<Part> group;
                    if(!groups.TryGetValue(doc,out group)) groups.Add(doc,group=new List<Part>());
                    if(group.Count!=0 && s.Repeat!=group[0].Repeat)
                        throw new NotSupportedException("The same texture is using different wrapping settings.");
                    var part=new Part {Target=targets[i], Offset=count, Owner=i+1, Width=doc.Width, Height=doc.Height,
                        UV=s.UV, Scale=s.Scale, Shift=s.Offset, Repeat=s.Repeat, Faces=s.Restrict ? new HashSet<int>(s.SelectedFaces) : null};
                    parts.Add(part);group.Add(part);
                }
                count=checked(count+tree.FaceCount);
                if (count>2000000) throw new NotSupportedException("These meshes exceed the GPU triangle limit.");
            }
            closed=closedBounds==null ? new List<Bounds>() : new List<Bounds>(closedBounds);
            count=checked(count+12*closed.Count);
            if(count>2000000) throw new NotSupportedException("These meshes exceed the GPU triangle limit.");
            Scene=new TexturePaintGpuNative.SurfaceTriangle[count];
            int cursor=0;
            for (int i=0;i<trees.Length;i++)
            {
                bool receiver=i<targets.Count;
                // Scene UVs aren't sampled by multi Paint/Eraser. The owner in
                // Ua.x distinguishes same-surface tolerance from other layers.
                bool bodyBlocker = !receiver && trees[i].UncheckedBodyContact;
                for(int face=0;face<trees[i].FaceCount;face++)
                {
                    trees[i].GetWorldTriangle(face,out Scene[cursor].A,out Scene[cursor].B,out Scene[cursor].C);
                    Scene[cursor].Ua.x=receiver ? (WrapGeometry==null ? i+1 : WrapGeometry.ComponentFor(targets[i].Surface,face)) : bodyBlocker ? -1 : 0;
                    // By Claude (0.41.14): Ua.y is how far in front this surface may be
                    // and still let the brush through (helper 2026-11-07c and later
                    // read it for every surface; older helpers only for the body).
                    Scene[cursor].Ua.y=bodyBlocker ? BrushSurface.BodyContactDistance :
                        receiver && targets[i].ProtectLining ? 0f : BrushSurface.MeshContactDistance;
                    // By Claude (0.43.89): a mesh limited to its selected faces paints only those
                    // (the others still block, as in painting one mesh).
                    bool selected=receiver;
                    if(receiver && targets[i].Surface.Restrict)
                    {
                        var s=targets[i].Surface;
                        selected=s.SelectedFaces.Contains(s.SourceFaces==null ? face : s.SourceFaces[face]);
                    }
                    Scene[cursor++].Selected=selected ? 1u : 0u;
                }
            }
            // CPU paint treats unreadable geometry as an opaque bounding box.
            // Its twelve faces give the same nearest entry from an outside eye.
            var corners=new Vector3[8];
            foreach(var bounds in closed)
            {
                Vector3 lo=bounds.min,hi=bounds.max;
                if(lo.x>=hi.x || lo.y>=hi.y || lo.z>=hi.z)
                    throw new NotSupportedException("An unreadable mesh has flat bounds that need CPU depth checks.");
                for(int j=0;j<8;j++)
                    corners[j]=new Vector3((j&1)==0?lo.x:hi.x,(j&2)==0?lo.y:hi.y,(j&4)==0?lo.z:hi.z);
                for(int j=0;j<BoxFaces.Length;j+=3)
                {
                    Scene[cursor].A=corners[BoxFaces[j]];
                    Scene[cursor].B=corners[BoxFaces[j+1]];
                    Scene[cursor++].C=corners[BoxFaces[j+2]];
                }
            }
            PaintScene = new PaintGpuScene(Scene,trees);
            cutouts=new PaintCutout[trees.Length]; faceCounts=new int[trees.Length];
            for(int i=0;i<trees.Length;i++){cutouts[i]=trees[i].Cutout;faceCounts[i]=trees[i].FaceCount;}
            bodyContact=BrushSurface.BodyContactDistance; meshContact=BrushSurface.MeshContactDistance;
        }

        // By Claude (0.43.46): multi-mesh strokes rebuilt this whole book (about half a
        // second plus a large allocation) whenever the pose moved, which is before nearly
        // every stroke. Same meshes in the same order (same textures, UV mappings, wrap
        // geometry, unreadable-mesh count and contact allowances) only need new positions,
        // like single-mesh painting since 0.43.42. Null when the layout is the same,
        // otherwise the first difference (for the diagnostic file).
        internal string LayoutDifference(IList<Target> targets,IList<BrushSurface> blockers,IList<Bounds> closedBounds,MultiWrapGeometry wrapGeometry)
        {
            // By Claude (0.43.47): wrap geometry is rebuilt whenever the pose moves; the
            // scene only stores its group numbers, so the same groups need no rebuild.
            if(WrapGeometry!=wrapGeometry)
            {
                if(WrapGeometry==null || wrapGeometry==null)return "wrap turned on or off";
                if(!WrapGeometry.SameComponents(wrapGeometry))return "wrap groups changed";
            }
            if(targets.Count!=parts.Count)return "checked meshes "+parts.Count+"->"+targets.Count;
            if(targets.Count+blockers.Count!=trees.Length)return "blocker count "+(trees.Length-parts.Count)+"->"+blockers.Count;
            if(closed.Count!=(closedBounds==null?0:closedBounds.Count))return "unreadable meshes changed";
            if(bodyContact!=BrushSurface.BodyContactDistance || meshContact!=BrushSurface.MeshContactDistance)return "contact allowance changed";
            for(int i=0;i<trees.Length;i++)
            {
                BrushSurface tree;
                if(i<targets.Count)
                {
                    var p=parts[i];var s=targets[i].Surface;var doc=targets[i].Document;
                    if(p.Target.ProtectLining!=targets[i].ProtectLining)return "lining protection changed";
                    if(p.Target.Document!=doc || p.Target.Surface!=s || p.Width!=doc.Width || p.Height!=doc.Height ||
                        !SameFaces(p,s) || p.UV!=s.UV || !p.Scale.Equals(s.Scale) || !p.Shift.Equals(s.Offset) || p.Repeat!=s.Repeat) return "checked mesh #"+i+" texture or mapping changed";
                    tree=s.Surface;
                }
                else tree=blockers[i-targets.Count];
                if(trees[i]!=tree) return (i<targets.Count?"checked mesh #":"blocker #")+i+" replaced";
                if(tree.FaceCount!=faceCounts[i]) return "face count changed";
            }
            return null;
        }

        // Same layout: copies the new positions into the other of two reused buffers
        // (faces keep their owner, allowance and selection values) and lets the GPU
        // helper refit. Alpha masks that became new objects (for example a moved texture
        // offset) are refreshed in place. False when this cannot be done (a mask change
        // with an older GPU helper); the caller then builds a new book.
        internal bool Refresh(IList<Bounds> closedBounds,MultiWrapGeometry wrapGeometry)
        {
            WrapGeometry=wrapGeometry; // same groups (LayoutDifference); later dabs use the current one
            bool moved=false, masks=false;
            for(int i=0;i<trees.Length;i++)
            {
                if(revisions[i]!=trees[i].Revision)moved=true;
                if(cutouts[i]!=trees[i].Cutout)masks=true;
            }
            for(int i=0;i<closed.Count;i++)
                if(!closed[i].center.Equals(closedBounds[i].center)||!closed[i].extents.Equals(closedBounds[i].extents))moved=true;
            if(!moved && !masks)return true;
            if(masks && !(TexturePaintGpuNative.SupportsAlphaRefit && PaintScene.HasAlpha && PaintGpuScene.AnyCutout(trees)))return false;
            if(moved)
            {
                foreach(var bounds in closedBounds)
                {
                    Vector3 lo=bounds.min,hi=bounds.max;
                    if(lo.x>=hi.x || lo.y>=hi.y || lo.z>=hi.z)return false; // the constructor reports this case
                }
                var next=spare!=null && spare.Length==Scene.Length && spare!=Scene ? spare : new TexturePaintGpuNative.SurfaceTriangle[Scene.Length];
                Array.Copy(Scene,next,Scene.Length);
                int cursor=0;
                for(int i=0;i<trees.Length;i++){trees[i].CopyWorldPositions(next,cursor);cursor+=trees[i].FaceCount;revisions[i]=trees[i].Revision;}
                var corners=new Vector3[8];
                for(int b=0;b<closed.Count;b++)
                {
                    Vector3 lo=closedBounds[b].min,hi=closedBounds[b].max;
                    for(int j=0;j<8;j++)corners[j]=new Vector3((j&1)==0?lo.x:hi.x,(j&2)==0?lo.y:hi.y,(j&4)==0?lo.z:hi.z);
                    for(int j=0;j<BoxFaces.Length;j+=3)
                    {
                        next[cursor].A=corners[BoxFaces[j]];next[cursor].B=corners[BoxFaces[j+1]];next[cursor++].C=corners[BoxFaces[j+2]];
                    }
                    closed[b]=closedBounds[b];
                }
                spare=Scene; Scene=next;
            }
            if(masks)
            {
                PaintScene=new PaintGpuScene(Scene,trees,PaintScene,cutouts);
                for(int i=0;i<trees.Length;i++)cutouts[i]=trees[i].Cutout;
            }
            else PaintScene=PaintScene.WithTriangles(Scene);
            return true;
        }

        internal bool Matches(IList<Target> targets,IList<BrushSurface> blockers,IList<Bounds> closedBounds=null,MultiWrapGeometry wrapGeometry=null)
        {
            if(WrapGeometry!=wrapGeometry)return false;
            if(targets.Count!=parts.Count || targets.Count+blockers.Count!=trees.Length) return false;
            if(closed.Count!=(closedBounds==null?0:closedBounds.Count)) return false;
            for(int i=0;i<closed.Count;i++)
                if(!closed[i].center.Equals(closedBounds[i].center)||!closed[i].extents.Equals(closedBounds[i].extents))return false;
            for(int i=0;i<trees.Length;i++)
            {
                BrushSurface tree;
                if(i<targets.Count)
                {
                    var p=parts[i];var s=targets[i].Surface;var doc=targets[i].Document;
                    if(p.Target.ProtectLining!=targets[i].ProtectLining ||
                        p.Target.Document!=doc || p.Target.Surface!=s || p.Width!=doc.Width || p.Height!=doc.Height ||
                        !SameFaces(p,s) || p.UV!=s.UV || !p.Scale.Equals(s.Scale) || !p.Shift.Equals(s.Offset) || p.Repeat!=s.Repeat) return false;
                    tree=s.Surface;
                }
                else tree=blockers[i-targets.Count];
                if(trees[i]!=tree || revisions[i]!=tree.Revision) return false;
            }
            return true;
        }

        internal void ValidateView(Vector3 eye)
        {
            foreach(var box in closed)
            {
                Vector3 local=eye-box.center, ext=box.extents;
                if(Math.Abs(local.x)<=ext.x && Math.Abs(local.y)<=ext.y && Math.Abs(local.z)<=ext.z)
                    throw new NotSupportedException("The camera is inside an unreadable mesh. CPU painting will use the mesh bounds.");
            }
        }

        internal TexturePaintGpuNative.Triangle[] Dab(TexturePaintDocument doc,TexturePaintSurface.Hit hit,
            float radius,Vector3 right,Vector3 up,TextureBrushShape shape,Vector3? view=null,MultiWrapGeometry.PreparedPatch wrapPatch=null,TexturePaintSurface only=null,bool smearLookup=false)
        {
            return CollectDab(doc,hit,radius,right,up,shape,view,wrapPatch,only,smearLookup,false);
        }

        internal TexturePaintGpuNative.Triangle[] SelectionDab(TexturePaintDocument doc,TexturePaintSurface.Hit hit,float radius,Vector3 view)
        {
            // Selection uses a hard sphere in world space. Existing face selections limit paint only.
            return CollectDab(doc,hit,radius,Vector3.zero,Vector3.zero,null,view,null,null,false,true);
        }

        internal TexturePaintGpuNative.Triangle[] ProjectedDrawing(TexturePaintDocument doc,TexturePaintSurface.Hit hit,
            float radius,Vector3 right,Vector3 up,TextureBrushShape shape,Vector3 view,float depth,TexturePaintSurface only=null)
        {
            ValidateView(view);
            var all = new List<TexturePaintGpuNative.Triangle>();
            foreach (var part in groups[doc])
            {
                if (only!=null && part.Target.Surface!=only) continue;
                var faces=TexturePaintProjectionChart.Project(part.Target.Surface,doc,hit,radius,right,up,shape,depth);
                for (int j=0;j<faces.Length;j++)
                {
                    faces[j].Pad0+=part.Offset;
                    faces[j].Pad1=part.Owner;
                    all.Add(faces[j]);
                }
            }
            return all.ToArray();
        }

        private TexturePaintGpuNative.Triangle[] CollectDab(TexturePaintDocument doc,TexturePaintSurface.Hit hit,
            float radius,Vector3 right,Vector3 up,TextureBrushShape shape,Vector3? view,MultiWrapGeometry.PreparedPatch wrapPatch,TexturePaintSurface only,bool smearLookup,bool ignoreFaceSelection)
        {
            if(view.HasValue)ValidateView(view.Value);
            var group=groups[doc];
            TexturePaintGpuNative.Triangle[] first=null;
            List<TexturePaintGpuNative.Triangle> merged=null;
            float radiusSquared=radius*radius*(shape==null?1f:2.000002f);
            foreach(var part in group)
            {
                var s=part.Target.Surface;
                if(only!=null && only!=s) continue;
                ITexturePaintWrapMap map=wrapPatch==null ? null : wrapPatch.ForSurface(s);
                if(wrapPatch!=null && map==null)continue;
                Vector3 offset=hit.Point-s.Bounds.center, extents=s.Bounds.extents;
                float dx=Math.Max(0,Math.Abs(offset.x)-extents.x), dy=Math.Max(0,Math.Abs(offset.y)-extents.y),
                    dz=Math.Max(0,Math.Abs(offset.z)-extents.z);
                if(wrapPatch==null && dx*dx+dy*dy+dz*dz>radiusSquared) continue;
                var faces=s.PrepareGpuDab(hit,radius,right,up,doc.Width,doc.Height,shape,false,TexturePaintWrapPatch.DefaultMaximumBend,map,ignoreFaceSelection);
                if(faces.Length==0) continue;
                for(int j=0;j<faces.Length;j++)
                {
                    int localFace=(int)faces[j].Pad0-1;
                    faces[j].Pad0+=part.Offset; // local face + 1 becomes global scene face + 1
                    faces[j].Pad1=wrapPatch==null || smearLookup ? part.Owner : WrapGeometry.ComponentFor(s,localFace);
                }
                if(first==null)first=faces;
                else
                {
                    if(merged==null)merged=new List<TexturePaintGpuNative.Triangle>(first);
                    merged.AddRange(faces);
                }
            }
            return merged==null ? first??Empty : merged.ToArray();
        }
    }
}
