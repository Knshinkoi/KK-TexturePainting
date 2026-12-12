using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal byte[] NoiseLayerCoverage(bool dataChannels)
        {
            var result = new byte[Width * Height];
            var layer = Active;
            if (!layer.Visible || layer.Opacity <= 0) return result;
            foreach (var pair in layer.Tiles)
            {
                int x0,y0,x1,y1;
                GetTileBounds(pair.Key,out x0,out y0,out x1,out y1);
                byte[] tile=pair.Value;
                for (int y=y0;y<y1;++y) for (int x=x0;x<x1;++x)
                {
                    int i=((y-y0)*TileSize+x-x0)*8, rgb;
                    int alpha;
                    if (dataChannels)
                        alpha=(int)(Math.Max(Math.Max(tile[i+4],tile[i+5]),Math.Max(tile[i+6],tile[i+7]))*layer.Opacity+.5f);
                    else
                    {
                        alpha=StampAlpha(tile,i,layer.Opacity,out rgb);
                        if (rgb==0) alpha=(int)(tile[i+7]*tile[i+3]/255f*layer.Opacity+.5f);
                    }
                    result[y*Width+x]=(byte)alpha;
                }
            }
            return result;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool CanGroupNoise()
        {
            return MultiMeshPainting && mode == multiMode && MultiModeSupported(mode);
        }

        private bool UseCheckedNoise() { return !noiseViewedOnly && CanGroupNoise(); }

        private bool NoiseAreaAvailable(TexturePaintDocument doc, TexturePaintSurface geometry)
        {
            return EffectAreaAvailable(noiseArea, doc, geometry);
        }

        // By Claude (0.50.213): shared with the Grid bake, which has its own area choice.
        private bool EffectAreaAvailable(NoiseArea area, TexturePaintDocument doc, TexturePaintSurface geometry)
        {
            if (doc == null) return false;
            if (area == NoiseArea.Uvs) return geometry != null && geometry.Positions != null && HasSelectionTransferUvs(geometry);
            if (area == NoiseArea.Selection)
                return doc.ColorSelectionCount > 0 || (geometry != null && geometry.SelectedFaces.Count > 0);
            return doc.Active.Visible && doc.Active.Opacity > 0 && doc.Active.Tiles.Count > 0;
        }

        private NoiseSource CaptureNoiseSource()
        {
            return CaptureAreaSource(noiseArea, UseCheckedNoise());
        }

        // By Claude (0.50.213): the area capture of Noise, for any area choice (Grid uses it too).
        private NoiseSource CaptureAreaSource(NoiseArea area, bool grouped)
        {
            if (document == null || !target)
                throw new InvalidOperationException("Open a texture on the model first.");
            var src = new NoiseSource { Piece=target, Material=LookupOriginalMaskMaterial(target, slot), Slot=slot,
                Doc=document, Mode=mode, Overlay=overlayType, Width=document.Width, Height=document.Height, Area=area };
            if (grouped)
            {
                CaptureSurface();
                CaptureMultiSurfaces();
                src.Members = new List<NoiseSource>();
                long retained = 0;
                int checkedCount=0;
                foreach (var row in EquippedChecklistRows()) if (row.Checked) ++checkedCount;
                src.Unavailable=Math.Max(0,checkedCount-multiTargets.Count);
                var faceLimited = new HashSet<TexturePaintDocument>();
                foreach (var member in multiTargets)
                    if (member.Visible && member.Surface != null && member.Surface.SelectedFaces.Count > 0)
                        faceLimited.Add(member.Document);
                foreach (var member in multiTargets)
                {
                    if (!member.Visible || member.Document==null || member.Document.Property!=document.Property ||
                        member.Surface==null || member.Surface.Positions==null || !HasSelectionTransferUvs(member.Surface))
                    { ++src.Unavailable; continue; }
                    if (!EffectAreaAvailable(area,member.Document,member.Surface) ||
                        (area == NoiseArea.Selection && faceLimited.Contains(member.Document) && member.Surface.SelectedFaces.Count == 0))
                    { ++src.EmptyAreas; continue; }
                    var part = new NoiseSource { Piece=member.Renderer, Slot=member.Slot, Material=member.Original, Doc=member.Document,
                        Width=member.Document.Width, Height=member.Document.Height, Mode=mode, Area=area };
                    if (!CaptureNoiseArea(part, member.Surface, true, retained)) { ++src.EmptyAreas; continue; }
                    src.Members.Add(part);
                    retained += part.Bytes;
                }
                if (src.Members.Count == 0) throw new InvalidOperationException("The chosen area is empty on the checked meshes.");
                src.Label = src.Members.Count + (src.Members.Count == 1 ? " checked material" : " checked materials");
            }
            else
            {
                if (!CaptureNoiseArea(src,surface,false,0)) throw new InvalidOperationException("The chosen source area is empty or has no usable UVs.");
                src.Label = area == NoiseArea.Uvs ? "Mesh UVs" : area == NoiseArea.Selection ? "Current selection" : document.Active.Name;
            }
            src.Label += " · " + (mode==OverlayMode ? OverlayLabel(overlayType) : Modes[mode]);
            return src;
        }

        private bool CaptureNoiseArea(NoiseSource src, TexturePaintSurface geometry, bool group, long retained)
        {
            long pixels = (long)src.Width * src.Height;
            if (src.Area == NoiseArea.Uvs) return geometry != null && geometry.Positions != null && HasSelectionTransferUvs(geometry);
            EnsureWorkspaceGrowth(retained + pixels * (src.Area == NoiseArea.Selection ? 3 : 1));
            if (src.Area == NoiseArea.Paint)
                src.Mask = src.Doc.NoiseLayerCoverage(mode!=0 && mode!=OverlayMode || (mode==0 && mainTransparency));
            else if (!group) src.Mask = CaptureViewedEffectSelection();
            else if (geometry != null && geometry.SelectedFaces.Count > 0)
            {
                src.Mask = geometry.SelectedFacesMask(src.Width,src.Height);
                var pixelSelection = src.Doc.ColorSelectionMask;
                if (src.Doc.ColorSelectionCount > 0 && pixelSelection != null)
                    for (int i=0;i<src.Mask.Length;++i) if (src.Mask[i]!=0) src.Mask[i]=pixelSelection[i];
            }
            else if (src.Doc.ColorSelectionCount > 0) src.Mask=(byte[])src.Doc.ColorSelectionMask.Clone();
            return src.Mask != null && Array.Exists(src.Mask,p=>p!=0);
        }

        private static byte[] NoisePieceCoverage(NoiseSource src, TexturePaintSurface geometry, bool clipToMesh)
        {
            var dst = src.Doc;
            if (dst.Width != src.Width || dst.Height != src.Height)
                throw new InvalidOperationException("The texture size changed. Preview Noise again.");
            byte[] mapped = src.Mask;
            if (src.Area != NoiseArea.Uvs && !clipToMesh) return mapped;
            if (geometry == null || geometry.Positions == null || !HasSelectionTransferUvs(geometry))
                throw new InvalidOperationException("This mesh has no usable UVs for the open texture.");
            uint[] faces=geometry.PaintedTexelMask(dst.Width,dst.Height);
            var mask=new byte[dst.Width*dst.Height];
            for (int p=0;p<mask.Length;++p)
                if ((faces[p>>5] & (1u<<(p&31)))!=0) mask[p]=mapped==null ? (byte)255 : mapped[p];
            return mask;
        }

        private TextureNoiseBake.Settings NoiseInk(int targetMode)
        {
            var ink=new TextureNoiseBake.Settings { UseGrainColor=noiseUseColor && CanChooseGrainColor(targetMode), GrainColor=noiseColor,
                Seed=noiseSeed, Size=noisePattern==1 ? noiseCellSize : noiseSize, Stretch=noiseStretch, Angle=noiseAngle,
                Pattern=noisePattern, CellDraw=noiseCellDraw, CellLine=noiseCellLine, Irregularity=noiseIrregular, // By Claude (0.50.245)
                Strength=noiseStrength, Channels=7, Kind=TextureNoiseBake.Ink.Channels, Linear=QualitySettings.activeColorSpace==ColorSpace.Linear };
            if (NormalMode(targetMode)) ink.Kind=TextureNoiseBake.Ink.Normal;
            else if (targetMode==OverlayMode) ink.Kind=TextureNoiseBake.Ink.Overlay;
            else if (targetMode==ClothingMaskMode) {ink.Kind=TextureNoiseBake.Ink.ClothingMask; ink.MaskSwatch=noiseSwatch;}
            else if (targetMode==0 && noiseTransparency) ink.Channels=8;
            else if (NoiseChannelChoice(targetMode) && noiseChannel>0) ink.Channels=1<<(noiseChannel-1);
            return ink;
        }

        private void StartNoiseBake(bool update)
        {
            if (!CanStartBakeTile(BakeNoiseTile)) return;
            if (Busy || gesture || finishStroke || Placing || bakeJob != null) return;
            var previous = bakePreview;
            if (update ? !NoisePreview || !BakePreviewReplaceable() || noiseSource == null : previous != null) return;
            var source = update ? noiseSource : CaptureNoiseSource();
            if (!ViewingNoiseSource(source) || source.Material != LookupOriginalMaskMaterial(target,slot))
                throw new InvalidOperationException("Return to the texture where you started this preview, or keep or discard it first.");
            var pieces = ResolveNoisePieces(source);
            var ink = NoiseInk(mode);
            string textureName = mode == OverlayMode ? OverlayLabel(overlayType) : Modes[mode];
            noiseSource = source;
            jobs.Enqueue(RunNoiseBake(source, document, pieces, ink, previous).GetEnumerator());
            ReportBakeStatus(BakeNoiseTile, "Preparing noise on " + textureName + "…");
        }

        private sealed class NoisePiece
        {
            internal NoiseSource Source;
            internal TexturePaintDocument Destination;
            internal TexturePaintSurface Geometry;
            internal bool ClipToMesh;
        }

        private sealed class NoiseOutput
        {
            internal TexturePaintDocument Doc;
            internal long Revision;
            internal byte[] Mask;
            internal readonly Dictionary<int,byte[]> Tiles = new Dictionary<int,byte[]>();
        }

        private List<NoisePiece> ResolveNoisePieces(NoiseSource src)
        {
            var pieces = new List<NoisePiece>();
            if (src.Members == null)
                pieces.Add(new NoisePiece { Source=src, Destination=document, Geometry=surface });
            else
            {
                if (!CanGroupNoise())
                    throw new InvalidOperationException("The checked materials are no longer available. Preview again.");
                foreach (var part in src.Members)
                {
                    var member=FindMultiTarget(part.Piece,part.Slot);
                    if (member==null || !member.Visible) continue; // The checklist omits unavailable slots of the destination type.
                    if (member.Original!=part.Material || member.Document!=part.Doc || !MultiTargetCurrent(member) || !BakeDocumentOpen(part.Doc))
                        throw new InvalidOperationException("A checked material changed. Capture the area again.");
                    pieces.Add(new NoisePiece { Source=part, Destination=member.Document, Geometry=member.Surface, ClipToMesh=true });
                }
            }
            if (pieces.Count==0) throw new InvalidOperationException("No material with this source area has the selected destination texture.");
            return pieces;
        }

        // Several checked submeshes can write to one editable texture. Combine their
        // coverage before generating the grain so overlapping UVs are processed once.
        private static bool MergeNoiseMask(List<NoiseOutput> outputs, TexturePaintDocument doc, byte[] mask)
        {
            if (mask == null || !Array.Exists(mask,p=>p!=0)) return false;
            var existing=outputs.Find(item=>item.Doc==doc);
            if (existing==null)
            {
                outputs.Add(new NoiseOutput { Doc=doc, Mask=mask, Revision=doc.GpuRevision });
                return true;
            }
            for (int i=0;i<mask.Length;++i) if (mask[i]>existing.Mask[i]) existing.Mask[i]=mask[i];
            return false;
        }

        private IEnumerable<int> GenerateNoise(List<NoisePiece> pieces, List<NoiseOutput> outputs, TextureNoiseBake.Settings ink, BakePreview previous)
        {
            foreach (var piece in pieces)
            {
                var dst=piece.Destination;
                long pixels=(long)dst.Width*dst.Height;
                if (!BakeLayerAvailable(previous,dst)) throw new InvalidOperationException("A destination already has 16 layers.");
                if (piece.ClipToMesh || piece.Source.Area==NoiseArea.Uvs)
                    EnsureWorkspaceGrowth(6*pixels);
                var mask = NoisePieceCoverage(piece.Source,piece.Geometry,piece.ClipToMesh);
                if (MergeNoiseMask(outputs,dst,mask) && mask!=piece.Source.Mask) noiseScratch+=mask.LongLength;
                yield return 1;
            }
            foreach (var output in outputs)
            {
                var dst=output.Doc;
                EnsureWorkspaceGrowth(4L*dst.Width*dst.Height);
                byte[] below=ReadBelowBakePreview(previous,dst,buf=>(byte[])buf.Clone());
                noiseScratch+=below.LongLength;
                int reserved=0;
                Action reserve=delegate {
                    if (output.Tiles.Count<reserved) return;
                    int n=32;
                    while(n>1 && !AllowWorkspaceGrowth((long)n*TexturePaintDocument.TileBytes)) n/=2;
                    long bytes=(long)n*TexturePaintDocument.TileBytes;
                    EnsureWorkspaceGrowth(bytes); noiseScratch+=bytes; reserved+=n;
                };
                // ReadBelowBakePreview may temporarily hide and recompose a preview.
                output.Revision=dst.GpuRevision;
                foreach (var step in TextureNoiseBake.Build(output.Mask,dst.Width,dst.Height,below,ink,output.Tiles,reserve))
                    yield return step;
                noiseScratch-=below.LongLength+(long)(reserved-output.Tiles.Count)*TexturePaintDocument.TileBytes;
                if (!pieces.Exists(p=>p.Source.Mask==output.Mask)) noiseScratch-=output.Mask.LongLength;
                below=null; output.Mask=null;
            }
        }

        private void InstallNoiseOutputs(List<NoiseOutput> outputs,BakePreview previous,TexturePaintDocument viewed)
        {
            var result=new BakePreview {Effect=NoiseEffect,Name="Noise",ViewedDocument=viewed,Multi=MultiMeshPainting};
            var installs=new List<Action>();
            if (previous!=null)
                for (int i=0;i<previous.Documents.Count;++i)
                    if (!BakeDocumentOpen(previous.Documents[i]) || !previous.Documents[i].CanReplaceBakeLayer(previous.Tokens[i]))
                        throw new InvalidOperationException("The previous Noise layer changed. Keep that layer and preview again.");
            foreach (var output in outputs)
            {
                var dst=output.Doc;
                if (dst.InStroke || dst.HasPendingOpacity || dst.GpuRevision!=output.Revision || !BakeDocumentOpen(dst))
                    throw new InvalidOperationException("A destination texture changed during the bake. Preview again.");
                if (output.Tiles.Count==0) continue;
                long added;
                // These owned tiles will move directly into the new layer.
                noiseScratch-=(long)output.Tiles.Count*TexturePaintDocument.TileBytes;
                try { installs.Add(dst.PrepareBakeLayerChange(BakeLayerToken(previous,dst),"Noise",output.Tiles,0,out added)); }
                finally { noiseScratch+=(long)output.Tiles.Count*TexturePaintDocument.TileBytes; }
                result.Documents.Add(dst);
            }
            if (installs.Count==0) throw new InvalidOperationException("The noise makes no visible change in this area. Try more strength or a different mask value.");
            var removeOld=PrepareBakePreviewRemovals(previous,result.Documents);
            if (result.Multi) multiHistory.ApplyPreparedResizes(result.Documents,installs,HistoryDocument);
            else installs[0]();
            foreach (var remove in removeOld) remove();
            ForgetBakePreviewGroup(previous);
            foreach (var doc in result.Documents) result.Tokens.Add(doc.UndoToken);
            bakePreview=result; rename=viewed.Active.Name; nextUpload=0;
        }

        private IEnumerable<int> RunNoiseBake(NoiseSource src,TexturePaintDocument viewed,List<NoisePiece> pieces,
            TextureNoiseBake.Settings ink,BakePreview previous)
        {
            string failure=null;
            bool installed=false;
            var outputs=new List<NoiseOutput>();
            var work=GenerateNoise(pieces,outputs,ink,previous).GetEnumerator();
            try
            {
                while (true)
                {
                    if (!active || !InProjectWork || noiseSource!=src || !ViewingNoiseSource(src) || bakePreview!=previous) yield break;
                    bool more;
                    try { more=work.MoveNext(); }
                    catch(Exception ex) { failure=ex.Message; yield break; }
                    if (!more) break;
                    yield return 1;
                }
                try
                {
                    foreach (var piece in pieces)
                    {
                        var part=piece.Source;
                        if (!part.Piece || !BakeDocumentOpen(part.Doc) || part.Material!=LookupOriginalMaskMaterial(part.Piece,part.Slot) ||
                            (piece.ClipToMesh && !multiTargets.Exists(m=>m.Renderer==part.Piece && m.Slot==part.Slot && m.Document==piece.Destination && m.Visible && MultiTargetCurrent(m))))
                            throw new InvalidOperationException("A material changed during the bake. Preview again.");
                    }
                    InstallNoiseOutputs(outputs,previous,viewed); installed=true;
                    int count=bakePreview.Documents.Count;
                    string skipped="";
                    if (src.Members!=null && MultiModeSupported(mode))
                    {
                        int unavailable=src.Unavailable+src.Members.Count-pieces.Count;
                        if (unavailable>0) skipped+=" "+unavailable+(unavailable==1?" slot was":" slots were")+" hidden or unavailable.";
                        if (src.EmptyAreas>0) skipped+=" "+src.EmptyAreas+(src.EmptyAreas==1?" slot had":" slots had")+" no source area.";
                    }
                    ReportBakeStatus(BakeNoiseTile,"Previewing Noise on "+count+(count==1 ? " texture." : " textures.")+skipped+" Keep as layer to keep the grain.");
                }
                catch(Exception ex) { failure=ex.Message; }
            }
            finally
            {
                work.Dispose(); noiseScratch=0;
                if (!installed && noiseSource==src)
                {
                    if (!NoisePreview) noiseSource=null;
                    if (failure!=null) ReportBakeStatus(BakeNoiseTile,"Noise: "+failure);
                }
            }
        }
    }
}
