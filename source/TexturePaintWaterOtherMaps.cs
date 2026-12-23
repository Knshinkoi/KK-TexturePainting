using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.297): user report: Water runs reached only some of the checked meshes. "Bake into" is one
    // texture type, and the group only binds materials that have it. The game's clothing shaders have a Normal
    // map but no Detail normal map (the skin has both), so with Detail normal map chosen the clothes got nothing.
    // Those meshes now get the water on the normal map they do have, in the same preview, Keep and Undo.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class WaterOther
        {
            internal Renderer Piece;
            internal int Slot;
            internal Material Material;
            internal TexturePaintDocument Document;
            internal TexturePaintSurface Surface;
            internal byte[] Allowed; // selected pixels on its own normal map, or null for no pixel selection
            internal bool Selected;
        }

        // Selected faces of checked meshes that have no slot of the texture type switched to. The group no
        // longer holds those meshes, so their faces are kept here until the next switch.
        private readonly List<TextureSwitchSelection> leftOutFaces = new List<TextureSwitchSelection>();

        private void KeepLeftOutFaces(TextureSwitchCapture capture)
        {
            leftOutFaces.Clear();
            if (capture == null) return;
            foreach (var item in capture.Faces)
                if (item.Faces.Length > 0 && !MultiTargetSelected(item.Renderer, item.Slot) && WorkChecklistChecked(item.Renderer, item.Slot))
                {
                    item.Mask = null; // the pixels are in the mesh's master selection
                    leftOutFaces.Add(item);
                }
        }

        // User request and wording: before anything changes, say which checked meshes do not have the chosen
        // map. Proceed uses the other normal map for them; Cancel leaves everything as it was.
        private readonly HashSet<long> waterOthersAgreed = new HashSet<long>();

        private void AskWaterRuns(bool update)
        {
            RefreshChecklistMembership(false); // a mesh checked just before the click counts too
            if (HasPendingConfirmation) return;
            var slots = new HashSet<long>();
            var names = MultiMeshPainting ? WaterOtherNames(waterMapMode, slots) : new List<string>();
            // Update preview asks again only when another such mesh was checked since.
            if (names.Count == 0 || (update && slots.IsSubsetOf(waterOthersAgreed))) { StartWaterRuns(update, false); return; }
            string map = Modes[waterMapMode], other = Modes[waterMapMode == 6 ? 7 : 6];
            AskProject("No " + map, WaterOtherQuestion(names, map, other), "Proceed", delegate
            {
                waterOthersAgreed.Clear();
                waterOthersAgreed.UnionWith(slots);
                waterRequest = delegate { StartWaterRuns(update, false); };
            }, null, null);
        }

        internal static string WaterOtherQuestion(List<string> names, string map, string other)
        {
            bool one = names.Count == 1;
            string list = one ? names[0] : string.Join(", ", names.GetRange(0, names.Count - 1).ToArray()) + " and " + names[names.Count - 1];
            return list + (one ? " has no " : " have no ") + map + ". The water will go on " + (one ? "its " + other : "their " + other + "s") + " instead. Proceed?";
        }

        // The garments, by the names in Painting targets, whose water would go on the other normal map.
        private List<string> WaterOtherNames(int normalMode, HashSet<long> slots)
        {
            int otherMode = normalMode == 6 ? 7 : 6;
            var rows = new List<ChecklistRow>();
            var withMap = new HashSet<string>();
            bool selecting = HasCheckedPaintSelection();
            foreach (var row in EquippedChecklistRows())
            {
                var piece = row.Renderer; int index = row.Info.Slot;
                if (!row.Checked || !WorkMeshVisible(piece)) continue;
                var material = MultiOriginalMaterial(piece, index);
                if (!material) continue;
                if (material.HasProperty(Properties[normalMode])) { withMap.Add(row.Info.GarmentGroupKey); continue; }
                if (!SupportsPaintMode(material, piece, index, otherMode) || !PaintSurfaceVisibility.DrawsPaintSurface(piece, material) ||
                    LargeTextureWaiting(piece, index, otherMode) != null) continue;
                rows.Add(row);
                selecting |= WaterOtherSelected(piece, index, material);
            }
            var names = new List<string>();
            foreach (var row in rows)
            {
                // With a selection anywhere, only the selected meshes get water.
                if (selecting && !WaterOtherSelected(row.Renderer, row.Info.Slot, MultiOriginalMaterial(row.Renderer, row.Info.Slot))) continue;
                slots.Add(ChecklistSlot(row.Renderer, row.Info.Slot));
                string name = string.IsNullOrEmpty(row.Info.Garment) ? row.Info.Mesh : row.Info.Garment;
                // Another part of the same garment does have the map: name the mesh too.
                if (withMap.Contains(row.Info.GarmentGroupKey) && name != row.Info.Mesh) name += " (" + row.Info.Mesh + ")";
                if (!names.Contains(name)) names.Add(name);
            }
            return names;
        }

        private bool WaterOtherSelected(Renderer piece, int index, Material material)
        {
            var item = FindMultiTarget(piece, index);
            if (item != null) return CheckedTargetAcceptsPaint(item, true);
            if (leftOutFaces.Exists(faces => faces.Renderer == piece && faces.Slot == index && faces.Material == material)) return true;
            var master = FindSelectionMaster(piece, index, material);
            return master != null && master.Mask != null && master.Enabled;
        }

        // False while a saved texture has to be chosen first; the bake then starts again.
        private bool CollectWaterOthers(int normalMode, bool update, List<WaterOther> others, ref int leftOut)
        {
            int otherMode = normalMode == 6 ? 7 : 6;
            string property = Properties[otherMode];
            foreach (var row in new List<ChecklistRow>(EquippedChecklistRows()))
            {
                var piece = row.Renderer; int index = row.Info.Slot;
                if (!row.Checked || !WorkMeshVisible(piece) || MultiTargetSelected(piece, index)) continue;
                var material = MultiOriginalMaterial(piece, index);
                if (!material || material.HasProperty(Properties[normalMode]) || !SupportsPaintMode(material, piece, index, otherMode) ||
                    !PaintSurfaceVisibility.DrawsPaintSurface(piece, material) || LargeTextureWaiting(piece, index, otherMode) != null)
                { leftOut++; continue; }
                TexturePaintDocument doc;
                try { doc = OpenWaterMap(piece, index, material, property, update); }
                catch (InvalidOperationException) { leftOut++; continue; }
                if (doc == null) return false;
                others.Add(new WaterOther { Piece = piece, Slot = index, Material = material, Document = doc });
            }
            // One UV choice for the whole group: read them all again if a mesh has no second UV set.
            int channel;
            do
            {
                channel = uvChannel;
                foreach (var other in others)
                {
                    other.Surface = new TexturePaintSurface();
                    try { CaptureFocusedPaintSurface(other.Surface, other.Piece, other.Slot, other.Material, property); }
                    catch (InvalidOperationException) { other.Surface = null; continue; }
                    SetMultiSurfaceMapping(other.Surface, other.Material, property, AssignedPaintTexture(other.Material, property), null);
                }
            }
            while (channel != uvChannel);
            for (int i = others.Count - 1; i >= 0; i--)
                if (others[i].Surface == null || !ReadWaterOtherSelection(others[i])) { others.RemoveAt(i); leftOut++; }
            return true;
        }

        // The selection last seen on this mesh limits the water here too. It is only read: this texture
        // takes the selection over in the usual way once it is opened. False when it does not fit the mesh.
        private bool ReadWaterOtherSelection(WaterOther other)
        {
            var faces = leftOutFaces.Find(item => item.Renderer == other.Piece && item.Slot == other.Slot && item.Material == other.Material);
            if (faces != null)
            {
                if (!faces.Mapping.MatchesTopology(other.Surface)) return false;
                other.Surface.SelectedFaces = new HashSet<int>(faces.Faces);
                other.Selected = true;
            }
            var master = FindSelectionMaster(other.Piece, other.Slot, other.Material);
            if (master == null || master.Mask == null || !master.Enabled) return true;
            var doc = other.Document;
            var view = CaptureSelectionTransferMapping(other.Surface);
            EnsureWorkspaceGrowth(2L * doc.Width * doc.Height);
            uint[] covered;
            other.Allowed = DeriveSelectionView(master.Mask, master.Width, master.Height, master.Mapping, view, doc.Width, doc.Height, out covered);
            other.Selected = true;
            return other.Allowed != null;
        }

        // The pixels of a shared map that may change. Parts limited by faces only add theirs while the water is drawn.
        private static byte[] WaterOtherArea(WaterMap map)
        {
            byte[] area = null;
            foreach (var part in map.Parts)
            {
                if (part.Allowed == null) continue;
                if (area == null) { area = (byte[])part.Allowed.Clone(); continue; }
                for (int i = 0; i < area.Length; i++) if (part.Allowed[i] != 0) area[i] = 255;
            }
            return area;
        }
    }
}
