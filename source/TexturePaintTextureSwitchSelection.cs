using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal sealed class PaintFaceSelection
        {
            internal Renderer Renderer;
            internal int Slot, Vertices;
            internal Material Material;
            internal int[] Triangles, SourceFaces;
            internal HashSet<int> Faces;
        }

        // Undo entries point to these face sets. Keep those same sets when a
        // texture's surface is rebuilt, without retaining its posed geometry.
        internal List<PaintFaceSelection> PaintFaceSelections;
    }

    internal sealed partial class TexturePaintingPanel
    {
        private void BindPaintFaceSelection(TexturePaintDocument doc, Renderer renderer, int materialSlot,
            Material material, TexturePaintSurface geometry)
        {
            if (doc == null || !renderer || !material || geometry == null || geometry.Positions == null || geometry.Triangles == null) return;
            var bindings = doc.PaintFaceSelections;
            if (bindings == null) doc.PaintFaceSelections = bindings = new List<TexturePaintDocument.PaintFaceSelection>();
            TexturePaintDocument.PaintFaceSelection binding = null;
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                var existing = bindings[i];
                if (!existing.Renderer || !existing.Material) { bindings.RemoveAt(i); continue; }
                if (existing.Renderer != renderer || existing.Slot != materialSlot) continue;
                if (existing.Material != material) { bindings.RemoveAt(i); continue; }
                binding = existing;
            }
            int[] triangles = geometry.Triangles;
            int vertices = geometry.Positions.Length;
            if (binding == null)
            {
                binding = new TexturePaintDocument.PaintFaceSelection { Renderer = renderer, Slot = materialSlot, Material = material };
                bindings.Add(binding);
            }
            else if (binding.Vertices == vertices && SameSelectionIndices(binding.Triangles, triangles) &&
                SameSelectionIndices(binding.SourceFaces, geometry.SourceFaces))
                geometry.SelectedFaces = binding.Faces;
            else if (geometry.SelectedFaces == binding.Faces)
                geometry.SelectedFaces = new HashSet<int>();
            binding.Vertices = vertices;
            binding.Triangles = triangles;
            binding.SourceFaces = geometry.SourceFaces;
            binding.Faces = geometry.SelectedFaces;
        }

        private sealed class TextureSwitchSelection
        {
            internal Renderer Renderer;
            internal int Slot;
            internal Material Material;
            internal TexturePaintDocument Document;
            internal SelectionTransferMapping Mapping;
            internal int Width, Height;
            internal byte[] Mask;
            internal bool ByBrush, ByColor, Enabled;
            internal int[] Faces;
        }

        private sealed class TextureSwitchSelectionEdit
        {
            internal TexturePaintDocument Document;
            internal byte[] Mask;
            internal bool ByBrush, ByColor, Enabled, ClearMask;
            internal readonly Dictionary<HashSet<int>, int[]> Faces = new Dictionary<HashSet<int>, int[]>();
        }

        private void AddTextureSwitchSelection(List<TextureSwitchSelection> captured, bool viewed, Renderer renderer,
            int materialSlot, Material material, TexturePaintDocument doc, TexturePaintSurface geometry)
        {
            if (!renderer || !material || doc == null || doc.InStroke || geometry == null) return;
            if (doc.ColorSelectionCount == 0 && geometry.SelectedFaces.Count == 0) return;
            var mapping = CaptureSelectionTransferMapping(geometry);
            if (mapping == null) return;
            var selection = new TextureSwitchSelection
            {
                Renderer = renderer, Slot = materialSlot, Material = material, Document = doc, Mapping = mapping,
                Width = doc.Width, Height = doc.Height, Mask = doc.ColorSelectionCount > 0 ? doc.ColorSelectionMask : null,
                ByBrush = doc.SelectionByBrush, ByColor = doc.SelectionByColor, Enabled = doc.ColorSelectionEnabled
            };
            selection.Faces = new int[geometry.SelectedFaces.Count];
            geometry.SelectedFaces.CopyTo(selection.Faces);
            if (viewed)
            {
                int prior = captured.FindIndex(item => item.Renderer == renderer && item.Slot == materialSlot);
                if (prior >= 0) { captured[prior] = selection; return; }
            }
            captured.Add(selection);
        }

        private List<TextureSwitchSelection> CaptureTextureSwitchSelections(Renderer destination, int destinationSlot, bool switchingGroup)
        {
            if (brushSelecting || selectingColors) return null;
            FlushSelectionRecord();
            var captured = new List<TextureSwitchSelection>();
            if (switchingGroup)
                foreach (var item in multiTargets)
                    if (item.Visible && MultiTargetCurrent(item) && !IsPrimaryGroupPreview(item))
                        AddTextureSwitchSelection(captured, false, item.Renderer, item.Slot, item.Original, item.Document, item.Surface);
            if (destination == target && destinationSlot == slot && target && document != null)
                AddTextureSwitchSelection(captured, true, target, slot, LookupOriginalMaskMaterial(target, slot), document, surface);
            else if (switchingGroup)
            {
                var primary = FindMultiTarget(target, slot);
                if (IsPrimaryGroupPreview(primary) && primary.Visible && MultiTargetCurrent(primary))
                    AddTextureSwitchSelection(captured, false, primary.Renderer, primary.Slot, primary.Original, primary.Document, surface);
            }
            return captured.Count > 0 ? captured : null;
        }

        private void PrepareTextureSwitchSelection(List<TextureSwitchSelection> captured,
            Dictionary<TexturePaintDocument, TextureSwitchSelectionEdit> edits, Renderer renderer, int materialSlot,
            Material material, TexturePaintDocument doc, TexturePaintSurface geometry, ref long preparedBytes)
        {
            if (doc == null || doc.InStroke || geometry == null || !renderer || !material) return;
            var old = captured.Find(item => item.Renderer == renderer && item.Slot == materialSlot && item.Material == material);
            if (old == null || old.Document == doc || !old.Mapping.MatchesTopology(geometry)) return;
            byte[] mask = null;
            if (old.Mask != null && CanTransferSelectionPixels(old.Mapping, geometry))
            {
                EnsureWorkspaceGrowth(preparedBytes + (long)doc.Width * doc.Height * 4);
                mask = TransferSelectionPixels(old.Mask, old.Width, old.Height, old.Mapping, geometry, doc.Width, doc.Height);
            }
            if (mask == null && old.Faces.Length == 0) return;
            bool facesChanged = !geometry.SelectedFaces.SetEquals(old.Faces);
            bool clearMask = old.Mask == null && doc.ColorSelectionMask != null;
            if (mask == null && !facesChanged && !clearMask) return;
            TextureSwitchSelectionEdit edit;
            if (!edits.TryGetValue(doc, out edit))
            {
                edit = new TextureSwitchSelectionEdit { Document = doc };
                edits.Add(doc, edit);
            }
            edit.ClearMask |= clearMask;
            if (facesChanged)
            {
                EnsureWorkspaceGrowth(preparedBytes + (4L * old.Faces.Length) + (8L * geometry.SelectedFaces.Count));
                preparedBytes += 4L * old.Faces.Length + 8L * geometry.SelectedFaces.Count;
                edit.Faces[geometry.SelectedFaces] = old.Faces;
            }
            if (mask == null) return;
            if (edit.Mask == null)
            {
                edit.Mask = mask;
                preparedBytes += 3L * mask.Length; // selection result and its tile history
            }
            else
                for (int i = 0; i < mask.Length; i++)
                    if (mask[i] > edit.Mask[i]) edit.Mask[i] = mask[i];
            edit.ByBrush |= old.ByBrush;
            edit.ByColor |= old.ByColor;
            edit.Enabled |= old.Enabled;
        }

        private static bool SameTextureSwitchMask(byte[] previous, byte[] next)
        {
            if (previous == next) return true;
            if (previous == null || next == null || previous.Length != next.Length) return false;
            for (int pixel = 0; pixel < previous.Length; pixel++)
                if (previous[pixel] != next[pixel]) return false;
            return true;
        }

        private static void ApplyTextureSwitchSelection(TextureSwitchSelectionEdit edit, bool replaceMask)
        {
            var doc = edit.Document;
            var before = doc.MarkSelections(new List<HashSet<int>>(edit.Faces.Keys));
            before.TrackEnabled = replaceMask && edit.Mask != null;
            if (replaceMask)
            {
                doc.SetColorSelection(edit.Mask);
                if (edit.Mask != null)
                {
                    doc.SelectionByBrush = edit.ByBrush;
                    doc.SelectionByColor = edit.ByColor;
                    doc.ColorSelectionEnabled = edit.Enabled;
                }
            }
            foreach (var faces in edit.Faces)
            {
                faces.Key.Clear();
                faces.Key.UnionWith(faces.Value);
            }
            doc.RecordSelection(before, null);
        }

        private void CarryTextureSwitchSelections(List<TextureSwitchSelection> captured, Renderer destination, int destinationSlot,
            string property, bool switchingGroup)
        {
            if (captured == null || Busy || gesture) return;
            var edits = new Dictionary<TexturePaintDocument, TextureSwitchSelectionEdit>();
            var preparedGeometry = new HashSet<TexturePaintSurface>();
            long preparedBytes = 0;
            try
            {
                if (switchingGroup)
                    foreach (var item in multiTargets)
                    {
                        if (!item.Visible || item.Property != property || !MultiTargetCurrent(item) || !preparedGeometry.Add(item.Surface)) continue;
                        PrepareTextureSwitchSelection(captured, edits, item.Renderer, item.Slot, item.Original, item.Document, item.Surface, ref preparedBytes);
                    }
                if (destination == target && destinationSlot == slot && document != null && document.Property == property && preparedGeometry.Add(surface))
                    PrepareTextureSwitchSelection(captured, edits, target, slot, LookupOriginalMaskMaterial(target, slot), document, surface, ref preparedBytes);
            }
            catch (InvalidOperationException ex)
            {
                Message("Selection could not follow this texture switch. " + ex.Message);
                return;
            }
            if (edits.Count == 0) return;
            var changed = new List<TexturePaintDocument>();
            var installs = new List<Action>();
            foreach (var edit in edits.Values)
            {
                var doc = edit.Document;
                bool replaceMask = edit.Mask == null ? edit.ClearMask :
                    doc.SelectionByBrush != edit.ByBrush || doc.SelectionByColor != edit.ByColor ||
                    doc.ColorSelectionEnabled != edit.Enabled || !SameTextureSwitchMask(doc.ColorSelectionMask, edit.Mask);
                if (!replaceMask && edit.Faces.Count == 0) continue;
                changed.Add(doc);
                installs.Add(delegate { ApplyTextureSwitchSelection(edit, replaceMask); });
            }
            if (installs.Count == 0) return;
            if (MultiMeshPainting) multiHistory.ApplyPreparedResizes(changed, installs, HistoryDocument);
            else foreach (var install in installs) install();
            AfterSelectionHistory();
            if (MultiMeshPainting) SyncMultiRestrictions();
        }
    }
}
