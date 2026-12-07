using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private WeakReference skinImportChoiceOwner;
        private int coveredSkinImportPart;
        private string skinImportNotice;
        private bool canUseCardSkin;

        private void DrawSkinLayerImport(UiTheme theme)
        {
            if (skinImportChoiceOwner != null && skinImportChoiceOwner.Target != document) skinImportChoiceOwner = null;
            if (GUILayout.Button(new GUIContent(" Overlay & Underlay", theme.IconCombine,
                "Add the current outfit’s skin artwork as locked layers beneath your paint. On other meshes, choose Body or Face."), theme.LayerGroupButton))
            {
                if (skinImportChoiceOwner != null) skinImportChoiceOwner = null;
                else
                {
                    int part = SkinPart(target, slot);
                    if (part != 0) Attempt(delegate { AddSkinOverlayLayers(part, false); });
                    else { coveredSkinImportPart = 0; skinImportChoiceOwner = new WeakReference(document); }
                }
            }
            if (skinImportChoiceOwner == null) return;
            if (coveredSkinImportPart != 0)
            {
                GUILayout.Label(skinImportNotice, theme.LayerMaskHint);
                if (canUseCardSkin && GUILayout.Button("Use card skin & separate layers", theme.LayerGroupButton))
                {
                    int part = coveredSkinImportPart;
                    Attempt(delegate { ImportSkinOverlayLayers(part, false, true); });
                    return;
                }
                if (GUILayout.Button("Add as hidden layers", theme.LayerGroupButton))
                {
                    int part = coveredSkinImportPart;
                    skinImportChoiceOwner = null;
                    Attempt(delegate { AddSkinOverlayLayers(part, true); });
                }
            }
            else
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Body", theme.LayerGroupButton)) Attempt(delegate { AddSkinOverlayLayers(1, false); });
                if (GUILayout.Button("Face", theme.LayerGroupButton)) Attempt(delegate { AddSkinOverlayLayers(2, false); });
                GUILayout.EndHorizontal();
            }
        }

        private void AddSkinOverlayLayers(int part, bool allowCovered)
        {
            ImportSkinOverlayLayers(part, allowCovered, false);
        }

        private void ImportSkinOverlayLayers(int part, bool allowCovered, bool useCardSkin)
        {
            skinImportChoiceOwner = null;
            if (part != 1 && part != 2) throw new ArgumentOutOfRangeException("part");
            if (!character || !target || document == null)
                throw new InvalidOperationException("Choose a texture on a character first.");
            if (BakeDecisionPending) throw new InvalidOperationException(FinishBakeFirst);
            if (ChangingCheckedTargetsBlocked || finishStroke)
                throw new InvalidOperationException("Finish the current edit before adding skin layers.");
            SkinOverlayBridge.Initialize();
            if (!SkinOverlayBridge.Ready(character))
                throw new InvalidOperationException(SkinOverlayBridge.Problem ?? "The Skin Overlay Mod is not ready on this character.");

            string region = part == 2 ? "Face" : "Body";
            bool skinMain = document.Property == "_MainTex" && SkinPart(target, slot) == part;
            bool restoring = skinMain && document.HasSeparatedSkinBase;
            int underType = part == 2 ? SkinOverlayBridge.FaceUnder : SkinOverlayBridge.BodyUnder;
            int overType = part == 2 ? SkinOverlayBridge.FaceOver : SkinOverlayBridge.BodyOver;
            var under = SkinOverlayBridge.Stored(character, underType);
            var over = SkinOverlayBridge.Stored(character, overType);
            if (!under && !over) { Message("No " + region.ToLowerInvariant() + " overlay or underlay is assigned for the current outfit."); return; }
            bool addUnder = under && (!restoring || !document.HasNativeSkinLayer(SkinLayerSource.Underlay));
            bool addOver = over && (!restoring || !document.HasNativeSkinLayer(SkinLayerSource.Overlay));
            int count = (addUnder ? 1 : 0) + (addOver ? 1 : 0);
            if (count == 0) { Message(region + " skin is already separated in this texture. Manage its artwork in Layers."); return; }
            // The controller can change between the source choice and confirmation.
            bool covered = skinMain && (allowCovered || SkinMainIsReplaced(part));
            if (covered && !allowCovered)
            {
                OfferHiddenSkinLayers(part, "This main texture has a custom replacement. Its skin artwork may already be baked in.");
                return;
            }
            bool checkPrevious = skinMain && !covered && !restoring && part == 1;
            if (document.Layers.Count + count > TexturePaintDocument.MaxLayers &&
                (!checkPrevious || !document.Layers.Exists(layer => layer.Visible && layer.SkinSource != SkinLayerSource.None)))
                throw new InvalidOperationException("There is not enough room in this texture for the skin layers.");
            var layers = new List<TexturePaintLayer>(count);
            bool skinDestination = IsOverlayProperty(document.Property);
            TexturePaintLayer underlay = null;
            if (addUnder)
            {
                underlay = ReadSkinLayer(under, region, SkinLayerSource.Underlay, skinDestination, null);
                layers.Add(underlay);
            }
            if (addOver) layers.Add(ReadSkinLayer(over, region, SkinLayerSource.Overlay, skinDestination, underlay));
            byte[] clean = null;
            var replace = new List<int>();
            if (checkPrevious) FindPreviousBodyImports(layers, replace);
            if (document.Layers.Count - replace.Count + count > TexturePaintDocument.MaxLayers)
                throw new InvalidOperationException("There is not enough room in this texture for the skin layers.");
            if (skinMain && !covered)
            {
                byte[] underOnly, full, overOnly;
                int w = document.AtlasBaseWidth, h = document.AtlasBaseHeight;
                try
                {
                    if (useCardSkin && KKAPI.Studio.StudioAPI.InsideStudio)
                        CaptureSkinStages(part, w, h, under, over, true, false, out clean, out underOnly, out full, out overOnly);
                    else
                        CaptureSkinLayerStages(part, w, h, under, over, out clean, out underOnly, out full, out overOnly);
                }
                catch (SkinCaptureMismatchException ex) { OfferHiddenSkinLayers(part, ex.Message, ex.CanUseCardSkin && !restoring); return; }
                if (document.AtlasExpanded)
                {
                    var expandedClean = document.AtlasReplacementBase(clean);
                    var expandedUnder = under ? document.AtlasReplacementBase(underOnly) : expandedClean;
                    var expandedFull = over ? document.AtlasReplacementBase(full) : expandedUnder;
                    overOnly = under && over ? document.AtlasReplacementBase(overOnly) : (over ? expandedFull : expandedClean);
                    clean = expandedClean; underOnly = expandedUnder; full = expandedFull;
                }
                if (!restoring && SkinArtworkMovedWithUvs(clean))
                {
                    OfferHiddenSkinLayers(part, "This project has skin pixels moved with UV islands. Their artwork may already be baked in.");
                    return;
                }
                if (addUnder) FitSkinLayer(underlay, clean, underOnly, null, null, document.Width, document.Height);
                if (addOver)
                {
                    // The native shader can mix in a different color space from ordinary
                    // paint. When rounding is necessary, match the currently visible skin.
                    bool underVisible = under && SkinOverlayBridge.StoredShown(character, underType);
                    FitSkinLayer(layers[layers.Count - 1],
                        underVisible ? underOnly : clean, underVisible ? full : overOnly,
                        under ? (underVisible ? clean : underOnly) : null, under ? (underVisible ? overOnly : full) : null,
                        document.Width, document.Height);
                }
            }
            foreach (var layer in layers)
                layer.Visible = !covered && (!skinMain || SkinOverlayBridge.StoredShown(character,
                    layer.SkinSource == SkinLayerSource.Overlay ? overType : underType));
            FlushSelectionRecord();
            document.AddSkinLayers(layers, restoring ? null : clean, replace, restoring);
            rename = document.Active.Name;
            layerRenaming = false;
            nextUpload = 0;
            Message((count == 2 ? region + " underlay and overlay" : region + (addUnder ? " underlay" : " overlay")) +
                (covered ? " added hidden and locked." : " added beneath your paint and locked."));
        }

        private void OfferHiddenSkinLayers(int part, string reason, bool offerCardSkin = false)
        {
            coveredSkinImportPart = part;
            skinImportNotice = reason;
            canUseCardSkin = offerCardSkin;
            skinImportChoiceOwner = new WeakReference(document);
        }

        private bool SkinMainIsReplaced(int part)
        {
            nextSkinCoverCheck = 0;
            if (SkinCoveredByMaterialEditor(part == 2 ? SkinOverlayBridge.FaceOver : SkinOverlayBridge.BodyOver)) return true;
            var generator = part == 2 ? character.customTexCtrlFace : character.customTexCtrlBody;
            Texture generated = generator == null ? null : generator.GetCreateTexture();
            var material = LookupOriginalMaskMaterial(target, slot);
            Texture assigned = AssignedPaintTexture(material, "_MainTex");
            return generated && assigned && assigned != generated;
        }

        private bool SkinArtworkMovedWithUvs(byte[] clean)
        {
            // UV moves protect their relocated base pixels from refresh. Replacing the
            // rest of that base can leave a second copy of the artwork in the moved area.
            byte[] protectedPixels = document.UvBaseCoverage;
            if (protectedPixels == null) return false;
            for (int p = 0; p < clean.Length / 4; ++p)
                if ((protectedPixels[p >> 3] & (1 << (p & 7))) != 0 && SkinPixelDiffers(clean, document.Original, p * 4)) return true;
            return false;
        }

        private void FindPreviousBodyImports(List<TexturePaintLayer> fresh, List<int> replace)
        {
            var roles = new HashSet<SkinLayerSource>();
            for (int i = 0; i < document.Layers.Count; ++i)
            {
                var existing = document.Layers[i];
                if (!existing.Visible || existing.SkinSource == SkinLayerSource.None) continue;
                var match = fresh.Find(layer => layer.SkinSource == existing.SkinSource);
                var linked = document.Companion == null ? null : document.Companion.Layers[i];
                if (match == null || !roles.Add(existing.SkinSource) || existing.IsMask || existing.ClipToBelow ||
                    document.MaskOf(i) != null || (i + 1 < document.Layers.Count && document.Layers[i + 1].ClipToBelow) ||
                    !string.IsNullOrEmpty(existing.LinkGroupId) || existing.Hue != 0 || existing.Saturation != 1 ||
                    existing.Blend != 0 || existing.HasAdjustments || existing.Opacity != 1 || existing.LockTransparency ||
                    (linked != null && (linked.Tiles.Count != 0 || !string.IsNullOrEmpty(linked.LinkGroupId))) ||
                    !SameSkinLayerTiles(existing, match))
                    throw new InvalidOperationException("Hide the earlier copy of “" + existing.Name + "” and try again. Its edits will stay in the project.");
                match.Name = existing.Name;
                replace.Add(i);
            }
        }

        private static bool SameSkinLayerTiles(TexturePaintLayer previous, TexturePaintLayer fresh)
        {
            if (previous.Tiles.Count != fresh.Tiles.Count) return false;
            foreach (var pair in previous.Tiles)
            {
                byte[] next;
                if (!fresh.Tiles.TryGetValue(pair.Key, out next) || pair.Value.Length != next.Length) return false;
                for (int i = 0; i < next.Length; ++i) if (pair.Value[i] != next[i]) return false;
            }
            return true;
        }

        private TexturePaintLayer ReadSkinLayer(Texture2D stored, string region, SkinLayerSource source, bool skinDestination, TexturePaintLayer underlay)
        {
            const int size = TexturePaintDocument.TileSize, tileBytes = TexturePaintDocument.TileBytes;
            int sw = stored.width, sh = stored.height, w = document.Width, h = document.Height;
            long staged = underlay == null ? 0 : (long)underlay.Tiles.Count * tileBytes;
            EnsureWorkspaceGrowth(staged + (long)sw * sh * 8);
            var pixels = ReadPaintPixels(stored, sw, sh, MaxImportSize, image => image.GetPixels32());
            var sampler = new ImagePlacement { Width = sw, Height = sh, Pixels = pixels };
            bool resize = sw != w || sh != h;
            float scaleX = sw / (float)w, scaleY = sh / (float)h;
            var layer = new TexturePaintLayer(region + (source == SkinLayerSource.Underlay ? " underlay" : " overlay"))
                { SkinSource = source, Imported = skinDestination, Locked = true };
            var baseLayer = skinDestination && document.UsesOriginalLayer && document.Layers[0].Visible ? document.Layers[0] : null;

            int key = 0;
            for (int y0 = 0; y0 < h; y0 += size)
            for (int x0 = 0; x0 < w; x0 += size, key++)
            {
                int x1 = Math.Min(x0 + size, w), y1 = Math.Min(y0 + size, h);
                byte[] tile = null, underTile = null, baseTile = null;
                if (baseLayer != null) baseLayer.Tiles.TryGetValue(key, out baseTile);
                if (skinDestination && underlay != null) underlay.Tiles.TryGetValue(key, out underTile);
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    Color32 color;
                    if (resize)
                    {
                        // Skin images cover the full UV square. Clamp at its edges and
                        // sample in premultiplied form so transparent RGB cannot bleed in.
                        float r, g, b, a;
                        if (!sampler.Sample(Mathf.Clamp((x + .5f) * scaleX - .5f, 0, sw - 1),
                            Mathf.Clamp((y + .5f) * scaleY - .5f, 0, sh - 1), out r, out g, out b, out a)) continue;
                        color = new Color32(TexturePaintDocument.RoundByte(r), TexturePaintDocument.RoundByte(g),
                            TexturePaintDocument.RoundByte(b), TexturePaintDocument.RoundByte(a * 255f));
                    }
                    else color = pixels[y * w + x];
                    if (color.a == 0) continue;
                    if (tile == null)
                    {
                        if ((layer.Tiles.Count & 63) == 0)
                            EnsureWorkspaceGrowth(staged + pixels.LongLength * 4 + (layer.Tiles.Count + 64L) * tileBytes);
                        tile = new byte[tileBytes];
                        layer.Tiles.Add(key, tile);
                    }
                    int at = ((y - y0) * size + x - x0) * 8;
                    tile[at] = color.r; tile[at + 1] = color.g; tile[at + 2] = color.b;
                    byte coverage = color.a;
                    if (skinDestination)
                    {
                        // Legacy skin documents composite RGBA over transparency. Match
                        // image placement's straight color there, including the first layer.
                        float below = document.Original[(y * w + x) * 4 + 3] / 255f;
                        if (baseTile != null)
                            below += (baseTile[at + 3] / 255f - below) * (baseTile[at + 7] / 255f) * baseLayer.Opacity;
                        if (underTile != null) below += (1f - below) * (underTile[at + 7] / 255f);
                        float result = coverage + below * (255 - coverage);
                        coverage = TexturePaintDocument.RoundByte(255f * coverage / result);
                        tile[at + 3] = 255; tile[at + 7] = color.a;
                    }
                    // On ordinary textures, source alpha is paint coverage. The
                    // destination's alpha channel can hold unrelated shader data.
                    tile[at + 4] = tile[at + 5] = tile[at + 6] = coverage;
                }
            }
            return layer;
        }
    }
}
