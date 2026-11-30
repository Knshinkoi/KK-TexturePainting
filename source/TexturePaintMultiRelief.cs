using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool reliefViewedOnly;

        private sealed class ReliefGroup
        {
            internal readonly List<ReliefSource> Parts = new List<ReliefSource>();
            internal readonly Dictionary<TexturePaintDocument, ReliefShape> Shapes = new Dictionary<TexturePaintDocument, ReliefShape>();
            internal readonly HashSet<long> Checked = new HashSet<long>();
            internal ReliefSource Focus;
            internal int Empty, Unavailable;
            internal long Bytes;
        }

        private sealed class ReliefShape
        {
            internal TexturePaintDocument Document;
            internal byte[] Area;
            internal uint[] MeshPixels;
            internal int Width, Height;
            internal bool Repeat;
        }

        private bool CanGroupRelief()
        {
            return PaintAcrossCheckedMeshes && mode == multiMode && MultiModeSupported(mode) && HasCheckedPaintFocus;
        }

        private bool UseCheckedRelief() { return !reliefViewedOnly && CanGroupRelief(); }

        private static bool ReliefSelectionOn(MultiPaintTarget item)
        {
            return item.Document.ColorSelectionCount > 0 || item.Surface != null && item.Surface.SelectedFaces.Count > 0;
        }

        private bool AnyGroupedReliefSelection()
        {
            return multiTargets.Exists(item => item.Visible && ReliefSelectionOn(item));
        }

        private bool GroupReliefCanStart()
        {
            if (!reliefSelection && reliefColor && reliefSeed < 0) return false;
            bool selectedOnly = reliefSelection || AnyGroupedReliefSelection();
            return multiTargets.Exists(item => item.Visible && SupportsPaintMode(item.Original,item.Renderer,item.Slot,reliefMode) &&
                (!selectedOnly || ReliefSelectionOn(item)) && (reliefSelection || (item.Document.Active.Tiles.Count > 0 &&
                item.Document.Active.Opacity > 0 && (!reliefColor || !reliefConnected || item.Document==document))));
        }

        private ReliefSource CaptureGroupedReliefSource()
        {
            CaptureSurface();
            CaptureMultiSurfaces();
            var group = new ReliefGroup();
            foreach (var row in EquippedChecklistRows())
                if (row.Checked) group.Checked.Add(ChecklistSlot(row.Renderer,row.Info.Slot));
            group.Unavailable = Math.Max(0,group.Checked.Count-multiTargets.Count);
            var src = new ReliefSource {
                Group=group, Piece=target, Slot=slot, Material=MultiOriginalMaterial(target,slot), Doc=document, Layer=document.Active,
                SourceMode=mode, SourceOverlay=overlayType, Destination=reliefMode, Selection=reliefSelection, Chosen=reliefSourceChosen,
                Seed=reliefSeed, Name=reliefSelection ? "Selection relief" : "Layer relief"
            };
            int wanted = 0;
            if (!reliefSelection && reliefColor && (reliefSeed<0 || reliefSeed>=document.Width*document.Height ||
                !LayerReliefBake.PaintedColor(document.Active,document.Width,reliefSeed,out wanted)))
                throw new InvalidOperationException("Pick a painted color on the displayed layer first.");

            bool selectedOnly=reliefSelection || AnyGroupedReliefSelection();
            var faceLimited = new HashSet<TexturePaintDocument>();
            foreach (var item in multiTargets)
                if (item.Visible && item.Surface!=null && item.Surface.SelectedFaces.Count>0) faceLimited.Add(item.Document);
            foreach (var item in multiTargets)
            {
                if (!item.Visible || !SupportsPaintMode(item.Original,item.Renderer,item.Slot,reliefMode))
                { ++group.Unavailable; continue; }
                if (!MultiTargetCurrent(item) || item.Document.Property!=document.Property || item.Surface==null)
                    throw new InvalidOperationException("A checked painting target changed. Preview relief again.");
                if (selectedOnly && (!ReliefSelectionOn(item) || faceLimited.Contains(item.Document) && item.Surface.SelectedFaces.Count==0) ||
                    !reliefSelection && (item.Document.Active.Tiles.Count==0 || item.Document.Active.Opacity<=0 ||
                    reliefColor && reliefConnected && item.Document!=document))
                { ++group.Empty; continue; }

                var d=item.Document;
                long pixels=(long)d.Width*d.Height;
                var geometry=item.Surface;
                if (geometry.Triangles==null || geometry.UV==null)
                    throw new InvalidOperationException(item.Renderer.name+" has no usable UVs for this artwork.");
                long geometryBytes=geometry.Triangles.LongLength*4+geometry.UV.LongLength*8+
                    (geometry.SourceFaces==null ? 0 : geometry.SourceFaces.LongLength*4);
                EnsureWorkspaceGrowth(group.Bytes + pixels*(reliefColor && reliefConnected ? 8 : 3) + geometryBytes);
                var area=ReadGroupedReliefArea(item,selectedOnly,wanted);
                if (area==null || !Array.Exists(area,p=>p!=0)) { ++group.Empty; continue; }
                var normal=AssignedPaintTexture(item.Original,Properties[reliefMode]);
                if (!ReliefWrapSupported(item.Source) || !ReliefWrapSupported(normal))
                    throw new InvalidOperationException(item.Renderer.name+" needs Repeat or Clamp texture wrapping to transfer relief.");
                var mapping=CaptureSelectionTransferMapping(geometry);
                if (mapping==null || !mapping.HasUvs)
                    throw new InvalidOperationException(item.Renderer.name+" has no usable UVs to transfer relief.");
                var part=new ReliefSource { Piece=item.Renderer, Slot=item.Slot, Material=item.Original, Doc=d, Layer=d.Active,
                    Width=d.Width, Height=d.Height, Mask=area, Mapping=mapping, NormalImage=normal };
                group.Parts.Add(part);
                group.Bytes+=part.Bytes;
                if (group.Focus==null || item.Renderer==target && item.Slot==slot) group.Focus=part;
            }
            if (group.Focus==null) throw new InvalidOperationException("No checked material has both the chosen source area and the selected normal map.");
            return src;
        }

        private static bool ReliefWrapSupported(Texture image)
        {
            return !image || image.wrapMode==TextureWrapMode.Repeat || image.wrapMode==TextureWrapMode.Clamp;
        }

        private byte[] ReadGroupedReliefArea(MultiPaintTarget item,bool selectedOnly,int wanted)
        {
            var d=item.Document;
            byte[] selected=null;
            if (selectedOnly)
            {
                if (item.Surface.SelectedFaces.Count>0)
                {
                    selected=item.Surface.SelectedFacesMask(d.Width,d.Height);
                    if (d.ColorSelectionCount>0)
                        for (int i=0;i<selected.Length;i++) if (selected[i]!=0) selected[i]=d.ColorSelectionMask[i];
                }
                else if (d.ColorSelectionCount>0) selected=d.ColorSelectionMask;
            }
            if (reliefSelection)
                return selected!=null && ReferenceEquals(selected,d.ColorSelectionMask) ? (byte[])selected.Clone() : selected;
            byte[] paint;
            if (!reliefColor) paint=LayerReliefBake.Coverage(d.Active,d.Width,d.Height);
            else if (reliefConnected) paint=LayerReliefBake.ColorArea(d.Active,d.Width,d.Height,reliefSeed,reliefTolerance,true);
            else paint=LayerReliefBake.MatchingColors(d.Active,d.Width,d.Height,wanted,reliefTolerance);
            if (selected!=null) for (int i=0;i<paint.Length;i++) paint[i]=Math.Min(paint[i],selected[i]);
            return paint;
        }

        private void CheckGroupedReliefTargets(ReliefSource src)
        {
            var group=src.Group;
            if (!MultiMeshPainting || mode!=src.Destination || multiMode!=src.Destination ||
                target!=group.Focus.Piece || slot!=group.Focus.Slot || document==null || document.Property!=Properties[src.Destination])
                throw new InvalidOperationException("The selected normal map did not open. Preview relief again.");
            int checkedCount=0;
            foreach (var row in EquippedChecklistRows())
                if (row.Checked)
                {
                    ++checkedCount;
                    if (!group.Checked.Contains(ChecklistSlot(row.Renderer,row.Info.Slot)))
                        throw new InvalidOperationException("The checked meshes changed. Start a new relief preview.");
                }
            if (checkedCount!=group.Checked.Count) throw new InvalidOperationException("The checked meshes changed. Start a new relief preview.");
            foreach (var part in group.Parts)
            {
                var item=FindMultiTarget(part.Piece,part.Slot);
                if (item==null || !item.Visible || item.Original!=part.Material || !MultiTargetCurrent(item) ||
                    item.Source!=part.NormalImage || !BakeDocumentOpen(part.Doc) || part.Width!=part.Doc.Width || part.Height!=part.Doc.Height ||
                    (part.NormalDocument!=null && item.Document!=part.NormalDocument))
                    throw new InvalidOperationException("A checked relief source or normal map changed. Start a new relief preview.");
                part.NormalDocument=item.Document;
            }
        }

        private void QueueGroupedRelief(ReliefSource src,BakePreview previous)
        {
            CheckGroupedReliefTargets(src);
            foreach (var part in src.Group.Parts)
                if (!BakeLayerAvailable(previous,part.NormalDocument)) throw new InvalidOperationException("One of the destination normal maps has no free layer slot.");
            reliefSource=src;
            var work=GenerateGroupedRelief(src,previous,reliefEdge,reliefRecess ? -reliefStrength : reliefStrength);
            jobs.Enqueue(RunGroupedRelief(src,previous,work).GetEnumerator());
            ReportBakeStatus(BakeReliefTile,"Preparing relief on the checked "+Modes[reliefMode]+" textures…");
        }

        private IEnumerable<int> GenerateGroupedRelief(ReliefSource src,BakePreview previous,int edge,float strength)
        {
            var group=src.Group;
            if (previous==null)
            {
                foreach (var part in group.Parts)
                {
                    var item=FindMultiTarget(part.Piece,part.Slot);
                    var d=part.NormalDocument;
                    var geometry=item.Surface;
                    long pixels=(long)d.Width*d.Height;
                    EnsureWorkspaceGrowth(4*pixels+geometry.UV.LongLength*8);
                    var uv=CaptureMappedSelectionUvs(geometry);
                    if (uv==null || !part.Mapping.MatchesTopology(geometry))
                        throw new InvalidOperationException(part.Piece.name+" has incompatible geometry between the artwork and normal map.");
                    var shape=GetReliefShape(group,d,geometry.Repeat);
                    byte[] mapped=part.Mask;
                    if (part.Mapping.MatchesUvs(uv,geometry.Repeat))
                    {
                        if (part.Width!=d.Width || part.Height!=d.Height)
                        {
                            mapped=new byte[pixels];
                            foreach (var step in LayerReliefBake.ResizeCoverage(part.Mask,part.Width,part.Height,mapped,d.Width,d.Height,geometry.Repeat))
                                yield return step;
                        }
                    }
                    else
                    {
                        mapped=new byte[pixels];
                        if (!RasterSelectionTransfer(part.Mask,part.Width,part.Height,part.Mapping,uv,geometry.Triangles,geometry.Repeat,mapped,d.Width,d.Height,true))
                            throw new InvalidOperationException("The UV transfer for "+part.Piece.name+" is too large. Reduce its tiling and preview again.");
                    }
                    var occupied=geometry.PaintedTexelMask(d.Width,d.Height);
                    MergeGroupedReliefArea(shape.Area,shape.MeshPixels,mapped,occupied);
                    group.Bytes-=part.Bytes;
                    part.Mapping=null; part.Mask=null; mapped=null;
                    yield return 1;
                }
                var shown=group.Shapes[document];
                src.Mask=shown.Area; src.Width=shown.Width; src.Height=shown.Height;
            }
            var outputs=new List<GroupedReliefOutput>();
            bool linear=QualitySettings.activeColorSpace==ColorSpace.Linear;
            foreach (var shape in group.Shapes.Values)
            {
                var d=shape.Document;
                if (d.Width!=shape.Width || d.Height!=shape.Height)
                    throw new InvalidOperationException("A destination normal map was resized. Start a new relief preview.");
                if (!Array.Exists(shape.Area,p=>p!=0)) continue;
                long scratch=LayerReliefBake.ScratchBytes(d.Width,d.Height,edge,shape.Repeat)+(long)d.Width*d.Height*4;
                EnsureWorkspaceGrowth(scratch);
                byte[] below=ReadBelowBakePreview(previous,d,pixels=>(byte[])pixels.Clone());
                reliefScratch+=scratch;
                var output=new GroupedReliefOutput { Document=d, Name=src.Name, Revision=d.GpuRevision, Tiles=new Dictionary<int,byte[]>() };
                outputs.Add(output);
                int reserved=0;
                Action reserve=delegate {
                    if (output.Tiles.Count<reserved) return;
                    int batch=16;
                    while (batch>1 && !AllowWorkspaceGrowth((long)batch*TexturePaintDocument.TileBytes)) batch/=2;
                    long bytes=(long)batch*TexturePaintDocument.TileBytes;
                    EnsureWorkspaceGrowth(bytes);
                    reliefScratch+=bytes;
                    reserved+=batch;
                };
                foreach (var step in LayerReliefBake.BuildMappedArea(shape.Area,d.Width,d.Height,below,d.Width,d.Height,edge,strength,
                    shape.Repeat,linear,output.Tiles,reserve,shape.MeshPixels)) yield return step;
                below=null;
                reliefScratch-=scratch+(long)(reserved-output.Tiles.Count)*TexturePaintDocument.TileBytes;
            }
            CheckGroupedReliefTargets(src);
            reliefScratch=0; // ownership of these tiles passes to the transaction
            InstallGroupedReliefPreview(previous,outputs,src.Name);
            if (group.Empty+group.Unavailable>0)
                ReportBakeStatus(BakeReliefTile,bakeStatusText+
                    (group.Empty==0 ? "" : " "+group.Empty+" checked "+(group.Empty==1 ? "slot had" : "slots had")+" no source area.")+
                    (group.Unavailable==0 ? "" : " "+group.Unavailable+" checked "+(group.Unavailable==1 ? "slot was" : "slots were")+" hidden or unavailable."));
        }

        private static ReliefShape GetReliefShape(ReliefGroup group,TexturePaintDocument dst,bool repeat)
        {
            ReliefShape shape;
            if (!group.Shapes.TryGetValue(dst,out shape))
            {
                int count=dst.Width*dst.Height;
                shape=new ReliefShape {Document=dst,Width=dst.Width,Height=dst.Height,Repeat=repeat,
                    Area=new byte[count],MeshPixels=new uint[(count+31)/32]};
                group.Shapes.Add(dst,shape);
                group.Bytes+=shape.Area.LongLength+shape.MeshPixels.LongLength*4;
            }
            return shape;
        }

        internal static void MergeGroupedReliefArea(byte[] area,uint[] mesh,byte[] part,uint[] occupied)
        {
            for (int word=0;word<mesh.Length;word++)
            {
                uint bits=occupied[word];
                if (bits==0) continue;
                mesh[word]|=bits;
                int start=word*32,end=Math.Min(start+32,area.Length);
                for (int pixel=start;pixel<end;pixel++,bits>>=1)
                    if ((bits&1)!=0 && part[pixel]>area[pixel]) area[pixel]=part[pixel];
            }
        }

        private IEnumerable<int> RunGroupedRelief(ReliefSource src,BakePreview previous,IEnumerable<int> generation)
        {
            string failure=null;
            var work=generation.GetEnumerator();
            var viewed=document;
            try
            {
                while (true)
                {
                    if (!active || !InProjectWork || reliefSource!=src || document!=viewed || bakePreview!=previous)
                    { failure="The painting target changed. Preview relief again."; yield break; }
                    bool more;
                    try { more=work.MoveNext(); }
                    catch(Exception ex) { failure=ex.Message; yield break; }
                    if (!more) break;
                    yield return 1;
                }
            }
            finally
            {
                work.Dispose();
                reliefScratch=0;
                if (failure!=null)
                {
                    ReportBakeStatus(BakeReliefTile,"Bake relief: "+failure);
                    if (previous==null && reliefSource==src)
                    {
                        reliefSource=null;
                        if (active && InProjectWork && document==viewed && !HasPendingConfirmation)
                            reliefRequest=delegate { ReturnToReliefSource(src); ReportBakeStatus(BakeReliefTile,"Bake relief: "+failure); };
                    }
                }
            }
        }
    }
}
