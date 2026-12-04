using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int LayerReliefEffect = -1;
        private sealed class ReliefSource
        {
            internal byte[] Mask;
            internal int Width, Height, SourceMode, SourceOverlay, Slot, Destination, Seed;
            internal bool Selection, Chosen;
            internal string Name;
            internal Renderer Piece;
            internal Material Material;
            internal TexturePaintDocument Doc, NormalDocument;
            internal Texture NormalImage;
            internal TexturePaintLayer Layer;
            internal SelectionTransferMapping Mapping;
            internal ReliefGroup Group;
            internal long Bytes { get { return Group != null ? Group.Bytes : Mask.LongLength + (Mapping == null ? 0 : Mapping.RetainedBytes); } }
        }

        private bool reliefSelection, reliefRecess;
        private int reliefMode = 6, reliefEdge = 4;
        private float reliefStrength = .7f;
        private ReliefSource reliefSource, reliefWaitingForTarget;
        private Action reliefRequest;
        private long reliefScratch;
        private bool ReliefPreview { get { return bakePreview != null && bakePreview.Effect == LayerReliefEffect; } }
        private long ReliefWorkspaceBytes { get { return reliefScratch + (reliefSource != null ? reliefSource.Bytes : 0) +
            (reliefWaitingForTarget != null ? reliefWaitingForTarget.Bytes : 0) + (reliefOverlay ? (long)reliefOverlay.width * reliefOverlay.height * 4 : 0); } }

        private string ReliefTransferLabel()
        {
            var captured=reliefWaitingForTarget ?? reliefSource;
            int from=captured==null ? mode : captured.SourceMode;
            string source=from==OverlayMode ? OverlayLabel(captured==null ? overlayType : captured.SourceOverlay) : Modes[from];
            bool selection=captured==null ? reliefSelection : captured.Selection;
            if (captured != null ? captured.Group != null : UseCheckedRelief())
                return "From " + source + " · " + (selection ? "Selections on checked meshes" : "Active layers on checked meshes") + "   →   " + Modes[captured==null ? reliefMode : captured.Destination];
            string area=selection ? "Current selection" : (captured==null ? document.Active : captured.Layer).Name;
            return "From "+source+" · "+area+"   →   "+Modes[captured==null ? reliefMode : captured.Destination];
        }

        private void DrawLayerRelief(UiTheme theme)
        {
            bool before = GUI.enabled;
            GUILayout.BeginVertical(); // By Claude (0.50.94): no second box inside the Bake effects frame, as for the other effects
            bool preview = ReliefPreview;
            bool settings = before && !Busy && !gesture && !finishStroke && !uniformHeld && !Placing && !HasPendingConfirmation && bakeJob == null;
            bool canStart = false;
            if (!preview)
            {
                GUI.enabled = settings;
                if (MultiMeshPainting)
                {
                    bool grouped = CanGroupRelief();
                    GUI.enabled = settings && grouped;
                    int scope = GUILayout.Toolbar(grouped && !reliefViewedOnly ? 0 : 1, NoiseScopeOptions, theme.BakeSetting);
                    if (GUI.enabled) reliefViewedOnly = scope == 1;
                    GUI.enabled = settings;
                }
                DrawReliefSourceOptions(theme);
                DrawReliefOverlayToggle();
                var mat = LookupOriginalMaskMaterial(target,slot);
                bool main = SupportsPaintMode(mat,target,slot,6), detail = SupportsPaintMode(mat,target,slot,7);
                bool group = UseCheckedRelief();
                if (group)
                {
                    main = multiTargets.Exists(item => item.Visible && SupportsPaintMode(item.Original,item.Renderer,item.Slot,6));
                    detail = multiTargets.Exists(item => item.Visible && SupportsPaintMode(item.Original,item.Renderer,item.Slot,7));
                }
                if (!main && detail) reliefMode = 7;
                if (!detail && main) reliefMode = 6;
                GUILayout.Label(ReliefTransferLabel(),theme.MeshDetail);
                GUILayout.BeginHorizontal();
                GUI.enabled = settings && main;
                if (GUILayout.Button(new GUIContent("Normal map",main?"Put the relief on the main normal map of each included material.":"This material has no main normal map slot."),reliefMode==6?theme.BakeSettingOn:theme.BakeSetting)) reliefMode=6; // By Claude (0.50.94): Bake effects setting style
                GUI.enabled = settings && detail;
                if (GUILayout.Button(new GUIContent("Detail normal map",detail?"Put the relief on the detail normal map of each included material.":"This material has no detail normal map slot."),reliefMode==7?theme.BakeSettingOn:theme.BakeSetting)) reliefMode=7;
                GUILayout.EndHorizontal();
                canStart = group ? GroupReliefCanStart() : (main || detail) && (reliefSelection ? HasViewedEffectSelection() : document.Active.Tiles.Count > 0 && document.Active.Opacity > 0 && (!reliefColor || reliefSeed >= 0));
                if (group) GUILayout.Label("Each checked material uses its own artwork. Shared normal maps get one layer. One Undo removes the whole bake.",theme.MeshDetail);
                if (!main && !detail) GUILayout.Label(group ? "The checked materials have no normal-map slot." : "This material has no normal-map slot.", theme.MeshDetail);
                else if (group && !canStart) GUILayout.Label(reliefSelection ? "Select an area on a checked mesh with the chosen normal map." : reliefColor && reliefSeed < 0 ? "Pick a painted color on the displayed layer first." : "Choose an active layer with paint inside the area to bake.",theme.MeshDetail);
                else if (!canStart) GUILayout.Label(reliefSelection ? "Select an area on the texture shown in 2D first." : reliefColor && reliefSeed < 0 ? "Pick a painted color from the active layer first." : "Choose a painted layer, or use Current selection.",theme.MeshDetail);
                if (MultiMeshPainting && !group) GUILayout.Label("Uses the layer or selection shown in 2D and the normal map on that material slot.",theme.MeshDetail);
            }
            else
            {
                if (reliefSource!=null) GUILayout.Label(ReliefTransferLabel(),theme.MeshDetail);
                GUILayout.Label("Previewing " + bakePreview.Name + " on " + bakePreview.Documents.Count + (bakePreview.Documents.Count==1 ? " texture." : " textures.") + " Keep the result, adjust the bevel, or discard it.",theme.MeshDetail);
                DrawReliefOverlayToggle();
            }
            GUI.enabled = settings;
            reliefRecess = GUILayout.Toolbar(reliefRecess ? 1 : 0,new[] {
                new GUIContent("Raise","Make the shape look as though it stands out from the surface."),
                new GUIContent("Recess","Make the shape look as though it is pressed into the surface.")}, theme.BakeSetting) == 1; // By Claude (0.50.94): Bake effects setting style
            reliefStrength = PaintSlider("Strength",reliefStrength*100,1,200,"%","Increase this to make the edge catch the light more strongly.",theme,false)/100;
            reliefEdge = Mathf.RoundToInt(PaintSlider("Edge width",reliefEdge,1,32," px","Choose how far the rounded edge extends into the shape, in pixels on the normal map.",theme,false));
            GUILayout.BeginHorizontal();
            GUI.enabled = settings && (preview ? reliefSource != null && BakePreviewReplaceable() : canStart && bakePreview == null);
            if (GUILayout.Button(new GUIContent(preview ? "Update preview" : "Preview relief", preview ? "Replace the preview with the current strength, width and direction." : "Open the chosen normal map and see how the edge catches the light before keeping it."),theme.PendingWrappedButton))
            {
                var viewed = document; var layer = document.Active;
                reliefRequest = delegate {
                    if (document != viewed || document == null || document.Active != layer) throw new InvalidOperationException("The active texture or layer changed. Choose Preview relief again.");
                    StartLayerRelief(preview);
                };
            }
            if (preview)
            {
                GUI.enabled = settings;
                if (GUILayout.Button(new GUIContent(bakePreview.Documents.Count > 1 ? "Keep all layers" : "Keep as layer","Keep this relief preview. One Undo removes all its layers."),theme.PendingWrappedButton))
                { KeepBakePreview(); reliefSource=null; EndReliefEffect(); }
                if (GUILayout.Button(new GUIContent("Discard","Remove the preview and return to the source artwork."),theme.DangerWrappedButton))
                    reliefRequest=delegate {
                        var src=reliefSource;
                        DiscardBakePreview(); reliefSource=null;
                        string outcome=bakeStatusText;
                        ReturnToReliefSource(src);
                        bakeStatusTile=BakeReliefTile; bakeStatusText=outcome;
                    };
            }
            GUI.enabled=before;
            GUILayout.EndHorizontal();
            if (preview && (!enabled || !previewEnabled)) GUILayout.Label("Turn editing on and enable Preview while editing to see this normal map on the model.",theme.MeshDetail);
            if (!preview && bakePreview != null) GUILayout.Label("Keep or discard the other bake preview first.",theme.MeshDetail);
            GUILayout.EndVertical();
        }

        private void TickLayerRelief()
        {
            if (!Busy) reliefScratch=0;
            if (!Busy && reliefSource != null && !ReliefPreview) reliefSource=null;
            if (reliefWaitingForTarget!=null && (!active || !InProjectWork || uniformHeld)) reliefWaitingForTarget=null;
            if (reliefWaitingForTarget!=null && !Busy && !HasPendingConfirmation && (!finishStroke || document==null))
            {
                var source=reliefWaitingForTarget; reliefWaitingForTarget=null;
                try { QueueLayerRelief(source,null); }
                catch(Exception ex) { ReportBakeStatus(BakeReliefTile,"Bake relief: "+ex.Message); }
            }
            var next=reliefRequest; reliefRequest=null;
            if (next != null && active && InProjectWork)
            {
                if (uniformHeld || Busy || HasPendingConfirmation) ReportBakeStatus(BakeReliefTile,"The painting target is busy. Finish the current action and try again.");
                else try { next(); }
                catch(Exception ex) { ReportBakeStatus(BakeReliefTile,"Bake relief: "+ex.Message); }
            }
            TickReliefArea();
        }

        private ReliefSource CaptureReliefSource()
        {
            if (document == null || surface == null || !target) throw new InvalidOperationException("Choose a texture on the model first.");
            if (IsNormalTarget && !reliefSelection) throw new InvalidOperationException("Choose Current selection to bake from a normal map.");
            var mat = LookupOriginalMaskMaterial(target,slot);
            if (!SupportsPaintMode(mat,target,slot,reliefMode)) throw new InvalidOperationException("This material has no selected normal-map slot.");
            var property=Properties[reliefMode];
            Vector2 scale,offset; Texture tex,art;
            PaintTextureMapping(mat,document.Property,out scale,out offset,out art);
            PaintTextureMapping(mat,property,out scale,out offset,out tex);
            var artWrap=art ? art.wrapMode : TextureWrapMode.Repeat;
            var normalWrap=tex ? tex.wrapMode : TextureWrapMode.Repeat;
            if ((artWrap!=TextureWrapMode.Repeat && artWrap!=TextureWrapMode.Clamp) ||
                (normalWrap!=TextureWrapMode.Repeat && normalWrap!=TextureWrapMode.Clamp))
                throw new InvalidOperationException("The artwork and normal map need Repeat or Clamp texture wrapping.");
            bool direct = !UsesHairGlossShaderMapping(mat,document.Property) && surface.UvChannel==PaintUvChannel(mat,property,uvChannel) &&
                (scale-surface.Scale).sqrMagnitude<=1e-10f && (offset-surface.Offset).sqrMagnitude<=1e-10f &&
                (artWrap==normalWrap || ReliefUvsInsideImage(surface));
            int w=document.Width,h=document.Height;
            long geometryBytes=direct ? 0 : (surface.Triangles==null ? 0 : surface.Triangles.LongLength*4) +
                (surface.SourceFaces==null ? 0 : surface.SourceFaces.LongLength*4) + (surface.UV==null ? 0 : surface.UV.LongLength*8);
            EnsureWorkspaceGrowth((long)w*h*2+geometryBytes);
            byte[] mask=ReadReliefArea();
            if(mask==null || mask.Length==0) throw new InvalidOperationException("The source shape is empty.");
            byte first=mask[0]; int i=1;
            while(i<mask.Length && mask[i]==first) ++i;
            if(i==mask.Length) throw new InvalidOperationException("This shape has no internal edge to bevel. Choose an area that covers only part of the texture.");
            var mapping=direct ? null : CaptureSelectionTransferMapping(surface);
            if (!direct && (mapping==null || !mapping.HasUvs)) throw new InvalidOperationException("The artwork has no usable UVs to transfer to the normal map.");
            return new ReliefSource {Mask=mask,Width=w,Height=h,Mapping=mapping,Name=(reliefSelection?"Selection":document.Active.Name)+" relief",
                SourceMode=mode,SourceOverlay=overlayType,Piece=target,Slot=slot,Destination=reliefMode,Material=mat,Doc=document,
                Layer=document.Active,Seed=reliefSeed,Selection=reliefSelection,Chosen=reliefSourceChosen};
        }

        private static bool ReliefUvsInsideImage(TexturePaintSurface mesh)
        {
            if (mesh.UV==null || mesh.Triangles==null || mesh.Triangles.Length==0) return false;
            foreach (int index in mesh.Triangles)
            {
                if (index<0 || index>=mesh.UV.Length) return false;
                Vector2 uv=Vector2.Scale(mesh.UV[index],mesh.Scale)+mesh.Offset;
                if (!(uv.x>=0 && uv.x<=1 && uv.y>=0 && uv.y<=1)) return false;
            }
            return true;
        }

        private void StartLayerRelief(bool update)
        {
            if (!CanStartBakeTile(BakeReliefTile)) return;
            if (Busy || bakeJob!=null || gesture || finishStroke || Placing || reliefWaitingForTarget!=null)
                throw new InvalidOperationException("Finish the current painting action before starting the relief preview.");
            var previous=bakePreview;
            if (update ? !ReliefPreview || !BakePreviewReplaceable() || reliefSource==null : previous!=null)
                throw new InvalidOperationException("Keep or discard the current preview before baking again.");
            var src=update ? reliefSource : UseCheckedRelief() ? CaptureGroupedReliefSource() : CaptureReliefSource();
            var focus=src.Group==null ? src : src.Group.Focus;
            if (!update && (mode!=src.Destination || target!=focus.Piece || slot!=focus.Slot))
            {
                reliefScratch=src.Bytes;
                try { ChangeViewedTexture(focus.Piece,focus.Slot,src.Destination,false); }
                catch { reliefScratch=0; ReturnToReliefSource(src); throw; }
                // Choosing a texture stops the outgoing editing session and marks its stroke
                // for finishing on the next update. Let navigation and any saved-texture
                // question finish before reading or changing the new document.
                reliefWaitingForTarget=src; reliefScratch=0;
                ReportBakeStatus(BakeReliefTile,HasPendingConfirmation
                    ? "Choose which saved normal map to open to continue the relief preview."
                    : "Opening "+Modes[src.Destination]+" for the relief preview…");
                return;
            }
            QueueLayerRelief(src,previous);
        }

        private void QueueLayerRelief(ReliefSource src,BakePreview previous)
        {
            try
            {
                if (src.Group!=null) { QueueGroupedRelief(src,previous); return; }
                if (previous==null) reliefScratch=src.Bytes;
                if (document==null || surface==null || mode!=src.Destination || document.Property!=Properties[src.Destination] ||
                    src.Piece!=target || src.Slot!=slot || src.Material!=LookupOriginalMaskMaterial(target,slot) ||
                    !BakeDocumentOpen(src.Doc) || bakePreview!=previous)
                    throw new InvalidOperationException("The destination did not open. The relief preview was canceled.");
                var dst=document;
                if(!BakeLayerAvailable(previous,dst)) throw new InvalidOperationException("The destination has no free layer slot.");
                if(src.Mapping!=null)
                {
                    long pixels=(long)dst.Width*dst.Height;
                    EnsureWorkspaceGrowth(2*pixels+(surface.UV==null ? 0 : surface.UV.LongLength*8));
                    var transferred=TransferAreaPixels(src.Mask,src.Width,src.Height,src.Mapping,surface,dst.Width,dst.Height,true);
                    if(transferred==null) throw new InvalidOperationException("The shape could not be mapped onto this normal texture's UVs. Try another destination.");
                    src.Mask=transferred; src.Width=dst.Width; src.Height=dst.Height; src.Mapping=null;
                    reliefScratch=src.Bytes;
                }
                bool repeat=surface.Repeat, linear=QualitySettings.activeColorSpace==ColorSpace.Linear;
                long scratch=LayerReliefBake.ScratchBytes(dst.Width,dst.Height,reliefEdge,repeat)+(long)dst.Width*dst.Height*4;
                EnsureWorkspaceGrowth(scratch);
                byte[] below=ReadBelowBakePreview(previous,dst,delegate(byte[] pixels){ return (byte[])pixels.Clone(); });
                reliefScratch=scratch; reliefSource=src;
                jobs.Enqueue(RunLayerRelief(src,dst,below,repeat,linear,previous,dst.GpuRevision,reliefEdge,reliefRecess?-reliefStrength:reliefStrength).GetEnumerator());
                ReportBakeStatus(BakeReliefTile,"Preparing relief on "+Modes[reliefMode]+"…");
            }
            catch
            {
                reliefScratch=0;
                if (previous==null) { reliefSource=null; ReturnToReliefSource(src); }
                throw;
            }
        }

        private void ReturnToReliefSource(ReliefSource src)
        {
            if (src==null || !src.Piece || Busy || !active || !InProjectWork ||
                !((target==src.Piece && slot==src.Slot) || (src.Group!=null && src.Group.Focus.Piece==target && src.Group.Focus.Slot==slot)) ||
                HasPendingConfirmation || !BakeDocumentOpen(src.Doc)) return;
            if (src.SourceMode==OverlayMode) overlayType=src.SourceOverlay;
            if (document!=src.Doc || mode!=src.SourceMode || target!=src.Piece || slot!=src.Slot) ChangeViewedTexture(src.Piece,src.Slot,src.SourceMode,false);
            if (document==src.Doc && document.Active==src.Layer)
            {
                reliefAreaDoc=document; reliefAreaLayer=src.Layer;
                reliefSelection=src.Selection; reliefSourceChosen=src.Chosen; reliefSeed=src.Seed; reliefPicking=false;
                ResetReliefOverlay();
            }
        }

        private IEnumerable<int> RunLayerRelief(ReliefSource src,TexturePaintDocument dst,byte[] below,bool repeat,bool linear,BakePreview previous,long revision,int edge,float strength)
        {
            // The normal map is sampled just before this work starts. An intervening edit
            // invalidates the prepared layer rather than flattening the newer edit into it.
            var tiles=new Dictionary<int,byte[]>();
            string failure=null;
            int reservedTiles=0;
            Action reserve=delegate {
                if (reservedTiles==tiles.Count)
                {
                    int batch=16;
                    while (batch>1 && !AllowWorkspaceGrowth((long)batch*TexturePaintDocument.TileBytes)) batch/=2;
                    EnsureWorkspaceGrowth((long)batch*TexturePaintDocument.TileBytes);
                    reliefScratch+=(long)batch*TexturePaintDocument.TileBytes; reservedTiles+=batch;
                }
            };
            var work=LayerReliefBake.Build(src.Mask,src.Width,src.Height,below,dst.Width,dst.Height,edge,strength,repeat,linear,tiles,reserve).GetEnumerator();
            try
            {
                while(true)
                {
                    bool more;
                    try { more=work.MoveNext(); }
                    catch(Exception ex){failure="Bake relief: "+ex.Message;yield break;}
                    if(!more) break;
                    if (!active || !InProjectWork || reliefSource!=src || document!=dst || bakePreview!=previous)
                    { failure="The painting target changed during the bake. Preview relief again."; yield break; }
                    yield return 1;
                }
                if (dst.GpuRevision!=revision || dst.InStroke || dst.HasPendingOpacity || dst!=document || bakePreview!=previous) {failure="The normal map changed during the bake. Preview again.";yield break;}
                if (tiles.Count==0) { failure="No visible bevel at this resolution. Try a larger shape or a stronger bevel.";yield break; }
                // The tiles pass directly to the new layer; the install preflight accounts for them.
                reliefScratch-=(long)reservedTiles*TexturePaintDocument.TileBytes;
                try
                {
                    long added;
                    var install=dst.PrepareBakeLayerChange(BakeLayerToken(previous,dst),src.Name,tiles,0,out added);
                    var result=new BakePreview { Effect=LayerReliefEffect, Name=src.Name, ViewedDocument=dst, Multi=MultiMeshPainting };
                    result.Documents.Add(dst);
                    if (result.Multi) multiHistory.ApplyPreparedResizes(result.Documents,new[]{install},HistoryDocument);
                    else install();
                    ForgetBakePreviewGroup(previous);
                    result.Tokens.Add(dst.UndoToken); bakePreview=result; rename=dst.Active.Name;
                    nextUpload=0;
                    ReportBakeStatus(BakeReliefTile,"Previewing "+src.Name+" on "+Modes[mode]+". Keep as layer or discard the preview.");
                }
                catch(Exception ex) { failure="Bake relief: "+ex.Message; }
            }
            finally
            {
                work.Dispose(); reliefScratch=0;
                if (failure!=null) ReportBakeStatus(BakeReliefTile,failure);
                if (!ReliefPreview)
                {
                    if (reliefSource==src && active && document==dst && InProjectWork && !HasPendingConfirmation)
                        reliefRequest=delegate { ReturnToReliefSource(src); if (failure!=null) ReportBakeStatus(BakeReliefTile,failure); };
                    reliefSource=null;
                }
            }
        }
    }
}
