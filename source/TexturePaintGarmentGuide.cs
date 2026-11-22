using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.52, multi-mesh 0.43.53): "Show guide on garment". Each shown
    // piece displays the same picture as 2D view: the texture being edited with the
    // guide texture On top or Underneath, mixed by Guide strength. It is drawn into a
    // private image laid out like that piece's main texture and shown through the
    // piece's temporary preview material, so the game's own shader draws it with the
    // real pose, physics and lighting. The main texture's transparency is kept.
    // Single-mesh: the edited mesh. Multi-mesh: every visible checked piece, each with
    // its own version of the guide texture (its own material's image and tiling).
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class GarmentGuidePiece
        {
            internal Material Display;   // the temporary preview material showing the piece
            internal RenderTexture Image;
            internal Texture Normal;     // what the piece's main texture slot shows without the guide
            internal int Frame;
        }
        // Edited guide textures of other pieces (opaque copies, at most 2048 px each).
        private sealed class GarmentGuideCopy
        {
            internal Texture2D Texture;
            internal long Revision;
            internal int Frame;
        }

        private bool guideOnGarment;
        private Material garmentGuideDraw;
        private int garmentGuideFrame = -1;
        private string garmentGuideProblem;
        private readonly Dictionary<long, GarmentGuidePiece> garmentGuidePieces = new Dictionary<long, GarmentGuidePiece>();
        private readonly Dictionary<TexturePaintDocument, GarmentGuideCopy> garmentGuideCopies = new Dictionary<TexturePaintDocument, GarmentGuideCopy>();
        private readonly List<long> garmentGuideStale = new List<long>();
        private readonly List<TexturePaintDocument> garmentGuideStaleCopies = new List<TexturePaintDocument>();
        private byte[] garmentGuidePixels; // reused for the copies above

        private static readonly GUIContent GarmentGuideContent = new GUIContent("Show guide on garment",
            "Show the same picture as 2D view on the garment: the texture you are editing with the guide On top, Underneath or Under layers, mixed by Guide strength. In multi-mesh painting every checked piece shows its own version of the guide texture. Turn it off to see the garment normally again. Parts the garment's transparency hides stay hidden.");

        private string GarmentGuideUnavailable
        {
            get
            {
                if (!PaintAcrossCheckedMeshes && mode == ClothingMaskMode) return "Not available while editing the Color mask; its own preview already uses the garment's colors.";
                if (!PaintAcrossCheckedMeshes && document != null && IsOverlayProperty(document.Property)) return "Not available for skin overlays.";
                return null;
            }
        }

        private void DrawGarmentGuideOption()
        {
            string unavailable = GarmentGuideUnavailable;
            bool before = GUI.enabled;
            GUI.enabled = before && unavailable == null;
            bool next = GUILayout.Toggle(guideOnGarment && unavailable == null, GarmentGuideContent, GUILayout.ExpandWidth(false));
            GUI.enabled = before;
            if (unavailable == null) guideOnGarment = next;
            if (unavailable != null) GUILayout.Label(unavailable);
            else if (guideOnGarment && !string.IsNullOrEmpty(garmentGuideProblem)) GUILayout.Label(garmentGuideProblem);
        }

        private bool GarmentGuideWanted
        {
            get
            {
                return guideOnGarment && guideShown && guideProperty != null && GarmentGuideUnavailable == null &&
                    enabled && active && previewEnabled && !originalShown;
            }
        }

        private static long GarmentGuideKey(Renderer renderer, int slot) { return ((long)renderer.GetInstanceID() << 32) | (uint)slot; }

        // Called before the main camera renders (OnCamera), once per frame.
        private void UpdateGarmentGuide()
        {
            if (garmentGuideFrame == Time.frameCount) return;
            garmentGuideFrame = Time.frameCount;
            if (!GarmentGuideWanted) { ReleaseGarmentGuide(); return; }
            garmentGuideProblem = null;
            try
            {
                // The edited mesh (single-mesh, or the multi-mesh piece shown in 2D view).
                if (previewMaterial && document != null && target && (!PaintAcrossCheckedMeshes || IsPrimaryGroupPreview(FindMultiTarget(target, slot))))
                {
                    if (!PrepareInspectionGuide()) garmentGuideProblem = guideProblem;
                    else
                    {
                        Texture edited = PlacementSource(GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture);
                        Material source = SourceMaterial();
                        Vector2 editedScale, editedOffset; Texture ignored;
                        PaintTextureMapping(source, document.Property, out editedScale, out editedOffset, out ignored);
                        ShowGarmentGuide(GarmentGuideKey(target, slot), previewMaterial, source, document.Property, editedScale, editedOffset, edited, guideTexture, document, guideBuildCount);
                    }
                }
                // The other checked pieces in multi-mesh painting.
                if (PaintAcrossCheckedMeshes)
                    foreach (var item in multiTargets)
                    {
                        if (!item.Visible || !item.Preview || !item.Original || !item.BoundPreview || IsPrimaryGroupPreview(item)) continue;
                        if (!item.Original.HasProperty(guideProperty)) continue; // this piece has no such texture: shown normally
                        Texture guide = GarmentGuideSourceFor(item.Renderer, item.Slot, item.Original);
                        if (!guide) continue;
                        TexturePaintDocument guideEdits = FindGuideDocument(item.Renderer, item.Slot, guideProperty);
                        ShowGarmentGuide(GarmentGuideKey(item.Renderer, item.Slot), item.Preview, item.Original, item.Property,
                            item.Original.GetTextureScale(item.Property), item.Original.GetTextureOffset(item.Property), item.BoundPreview, guide,
                            item.Document, guideEdits != null ? guideEdits.GpuRevision : 0);
                    }
            }
            catch (InvalidOperationException ex) { garmentGuideProblem = "Guide on garment unavailable: " + ex.Message; ReleaseGarmentGuide(); return; }
            catch (UnityException ex) { garmentGuideProblem = "Guide on garment unavailable: " + ex.Message; ReleaseGarmentGuide(); return; }
            ReleaseUnusedGarmentGuides();
            ExpireUnderLayersGuides(false); // By Claude (0.43.66)
        }

        // The guide texture of another piece: its edited version from this session if
        // one is open, otherwise the game's own image.
        private Texture GarmentGuideSourceFor(Renderer renderer, int pieceSlot, Material original)
        {
            TexturePaintDocument edited = FindGuideDocument(renderer, pieceSlot, guideProperty);
            if (edited == null) return AssignedPaintTexture(original, guideProperty);
            GarmentGuideCopy copy;
            if (!garmentGuideCopies.TryGetValue(edited, out copy)) garmentGuideCopies.Add(edited, copy = new GarmentGuideCopy { Revision = long.MinValue });
            copy.Frame = Time.frameCount;
            if (!copy.Texture || copy.Revision != edited.GpuRevision)
            {
                int width, height; GuideSize(edited.Width, edited.Height, out width, out height);
                if (!copy.Texture || copy.Texture.width != width || copy.Texture.height != height)
                {
                    if (copy.Texture) UnityEngine.Object.Destroy(copy.Texture);
                    copy.Texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                    copy.Texture.name = "CF garment guide copy"; copy.Texture.hideFlags = HideFlags.HideAndDontSave;
                    copy.Texture.filterMode = FilterMode.Bilinear;
                }
                Texture shown = AssignedPaintTexture(original, guideProperty);
                copy.Texture.wrapMode = !shown || shown.wrapMode == TextureWrapMode.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                copy.Texture.LoadRawTextureData(OpaqueGuidePixels(edited, width, height, ref garmentGuidePixels));
                copy.Texture.Apply(false, false);
                copy.Revision = edited.GpuRevision;
            }
            return copy.Texture;
        }

        private void ShowGarmentGuide(long key, Material display, Material original, string editedProperty,
            Vector2 editedScale, Vector2 editedOffset, Texture edited, Texture guide, TexturePaintDocument editedDocument, long guideStamp)
        {
            if (!display || !edited || !guide || !display.HasProperty("_MainTex") || !original.HasProperty("_MainTex")) return;
            Vector2 mainScale = original.GetTextureScale("_MainTex"), mainOffset = original.GetTextureOffset("_MainTex");
            Rect editedCoords, guideCoordsMain;
            if (!GuideCoordinates(mainScale, mainOffset, editedScale, editedOffset, out editedCoords) ||
                !GuideCoordinates(mainScale, mainOffset, original.GetTextureScale(guideProperty), original.GetTextureOffset(guideProperty), out guideCoordsMain))
            { garmentGuideProblem = "The guide cannot be lined up on the garment: a texture tiling is zero."; return; }
            // What the main texture slot shows without the guide (keeps its transparency).
            Texture shownMain = editedProperty == "_MainTex" ? edited : original.GetTexture("_MainTex");
            int width, height;
            if (shownMain) GuideSize(shownMain.width, shownMain.height, out width, out height);
            else GuideSize(edited.width, edited.height, out width, out height);
            GarmentGuidePiece piece;
            if (!garmentGuidePieces.TryGetValue(key, out piece)) garmentGuidePieces.Add(key, piece = new GarmentGuidePiece());
            if (piece.Display && piece.Display != display) UnbindGarmentGuide(piece);
            if (piece.Image && (piece.Image.width != width || piece.Image.height != height))
            { UnbindGarmentGuide(piece); DestroyGarmentGuideImage(piece.Image); piece.Image = null; }
            if (!piece.Image)
            {
                piece.Image = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                piece.Image.name = "CF garment guide"; piece.Image.hideFlags = HideFlags.HideAndDontSave;
                piece.Image.filterMode = FilterMode.Bilinear;
                if (!piece.Image.Create()) throw new InvalidOperationException("The graphics card could not prepare the garment guide.");
            }
            piece.Image.wrapMode = !shownMain || shownMain.wrapMode == TextureWrapMode.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            // By Claude (0.43.66): Under layers uses this piece's own layers.
            Texture underLayers = null;
            Rect guideOverEdited;
            if (guideUnderLayers && editedDocument != null &&
                GuideCoordinates(editedScale, editedOffset, original.GetTextureScale(guideProperty), original.GetTextureOffset(guideProperty), out guideOverEdited))
                underLayers = UnderLayersGuideFor(editedDocument, guide, guideOverEdited, guideStamp);
            ComposeGarmentGuide(piece.Image, shownMain, edited, editedCoords, guide, guideCoordsMain, underLayers);
            BindDisplayTexture(display, "_MainTex", piece.Image);
            piece.Display = display; piece.Frame = Time.frameCount; piece.Normal = shownMain;
        }

        // 1) the piece's current main texture (keeps its transparency); 2) the bottom
        // image's colors; 3) the top image's colors at its strength. Steps 2 and 3
        // write color only. The guide is always drawn opaque, as in 2D view; the edited
        // image keeps its own transparency only when it is drawn over the guide.
        private void ComposeGarmentGuide(RenderTexture image, Texture shownMain, Texture edited, Rect editedCoords, Texture guide, Rect guideCoordsMain, Texture underLayers)
        {
            if (!garmentGuideDraw) garmentGuideDraw = UiMaterial("Clothing Fit garment guide");
            RenderTexture previous = RenderTexture.active; bool srgb = GL.sRGBWrite;
            RenderTexture opaqueGuide = null;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                if (!guideUnderLayers && guideOnTop && guideStrength > 0f && guideStrength < 1f)
                {
                    // The guide at partial strength: first an opaque copy in this layout.
                    opaqueGuide = RenderTexture.GetTemporary(image.width, image.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    RenderTexture.active = opaqueGuide;
                    GL.Clear(false, true, Color.black);
                    DrawGarmentGuideLayer(guide, guideCoordsMain, 1f, true, 15f);
                }
                if (shownMain) Graphics.Blit(shownMain, image);
                else { RenderTexture.active = image; GL.Clear(false, true, Color.white); }
                RenderTexture.active = image;
                if (guideUnderLayers)
                {
                    // By Claude (0.43.66): the texture, then the guide where the original shows.
                    DrawGarmentGuideLayer(edited, editedCoords, 1f, true, 14f);
                    if (underLayers) DrawGarmentGuideLayer(underLayers, editedCoords, guideStrength, false, 14f);
                }
                else if (guideOnTop)
                {
                    DrawGarmentGuideLayer(edited, editedCoords, 1f, true, 14f);
                    if (opaqueGuide) DrawGarmentGuideLayer(opaqueGuide, new Rect(0, 0, 1, 1), guideStrength, false, 14f);
                    else if (guideStrength >= 1f) DrawGarmentGuideLayer(guide, guideCoordsMain, 1f, true, 14f);
                }
                else
                {
                    DrawGarmentGuideLayer(guide, guideCoordsMain, 1f, true, 14f);
                    DrawGarmentGuideLayer(edited, editedCoords, 1f - guideStrength, false, 14f);
                }
            }
            finally
            {
                RenderTexture.active = previous; GL.sRGBWrite = srgb;
                if (opaqueGuide) RenderTexture.ReleaseTemporary(opaqueGuide);
            }
        }

        // opaque: ignore the image's own transparency (UI/Default adds 1 to the sampled
        // alpha; the result is limited to 1). colorMask: 14 = color only, 15 = all.
        private void DrawGarmentGuideLayer(Texture source, Rect coords, float alpha, bool opaque, float colorMask)
        {
            if (!source || alpha <= 0f) return;
            garmentGuideDraw.mainTexture = source;
            garmentGuideDraw.SetVector("_TextureSampleAdd", opaque ? new Vector4(0, 0, 0, 1) : Vector4.zero);
            if (garmentGuideDraw.HasProperty("_ColorMask")) garmentGuideDraw.SetFloat("_ColorMask", colorMask);
            GL.PushMatrix();
            try
            {
                GL.LoadOrtho();
                if (!garmentGuideDraw.SetPass(0)) throw new InvalidOperationException("The garment guide could not be drawn.");
                GL.Begin(GL.QUADS);
                try
                {
                    GL.Color(new Color(1f, 1f, 1f, Mathf.Clamp01(alpha)));
                    GL.TexCoord2(coords.xMin, coords.yMin); GL.Vertex3(0, 0, 0);
                    GL.TexCoord2(coords.xMax, coords.yMin); GL.Vertex3(1, 0, 0);
                    GL.TexCoord2(coords.xMax, coords.yMax); GL.Vertex3(1, 1, 0);
                    GL.TexCoord2(coords.xMin, coords.yMax); GL.Vertex3(0, 1, 0);
                }
                finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }

        // Puts the piece's normal main texture back. The next preview update of a
        // painted main texture binds the live image again on its own.
        private void UnbindGarmentGuide(GarmentGuidePiece piece)
        {
            if (piece.Display && piece.Image && piece.Display.HasProperty("_MainTex") && piece.Display.GetTexture("_MainTex") == piece.Image)
            {
                Texture normal = null;
                if (piece.Display == previewMaterial)
                {
                    if (document != null && document.Property == "_MainTex") normal = PlacementSource(GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture);
                    else if (originalMaterial && originalMaterial.HasProperty("_MainTex")) normal = originalMaterial.GetTexture("_MainTex");
                }
                else
                    foreach (var item in multiTargets)
                        if (item.Preview == piece.Display && item.Original && item.Original.HasProperty("_MainTex"))
                        { normal = item.Property == "_MainTex" && item.BoundPreview ? item.BoundPreview : item.Original.GetTexture("_MainTex"); break; }
                if (normal) piece.Normal = normal;
                BindDisplayTexture(piece.Display, "_MainTex", piece.Normal);
                if (piece.Display.GetTexture("_MainTex") == piece.Image) piece.Display.SetTexture("_MainTex", piece.Normal);
            }
            piece.Display = null;
        }

        private static void DestroyGarmentGuideImage(RenderTexture image)
        {
            if (!image) return;
            image.Release(); UnityEngine.Object.Destroy(image);
        }

        // Pieces not shown this frame (unchecked, hidden, preview replaced) go back to normal.
        private void ReleaseUnusedGarmentGuides()
        {
            garmentGuideStale.Clear();
            foreach (var pair in garmentGuidePieces) if (pair.Value.Frame != Time.frameCount) garmentGuideStale.Add(pair.Key);
            if (garmentGuideStale.Count > 0) ReleaseGarmentGuidePieces(garmentGuideStale);
            garmentGuideStaleCopies.Clear();
            foreach (var pair in garmentGuideCopies) if (pair.Value.Frame != Time.frameCount) garmentGuideStaleCopies.Add(pair.Key);
            foreach (var key in garmentGuideStaleCopies)
            { if (garmentGuideCopies[key].Texture) UnityEngine.Object.Destroy(garmentGuideCopies[key].Texture); garmentGuideCopies.Remove(key); }
        }

        private void ReleaseGarmentGuide()
        {
            if (garmentGuidePieces.Count > 0)
            {
                garmentGuideStale.Clear(); garmentGuideStale.AddRange(garmentGuidePieces.Keys);
                ReleaseGarmentGuidePieces(garmentGuideStale);
            }
            foreach (var pair in garmentGuideCopies) if (pair.Value.Texture) UnityEngine.Object.Destroy(pair.Value.Texture);
            garmentGuideCopies.Clear();
        }

        private void ReleaseGarmentGuidePieces(List<long> keys)
        {
            Material[] loaded = null;
            foreach (var key in keys)
            {
                var piece = garmentGuidePieces[key];
                UnbindGarmentGuide(piece);
                if (piece.Image)
                {
                    // Another tool can keep a copy of a displayed material; never leave
                    // one pointing at a released image (one search for the whole batch).
                    if (loaded == null) loaded = Resources.FindObjectsOfTypeAll<Material>();
                    foreach (Material candidate in loaded)
                        if (candidate && candidate.HasProperty("_MainTex") && candidate.GetTexture("_MainTex") == piece.Image)
                            candidate.SetTexture("_MainTex", piece.Normal);
                    DestroyGarmentGuideImage(piece.Image);
                }
                garmentGuidePieces.Remove(key);
            }
        }
    }
}
