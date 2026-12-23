using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Unselected character geometry participates only in depth testing. Capture it
        // lazily: an accessory on the foot need not be baked to paint a jacket.
        private sealed class MultiBlocker
        {
            internal TexturePaintingPanel Painter;
            internal Renderer Renderer;
            internal Material Material;
            internal Bounds Bounds;
            internal Mesh Mesh;
            internal int Slot;
            private int capturedSubmesh = -1;
            internal bool Captured;
            internal long Stamp; internal float NextLook; // By Claude (0.50.282): its see-through map
            internal BrushSurface Tree;
            internal bool Unreadable;

            internal bool BlocksRay(Ray ray, float limit, bool precise)
            {
                Capture();
                if (Unreadable) return true;
                if (!precise) return Tree.BlocksUncheckedPaint(ray, limit);
                BrushSurface.Hit hit;
                return Tree.Raycast(ray, limit, out hit) && hit.Distance < limit;
            }

            internal void Capture()
            {
                if (Captured) { Painter.RefreshSeeThrough(this); return; } // By Claude (0.50.282)
                Captured = true;
                try
                {
                    var skin = Renderer as SkinnedMeshRenderer;
                    Vector3[] points;
                    if (skin) points = PaintingMeshIdentity.BakeWorld(skin);
                    else
                    {
                        points = Mesh.vertices;
                        var matrix = Renderer.localToWorldMatrix;
                        for (int i=0; i<points.Length; i++) points[i] = matrix.MultiplyPoint3x4(points[i]);
                    }
                    int submesh = PaintingMeshIdentity.SubmeshForMaterial(Mesh, Slot);
                    if (Tree == null || submesh != capturedSubmesh)
                    {
                        Tree = new BrushSurface(points, Mesh.GetTriangles(submesh));
                        capturedSubmesh = submesh;
                    }
                    else Tree.Refit(points);
                    Tree.UncheckedBodyContact = Painter.character && Renderer == Painter.character.rendBody;
                    Tree.Cutout = Painter.ResolvePaintCutout(Renderer,Slot,Mesh,Material,null,true);
                    Painter.NoteSeeThrough(this);
                    Unreadable = false;
                }
                catch (UnityException) { Unreadable = true; }
                catch (System.IO.IOException) { Unreadable = true; }
                catch (ArgumentException) { Unreadable = true; }
            }
        }

        private readonly Dictionary<long, MultiBlocker> multiBlockerCache = new Dictionary<long, MultiBlocker>();
        private readonly List<MultiBlocker> multiBlockers = new List<MultiBlocker>();
        private readonly List<MultiPaintTarget> multiViewTargets = new List<MultiPaintTarget>();
        private bool multiBlockersReady;
        private bool multiBlockersForNormals;
        private int multiViewLayers;
        private Texture2D multiCursor;
        private readonly Color32[] multiCursorPixels = new Color32[32*32];
        private float nextMultiCursor;
        private bool showMultiBrushCoverage;
        // Cursor feedback reuses the blocker found by the existing ray test.
        // A miss without an identified blocker keeps the generic unavailable icon.
        private MultiBlocker lastMultiRayBlocker;
        private bool paintRayTiledBlocked;
        private MultiPaintTarget tiledRayPart; // By Claude (0.50.278): the checked mesh that set it, for the reason beside the icon

        private void InvalidateMultiOccluders(bool release = false)
        {
            multiBlockersReady = false;
            multiBlockers.Clear();
            multiViewTargets.Clear();
            nextMultiCursor = 0;
            if (!release) return;
            lastMultiGpuGeometry = null;
            multiWrapGeometry = null;
            multiBlockerCache.Clear();
            ForgetMainAlphaCutouts();
            if (multiCursor) UnityEngine.Object.Destroy(multiCursor);
            multiCursor = null;
        }

        private MultiGpuGeometryBook lastMultiGpuGeometry;
        private MultiGpuGeometryBook BuildMultiGpuGeometryBook(bool useWrap=false, DrawingSession guided=null)
        {
            var camera=Camera.main;
            if (!camera) throw new NotSupportedException("There is no painting camera.");
            CollectMultiBlockers(camera);
            var protectedShells=DrawingShells(guided);
            var receivers=new List<MultiGpuGeometryBook.Target>(multiViewTargets.Count);
            foreach(var targetPart in multiViewTargets)
            {
                if(!targetPart.Visible) continue;
                if(targetPart.Surface==null || targetPart.Surface.Surface==null)
                    throw new NotSupportedException("The selected mesh has no captured surface.");
                receivers.Add(new MultiGpuGeometryBook.Target(targetPart.Document,targetPart.Surface,
                    protectedShells!=null && protectedShells.Contains(targetPart.Surface)));
            }
            var blockers=new List<BrushSurface>(multiBlockers.Count);
            var closed=new List<Bounds>();
            foreach(var blocker in multiBlockers)
            {
                if(!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy) continue;
                blocker.Capture();
                if(blocker.Unreadable) closed.Add(blocker.Bounds);
                else
                {
                    if (blocker.Tree.UncheckedBodyContact && !TexturePaintGpuNative.SupportsBodyContact)
                        throw new NotSupportedException("Install the matching GPU helper to paint close to the body using the GPU.");
                    blockers.Add(blocker.Tree);
                }
            }
            MultiWrapGeometry wrapping=useWrap ? PrepareMultiWrapGeometry() : null;
            // By Claude (0.43.46): same layout -> positions (and moved alpha masks) refreshed
            // in place and refitted on the GPU; a new book only when the meshes changed.
            string difference=lastMultiGpuGeometry==null ? "no previous scene" : lastMultiGpuGeometry.LayoutDifference(receivers,blockers,closed,wrapping);
            if(difference==null && !lastMultiGpuGeometry.Refresh(closed,wrapping))difference="alpha masks changed (GPU helper cannot refit them)";
            if(difference!=null)
            {
                LogSceneRebuild("multi-mesh: "+difference,true);
                lastMultiGpuGeometry=new MultiGpuGeometryBook(receivers,blockers,closed,wrapping);
            }
            lastMultiGpuGeometry.ValidateView(camera.transform.position);
            return lastMultiGpuGeometry;
        }

        private bool IsMultiViewTarget(MultiPaintTarget t, int layers, bool forNormals)
        {
            return t.Visible && (layers & (1 << t.Renderer.gameObject.layer)) != 0 &&
                PaintSurfaceVisibility.DrawsPaintSurface(t.Renderer, t.Original) && t.Surface != null &&
                !t.Surface.MissingHairGlossUvs && (forNormals || !MultiTargetTiled(t));
        }

        private void CollectMultiBlockers(Camera camera, bool forNormals = false)
        {
            if (multiBlockersReady && multiViewLayers==camera.cullingMask && multiBlockersForNormals==forNormals) return;
            multiViewLayers=camera.cullingMask;
            multiBlockersForNormals=forNormals;
            multiViewTargets.Clear();
            // Vertex normals use the mesh, so too much texture tiling doesn't block the tool.
            foreach (var t in multiTargets)
                if (IsMultiViewTarget(t, multiViewLayers, forNormals)) // By Claude (0.43.14)
                    multiViewTargets.Add(t);
            multiBlockers.Clear();
            // By Claude (0.41.10): a single checked slot used to skip blockers, so
            // with only one checked mesh shown (the others hidden by clothing state)
            // the body and other meshes stopped blocking and the brush reached the
            // far side of the garment through the body. Blockers now always apply.
            foreach (var entry in targets)
            {
                var renderer = entry.Renderer;
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
                var skin = renderer as SkinnedMeshRenderer;
                var filter = skin ? null : renderer.GetComponent<MeshFilter>();
                var mesh = skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
                if (!mesh) continue;
                var materials = renderer.sharedMaterials;
                for (int i=0; i<materials.Length; i++)
                {
                    int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, i);
                    if (submesh < 0 || !PaintSurfaceVisibility.DrawsPaintSurface(renderer, materials[i]) ||
                        mesh.GetTopology(submesh) != MeshTopology.Triangles) continue;
                    bool selected = false;
                    foreach (var t in multiTargets)
                        if (t.Renderer == renderer && PaintingMeshIdentity.SubmeshForMaterial(mesh, t.Slot) == submesh &&
                            t.Surface != null && !t.Surface.MissingHairGlossUvs && (forNormals || !MultiTargetTiled(t))) { selected = true; break; }
                    if (selected) continue;
                    long key = ((long)renderer.GetInstanceID()<<32) | (uint)i;
                    MultiBlocker blocker;
                    if (!multiBlockerCache.TryGetValue(key,out blocker) || blocker.Mesh != mesh || blocker.Renderer != renderer)
                        multiBlockerCache[key] = blocker = new MultiBlocker { Painter=this, Renderer=renderer, Mesh=mesh, Slot=i };
                    blocker.Material = materials[i];
                    blocker.Bounds = renderer.bounds;
                    blocker.Captured = false;
                    multiBlockers.Add(blocker);
                }
            }
            multiBlockersReady = true;
        }

        private bool BehindUnselectedSurface(Ray ray, float limit, bool precise)
        {
            var blocker = FindUnselectedBlocker(ray, limit, precise);
            if (blocker == null) return false;
            lastMultiRayBlocker = blocker;
            return true;
        }

        private MultiBlocker FindUnselectedBlocker(Ray ray, float limit, bool precise)
        {
            foreach (var blocker in multiBlockers)
            {
                float enter;
                if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy) continue;
                if (!blocker.Bounds.IntersectRay(ray,out enter) || enter>limit) continue;
                if (blocker.BlocksRay(ray, limit, precise)) return blocker;
            }
            return null;
        }

        private bool PaintRaycast(Camera camera, Vector2 screen, out TexturePaintSurface.Hit hit, bool forNormals = false)
        {
            paintRayTiledBlocked=false;
            Ray ray=ScreenRay(camera,screen);
            if (!PaintAcrossCheckedMeshes)
            {
                // By Claude (0.43.35): other visible meshes block the ray, as in multi-mesh painting.
                if (surface == null || surface.MissingHairGlossUvs)
                {
                    hit = default(TexturePaintSurface.Hit);
                    return false;
                }
                bool found = surface.Raycast(ray,out hit);
                if (!forNormals) found = CorrectDisplacedHit(camera, screen, ray, surface, found, ref hit);
                if (!found) return false;
                CollectSingleBlockers(camera);
                return !BehindOtherMesh(ray, Vector3.Dot(hit.Point-ray.origin,ray.direction)-.000015f);
            }
            CollectMultiBlockers(camera, forNormals);
            if(MultiRaycast(ray,out hit))return forNormals || CorrectDisplacedHit(camera,screen,ray,multiHitSurface,true,ref hit);
            if(!forNormals && lastMultiRayBlocker!=null && !lastMultiRayBlocker.Unreadable)
                foreach(var part in multiTargets)
                    if(part.Renderer==lastMultiRayBlocker.Renderer && part.Slot==lastMultiRayBlocker.Slot && MultiTargetTiled(part))
                    { paintRayTiledBlocked=true;tiledRayPart=part;break; }
            // Joined wrapping needs a real seed on a checked face. A projected
            // centre borrowed across empty space is only valid for flat stamps.
            if(wrapSurface || !forNormals && tool == 4)return false;
            // The cursor can be centered in the zipper/gap between two panels.
            // Borrow depth from a visible panel under the footprint; placing its
            // tangent plane on the ORIGINAL ray keeps the artwork centered.
            for(int ring=0;ring<4;ring++)
            {
                float reach=radius*(.08f+ring*.3f);
                for(int side=0;side<8;side++)
                {
                    float angle=side*(Mathf.PI/4f);
                    Vector2 around=screen+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*reach;
                    TexturePaintSurface.Hit nearby;
                    if(!MultiRaycast(ScreenRay(camera,around),out nearby))continue;
                    if(!TexturePaintSurface.TryPlaceMultiCenter(ray,nearby,WorldRadius(camera,nearby.Point),out hit))continue;
                    paintRayTiledBlocked=false;
                    return true;
                }
            }
            return false;
        }

        // By Claude (0.41.15): the checked mesh found by the last successful
        // MultiRaycast. Read it right after PaintRaycast.
        private TexturePaintSurface multiHitSurface;
        private bool MultiRaycast(Ray ray, out TexturePaintSurface.Hit hit)
        {
            return RaycastMultiPoint(ray, out hit, false);
        }

        private bool RaycastMultiPoint(Ray ray, out TexturePaintSurface.Hit hit, bool precise)
        {
            lastMultiRayBlocker=null;
            if (precise) multiHitSurface = null;
            hit = default(TexturePaintSurface.Hit);
            TexturePaintSurface nearest = null;
            float best = float.PositiveInfinity;
            foreach (var t in multiViewTargets)
            {
                var s=t.Surface;
                TexturePaintSurface.Hit candidate;
                if (precise && !t.Visible) continue;
                if (s==null || s.Surface==null || !s.Bounds.IntersectRay(ray) || !s.Raycast(ray,out candidate)) continue;
                float distance=Vector3.Dot(candidate.Point-ray.origin,ray.direction);
                // Multiple checked material passes can hit exactly the same face.
                // Use the focused pass's UV mapping for the hit in that case.
                if (distance > best || (distance == best && (t.Renderer != target || t.Slot != slot))) continue;
                hit=candidate; best=distance; nearest=s;
            }
            if (nearest==null || BehindUnselectedSurface(ray,best-.000015f,precise)) return false;
            multiHitSurface=nearest; // By Claude (0.41.15): the mesh under the brush.
            return true;
        }

        // Conservative broad phase for the cone of rays between the eye and
        // the entire dab. Native renderer access and geometry baking stay out
        // of the per-texel loop.
        private static bool InDabCone(Bounds bounds, Vector3 eye, Vector3 axis, float end, float radius)
        {
            Vector3 offset=bounds.center-eye;
            float along=Vector3.Dot(offset,axis), extent=bounds.extents.magnitude;
            if (along+extent<0 || along-extent>end+radius) return false;
            float cone=radius*Mathf.Max(0,along+extent)/Mathf.Max(.000001f,end-radius);
            return (offset-axis*along).sqrMagnitude<=(cone+extent)*(cone+extent);
        }

        private sealed class DabOcclusion
        {
            private readonly List<BrushSurface> checkedPieces = new List<BrushSurface>();
            private readonly List<BrushSurface> trees = new List<BrushSurface>();
            private readonly List<Bounds> closed = new List<Bounds>();
            private readonly Vector3 eye;
            private readonly Func<Ray,float,bool> strictBlockers;
            internal DabOcclusion(TexturePaintingPanel panel, TexturePaintSurface own, PaintSample sample, float radius,MultiWrapGeometry wrapping=null,int wrapComponent=0)
            {
                eye=sample.View;
                strictBlockers=BlocksStrict;
                Vector3 delta=sample.Hit.Point-eye;
                float end=delta.magnitude;
                Vector3 axis=delta/Mathf.Max(.000001f,end);
                if(wrapping!=null)
                {
                    foreach(var other in wrapping.OtherComponents(wrapComponent))
                        if(InDabCone(other.Bounds,eye,axis,end,radius))checkedPieces.Add(other.Tree);
                }
                else foreach(var t in panel.multiViewTargets)
                {
                    var s=t.Surface;
                    if(s!=null && s!=own && s.Surface!=null && t.Visible && InDabCone(s.Bounds,eye,axis,end,radius)) checkedPieces.Add(s.Surface);
                }
                foreach(var blocker in panel.multiBlockers)
                {
                    if(!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy ||
                        !InDabCone(blocker.Bounds,eye,axis,end,radius)) continue;
                    blocker.Capture();
                    if(blocker.Unreadable) closed.Add(blocker.Bounds);
                    else trees.Add(blocker.Tree);
                }
            }
            internal bool Blocks(Vector3 point, ref BrushSurface.TexelFootprint footprint)
            {
                Vector3 delta=point-eye;float distance=delta.magnitude;
                if(distance<=0f)return true;
                Ray ray=new Ray(eye,delta/distance);
                float limit=distance-.000015f;
                if(footprint.Strict)return BlocksStrict(ray,limit);
                if(UncheckedBlocks(ray,limit))return true;
                footprint.StrictBlockers=strictBlockers;
                foreach (var piece in checkedPieces)
                    if (piece.BlocksPaintTexel(ray,limit,point,ref footprint)) return true;
                return false;
            }

            private bool BlocksStrict(Ray ray,float limit)
            {
                if(UncheckedBlocks(ray,limit))return true;
                foreach(var piece in checkedPieces)
                {
                    BrushSurface.Hit hit;
                    if(piece.Raycast(ray,out hit) && hit.Distance<limit-BrushSurface.MeshContactDistance)return true;
                }
                return false;
            }

            private bool UncheckedBlocks(Ray ray,float limit)
            {
                foreach(var tree in trees)
                {
                    if(tree.BlocksUncheckedPaint(ray, limit))return true;
                }
                foreach(var box in closed)
                {
                    float enter;
                    if(box.IntersectRay(ray,out enter)&&enter<limit)return true;
                }
                return false;
            }
        }

        private static bool HasMultiSmearDelta(TexturePaintSurface previous, TexturePaintSurface current)
        {
            return previous != null && ReferenceEquals(previous, current);
        }

        private GroupedSmearDab groupedSmearDab;

        private GroupedSmearDab GetGroupedSmearDab()
        {
            if (groupedSmearDab != null) return groupedSmearDab;
            var documents = new Dictionary<TexturePaintSurface,TexturePaintDocument>();
            foreach (var target in multiViewTargets)
                if (target.Visible && target.Surface != null && target.Document != null)
                    documents[target.Surface] = target.Document;
            return groupedSmearDab = new GroupedSmearDab(documents);
        }

        private MultiWrapGeometry SmearGeometry(List<PaintSample> samples, bool wrap, bool joined)
        {
            return wrap || (joined && samples.Exists(s => s.PreviousSmearSurface != null && s.Delta.sqrMagnitude >= 1e-14f))
                ? PrepareMultiWrapGeometry() : null;
        }

        private MultiWrapGeometry.PreparedPatch SmearDonorPatch(MultiWrapGeometry geometry, PaintSample sample,
            bool joined, bool wrap, TextureBrushShape shape, float maximumBend)
        {
            if (!joined || geometry == null || sample.PreviousSmearSurface == null) return null;
            float radius = sample.Radius + sample.Delta.magnitude;
            if (!wrap && !geometry.NearSmearJoin(sample.OwnerSurface, sample.Hit.Point,
                radius + (shape == null ? 0f : .42f * sample.Radius))) return null;
            try
            {
                return geometry.CreatePatch(sample.OwnerSurface, sample.Hit, radius, sample.Right, sample.Up,
                    maximumBend, TexturePaintWrapMode.Legacy, WrapReceiverVisible);
            }
            catch (TexturePaintWrapException)
            {
                if (wrap) throw;
                return null;
            }
        }

        private IEnumerable<int> RunMultiCpuSamples(List<PaintSample> samples,Color color,int bits,float strokeFlow,float strokeOpacity,float feather,bool erase,TextureBrushShape shape,bool useOriginalColors,bool wrap,float maximumBend,int blur=0,
            bool fitStamp=false,float stampAspect=1f,bool smear=false)
        {
            return RasterMultiSamples(samples,color,bits,strokeFlow,strokeOpacity,feather,erase,shape,useOriginalColors,wrap,
                maximumBend,blur,fitStamp,stampAspect,smear,null);
        }

        private IEnumerable<int> RasterMultiSamples(List<PaintSample> samples,Color color,int bits,float strokeFlow,float strokeOpacity,float feather,
            bool erase,TextureBrushShape shape,bool useOriginalColors,bool wrap,float maximumBend,int blur,bool fitStamp,float stampAspect,
            bool smear,GpuSmearPackets packets)
        {
            // Different renderers may share a working image. A single accepted
            // contribution per texel per dab keeps shared UVs at normal opacity.
            var marks = new Dictionary<TexturePaintDocument,TexturePaintSurface>();
            var smearDab = smear ? GetGroupedSmearDab() : null;
            bool joinedSmear = smear && !multiViewTargets.Exists(t => t.Document != null && t.Document.IsNormalMap);
            MultiWrapGeometry wrapping=SmearGeometry(samples,wrap,joinedSmear);
            foreach (var sample in samples)
            {
                if (smear && sample.Delta.sqrMagnitude < 1e-14f) continue;
                marks.Clear();
                if (packets != null) packets.BeginDab();
                var lining=smear ? null : PairLining(sample,true);
                if (sample.LiningOnly && lining == null) { NoteLiningMiss(); continue; }
                MultiWrapGeometry.PreparedPatch patch = null;
                var donorPatch = SmearDonorPatch(wrapping,sample,joinedSmear,wrap,shape,maximumBend);
                bool changesOwner = sample.PreviousSmearSurface != null && !HasMultiSmearDelta(sample.PreviousSmearSurface, sample.OwnerSurface);
                if (wrap && joinedSmear)
                {
                    if (donorPatch == null) continue;
                    patch = donorPatch;
                }
                else if (wrap && !sample.LiningOnly)
                {
                    var prepared = new MultiStampPatch();
                    foreach (int work in PrepareMultiStampPatch(wrapping, sample, shape, maximumBend, fitStamp, stampAspect, prepared))
                        yield return work;
                    if (prepared.Cancelled) yield break;
                    patch = prepared.Patch;
                }
                if (smear)
                {
                    bool wantsDonorChart = changesOwner || (wrap && joinedSmear);
                    bool mapped = smearDab.Begin(donorPatch, sample.PreviousSmearSurface, sample.PreviousSmearHit, !wantsDonorChart);
                    if (wantsDonorChart && !mapped) continue;
                }
                float reach=sample.Radius*(shape==null?1f:1.414214f);
                // Include the actual mapped geometry in the blocker broad phase,
                // including tiny accepted seam gaps and curved chart distortion.
                if(patch!=null)reach=Mathf.Max(reach,patch.WorldReach);
                if (!sample.LiningOnly)
                foreach (var t in multiViewTargets)
                {
                    var s=t.Surface; var doc=t.Document;
                    if (!t.Visible || s==null || s.Surface==null || doc==null) continue;
                    ITexturePaintWrapMap map=patch==null ? null : patch.ForSurface(s);
                    if(patch!=null ? map==null : s.Bounds.SqrDistance(sample.Hit.Point)>reach*reach)continue;
                    TexturePaintSurface owner;
                    if (!marks.TryGetValue(doc,out owner))
                    {
                        owner=s;
                        marks.Add(doc,owner);
                        owner.ClearStamp(doc.Width*doc.Height);
                    }
                    // By Claude (0.43.50): a wrapped impression follows its connected surface;
                    // other meshes and other wrap groups no longer block it (user decision).
                    TexturePaintSurface.TexelBlocked blocks=null;
                    if(patch==null) blocks=new DabOcclusion(this,s,sample,reach,wrap ? wrapping : null,0).Blocks;
                    foreach (int work in s.StampWithCoverage(doc,sample.Hit,sample.View,sample.Radius,color,bits,DabFlow(sample,strokeFlow),DabOpacity(sample,strokeOpacity),DabSoftness(sample,feather),
                        erase,shape,sample.Right,sample.Up,sample.Delta,smear,wrap,maximumBend,useOriginalColors,owner,blocks,map,blur,sample.StableRound,
                        smearDab)) yield return work;
                }
                if(lining!=null)
                {
                    var doc=lining.Document; var inner=lining.Inner;
                    TexturePaintSurface owner;
                    if(!marks.TryGetValue(doc,out owner)) { owner=inner; owner.ClearStamp(doc.Width*doc.Height); }
                    ITexturePaintWrapMap map=null;
                    if(wrap)
                    {
                        var prepared=new MultiStampPatch();
                        foreach(int work in PrepareMultiStampPatch(wrapping,LiningSample(sample,lining),shape,maximumBend,fitStamp,stampAspect,prepared)) yield return work;
                        if(prepared.Cancelled) yield break;
                        if(prepared.Patch!=null) map=prepared.Patch.ForSurface(inner);
                    }
                    foreach(int work in inner.StampLiningCoverage(doc,lining.Hit,sample.View,sample.Radius,color,bits,DabFlow(sample,strokeFlow),DabOpacity(sample,strokeOpacity),DabSoftness(sample,feather),
                        erase,shape,sample.Right,sample.Up,Vector3.zero,false,wrap,maximumBend,useOriginalColors,owner,null,map,0,sample.StableRound,lining)) yield return work;
                }
                if (packets != null && packets.Any)
                {
                    foreach (int wait in packets.Submit()) yield return wait;
                    gpuSubmitted = true;
                    yield return 1;
                }
            }
        }

        private void DrawMultiFootprint(Camera camera,Vector2 mouse)
        {
            // A small screen-space proof of which part of the impression reaches
            // the garment. Use the same brush frame and geometric depth limits.
            const int n=32;
            float extent=radius*1.42f;
            Rect bounds=new Rect(mouse.x-extent,mouse.y-extent,extent*2,extent*2);
            if (inputWindow.Overlaps(bounds) || (checklistBounds.width>0 && checklistBounds.Overlaps(bounds)) || ToolbarOverlaps(bounds)) return;
            if (!multiCursor)
            {
                multiCursor=new Texture2D(n,n,TextureFormat.RGBA32,false);
                multiCursor.hideFlags=HideFlags.HideAndDontSave;multiCursor.wrapMode=TextureWrapMode.Clamp;
            }
            if (Time.realtimeSinceStartup>=nextMultiCursor)
            {
                nextMultiCursor=Time.realtimeSinceStartup+.08f;
                var shape=StrokeShape(true);
                var filter=shape==null?default(TextureBrushShape.Filter):shape.PrepareFilter(Math.Max(shape.Width,shape.Height)/(float)n);
                var rot=Quaternion.AngleAxis(brushRotation,camera.transform.forward);
                Vector3 right=rot*camera.transform.right,up=rot*camera.transform.up;
                Color32 tint=tool==1?(Color32)Color.white:(Color32)WorldBrushColor;
                for (int y=0;y<n;y++) for (int x=0;x<n;x++)
                {
                    int index=y*n+x;multiCursorPixels[index]=new Color32();
                    Vector2 pt=new Vector2(bounds.xMin+(x+.5f)*bounds.width/n,bounds.yMax-(y+.5f)*bounds.height/n);
                    TexturePaintSurface.Hit nearby;
                    if (!MultiRaycast(ScreenRay(camera,pt),out nearby)) continue;
                    Vector3 delta=nearby.Point-hover.Point;
                    if (Mathf.Abs(Vector3.Dot(nearby.Normal,hover.Normal))<.2f || Mathf.Abs(Vector3.Dot(delta,hover.Normal))>hoverRadius*.45f) continue;
                    float u=Vector3.Dot(delta,right)/hoverRadius,v=Vector3.Dot(delta,up)/hoverRadius;
                    float distance=shape==null?delta.magnitude/hoverRadius:Mathf.Max(Mathf.Abs(u),Mathf.Abs(v));
                    if (distance>1f) continue;
                    Color32 value=tint;
                    float weight=1;
                    if (shape!=null)
                        weight=GroupBrushHasColors?filter.SampleColor(u,v,out value.r,out value.g,out value.b):filter.Sample(u,v);
                    float soft=brushShape==null&&Mathf.Abs(brushAspect-1f)>.001f?0:softness;
                    if (soft>.001f) weight*=brushShape==null ? RoundBrushWeight(distance,soft,BrushFalloff.Edited) : 1-Mathf.SmoothStep(0,1,Mathf.Clamp01((distance-(1-soft))/soft));
                    value.a=(byte)Mathf.RoundToInt(170f*opacity*weight);multiCursorPixels[index]=value;
                }
                multiCursor.SetPixels32(multiCursorPixels);
                multiCursor.Apply(false,false);
            }
            GUI.DrawTexture(bounds,multiCursor);
        }
    }
}
