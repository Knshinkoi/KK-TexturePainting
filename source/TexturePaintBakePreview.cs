using System;
using System.Collections.Generic;
using System.Globalization;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // A preview is a real layer with one Undo step across its textures. Updates prepare all
    // replacement layers before changing that step. Color and strength reuse the baked mask.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class BakePreview
        {
            internal int Effect;
            internal string Name, Key;
            internal bool Multi, Signed, IgnoreSelectionLimit;
            internal readonly List<TexturePaintDocument> Documents = new List<TexturePaintDocument>();
            internal readonly List<object> Tokens = new List<object>();
            internal TexturePaintDocument ViewedDocument;
            internal List<BakeTexture> Textures;
            internal long ImageBytes;
            internal int Look;
            internal float LookChangedAt = -1;
        }
        private BakePreview bakePreview;

        private int BakeDecisionTile
        {
            get
            {
                if (bakePreview != null)
                {
                    switch (bakePreview.Effect)
                    {
                        case LayerReliefEffect: return BakeReliefTile;
                        case NoiseEffect: return BakeNoiseTile;
                        case BodyNormalsEffect: return BakeBodyNormalsTile;
                        case GridEffect: return BakeGridTile; // By Claude (0.50.213)
                        case WaterEffect: return BakeWaterTile; // By Claude (0.50.248)
                        default: return bakePreview.Effect;
                    }
                }
                if (bakeJob != null && !bakeJob.AsSelection) return bakeJob.Effect;
                if (reliefRequest != null || reliefWaitingForTarget != null || (reliefSource != null && Busy)) return BakeReliefTile;
                if (noiseRequest != null || (noiseSource != null && Busy)) return BakeNoiseTile;
                if (gridRequest != null || gridCapturing) return BakeGridTile; // By Claude (0.50.213)
                if (waterRequest != null || waterWaiting) return BakeWaterTile; // By Claude (0.50.248; 0.50.249 + waiting for the map)
                if (BodyNormalsPending) return BakeBodyNormalsTile;
                return -1;
            }
        }

        private bool BakeDecisionPending { get { return BakeDecisionTile >= 0; } }
        private const string FinishBakeFirst = "Choose Keep as layer or Discard in Bake effects first.";

        private long BakeWorkspaceBytes()
        {
            long bytes = ReliefWorkspaceBytes + NoiseWorkspaceBytes + BodyNormalsWorkspaceBytes + GridWorkspaceBytes + (bakePreview == null ? 0 : bakePreview.ImageBytes); // By Claude (0.50.213): + Grid
            var job = bakeJob;
            return bytes + (job == null ? 0 : job.Done ? job.ImageBytes : job.WorkspaceBytes);
        }

        private void ReleaseBakeImages()
        {
            if (bakePreview == null) return;
            bakePreview.Textures = null;
            bakePreview.ImageBytes = 0;
        }

        private void ChangeBakeView()
        {
            glossPickTarget = null;
            gridPickTarget = null; // By Claude (0.50.213)
            ResetOmbrePoints();
            if (bakePreview==null) bakeStatusText=null;
            reliefSource = null; reliefRequest = null;
            // The layer and its Undo token can still be kept or discarded after
            // a switch. The masks were only needed for live color changes.
            ReleaseBakeImages();
            var job = bakeJob;
            if (job != null && !job.AsSelection)
            {
                job.Cancel = true;
                if (job.Done) FinishBakeEffect();
            }
        }

        private void ClearBakeWorkspace()
        {
            glossPickTarget = glossPlacementTarget = null;
            ResetOmbrePoints();
            bakeStatusText=null;
            EndReliefEffect();
            ResetNoiseBake();
            ResetGridBake(); // By Claude (0.50.213)
            ClearBodyNormalsBake();
            reliefSource = null; reliefRequest = null;
            ReleaseBakeImages();
            bakePreview = null;
            if (bakeJob == null) return;
            bakeJob.Cancel = true;
            if (bakeJob.Done) FinishBakeEffect();
        }

        private void TickBakeWorkspace()
        {
            var job = bakeJob;
            var preview = bakePreview;
            if (preview != null && preview.Textures != null &&
                (!active || !InProjectWork || document != preview.ViewedDocument ||
                 (!Busy && !gesture && !multiHistory.IsOpen && !BakePreviewReplaceable())))
                ReleaseBakeImages();
            if (job != null && !job.AsSelection && (!active || !InProjectWork || document != job.ViewedDocument))
                job.Cancel = true;
            FinishBakeEffect();
        }

        // Everything but colors and strength: a change here needs a new bake.
        private string BakeGeometryKey(int effect)
        {
            var c = CultureInfo.InvariantCulture;
            int faces = surface != null ? surface.SelectedFaces.Count : 0;
            return string.Join("|", new[] {
                effect.ToString(c), PaintAcrossCheckedMeshes ? "m" + multiTargets.Count : "s", faces.ToString(c),
                aoReachCm.ToString(c), aoSoften.ToString(c), aoQuality.ToString(c), aoOthers ? "1" : "0",
                edgeWidthCm.ToString(c), edgeSoften.ToString(c),
                stitchFollow.ToString(c), stitchSide.ToString(c), stitchCutoff.ToString(c), stitchInsetCm.ToString(c), stitchLengthCm.ToString(c), stitchGapCm.ToString(c), stitchThickness.ToString(c), stitchOpenEdges ? "1" : "0",
                dirtWidthMm.ToString(c), dirtSoften.ToString(c), lightAround.ToString(c), lightHeight.ToString(c), lightSoften.ToString(c),
                glowDepthCm.ToString(c), glowSoften.ToString(c), hemWidthCm.ToString(c), hemSoften.ToString(c),
                effect == BakeOmbre && ombreTwoPoints ? "points" + ombrePinRevision.ToString(c) : "",
                ombreAxis.ToString(c), ombreFlip ? "1" : "0", ombreStart.ToString(c), ombreEnd.ToString(c),
                dustSpread.ToString(c), dustSoften.ToString(c), wetHeightPct.ToString(c) + "%", wetEdgePct.ToString(c) + "%", wetHemPct.ToString(c),
                effect == BakeWet ? (wetCling ? "cling" + wetClingMm.ToString(c) + "/" + wetFadeMm.ToString(c) + (wetSkinPicked || wetSeeThrough <= 0 ? "p" : "b") : "dry") : "", // By Claude (0.50.246)
                effect == BakeCavity && CreaseShadows ? "crease/" + creaseMesh + "/" + bakeNormalMap[effect] + "/" + bakeDetailNormalMap[effect] +
                    "/" + creaseRadiusMm.ToString(c) + "/" + creaseThreshold.ToString(c) +
                    (CreaseUsesMaps ? "/" + creaseIgnoreDetailMm.ToString(c) : "") :
                    effect == BakeCavity ? taperedInk + "/" + inkCreaseAngle.ToString(c) + "/" + inkTaperMm.ToString(c) : "",
                UsesSurfaceNormalMaps(effect) ? bakeNormalMap[effect] + "/" + bakeDetailNormalMap[effect] : "",
                effect == BakeGloss ? glossPlacementRevision.ToString(c) + "/" + glossWidth.ToString(c) + "/" + glossSoften.ToString(c) : "",
                effect == BakeShading && formShading ? FormGeometryKey(c) : "",
                effect == BakePattern ? PatternGeometryKey() : "", FollowsSelectionEdge(effect) ? BakeSelectionKey(true).ToString(c) : "",
                FollowVisibleBakeEdges(effect) ? "visible" : "" });
        }

        // Colors and strength: re-applied without baking again.
        private int BakeLookKey(int effect)
        {
            unchecked
            {
                Color32 a = bakeColors[effect], b = BakeShadeColor;
                int h = (a.r | a.g << 8 | a.b << 16) * 31 + (b.r | b.g << 8 | b.b << 16);
                if (effect == BakeOmbre && ombreTwoPoints)
                {
                    Color32 start = ombreFirstColor, end = ombreLastColor;
                    h = (start.r | start.g << 8 | start.b << 16) * 31 + (end.r | end.g << 8 | end.b << 16);
                }
                if (effect == BakeWet) { Color32 skin = wetSkinColor; h = h * 31 + Mathf.RoundToInt(wetSeeThrough) * 7919 + (skin.r | skin.g << 8 | skin.b << 16) + (wetRealTransparency ? 1 << 30 : 0); } // By Claude (0.50.246, 0.50.247)
                return (h * 397 + Mathf.RoundToInt(BakeStrengthFor(effect) * 1000)) * 31 + BakeColorModeKey(effect); // By Claude (0.43.94)
            }
        }

        // The preview's layers are still the newest change of each texture.
        private bool BakePreviewReplaceable()
        {
            var p = bakePreview;
            if (p == null || p.Documents.Count == 0 || Busy || gesture || multiHistory.IsOpen) return false;
            for (int i = 0; i < p.Documents.Count; i++)
            {
                var doc = p.Documents[i];
                if (!BakeDocumentOpen(doc) || !doc.CanReplaceBakeLayer(p.Tokens[i])) return false;
            }
            return true;
        }

        private static object BakeLayerToken(BakePreview preview, TexturePaintDocument doc)
        {
            int index = preview == null ? -1 : preview.Documents.IndexOf(doc);
            return index >= 0 ? preview.Tokens[index] : null;
        }

        private static bool BakeLayerAvailable(BakePreview preview, TexturePaintDocument doc)
        {
            return doc.Layers.Count < TexturePaintDocument.MaxLayers || BakeLayerToken(preview, doc) != null;
        }

        private static T ReadBelowBakePreview<T>(BakePreview preview, TexturePaintDocument doc, Func<byte[], T> read)
        {
            if (BakeLayerToken(preview, doc) == null)
            {
                doc.RecomposeDirty();
                return read(doc.Composite);
            }
            var layer = doc.Layers[doc.Layers.Count - 1];
            bool visible = layer.Visible;
            layer.Visible = false;
            try
            {
                doc.DirtyAll();
                doc.RecomposeDirty();
                return read(doc.Composite);
            }
            finally { layer.Visible = visible; doc.DirtyAll(); }
        }

        // Layer tiles and the installs that add them (one per texture).
        private void BakeLayerInstalls(BakePreview preview, int effect, List<BakeTexture> textures, string name, bool signed, bool ignoreSelectionLimit,
            List<TexturePaintDocument> docs, List<Action> installs, List<string> skipped)
        {
            bool fromTexture = bakeFromTexture[effect];
            int blend = bakeBlend[effect];
            float strength = BakeStrengthFor(effect);
            long bytes = 0;
            foreach (var texture in textures)
            {
                var doc = texture.Document;
                if (texture.Image == null) continue;
                if (doc.Width != texture.Width || doc.Height != texture.Height || !BakeDocumentOpen(doc) || doc.InStroke || doc.HasPendingOpacity)
                {
                    if (BakeLayerToken(preview, doc) != null) throw new InvalidOperationException("a preview texture changed while baking");
                    skipped.Add("a texture changed while baking");
                    continue;
                }
                if (!BakeLayerAvailable(preview, doc)) { skipped.Add("a texture already has 16 layers"); continue; }
                Func<int, int, bool> allows = doc.ColorSelectionMask == null || ignoreSelectionLimit ? null : (Func<int, int, bool>)doc.ColorAllowsPixel;
                // By Claude (0.50.120): the layer stays inside the UV pieces. The 4 px the bake spreads past
                // the edges kept edge padding from filling those pixels, which showed a seam on the model.
                if (texture.Inside != null && texture.Inside.Length == texture.Width * texture.Height)
                {
                    var inside = texture.Inside; int stride = texture.Width; var limit = allows;
                    allows = (x, y) => inside[y * stride + x] != 0 && (limit == null || limit(x, y));
                }
                Dictionary<int, byte[]> tiles;
                if (texture.Rgba != null) tiles = PatternTiles(texture.Image, texture.Rgba, texture.Width, texture.Height, strength, allows); // By Claude (0.50.5)
                else if (effect == BakePattern && PatternCutsOut && doc.Property == "_MainTex") // By Claude (0.50.244): Cut out
                    tiles = AmbientOcclusionBake.CutoutTiles(texture.Image, texture.Width, texture.Height, strength, allows);
                else if (texture.TwoPointOmbre)
                    tiles = AmbientOcclusionBake.GradientTiles(texture.Image, texture.Width, texture.Height, ombreFirstColor, ombreLastColor, strength, allows);
                else if (fromTexture || (effect == BakeWet && texture.WetCling != null && wetSeeThrough > 0)) // By Claude (0.50.246): Wet's skin needs the colors below
                {
                    doc.DirtyAll();
                    tiles = ReadBelowBakePreview(preview, doc, pixels =>
                    {
                        if (effect == BakeWet) return WetLayerTiles(texture, pixels, strength, allows);
                        return BakeTextureColor.Tiles(texture.Image, texture.Width, texture.Height, pixels, signed, bakeLighter[effect],
                            bakeSaturation[effect] / 100f, bakeColors[effect], bakeTint[effect] / 100f, strength, allows);
                    });
                }
                else tiles = signed ? TopLightTiles(texture.Image, texture.Width, texture.Height, bakeColors[effect], BakeShadeColor, strength, allows) :
                    AmbientOcclusionBake.Tiles(texture.Image, texture.Width, texture.Height, bakeColors[effect], strength, allows);
                if (tiles.Count == 0) continue;
                long added;
                installs.Add(doc.PrepareBakeLayerChange(BakeLayerToken(preview, doc), name, tiles, blend, out added));
                bytes += added;
                docs.Add(doc);
            }
            if (bytes > 0) EnsureWorkspaceGrowth(bytes);
        }

        private void ShowBakePreview(BakeJob job, int effect, string key)
        {
            if (job.Replaces != null && (job.Replaces != bakePreview || !BakePreviewReplaceable()))
            {
                Message("The bake preview changed before the update finished. No new layers were added.");
                return;
            }
            var result = new BakePreview { Effect = effect, Name = job.Name, Key = key, Multi = job.Multi, Signed = job.Signed,
                IgnoreSelectionLimit = job.IgnoreSelectionLimit, Textures = new List<BakeTexture>(job.Textures),
                ViewedDocument = document, ImageBytes = BakeImageBytes(job.Textures), Look = BakeLookKey(effect) };
            ApplyBakePreview(job.Replaces, result, job);
        }

        private void RetintBakePreview()
        {
            var p = bakePreview;
            if (p == null || p.Textures == null || p.ViewedDocument != document || !BakePreviewReplaceable()) return;
            p.Look = BakeLookKey(p.Effect);
            var result = new BakePreview { Effect = p.Effect, Name = p.Name, Key = p.Key, Multi = p.Multi, Signed = p.Signed,
                IgnoreSelectionLimit = p.IgnoreSelectionLimit, Textures = p.Textures, ViewedDocument = p.ViewedDocument,
                ImageBytes = p.ImageBytes, Look = p.Look };
            ApplyBakePreview(p, result, null);
        }

        private void ApplyBakePreview(BakePreview previous, BakePreview result, BakeJob job)
        {
            var installs = new List<Action>();
            var skipped = new List<string>();
            List<Action> removals;
            try
            {
                BakeLayerInstalls(previous, result.Effect, result.Textures, result.Name, result.Signed, result.IgnoreSelectionLimit, result.Documents, installs, skipped);
                if (installs.Count == 0)
                {
                    Message("Bake " + result.Name + ": nothing was found to bake here." +
                        (previous == null ? " Try other settings." : " The current preview was kept.") +
                        (skipped.Count > 0 ? " (" + skipped[0] + ")" : ""));
                    return;
                }
                removals = PrepareBakePreviewRemovals(previous, result.Documents);
            }
            catch (InvalidOperationException ex)
            {
                Message("Bake " + result.Name + ": " + ex.Message + "." + (previous == null ? "" : " The current preview was kept."));
                return;
            }

            if (job != null && job.Cancel) { Message("Baking stopped. Nothing was added."); return; }
            foreach (var remove in removals) remove();
            if (result.Multi) multiHistory.ApplyPreparedResizes(result.Documents, installs, HistoryDocument);
            else foreach (var install in installs) install();
            ForgetBakePreviewGroup(previous);
            foreach (var doc in result.Documents) result.Tokens.Add(doc.UndoToken);
            ReleaseBakeImages();
            bakePreview = result;
            if (job != null) Message("Previewing \"" + result.Name + "\"" + (result.Documents.Count > 1 ? " on " + result.Documents.Count + " textures" : "") +
                ". Change the settings and press Update preview, or Keep as layer." + (skipped.Count > 0 ? " Left out: " + string.Join("; ", skipped.ToArray()) + "." : ""));
        }

        private static List<Action> PrepareBakePreviewRemovals(BakePreview preview, List<TexturePaintDocument> replacing)
        {
            var removals = new List<Action>();
            if (preview != null)
                for (int i = 0; i < preview.Documents.Count; i++)
                {
                    var doc = preview.Documents[i];
                    if (replacing != null && replacing.Contains(doc)) continue;
                    long added;
                    removals.Add(doc.PrepareBakeLayerChange(preview.Tokens[i], null, null, 0, out added));
                }
            return removals;
        }

        private void ForgetBakePreviewGroup(BakePreview preview)
        {
            if (preview != null && preview.Multi) multiHistory.ForgetPreparedGroup(preview.Documents[0], preview.Tokens[0]);
        }

        private void ReportPreviewOutcome(string text)
        {
            if (ReliefPreview) ReportBakeStatus(BakeReliefTile,text);
            else if (NoisePreview) ReportBakeStatus(BakeNoiseTile,text);
            else if (GridPreview) ReportBakeStatus(BakeGridTile,text); // By Claude (0.50.213)
            else if (BodyNormalsPreview) ReportBakeStatus(BakeBodyNormalsTile,text);
            else if (WaterPreview) ReportBakeStatus(BakeWaterTile,text);
            else Message(text);
        }

        private void KeepBakePreview()
        {
            if (bakePreview == null) return;
            if (bakePreview.Effect == BakeGloss) glossPickTarget = null;
            if (ReliefPreview && bakePreview.Multi && bakePreview.Documents.Count > 1)
                ReportPreviewOutcome("Kept relief on " + bakePreview.Documents.Count + " textures. One Undo removes the whole bake.");
            else ReportPreviewOutcome("Kept \"" + bakePreview.Name + "\" as a layer. Undo still removes it.");
            ReleaseBakeImages();
            bakePreview = null;
        }

        private void DiscardBakePreview()
        {
            if (bakePreview == null) return;
            if (Busy || gesture || multiHistory.IsOpen) throw new InvalidOperationException("Finish the current action before discarding the preview.");
            string name = bakePreview.Name;
            // The texture may no longer be on screen. Prepare all removals against the
            // original documents before applying any, just as when replacing a preview.
            foreach (var remove in PrepareBakePreviewRemovals(bakePreview, null)) remove();
            ForgetBakePreviewGroup(bakePreview);
            if (bakePreview.Effect == BakeGloss) glossPickTarget = null;
            nextUpload = nextMultiUpload = 0;
            if (document != null) rename = document.Active.Name;
            ReportPreviewOutcome("Discarded the \"" + name + "\" preview.");
            ReleaseBakeImages();
            bakePreview = null;
        }

        private void DrawBakeDecisionWithoutTarget(UiTheme theme)
        {
            if (bakePreview == null) return;
            GUILayout.Label("Bake preview · " + bakePreview.Name, theme.MeshHeading);
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture && !multiHistory.IsOpen && bakeJob == null;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Keep as layer",theme.PendingWrappedButton)) KeepBakePreview();
            if (GUILayout.Button("Discard",theme.DangerWrappedButton)) Attempt(DiscardBakePreview);
            GUILayout.EndHorizontal();
            GUI.enabled = before;
        }

        // The buttons under the bake settings (layer mode).
        private void DrawBakePreviewButtons(UiTheme theme, int effect, bool canBake, bool before)
        {
            var p = bakePreview;
            if (p == null)
            {
                GUI.enabled = before && canBake;
                if (GUILayout.Button(new GUIContent("Preview " + BakeDisplayName(effect).ToLowerInvariant(),
                    "Work it out (a few seconds; you can keep using the game) and show it on the garment as a layer you can still change. Then adjust the settings and press Update preview, or Keep as layer."),
                    GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                    Attempt(delegate { StartBakeEffect(effect); });
                GUI.enabled = before;
                return;
            }
            string key = BakeGeometryKey(effect);
            bool stale = p.Textures == null || p.Effect != effect || p.Key != key;
            // Colors and strength follow the sliders directly (a short pause after the last change).
            if (!stale && Event.current.type == EventType.Layout)
            {
                int look = BakeLookKey(effect);
                if (look != p.Look)
                {
                    if (p.LookChangedAt < 0) p.LookChangedAt = Time.realtimeSinceStartup;
                    else if (Time.realtimeSinceStartup - p.LookChangedAt > .25f && !Input.GetMouseButton(0)) { p.LookChangedAt = -1; Attempt(RetintBakePreview); }
                }
                else p.LookChangedAt = -1;
            }
            const string releasedNote = "Changed textures: press Update preview to adjust this bake again.";
            GUILayout.Label(p.Textures == null ? releasedNote : stale ? "Settings changed: press Update preview to see them."
                : "Previewing \"" + p.Name + "\" on the garment. Color options and strength update by themselves; other settings need Update preview.", theme.MeshDetail);
            GUILayout.BeginHorizontal();
            GUI.enabled = before && canBake && BakePreviewReplaceable();
            if (GUILayout.Button(new GUIContent("Update preview", "Bake again and replace the temporary layer on the affected textures. This also refreshes the preview after changing textures. If the update fails, the previous layer stays."),
                stale && GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                Attempt(delegate { StartBakeEffect(effect); });
            GUI.enabled = before && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Keep as layer", "Keep the preview as a finished layer and free its temporary bake data. Undo still removes the layer."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                KeepBakePreview();
            if (GUILayout.Button(new GUIContent("Discard", "Remove the temporary bake layers from their textures, even if you are viewing another texture."), theme.DangerWrappedButton))
                Attempt(DiscardBakePreview);
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }
    }
}
