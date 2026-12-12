using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class DragPaintLayerState
        {
            internal TexturePaintLayer Layer;
            internal int Width, Height, SelectionRevision;
            internal long Revision;
            internal bool LimitSelection;
            internal byte[] Selection;

            internal DragPaintLayerState(TexturePaintDocument doc)
            {
                Layer = doc.Active; Width = doc.Width; Height = doc.Height;
                Revision = doc.GpuRevision; SelectionRevision = doc.SelectionRevision; LimitSelection = doc.ColorSelectionEnabled;
                Selection = doc.ColorSelectionMask;
            }
            internal bool Current(TexturePaintDocument doc)
            {
                return Layer == doc.Active && Width == doc.Width && Height == doc.Height && Revision == doc.GpuRevision &&
                    SelectionRevision == doc.SelectionRevision && Selection == doc.ColorSelectionMask && LimitSelection == doc.ColorSelectionEnabled;
            }
        }

        private sealed class DragPaintSettings
        {
            internal TextureProject Project;
            internal Renderer Renderer;
            internal Material Material;
            internal int Slot, Mode, Bits;
            internal bool Canvas, Multiple, Alpha, LiningOnly, LiningBlocked;
            internal byte[] LimitMask;
            internal CanvasPaintLimit Limit;
            internal float Softness, Opacity, LiningMaximum;
            internal Color32 Ink;
            internal TexturePaintDocument Main, Companion;
            internal TexturePaintSurface CompanionSurface;
            internal MultiPaintTarget[] Targets;
            internal bool[] Visible;
            internal readonly Dictionary<TexturePaintDocument,DragPaintLayerState> Layers = new Dictionary<TexturePaintDocument,DragPaintLayerState>();

            internal void Track(TexturePaintDocument doc)
            {
                if (doc == null || doc.Active == null) throw new InvalidOperationException("Wait for the painting target to be ready.");
                if (!Layers.ContainsKey(doc)) Layers.Add(doc, new DragPaintLayerState(doc));
            }
        }

        private bool DragPaintSupported { get { return document != null && (!IsNormalTarget || PaintingMask); } }

        private DragPaintSettings CaptureDragPaintSettings(bool onCanvas = false)
        {
            if (tool != 0 || !DragPaintSupported) return null;
            bool groupedModel = !onCanvas && PaintAcrossCheckedMeshes;
            if (MultiMeshPainting) AdoptCopiedMultiMaterials();
            Material material = SourceMaterial();
            if ((onCanvas && NeedsCanvasSurfaceCapture(false)) || (!groupedModel && paintOvertex1 && mode == 0 && !mainTransparency)) CaptureSurface();
            if (groupedModel) SyncMultiRestrictions(); else SyncFaceRestriction();
            var settings = new DragPaintSettings {
                Project = activeProject, Renderer = target, Material = material, Slot = slot, Main = document,
                Limit = canvasPaintLimit, LimitMask = onCanvas ? GetCanvasPaintMask() : null,
                Mode = mode, Alpha = mainTransparency, Bits = ChannelBits, Canvas = onCanvas, Multiple = MultiMeshPainting,
                Softness = Mathf.Clamp(softness,0,2), Opacity = Mathf.Clamp01(opacity), Ink = onCanvas ? paintColor : WorldBrushColor,
                LiningMaximum = !onCanvas && LiningTool && LiningPreferences.Enabled ? LiningPreferences.Millimeters * .001f : 0f,
                LiningOnly = !onCanvas && LiningTool && LiningPreferences.Only
            };
            if (!groupedModel && (!onCanvas || canvasPaintLimit != CanvasPaintLimit.Outside) && material && PrepareCompanion())
            {
                settings.Companion = document.Companion;
                settings.CompanionSurface = companionSurface;
                settings.Track(settings.Companion);
            }
            settings.Track(document);
            if (groupedModel)
            {
                if (mode != multiMode) throw new InvalidOperationException("Wait for the checked textures to be ready.");
                settings.Targets = multiTargets.ToArray(); settings.Visible = new bool[settings.Targets.Length];
                for (int i = 0; i < settings.Targets.Length; i++)
                {
                    var item = settings.Targets[i];
                    settings.Visible[i] = item.Visible;
                    if (item.Visible) settings.Track(item.Document);
                }
            }
            return settings;
        }

        private bool DragPaintSettingsCurrent(DragPaintSettings s)
        {
            if (s == null || (s.Canvas && s.Limit != canvasPaintLimit) || tool != 0 || !DragPaintSupported || s.Project != activeProject || s.Renderer != target ||
                s.Main != document || s.Material != SourceMaterial() || s.Slot != slot || s.Mode != mode ||
                s.Alpha != mainTransparency || s.Multiple != MultiMeshPainting || (s.Companion != null && s.Companion != document.Companion)) return false;
            if (s.Targets != null)
            {
                if (s.Targets.Length != multiTargets.Count) return false;
                for (int i = 0; i < s.Targets.Length; i++)
                {
                    var item = multiTargets[i];
                    if (item != s.Targets[i] || item.Visible != s.Visible[i] ||
                        item.Visible && (!s.Layers.ContainsKey(item.Document) || !MultiTargetCurrent(item))) return false;
                }
            }
            foreach (var pair in s.Layers) if (!pair.Value.Current(pair.Key)) return false;
            return true;
        }

        private void PrepareCanvasDragPaintMasks(Dictionary<TexturePaintDocument,byte[]> coverage, DragPaintSettings s)
        {
            byte[] mask;
            if (!coverage.TryGetValue(s.Main, out mask) || mask == null) return;
            if (s.LimitMask != null)
                for (int i = 0; i < mask.Length; i++) if (s.LimitMask[i] == 0) mask[i] = 0;
            if (s.Companion != null)
            {
                // The canvas layout pairs destination UVs with the main-image position, including subdivided overtex1 faces.
                float aspect = (float)s.Main.Width / s.Main.Height;
                var layout = linkedCanvasLayout.Get(surface, s.CompanionSurface, aspect);
                if (layout != null)
                {
                    EnsureWorkspaceGrowth((long)s.Companion.Width * s.Companion.Height * 2 + layout.UV.LongLength * 8);
                    var result = new byte[checked(s.Companion.Width * s.Companion.Height)];
                    var uv = CaptureMappedSelectionUvs(layout);
                    Predicate<int> allowed = surface.Restrict ? (Predicate<int>)(face => surface.SelectedFaces.Contains(layout.SourceFaces[face])) : null;
                    if (uv == null || !RasterMappedArea(mask,s.Main.Width,s.Main.Height,i => new Vector2(layout.Positions[i].x / aspect,layout.Positions[i].y),
                        false,uv,layout.Triangles,layout.Repeat,result,s.Companion.Width,s.Companion.Height,true,allowed,true))
                        throw new InvalidOperationException("The linked overtex1 UV layout is too large for this rectangle.");
                    coverage[s.Companion] = result;
                }
            }
            if (surface != null && surface.Restrict)
            {
                EnsureWorkspaceGrowth(mask.LongLength);
                var faces = surface.SelectedFacesMask(s.Main.Width,s.Main.Height);
                for (int i = 0; i < mask.Length; i++) if (faces[i] == 0) mask[i] = 0;
            }
        }

        private void ApplyDragPaintCoverage(Dictionary<TexturePaintDocument,byte[]> coverage, DragPaintSettings settings, bool grouped, bool modelStroke = false)
        {
            // A locked layer or a memory limit rejects this rectangle. The writer
            // rolls back the stroke, leaving the tool ready for the next drag.
            try { WriteDragPaintCoverage(coverage, settings, grouped, modelStroke); }
            catch (InvalidOperationException ex) { Message("Drag fill: " + ex.Message); }
        }

        private void WriteDragPaintCoverage(Dictionary<TexturePaintDocument,byte[]> coverage, DragPaintSettings settings, bool grouped, bool modelStroke)
        {
            if (!DragPaintSettingsCurrent(settings)) { Message("Drag fill cancelled because the painting target changed."); return; }
            if (settings.Opacity <= 0) { Message("Stroke opacity is zero."); return; }
            if (coverage == null) { Message("The box missed the painting surface."); return; }
            foreach (var pair in coverage)
                if (!settings.Layers.ContainsKey(pair.Key) || (pair.Value != null && pair.Value.LongLength != (long)pair.Key.Width * pair.Key.Height))
                    throw new InvalidOperationException("The drag area no longer matches the painting target.");
            if (settings.Canvas) PrepareCanvasDragPaintMasks(coverage, settings);
            var owners = new HashSet<TexturePaintDocument>();
            foreach (var pair in coverage)
            {
                var doc = pair.Key;
                if (pair.Value == null || !Array.Exists(pair.Value, value => value != 0)) continue;
                if (doc.Active.Locked || !doc.Active.Visible || doc.Layers[doc.OwnerIndex(doc.ActiveLayer)].Locked)
                    throw new InvalidOperationException("Choose an unlocked, visible layer on each texture inside the box.");
                if (doc.ActiveIsMask != settings.Main.ActiveIsMask)
                    throw new InvalidOperationException("Choose Paint on: Layer or Paint on: Mask consistently on the checked textures.");
                owners.Add(doc == settings.Companion ? settings.Main : doc);
            }
            if (owners.Count == 0)
            {
                if (settings.LiningBlocked) NoteSharedLining();
                else if (settings.LiningOnly) NoteLiningMiss();
                else Message("The box missed the painting surface.");
                return;
            }
            if (!grouped && (owners.Count != 1 || !owners.Contains(settings.Main)))
                throw new InvalidOperationException("The checked painting targets changed. Draw the box again.");
            foreach (var doc in owners)
                if (doc.InStroke) throw new InvalidOperationException("Finish the current stroke before using Drag fill.");
            try
            {
                if (grouped) BeginCheckedPaintHistory(owners, "Drag fill", modelStroke);
                else
                {
                    settings.Main.BeginNamedStroke("Drag fill");
                    if (modelStroke || (settings.Canvas && settings.Limit == CanvasPaintLimit.Inside)) settings.Main.SetSkinStrokeSeams(DirectSkinStrokeSeams(settings.Main));
                }
                foreach (var pair in coverage)
                {
                    var doc = pair.Key;
                    if (pair.Value == null || !owners.Contains(doc == settings.Companion ? settings.Main : doc)) continue;
                    int bits = doc.ActiveIsMask ? 15 : doc == settings.Companion ? 7 : settings.Bits;
                    doc.PaintBoxPixels(pair.Value, settings.Ink, bits, settings.Opacity, doc.ActiveIsMask && doc.Active.MaskInverted);
                }
                if (grouped) multiHistory.Commit(); else settings.Main.EndStroke();
            }
            catch
            {
                if (grouped) multiHistory.Cancel(); else settings.Main.CancelStroke(false);
                throw;
            }
            NotePaintForPathUndo(); NoteToolbarColor();
            if (mode == ClothingMaskMode) DirtyClothingMaskPreview();
            nextMultiUpload = nextUpload = 0; lastInspect = -1;
            Message("Drag fill finished.");
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        internal void PaintBoxPixels(byte[] coverage, Color32 ink, int bits, float opacity, bool erase)
        {
            // A Drag fill rectangle supplies its final coverage once for each texel. Reuse the dab's ink math,
            // without its per-stamp accumulation arrays or repeated dirty notifications for the same tile.
            var layer = Active;
            if (stroke == null || stroke.Layer != ActiveLayer || layer.Locked || !layer.Visible) throw new InvalidOperationException("Choose a visible, editable layer.");
            bool keepShape = layer.LockTransparency;
            if (keepShape && erase) return;
            byte[] selection = HasColorRestriction ? ColorSelectionMask : null;
            EnsureContentCount(layer);
            for (int top = 0; top < Height; top += TileSize)
                for (int left = 0; left < Width; left += TileSize)
                {
                    int key = top / TileSize * columns + left / TileSize;
                    byte[] before; layer.Tiles.TryGetValue(key,out before);
                    if (before == null && (erase || keepShape)) continue;
                    byte[] tile = null;
                    int bottom = Math.Min(top + TileSize, Height), right = Math.Min(left + TileSize, Width);
                    for (int y = top; y < bottom; y++)
                    {
                        int row = y * Width;
                        for (int x = left; x < right; x++)
                        {
                            byte amount = coverage[row + x];
                            if (amount == 0 || selection != null && selection[row+x] == 0) continue;
                            int local = ((y-top)*TileSize + x-left)*8;
                            bool hadCoverage = HasCoverage(before,local);
                            if (!hadCoverage && (erase || keepShape)) continue;
                            if (tile == null)
                            {
                                if (before == null && LayerBytes(Layers) + TileBytes > MaxEditableBytes)
                                    throw new InvalidOperationException("The editable layer limit is reached. Export or remove a layer before adding more paint.");
                                CheckOperationMemory(TileBytes);
                                tile = before == null ? new byte[TileBytes] : (byte[])before.Clone();
                                stroke.Before.Add(key,before);
                                layer.Tiles[key] = tile;
                                if (!estimateDirty) estimatedBytes += TileBytes;
                                DirtyTile(key);
                                AdvanceGpuRevision(true);
                            }
                            ApplyPaintInk(before,tile,local,ink.r,ink.g,ink.b,ink.a,bits,amount/255f * opacity,keepShape,erase);
                            bool hasCoverage = HasCoverage(tile,local);
                            if (hasCoverage != hadCoverage) layer.ContentPixels += hasCoverage ? 1 : -1;
                        }
                    }
                }
        }
    }
}
