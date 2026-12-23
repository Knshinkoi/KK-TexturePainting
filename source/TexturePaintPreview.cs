#if !TEXTURE_PAINT_PREVIEW_TEST
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
#endif
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool composing;
        private readonly List<int> composeTiles = new List<int>();
        private readonly Dictionary<int, Color32[]> uploadBuffers = new Dictionary<int, Color32[]>();
        private readonly System.Diagnostics.Stopwatch composeClock = new System.Diagnostics.Stopwatch();
        private int composeTileIndex;
        private bool textureUploadPending;
        private bool cpuBackingNeedsSync;
        private float nextPresent;
        private static byte[] ReadPaintPixels(Texture input)
        {
            return ReadPaintPixels(input, input ? input.width : 0, input ? input.height : 0);
        }
        private static byte[] ReadPaintPixels(Texture input, int width, int height)
        {
            // By Claude (0.50.276): a larger source can be read at a reduced size.
            if (LargeTexture.TooLarge(width, height)) throw new InvalidOperationException("Texture Painting supports 2D textures up to 4096 pixels per side.");
            return ReadPaintPixels(input, width, height, 16384, image => image.GetRawTextureData());
        }
        private static T ReadPaintPixels<T>(Texture input, int width, int height, int maxSourceSize, Func<Texture2D,T> read)
        {
            if (!input || input.width < 1 || input.height < 1 || input.width > maxSourceSize || input.height > maxSourceSize)
                throw new InvalidOperationException("Texture Painting supports 2D textures up to " + maxSourceSize + " pixels per side.");
            if (!(input is Texture2D) && !(input is RenderTexture)) throw new InvalidOperationException("Choose a two-dimensional texture.");
            RenderTexture previous = RenderTexture.active; bool write = GL.sRGBWrite;
            RenderTexture temporary = null; Texture2D readable = null;
            try
            {
                // Encode during the GPU copy, BEFORE the 8-bit readback. A
                // linear 8-bit intermediate loses dark sRGB color precision.
                temporary = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(input, temporary); RenderTexture.active = temporary;
                readable = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                readable.hideFlags = HideFlags.HideAndDontSave;
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false); readable.Apply(false, false);
                return read(readable);
            }
            finally
            {
                RenderTexture.active = previous; GL.sRGBWrite = write;
                if (temporary) RenderTexture.ReleaseTemporary(temporary);
                if (readable) UnityEngine.Object.Destroy(readable);
            }
        }
        private void Upload()
        {
            try { UploadChangedTiles(); }
            catch
            {
                // A failed allocation must neither lose queued edits nor retry
                // the same failing operation every game frame. Editing on or a
                // preview toggle provides an explicit retry after freeing RAM.
                if(document!=null)document.DirtyAll();
                composing=false;composeTiles.Clear();composeTileIndex=0;
                nextUpload=float.PositiveInfinity;
                throw;
            }
        }
        private void UploadChangedTiles()
        {
            if (document == null) return;
            if (!paintedTexture || paintedTexture.width != document.Width || paintedTexture.height != document.Height)
            {
                if (paintedTexture) UnityEngine.Object.Destroy(paintedTexture);
                paintedTexture = new Texture2D(document.Width, document.Height, TextureFormat.RGBA32, false, false);
                paintedTexture.name = "CF private texture painting preview"; paintedTexture.hideFlags = HideFlags.HideAndDontSave;
                paintedTexture.wrapMode = surface != null && !surface.Repeat ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                paintedTexture.LoadRawTextureData(document.Original); paintedTexture.Apply(false, false);
                bool empty=object.ReferenceEquals(document.Composite,document.Original);
                foreach(var layer in document.Layers)if(layer.Tiles.Count!=0){empty=false;break;}
                if(empty)document.ClearDirty();else document.DirtyAll();
            }
            if (!composing && document.HasDirty)
            {
                document.TakeDirtyTiles(composeTiles); composeTileIndex = 0;
                composing = composeTiles.Count != 0;
            }
            composeClock.Reset(); composeClock.Start();
            bool deferCpuImage=false;
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
            deferCpuImage=CanDeferCpuImage;
#endif
            // Small, independently visible patches avoid waiting for the whole
            // rectangle between distant UV islands or mirrored brush marks.
            while (composing && composeClock.ElapsedMilliseconds < 2)
            {
                int x0,y0,x1,y1;
                document.GetTileBounds(composeTiles[composeTileIndex++],out x0,out y0,out x1,out y1);
                // Adjacent dirty tiles can share one upload. Do not bridge clean
                // gaps or rows: distant islands remain separate small updates.
                while(composeTileIndex<composeTiles.Count)
                {
                    int nx0,ny0,nx1,ny1;
                    document.GetTileBounds(composeTiles[composeTileIndex],out nx0,out ny0,out nx1,out ny1);
                    if(ny0!=y0||ny1!=y1||nx0!=x1||(nx1-x0)*(y1-y0)>32768)break;
                    x1=nx1;composeTileIndex++;
                }
                document.RecomposeRegion(x0,y0,x1,y1);
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
                UpdateRawCpuChannelRegion(document, x0, y0, x1, y1);
#endif
                // The working document stays current for selections, saves and
                // undo. There is no need to make a second GPU copy just to
                // maintain an invisible CPU-backed display texture.
                if(deferCpuImage)
                {
                    cpuBackingNeedsSync=true;
                    lastInspect=-1;
                    if(composeTileIndex>=composeTiles.Count){composing=false;composeTiles.Clear();}
                    continue;
                }
                int width=x1-x0,rows=y1-y0,length=width*rows;
                Color32[] band;
                if (!uploadBuffers.TryGetValue(length,out band))
                { band=new Color32[length]; uploadBuffers.Add(length,band); }
                int index=0; byte[] bytes=document.Composite;
                for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)
                {int at=(y*document.Width+x)*4;band[index++]=new Color32(bytes[at],bytes[at+1],bytes[at+2],bytes[at+3]);}
                paintedTexture.SetPixels32(x0,y0,width,rows,band); textureUploadPending=true;
                if(composeTileIndex>=composeTiles.Count){composing=false;composeTiles.Clear();}
            }
            // Keep full-resolution output; limit expensive GPU uploads to 30 Hz
            // during a stroke, but present the final completed update immediately.
            if(!deferCpuImage && cpuBackingNeedsSync) PresentDeferredCpuImage();
            if(!deferCpuImage && textureUploadPending&&(Time.realtimeSinceStartup>=nextPresent||(!composing&&!document.HasDirty&&!Busy&&!gesture)))
            {
                paintedTexture.Apply(false,false); textureUploadPending=false; lastInspect=-1;
#if !TEXTURE_PAINT_PREVIEW_TEST
                if(mode==ClothingMaskMode) DirtyClothingMaskPreview();
#endif
                nextPresent=Time.realtimeSinceStartup+1f/30f;
            }
#if !TEXTURE_PAINT_PREVIEW_TEST
            UploadCompanion();
#endif
            nextUpload=Time.realtimeSinceStartup;
            if (previewEnabled && active && !originalShown && (!deferCpuImage || !previewMaterial)) ApplyPreview();
        }
        private void PresentDeferredCpuImage()
        {
            if(!cpuBackingNeedsSync || document==null || !paintedTexture ||
               paintedTexture.width!=document.Width || paintedTexture.height!=document.Height)return;
            paintedTexture.LoadRawTextureData(document.Composite);
            paintedTexture.Apply(false,false);
            cpuBackingNeedsSync=textureUploadPending=false;
            lastInspect=-1;
        }
        private void CompleteComposition()
        {
            if(document==null)return; composing=false; composeTiles.Clear(); composeTileIndex=0;
            document.DirtyAll(); document.RecomposeDirty();
            if(paintedTexture){paintedTexture.LoadRawTextureData(document.Composite);paintedTexture.Apply(false,false);}
            document.ClearDirty();cpuBackingNeedsSync=textureUploadPending=false;lastInspect=-1;
#if !TEXTURE_PAINT_PREVIEW_TEST
            if(mode==ClothingMaskMode) DirtyClothingMaskPreview();
            ComposeCompanion();
#endif
        }
        private void ApplyPreview()
        {
            if (!enabled || !active || !previewEnabled || !target || document == null || !paintedTexture) return;
            // Skin overlays are shown by the game's own skin build (see SyncOverlayEdits).
            if (IsOverlayProperty(document.Property)) { if (previewMaterial) RestorePreview(); return; }
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
            if(MultiMeshPainting && (PaintAcrossCheckedMeshes ?
                !IsPrimaryGroupPreview(FindMultiTarget(target,slot)) : !HasCheckedPaintFocus))return;
            if(cpuBackingNeedsSync && !GpuPreviewCurrent(gpuMain))PresentDeferredCpuImage();
#endif
#if !TEXTURE_PAINT_PREVIEW_TEST
            if(mode==ClothingMaskMode && !ClothingMaskCanPreviewOnMesh)
            {
                if(previewMaterial) RestorePreview();
                return;
            }
#endif
            if (!previewMaterial)
            {
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
                ReleaseReferenceSlot(target,slot);
#endif
                Material[] materials = target.sharedMaterials;
                if (slot >= materials.Length || !materials[slot]) return;
                originalMaterial = materials[slot]; previewRenderer = target; previewSlot = slot;
                previewMaterial = new Material(originalMaterial); previewMaterial.name = originalMaterial.name + " [CF temporary paint preview]";
                previewMaterial.hideFlags = HideFlags.HideAndDontSave;
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
                BeginPreviewSource(originalMaterial,previewMaterial);
#endif
#if !TEXTURE_PAINT_PREVIEW_TEST
                if(mode!=ClothingMaskMode && previewMaterial.HasProperty(document.Property)) BindLiveTexture(document.Property,paintedTexture);
#else
                previewMaterial.SetTexture(document.Property, paintedTexture);
#endif
                materials[slot] = previewMaterial; target.sharedMaterials = materials;
            }
            else if (previewRenderer == target && previewSlot == slot)
            {
#if !TEXTURE_PAINT_PREVIEW_TEST
                if(mode!=ClothingMaskMode && previewMaterial.HasProperty(document.Property)) BindLiveTexture(document.Property,paintedTexture);
#else
                previewMaterial.SetTexture(document.Property,paintedTexture);
#endif
            }
#if !TEXTURE_PAINT_PREVIEW_TEST
            if(mode==ClothingMaskMode)
            {
                RenderClothingMaskPreview(GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture);
                return;
            }
            if(previewMaterial&&document.Companion!=null&&companionTexture&&previewMaterial.HasProperty(document.Companion.Property))BindLiveTexture(document.Companion.Property,companionTexture);
            ApplyGpuPreview();
#endif
        }
        private void SetPreviewTexture(bool original)
        {
            if (original)
            {
                #if !TEXTURE_PAINT_PREVIEW_TEST
#if !TEXTURE_PAINT_INSPECTION_TEST
                ClearReferencePreviews();
#endif
                RestorePreview();
#else
                if (previewMaterial && originalMaterial) previewMaterial.SetTexture(document.Property, originalMaterial.GetTexture(document.Property));
#endif
            }
            else if (previewEnabled) ApplyPreview();
        }
#if !TEXTURE_PAINT_PREVIEW_TEST
        private readonly List<Material> retiredPreviewMaterials = new List<Material>();
        private readonly List<Renderer> retiredPreviewRenderers = new List<Renderer>();
        // By Claude (0.43.19): retired previews used to wait for their renderer to be
        // destroyed, so a long session kept every one of them (about one per
        // target switch). Keep the newest few in case another tool still shows
        // one; free older ones once their renderer no longer uses them.
        private readonly List<float> retiredPreviewTimes = new List<float>();
        private const int KeepRecentRetiredPreviews = 8;
        private const float RetiredPreviewGraceSeconds = 60f;
        private float nextRetiredPreviewSweep;
        private void RetirePreviewMaterial(Material material, Renderer renderer)
        {
            if (!material || retiredPreviewMaterials.Contains(material)) return;
            retiredPreviewMaterials.Add(material); retiredPreviewRenderers.Add(renderer); retiredPreviewTimes.Add(Time.realtimeSinceStartup);
        }
        private void CleanRetiredPreviews()
        {
            float now = Time.realtimeSinceStartup;
            bool sweep = now >= nextRetiredPreviewSweep && retiredPreviewMaterials.Count > KeepRecentRetiredPreviews;
            if (sweep) nextRetiredPreviewSweep = now + 20f;
            for (int i = retiredPreviewMaterials.Count - 1; i >= 0; i--)
            {
                Material material = retiredPreviewMaterials[i]; Renderer renderer = retiredPreviewRenderers[i];
                bool free = !material || !renderer;
                if (!free && sweep && i < retiredPreviewMaterials.Count - KeepRecentRetiredPreviews &&
                    now - retiredPreviewTimes[i] > RetiredPreviewGraceSeconds && material != previewMaterial && !RendererUsesMaterial(renderer, material))
                    free = true;
                if (!free) continue;
                if (material) UnityEngine.Object.Destroy(material);
                retiredPreviewMaterials.RemoveAt(i); retiredPreviewRenderers.RemoveAt(i); retiredPreviewTimes.RemoveAt(i);
            }
        }
        private static bool RendererUsesMaterial(Renderer renderer, Material material)
        {
            foreach (Material used in renderer.sharedMaterials) if (used == material) return true;
            return false;
        }
        // By Claude (0.50.144): the images that belong to the preview being restored. Before, any shared
        // padded preview counted ("Pad every mesh using this texture"), including the one another checked
        // garment was showing. Unchecking the garment shown in 2D then wrote its texture onto the other
        // garment (the swimsuit's texture on the coat), and that garment could not be checked again.
        private List<object> OwnPreviewImages()
        {
            var own = new List<object>();
            foreach (Texture image in new Texture[] { paintedTexture, companionTexture, clothingMaskPreviewRt,
                gpuMain != null ? gpuMain.Preview : null, gpuLinked != null ? gpuLinked.Preview : null })
                if (image) own.Add(image);
            return own;
        }

        // The shared padded images the preview material itself shows (taken before it is released).
        private List<object> ShownPaddedImages(Material preview)
        {
            var shown = new List<object>();
#if !TEXTURE_PAINT_INSPECTION_TEST
            if (!preview) return shown;
            foreach (string property in RestoredPreviewProperties())
                if (preview.HasProperty(property))
                {
                    Texture image = preview.GetTexture(property);
                    if (image && IsSharedPaddedPreview(image) && !shown.Contains(image)) shown.Add(image);
                }
#endif
            return shown;
        }

        private string[] RestoredPreviewProperties()
        { return new[] { document == null ? "_MainTex" : document.Property, "_MainTex", "_overtex1" }; }

        internal static bool IsRestoredPreviewImage(object image, IList<object> own, IList<object> shownPadded)
        {
            return image != null && (own.Contains(image) || shownPadded.Contains(image));
        }

        private void RestoreCopiedPreview(Material material, Material original, Material owned, List<object> own, List<object> shownPadded)
        {
            if (!material || !original || material == original) return;
            foreach (string property in RestoredPreviewProperties())
            {
                if (!material.HasProperty(property)) continue;
                Texture current = material.GetTexture(property);
                if (current && IsRestoredPreviewImage(current, own, shownPadded))
                    material.SetTexture(property, original.HasProperty(property) ? original.GetTexture(property) : null);
            }
        }
#endif
        private void RestorePreview()
        {
#if !TEXTURE_PAINT_PREVIEW_TEST
            List<object> shownPadded = ShownPaddedImages(previewMaterial); // By Claude (0.50.144): before anything is released
#endif
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
            ReleaseModelTexturePreviews();
#endif
            Material owned = previewMaterial; Renderer renderer = previewRenderer; Material original = originalMaterial;
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
            if(owned){RepairReplacedMaterial(renderer,previewSlot,owned);EndPreviewSource(owned);ReleaseReferenceSlot(renderer,previewSlot);}
#endif
            previewMaterial = null; previewRenderer = null; originalMaterial = null;
            if (renderer && owned)
            {
                Material[] materials = renderer.sharedMaterials;
                // Respect a material replacement performed by another plugin.
                if (previewSlot < materials.Length && materials[previewSlot] == owned) { materials[previewSlot] = original; renderer.sharedMaterials = materials; }
            }
#if !TEXTURE_PAINT_PREVIEW_TEST
            if (owned && original)
            {
                // Other editors can retain the material or clone it when their window opens.
                // Remove our transient textures from those copies before releasing GPU/CPU images.
                List<object> own = OwnPreviewImages(); // By Claude (0.50.144): only this preview's own images
                foreach (Material material in Resources.FindObjectsOfTypeAll<Material>())
                    RestoreCopiedPreview(material, original, owned, own, shownPadded);
                owned.shader = original.shader;
                owned.CopyPropertiesFromMaterial(original);
                owned.name = original.name;
                RetirePreviewMaterial(owned, renderer);
            }
            CleanRetiredPreviews();
            ReleaseClothingMaskPreview();
#else
            if (owned) UnityEngine.Object.Destroy(owned);
#endif
        }
        private void DestroyTextures()
        {
#if !TEXTURE_PAINT_PREVIEW_TEST
#if !TEXTURE_PAINT_INSPECTION_TEST
            ReleaseInspectionControl();ClearInspectionUvCaches();
#endif
            ReleaseGpuTargets();
            InvalidateGpuSeams(false); // By Claude (0.50.12)
#endif
            RestorePreview(); if (paintedTexture) UnityEngine.Object.Destroy(paintedTexture); if (inspectionTexture) UnityEngine.Object.Destroy(inspectionTexture);
            paintedTexture = inspectionTexture = null; focusedChannelDocument = null; lastInspect = -1;
#if !TEXTURE_PAINT_PREVIEW_TEST
            DestroyCompanionTexture();
#if !TEXTURE_PAINT_INSPECTION_TEST
            if(inspectionChecker)UnityEngine.Object.Destroy(inspectionChecker);
            inspectionChecker=null;inspectionVisibleFrame=-10;
            if (cloneCanvasCross) UnityEngine.Object.Destroy(cloneCanvasCross);
            cloneCanvasCross = null;
            DisposeCanvasOutline();
#endif
#endif
            composing=false;composeTiles.Clear();composeTileIndex=0;uploadBuffers.Clear();cpuBackingNeedsSync=textureUploadPending=false;nextPresent=0;nextUpload=0;
        }
#if !TEXTURE_PAINT_PREVIEW_TEST && !TEXTURE_PAINT_INSPECTION_TEST
        private bool inspectionTall;
        // 2D view navigation follows the plugin-wide camera convention: hold Alt
        // over the view to zoom with the wheel and pan with middle-drag. A plain
        // middle-drag also pans and zooms, but only until the button is released.
        // There is no timer: without Alt the wheel scrolls the window as usual.
        private static bool InspectionAltHeld
        { get { return AltKey.Held; } }
        private bool InspectionPanning
        { get { return inspectionPanControl != 0 && GUIUtility.hotControl == inspectionPanControl; } }
        private float inspectionZoom = 1f;
        private Vector2 inspectionCenter = new Vector2(.5f,.5f);
        private TexturePaintDocument inspectionDocument;
        private int inspectionPanControl;
        private Vector2 inspectionPanPointer;
        private bool inspectionDetailLimited;
        private GUIStyle inspectionWarning;
        private GUIStyle InspectionWarning(UiTheme theme)
        {
            if(inspectionWarning==null)
            {
                inspectionWarning=new GUIStyle(theme.Skin.label);inspectionWarning.wordWrap=true;
                inspectionWarning.fontSize=Math.Max(14,theme.Skin.label.fontSize+1);
                inspectionWarning.normal.textColor=new Color(1f,.34f,.39f,1f);
            }
            return inspectionWarning;
        }
        internal static Vector2 InspectionUv(Vector2 point,Rect image)
        {return CanvasPreviewGeometry.ToUv(point,image);}
        private void ReleaseInspectionControl()
        {if(inspectionPanControl!=0&&GUIUtility.hotControl==inspectionPanControl)GUIUtility.hotControl=0;inspectionPanControl=0;}
        private void ResetInspectionView()
        {inspectionZoom=1f;inspectionCenter=new Vector2(.5f,.5f);}
        private bool UpdateInspectionZoomFocus(Rect viewport, Event input, bool canInteract)
        {
            // Layout passes return placeholder rectangles. They must not cancel
            // focus acquired by the preceding click in the real preview bounds.
            if (input.type == EventType.Layout || input.type == EventType.Used) return false;
            // A left click on the view no longer enables zooming; it is still
            // absorbed so it cannot reach controls behind the preview.
            return viewport.Contains(input.mousePosition) && canInteract && GUIUtility.hotControl == 0 && tool != 3 &&
                !PickingSelectionColor && input.type == EventType.MouseDown && input.button == 0;
        }
        private Rect InspectionImageRect(Rect viewport)
        {
            float fit=Math.Min(viewport.width/document.Width,viewport.height/document.Height);
            float width=document.Width*fit*inspectionZoom,height=document.Height*fit*inspectionZoom;
            return new Rect(viewport.center.x-inspectionCenter.x*width,viewport.center.y-(1f-inspectionCenter.y)*height,width,height);
        }
        private void PickInspectionColor(Vector2 uv)
        {
            PickTextureColor(document, uv, false);
        }

        private void PickTextureColor(TexturePaintDocument source, Vector2 uv, bool repeat)
        {
            SupersedeScreenPick();
            if(source == null || Busy || gesture || composing || source.HasDirty)
            {Message("Let the texture update finish before sampling its preview.");return;}
            int x = ColorUvPixel(uv.x, source.Width, repeat);
            int y = ColorUvPixel(uv.y, source.Height, repeat);
            int at = (y * source.Width + x) * 4;
            byte[] pixels = source.Composite;
            Color selected=new Color32(pixels[at],pixels[at+1],pixels[at+2],pixels[at+3]);
            if(inspect>=1&&inspect<=4){float value=pixels[at+inspect-1]/255f;selected=new Color(value,value,value,1f);}
            // Transparency inspection samples the underlying texture, never the
            // checkerboard or a blended display color.
            if(mode==1&&!unlockAlphaColors){float gray=selected.grayscale;selected=new Color(gray,gray,gray,gray);}
            else if(mode==0&&mainTransparency)selected.a=pixels[at+3]/255f;
            UsePickedColor(selected); // By Claude (0.43.49)
            Message("Picked texture pixel ("+x+", "+y+") without scene lighting. Transparency backgrounds are excluded.");
        }
        private static readonly GUIContent[] inspectionDisplayLabels = {
            new GUIContent("Full color (RGB)","See every stored color, including hidden pixels. A fully transparent red flower still looks red in this view."),
            new GUIContent("Red","See how much red each pixel contains. A pure red flower appears white. Pure blue appears black."),
            new GUIContent("Green","See how much green each pixel contains. A pure green leaf appears white. Pure red appears black."),
            new GUIContent("Blue","See how much blue each pixel contains. A pure blue petal appears white. Pure red appears black."),
            new GUIContent("View alpha","See the stored opacity in grayscale. A half-transparent red flower looks gray here. Black is transparent and white is opaque."),
            new GUIContent("With transparency","See color and opacity together. A sheer red flower looks red with the checkerboard showing through. The checkerboard is only a background.")
        };
        private static readonly int[] inspectionDisplayTints={4,5,6,7,8,1};
        private string CanvasInstruction(bool placing, bool edit, bool canvasBrush)
        {
            const string navigation = "Left Alt + wheel: zoom · Middle-drag: pan";
            if (MirrorPositioning) return "Drag a mirror line to position it · " + navigation;
            if (UvEditing) return (uvPickIsland ? "Edit UV islands · " : "Edit UV vertices · ") + navigation;
            if (placing) return "Drag to move the image · corners resize · round handle rotates · Enter applies · Backspace cancels · " + navigation;
            if (makerFraming) return "Drag a box · Backspace to cancel · " + navigation;
            if (!edit) return navigation;
            if (BakeDecisionPending && tool != 3 && tool != PathTool && !PickingReliefColor)
                return FinishBakeFirst + " " + navigation;

            string action;
            if (PickingSelectionColor) action = "Click to select a color";
            else if (tool == 3) action = "Click to sample";
            else if (tool == PathTool) action = "Place path points on the model";
            else if (tool == NormalsTool) action = "Edit mesh normals on the model";
            else if (DrawingMode) action = DrawingHelp;
            else if (Spraying) action = "Hold the left mouse button to spray";
            else if (SelectingBrushBox) action = "Drag a box to select texture pixels · Ctrl adds · Shift removes";
            else if (tool == 2 && SelectingFacesOrIslands) action = SelectingUvIslands ? "Click or drag a box to select UV islands" : "Click or drag a box to select faces";
            else if (tool == CloneTool)
            {
                if (pickingCloneSource) action = "Click to choose the clone source";
                else if (clonePinInTexture && clonePinDocument == document) action = "Drag to clone · Ctrl + click to choose a new source";
                else action = "Ctrl + click to choose the clone source";
            }
            else action = "Left-drag with the selected tool";

            string hint = action + " · " + navigation;
            if (canvasBrush) hint += " · Shift + wheel: brush size";
            if (BrushAdjustTool)
            {
                string horizontal = tool == 5 ? "Blur strength" : tool == 4 ? "Smear strength" : "stroke opacity";
                hint += " · Hold right button: drag sideways for " + horizontal;
                if (BrushUsesSoftness) hint += ", up/down for softness";
                if (tool != 4 && tool != 5 && !SolidDrawing) hint += ", wheel for flow";
            }
            string setting = ContextualBrushSettingName;
            if (setting != null) hint += " · Left Shift + middle-drag up/down: " + setting;
            return hint;
        }

        private TexturePaintDocument focusedChannelDocument;
        private int focusedBuiltChannel = -1;

        private Texture2D FocusedInspectionChannel(bool normalChannel, bool normalChannelReady)
        {
            bool ready = normalChannel ? normalChannelReady : !Busy && !gesture && !composing && !document.HasDirty;
            if (focusedChannelDocument != document)
            {
                lastInspect = -1;
                inspectionDetailLimited = false;
                focusedChannelDocument = document;
                focusedBuiltChannel = -1;
            }
            if (ready && (!inspectionTexture || lastInspect != inspect ||
                (!inspectionDetailLimited && (inspectionTexture.width != document.Width || inspectionTexture.height != document.Height))))
            {
                byte[] pixels = normalChannel && !normalDraftVisible ? normalPreviewPixels : document.Composite;
                BuildInspectionChannel(ref inspectionTexture, document, pixels, inspect, ref inspectionDetailLimited);
                lastInspect = focusedBuiltChannel = inspect;
            }
            return focusedBuiltChannel == inspect ? inspectionTexture : null;
        }

        private void BuildInspectionChannel(ref Texture2D texture, TexturePaintDocument working, byte[] rgba, int channel, ref bool limited)
        {
            if (!limited)
            {
                long area = (long)working.Width * working.Height;
                bool allocate = !texture || texture.width != working.Width || texture.height != working.Height;
                try { EnsureWorkspaceGrowth((allocate ? 8 * area : 0) + 4 * Math.Min(area, 32768)); }
                catch (InvalidOperationException) { limited = true; }
            }
            int width = limited ? Math.Min(256, working.Width) : working.Width;
            int height = limited ? Math.Min(256, working.Height) : working.Height;
            if (!texture || texture.width != width || texture.height != height)
            {
                if (texture) UnityEngine.Object.Destroy(texture);
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true) {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                };
            }
            SetInspectionRegion(texture, working, rgba, channel, 0, 0, working.Width, working.Height);
            texture.Apply(false, false);
        }

        private bool SetInspectionRegion(Texture2D texture, TexturePaintDocument working, byte[] rgba,
            int channel, int x0, int y0, int x1, int y1)
        {
            int width = texture.width, height = texture.height, sourceWidth = working.Width, sourceHeight = working.Height;
            bool fullSize = width == sourceWidth && height == sourceHeight;
            if (!fullSize)
            {
                // Include exactly the reduced preview samples that fall inside this source region.
                x0 = (x0 * width + sourceWidth - 1) / sourceWidth;
                x1 = (x1 * width + sourceWidth - 1) / sourceWidth;
                y0 = (y0 * height + sourceHeight - 1) / sourceHeight;
                y1 = (y1 * height + sourceHeight - 1) / sourceHeight;
            }
            int span = x1 - x0;
            if (span <= 0 || y0 >= y1) return false;
            int stripHeight = Math.Max(1, 32768 / span);
            for (int start = y0; start < y1; start += stripHeight)
            {
                int rows = Math.Min(stripHeight, y1 - start), length = span * rows;
                Color32[] band;
                if (!uploadBuffers.TryGetValue(length, out band)) uploadBuffers[length] = band = new Color32[length];
                int i = 0;
                for (int y = start; y < start + rows; ++y)
                {
                    int row = (fullSize ? y : y * sourceHeight / height) * sourceWidth;
                    int at = (row + x0) * 4 + channel - 1;
                    for (int x = x0; x < x1; ++x, at += 4)
                    {
                        byte value = rgba[fullSize ? at : (row + x * sourceWidth / width) * 4 + channel - 1];
                        band[i++] = new Color32(value, value, value, 255);
                    }
                }
                texture.SetPixels32(x0, start, span, rows, band);
            }
            return true;
        }

        private void DrawInspection(UiTheme theme,string empty)
        {
            if(inspectionDocument!=document && empty==null){ClearInspectionUvCaches();inspectionDocument=document;ResetInspectionView();lastInspect=-1;inspectionDetailLimited=false;}
            inspect=JewelToolbar(inspect,inspectionDisplayLabels,inspectionDisplayTints,theme,"Preview display",true);
            DrawUvEditorButton(theme);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("View zoom: "+Mathf.RoundToInt(inspectionZoom*100)+"%", "Hold Left Alt over the preview and use the wheel to zoom up to 3600%, or middle-drag to pan. A middle-drag without Alt also pans and zooms until you release it. Without Alt the wheel scrolls the window."),GUILayout.ExpandWidth(false));
            if(empty==null && target && document!=null)
            {
                RefreshViewedOwner();
                GUILayout.Label(new GUIContent(captionOwner,theme.WardrobeIcon(captionCategory),"This texture belongs to "+captionOwner+". The icon matches its category in Painting targets."),theme.TargetLabel,
                    GUILayout.MinWidth(0),GUILayout.Height(25),GUILayout.ExpandWidth(true));
            }
            else GUILayout.FlexibleSpace();
            if(GUILayout.Button(new GUIContent(inspectionTall ? "Standard height" : "Double height", "Switch the preview between 256 and 512 pixels tall. The controls below move with it."), GUILayout.Width(116))) inspectionTall=!inspectionTall;
            if(GUILayout.Button(new GUIContent("Reset view","Reset zoom and position to show the entire texture again. Your image and painted layers stay unchanged."),GUILayout.Width(95)))ResetInspectionView();
            GUILayout.EndHorizontal();
            DrawInspectionUvOption(theme);
            if(empty==null)
            {
                DrawInspectionGuideOption(theme);
                DrawRawTextureOption();
            }
            float previewHeight=inspectionTall ? 512f : 256f;
            if(empty!=null || document==null)
            {
                ReleaseInspectionControl();
                inspectionVisibleFrame=-10;
                Rect blank=GUILayoutUtility.GetRect(256,previewHeight,GUILayout.ExpandWidth(true));
                GUI.Box(blank,GUIContent.none,theme.OptionPanel);
                bool panelEnabled=GUI.enabled;
                GUI.enabled=true;
                ScaledWindowControls.Label(blank,empty??"No mesh material selected.",theme.EmptyInspectionMessage);
                GUI.enabled=panelEnabled;
                return;
            }
            Texture image=paintedTexture;bool liveChannel=false, reducedLive=false;
#if !TEXTURE_PAINT_PREVIEW_TEST
            bool live=GpuPreviewCurrent(gpuMain);
            if(live)image=gpuMain.Preview;
            // Share the model's full-size channel if it is already being drawn.
            // The canvas alone only needs the original lightweight live inspector.
            if(inspect>=1&&inspect<=4&&live&&(Busy||gesture||composing||document.HasDirty)&&
                gpuMain.Inspector && gpuMain.InspectorReady &&
                (gpuMain.InspectMode==inspect || gpuMain.InspectMode==TexturePaintGpuNative.ModelInspectionFlag+inspect))
            {
                image=gpuMain.Inspector;
                liveChannel=true;
                reducedLive=gpuMain.InspectMode==inspect;
            }
#endif
            DrawUvEditorOptions(theme);
            DrawImageMirrorOptions(theme);
            DrawImagePlacement(theme);
            bool placing=Placing && !UvEditing;
            bool normalChannel = placing && placement.NormalImage && inspect >= 1 && inspect <= 4;
            bool normalChannelReady = normalChannel && (normalDraftVisible || (normalPreviewRows == null && normalPreviewTiles != null));
            if (normalChannel) liveChannel = reducedLive = false;
            if(placing && placementRt && placementRt.IsCreated() && (inspect==0||inspect==5)) image=placementRt;
            Rect viewport=GUILayoutUtility.GetRect(256,previewHeight,GUILayout.ExpandWidth(true));
            Event e=Event.current;
            bool drawPixels=e.type==EventType.Repaint && ObserveInspectionImage(viewport);
            if(drawPixels && image==paintedTexture && cpuBackingNeedsSync)
                PresentDeferredCpuImage();
            if(drawPixels && inspect>=1&&inspect<=4&&!liveChannel)
            {
                Texture channel = FocusedInspectionChannel(normalChannel, normalChannelReady);
                if (channel) image = channel;
            }
            else if((inspect==0||inspect==5)&&inspectionTexture)
            {UnityEngine.Object.Destroy(inspectionTexture);inspectionTexture=null;lastInspect=-1;}
            // Keep the preview's height stable while letting zoomed detail use
            // the whole row. InspectionImageRect preserves the texture's aspect.
            Rect imageRect=InspectionImageRect(viewport);
            int control=GUIUtility.GetControlID(0x43464950,FocusType.Passive,viewport);
            bool overStart=HandleStartButton(viewport,imageRect,e); // By Claude (0.50.290)
            bool overUvTools = UvEditing && UvCornerContains(viewport,e.mousePosition);
            bool canNavigate=GUI.enabled && image && !overUvTools && !picker.IsOpen && !HasPendingConfirmation;
            if(canNavigate && PickingReliefColor && !Busy && !UvEditing && !placing && !InspectionAltHeld && GUIUtility.hotControl==0 &&
                e.type==EventType.MouseDown && e.button==0 && viewport.Contains(e.mousePosition) && imageRect.Contains(e.mousePosition))
            {
                PickReliefColor(InspectionUv(e.mousePosition,imageRect),false); e.Use();
            }
            if (QuickPointerEvent(e))
                ObserveQuickClick(e, true, GUI.enabled && !placing && viewport.Contains(e.mousePosition) && imageRect.Contains(e.mousePosition));
            HandleImageMirrorLines(viewport,imageRect,e);
            if(placing) HandlePlacementInput(viewport,imageRect,e,control);
            if(!placing && !ConsumeBrushAdjustEvent(e) && GUI.enabled && !UvEditing && !makerFraming && !InspectionAltHeld && viewport.Contains(e.mousePosition))
                BeginBrushAdjust(e,true);
            if (UvEditing && !MirrorPositioning) HandleUvEditorInput(viewport,imageRect,e);
            else HandleMakerFrame(viewport, imageRect, e, control);
            if(!BakeDecisionPending&&!placing&&!UvEditing&&!makerFraming&&GUI.enabled&&enabled&&CanEditTarget&&PickingSelectionColor&&GUIUtility.hotControl==0&&e.type==EventType.MouseDown&&e.button==0&&viewport.Contains(e.mousePosition))
            {
                if(imageRect.Contains(e.mousePosition))
                {
                    Vector2 uv=InspectionUv(e.mousePosition,imageRect);
                    int bits=inspect>=1&&inspect<=4?1<<(inspect-1):SelectionChannelBits; // By Claude (0.43.76): a chosen channel view still selects by that channel
                    Attempt(delegate { PickSelectionColor(uv,e.control,e.shift,bits,true); });
                }
                e.Use();
            }
            if (!MirrorPositioning && !UvEditing && !makerFraming && !placing) HandleCanvasInput(viewport,imageRect,e,control);
            if (UpdateInspectionZoomFocus(viewport, e, canNavigate && !UvEditing && !makerFraming)) e.Use();
            bool canvasBrush = !BakeDecisionPending && !SolidDrawing && !placing && !UvEditing && !makerFraming && enabled && CanEditTarget &&
                (tool==0 || tool==1 || tool==4 || tool==5 || tool==CloneTool || (tool==2 && selectionMethod==0 && !SelectingBrushBox));
            if(canNavigate && canvasBrush && e.type==EventType.ScrollWheel && e.shift && !e.alt && !e.control &&
                GUIUtility.hotControl==0 && viewport.Contains(e.mousePosition) && imageRect.Contains(e.mousePosition))
            {
                AdjustBrushSize(e.delta);
                e.Use();
            }
            bool navigating=canNavigate&&(InspectionPanning||(InspectionAltHeld&&viewport.Contains(e.mousePosition)));
            if(navigating&&e.type==EventType.ScrollWheel&&viewport.Contains(e.mousePosition))
            {
                Vector2 anchor=InspectionUv(e.mousePosition,imageRect);
                inspectionZoom=Mathf.Clamp(inspectionZoom*(float)Math.Pow(1.15,-e.delta.y),1f,36f);
                Rect next=InspectionImageRect(viewport);Vector2 after=InspectionUv(e.mousePosition,next);
                inspectionCenter+=anchor-after;
                inspectionCenter.x=Mathf.Clamp01(inspectionCenter.x);inspectionCenter.y=Mathf.Clamp01(inspectionCenter.y);
                imageRect=InspectionImageRect(viewport);e.Use();
            }
            if(canNavigate&&GUIUtility.hotControl==0&&e.type==EventType.MouseDown&&e.button==2&&viewport.Contains(e.mousePosition))
            {inspectionPanPointer=e.mousePosition;inspectionPanControl=control;GUIUtility.hotControl=control;e.Use();}
            else if(GUIUtility.hotControl==control&&inspectionPanControl==control&&e.type==EventType.MouseDrag)
            {
                Vector2 delta = e.mousePosition - inspectionPanPointer;
                inspectionPanPointer = e.mousePosition;
                inspectionCenter.x=Mathf.Clamp01(inspectionCenter.x-delta.x/imageRect.width);
                inspectionCenter.y=Mathf.Clamp01(inspectionCenter.y+delta.y/imageRect.height);
                imageRect=InspectionImageRect(viewport);e.Use();
            }
            else if(GUIUtility.hotControl==control&&inspectionPanControl==control&&e.rawType==EventType.MouseUp&&e.button==2)
            {GUIUtility.hotControl=0;inspectionPanControl=0;e.Use();}
            if(!placing&&!UvEditing&&!makerFraming&&GUI.enabled&&enabled&&CanEditTarget&&tool==3&&GUIUtility.hotControl==0&&e.type==EventType.MouseDown&&e.button==0&&viewport.Contains(e.mousePosition))
            {
                if(imageRect.Contains(e.mousePosition))PickInspectionColor(InspectionUv(e.mousePosition,imageRect));
                e.Use();
            }
            string navigation = CanvasInstruction(placing, enabled && CanEditTarget && GUI.enabled, canvasBrush);
            string canvasTip = navigation;
            if (!placing && !UvEditing && !makerFraming && !MirrorPositioning && enabled && CanEditTarget && GUI.enabled && tool == 3)
                canvasTip += ". Channel views sample the shown channel. Transparency samples the underlying texture.";
            GUI.Label(viewport,new GUIContent("",canvasTip),GUIStyle.none);
            bool waitingForChannel=inspect>=1 && inspect<=4 && !liveChannel &&
                (!inspectionTexture || lastInspect!=inspect || (normalChannel && !normalChannelReady));
            if(drawPixels && waitingForChannel)
                ScaledWindowControls.Label(viewport,"Updating channel preview…",theme.MeshDetail);
            if(drawPixels && image && !waitingForChannel)
            {
                GUI.BeginGroup(viewport);
                Rect local=new Rect(imageRect.x-viewport.x,imageRect.y-viewport.y,imageRect.width,imageRect.height);
                Color before=GUI.color;GUI.color=Color.white;
                if(inspect==5)
                {
                    DrawInspectionChecker(local,viewport);
                }
                // By Claude (0.43.51): optional guide texture, under or over the edited image.
                bool guide=!UvEditing && guideStrength>0f && PrepareInspectionGuide();
                // By Claude (0.43.66): Under layers: the guide over the original only, drawn after the texture.
                Texture underLayers=guide && guideUnderLayers?UnderLayersGuide2D():null;
                bool guideBelow=guide && !guideUnderLayers && !guideOnTop, guideAbove=guide && !guideUnderLayers && guideOnTop;
                if(guideBelow)
                {
                    DrawCanvasImage(local,guideTexture,guideCoords,false,true); // By Claude (0.50.292): real colors
                    GUI.color=new Color(1f,1f,1f,1f-guideStrength);
                }
                DrawCanvasImage(local,image,new Rect(0,0,1,1),inspect==5 || guideBelow,inspect<1 || inspect>4);
                if (normalChannel && normalDraftVisible) DrawNormalDraftChannel(local, inspect, guideBelow);
                // By Claude (0.50.67): See-through: the texture without the moving image, faded in over it (2D view only).
                if(placing && image==placementRt && placementSeeThrough>0 && placement.Projector==null) // By Claude (0.50.170): a projection fades its own preview
                {
                    Texture under=PlacementBase();
                    if(under)
                    {
                        Color keep=GUI.color;GUI.color=new Color(1f,1f,1f,placementSeeThrough);
                        DrawCanvasImage(local,under,new Rect(0,0,1,1),true,true);
                        GUI.color=keep;
                    }
                }
                if(guideAbove)
                {
                    GUI.color=new Color(1f,1f,1f,guideStrength);
                    DrawCanvasImage(local,guideTexture,guideCoords,true,true);
                }
                if(underLayers)
                {
                    GUI.color=new Color(1f,1f,1f,guideStrength);
                    DrawCanvasImage(local,underLayers,new Rect(0,0,1,1),true,true);
                }
                GUI.color=before;
                if (!UvEditing)
                {
                    DrawColorSelectionPreview(local);
                    DrawMakerFrame(local);
                }
                GUI.EndGroup();
                if (UvEditing) DrawUvEditorOverlay(viewport,imageRect);
                else {
                    DrawInspectionUvs(viewport,imageRect);DrawNoTextureBadge(viewport,imageRect,theme); // By Claude (0.50.242)
                    if (placing) { DrawPlacementGrid2D(viewport,imageRect); DrawPlacementOverlay(viewport,imageRect,e); } // By Claude (0.50.219): guide grid under the frame
                    else if (!makerFraming && !overStart && inspectionPanControl!=control) DrawCanvasOverlay(viewport,imageRect,e);
                }
                if (navigating || InspectionPanning)
                {
                    GUI.color = new Color(.94f,.96f,1f,.73f);
                    GUI.DrawTexture(new Rect(viewport.x,viewport.y,viewport.width,2),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(viewport.x,viewport.yMax-2,viewport.width,2),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(viewport.x,viewport.y,2,viewport.height),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(viewport.xMax-2,viewport.y,2,viewport.height),Texture2D.whiteTexture);
                    GUI.color = before;
                }
                if(!placing && !overStart) DrawCanvasToolBadge(viewport,imageRect,e,control);
                DrawBrushAdjustLabel(true);
            }
            DrawImageMirrorLines(viewport,imageRect);
            if (drawPixels && image && !waitingForChannel && !UvEditing && !placing)
                DrawCloneCanvasMarker(viewport,imageRect);
            if(UvEditing)DrawUvSymmetryMatches(viewport,imageRect);
            if (UvEditing) DrawUvCornerToolbar(viewport,theme);
            if(inspectionShowUvs&&!string.IsNullOrEmpty(inspectionUvProblem))GUILayout.Label(inspectionUvProblem,theme.MeshDetail);
            GUILayout.Label(navigation, theme.MeshDetail);
            if(reducedLive)GUILayout.Label("Live channel preview uses reduced detail while paint is processing; full detail returns when it finishes.",theme.MeshDetail);
            else if(inspect>=1&&inspect<=4&&(Busy||gesture||composing||document.HasDirty))GUILayout.Label("The channel preview refreshes as paint becomes available.",theme.MeshDetail);
            if(inspectionDetailLimited&&!liveChannel&&inspect>=1&&inspect<=4)GUILayout.Label("Channel preview detail is reduced because the texture-edit memory limit is near. RGB and Transparency still use the full texture.",theme.MeshDetail);
            GUILayout.Label(document.Width + " × " + document.Height + " pixels. RGB inspection preserves hidden color data.");
            DrawSharedTextureNotice();
            DrawTextureSizing(theme);
            DrawTiledPaintWarning();
            GUILayout.Label("Transparency depends on the destination shader.");
            DrawCanvasPaintLimitMenu();
        }
#endif
    }
}
