using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.50.235): which master selections this texture's pixel selection was last
        // made from, and what it looked like then (a TexturePaintingPanel.SelectionSync).
        internal object SelectionMasterSync;
        // Changes whenever this texture's size or layout changes (ApplyResolution).
        internal int SelectionLayoutRevision;
    }

    // By Claude (0.50.235): one master selection per mesh material, so a selection keeps its shape
    // when textures of different sizes are switched (user report: the selection shifted after
    // switching between the Main texture and another texture).
    //
    // Before, each switch converted the selection of the texture being left onto the next one
    // and replaced that texture's selection with the copy. Every conversion between pixel grids
    // loses a little, so going back and forth wore the shape down.
    //
    // Now each mesh material keeps a master selection at the finest size it was edited at,
    // together with the UVs it was made on. A texture's selection is always made from the master,
    // never from another texture's copy, and a conversion never writes back into the master. Only
    // the pixels the user actually changed on a texture go back, onto the master pixels they cover.
    // Converting the master back to that texture gives the same pixels, so switching any number of
    // times changes nothing.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class SelectionMaster
        {
            internal Renderer Renderer;
            internal int Slot;
            internal Material Material;
            internal SelectionTransferMapping Mapping; // the UVs the master grid lies on
            internal int Width, Height;
            internal byte[] Mask;                      // 0 or 255 per pixel; null when nothing is selected
            internal bool ByBrush, ByColor, Enabled = true;
            internal int Version;
            internal long Bytes { get { return (Mask == null ? 0 : Mask.LongLength) + (Mapping == null ? 0 : Mapping.RetainedBytes); } }
        }

        private sealed class SelectionSync
        {
            internal int Width, Height, Layout;
            internal readonly List<SelectionMaster> Masters = new List<SelectionMaster>();
            internal readonly List<SelectionTransferMapping> Views = new List<SelectionTransferMapping>();
            internal readonly List<int> Versions = new List<int>();
            internal byte[] Basis;                     // the selection as made from the masters (0/255, or null)
            internal bool ByBrush, ByColor, Enabled;
        }

        private struct SelectionSite
        {
            internal Renderer Renderer;
            internal int Slot;
            internal Material Material;
            internal TexturePaintDocument Document;
            internal TexturePaintSurface Surface;
        }

        private readonly List<SelectionMaster> selectionMasters = new List<SelectionMaster>();

        private static void AddSelectionSite(List<SelectionSite> sites, Renderer renderer, int materialSlot, Material material,
            TexturePaintDocument doc, TexturePaintSurface geometry)
        {
            if (!renderer || !material || doc == null || geometry == null) return;
            foreach (var site in sites)
                if (site.Document == doc && site.Renderer == renderer && site.Slot == materialSlot) return;
            sites.Add(new SelectionSite { Renderer = renderer, Slot = materialSlot, Material = material, Document = doc, Surface = geometry });
        }

        private SelectionMaster FindSelectionMaster(Renderer renderer, int materialSlot, Material material)
        {
            for (int i = selectionMasters.Count - 1; i >= 0; i--)
            {
                var master = selectionMasters[i];
                if (!master.Renderer || !master.Material) { selectionMasters.RemoveAt(i); continue; }
                if (master.Renderer == renderer && master.Slot == materialSlot && master.Material == material) return master;
            }
            return null;
        }

        private void ClearSelectionMasters()
        {
            selectionMasters.Clear();
            leftOutFaces.Clear(); // By Claude (0.50.297)
            foreach (DocumentEntry entry in documents.Values)
                if (entry.Document != null) entry.Document.SelectionMasterSync = null;
        }

        private long SelectionMasterBytes()
        {
            long bytes = 0;
            foreach (var master in selectionMasters) bytes += master.Bytes;
            var seen = new HashSet<TexturePaintDocument>();
            foreach (DocumentEntry entry in documents.Values)
            {
                var doc = entry.Document;
                if (doc == null || !seen.Add(doc)) continue;
                var sync = doc.SelectionMasterSync as SelectionSync;
                if (sync == null) continue;
                if (sync.Basis != null) bytes += sync.Basis.LongLength;
                for (int i = 0; i < sync.Views.Count; i++)
                    if (sync.Views[i] != sync.Masters[i].Mapping) bytes += sync.Views[i].RetainedBytes;
            }
            return bytes;
        }

        // The link of a texture to its masters, when it still holds: same size and layout, and
        // every master still kept for a mesh of the same shape.
        private SelectionSync ValidSelectionSync(TexturePaintDocument doc)
        {
            var sync = doc == null ? null : doc.SelectionMasterSync as SelectionSync;
            if (sync == null) return null;
            bool valid = sync.Width == doc.Width && sync.Height == doc.Height && sync.Layout == doc.SelectionLayoutRevision &&
                sync.Masters.Count > 0 && sync.Masters.Count == sync.Views.Count && sync.Masters.Count == sync.Versions.Count;
            for (int i = 0; valid && i < sync.Masters.Count; i++)
            {
                var master = sync.Masters[i];
                valid = master.Renderer && master.Material && selectionMasters.Contains(master) &&
                    master.Mapping != null && master.Mapping.SameTopology(sync.Views[i]);
            }
            if (!valid) doc.SelectionMasterSync = null;
            return valid ? sync : null;
        }

        // A master selection seen on one texture (0 or 255 per pixel). "covered" is null when every
        // pixel is reached, otherwise it marks the pixels the mesh reaches. Null when too large.
        private static byte[] DeriveSelectionView(byte[] mask, int maskWidth, int maskHeight, SelectionTransferMapping from,
            SelectionTransferMapping view, int width, int height, out uint[] covered)
        {
            covered = null;
            if (from == null || view == null || !from.HasUvs || !view.HasUvs || !from.SameTopology(view)) return null;
            if (from.SameUvs(view)) return SelectionResample.DeriveSameGrid(mask, maskWidth, maskHeight, width, height);
            covered = new uint[(width * height + 31) / 32];
            return SelectionResample.DeriveMapped(mask, maskWidth, maskHeight, from.Uvs, from.Repeat,
                view.Uvs, view.Repeat, view.Triangles, width, height, covered);
        }

        // Several meshes can share one texture: the texture shows the union of their masters.
        private static byte[] DeriveFromMasters(List<SelectionMaster> masters, List<SelectionTransferMapping> views,
            int width, int height, out uint[] covered)
        {
            byte[] union = null;
            covered = null;
            bool everywhere = false;
            for (int i = 0; i < masters.Count; i++)
            {
                uint[] part;
                var master = masters[i];
                byte[] shown = DeriveSelectionView(master.Mask, master.Width, master.Height, master.Mapping, views[i], width, height, out part);
                if (shown == null) { covered = null; return null; }
                if (part == null) everywhere = true;
                else if (!everywhere)
                {
                    if (covered == null) covered = part;
                    else for (int k = 0; k < covered.Length; k++) covered[k] |= part[k];
                }
                if (union == null) union = shown;
                else for (int k = 0; k < union.Length; k++) if (shown[k] != 0) union[k] = 255;
            }
            if (everywhere) covered = null;
            return union;
        }

        private static bool ShowsCurrentMasters(SelectionSync sync, List<SelectionMaster> masters)
        {
            if (sync == null || sync.Masters.Count != masters.Count) return false;
            for (int i = 0; i < sync.Masters.Count; i++)
                if (!masters.Contains(sync.Masters[i]) || sync.Versions[i] != sync.Masters[i].Version) return false;
            return true;
        }

        // Writes what the user changed on this texture since its selection was last made from the
        // masters back into them. Returns true when anything changed.
        private bool FlushSelectionEdits(TexturePaintDocument doc)
        {
            var sync = ValidSelectionSync(doc);
            if (sync == null || doc.InStroke) return false;
            byte[] view = doc.ColorSelectionMask;
            if (view != null && view.Length != doc.Width * doc.Height) return false;
            bool maskEdited = !SelectionResample.SameSelection(view, sync.Basis);
            bool flagsEdited = doc.SelectionByBrush != sync.ByBrush || doc.SelectionByColor != sync.ByColor ||
                doc.ColorSelectionEnabled != sync.Enabled;
            if (!maskEdited && !flagsEdited) return false;
            if (maskEdited) PushSelectionEdits(doc, sync, view);
            for (int i = 0; i < sync.Masters.Count; i++)
            {
                var master = sync.Masters[i];
                bool wasCurrent = sync.Versions[i] == master.Version;
                master.ByBrush = doc.SelectionByBrush; master.ByColor = doc.SelectionByColor; master.Enabled = doc.ColorSelectionEnabled;
                unchecked { master.Version++; }
                // A texture that missed other textures' edits stays out of date, so it gets them next time.
                if (wasCurrent) sync.Versions[i] = master.Version;
            }
            if (maskEdited) sync.Basis = SelectionResample.Normalized(view);
            sync.ByBrush = doc.SelectionByBrush; sync.ByColor = doc.SelectionByColor; sync.Enabled = doc.ColorSelectionEnabled;
            return true;
        }

        private void PushSelectionEdits(TexturePaintDocument doc, SelectionSync sync, byte[] view)
        {
            int width = doc.Width, height = doc.Height;
            var candidates = new List<SelectionMaster>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                candidates.Clear();
                long bytes = 0;
                bool mapped = false, grew = false;
                for (int i = 0; i < sync.Masters.Count; i++)
                {
                    var master = sync.Masters[i];
                    var shape = sync.Views[i];
                    bool same = master.Mapping.SameUvs(shape);
                    int w = master.Width, h = master.Height;
                    if (same)
                    {
                        // Edited on a finer texture: the master grows so each pixel of it gets its own master pixels.
                        w = Math.Max(w, width); h = Math.Max(h, height);
                    }
                    else
                    {
                        mapped = true;
                        int factor = 1 << attempt;
                        if ((long)master.Width * factor <= SelectionResample.MaxSide && (long)master.Height * factor <= SelectionResample.MaxSide)
                        {
                            w = master.Width * factor; h = master.Height * factor;
                            grew |= attempt > 0;
                        }
                    }
                    bytes += (long)w * h;
                    EnsureWorkspaceGrowth(bytes + 2L * width * height);
                    byte[] grid = master.Mask == null ? new byte[w * h] :
                        w == master.Width && h == master.Height ? (byte[])master.Mask.Clone() :
                        SelectionResample.Regrid(master.Mask, master.Width, master.Height, w, h);
                    int written = same
                        ? SelectionResample.PushSameGrid(grid, w, h, view, sync.Basis, width, height)
                        : SelectionResample.PushMapped(grid, w, h, master.Mapping.Uvs, master.Mapping.Repeat,
                            view, sync.Basis, shape.Uvs, shape.Repeat, shape.Triangles, width, height);
                    if (written < 0) throw new InvalidOperationException("This selection is too detailed to keep for the other textures of the material.");
                    candidates.Add(new SelectionMaster { Mapping = master.Mapping, Width = w, Height = h, Mask = grid });
                }
                // Same UVs: exact by construction. Different UVs: check, and use a finer master if needed.
                if (!mapped || (attempt > 0 && !grew)) break;
                uint[] covered;
                byte[] shown = DeriveFromMasters(candidates, sync.Views, width, height, out covered);
                if (shown != null && SelectionResample.MatchesView(shown, view, covered)) break;
            }
            for (int i = 0; i < sync.Masters.Count; i++)
            {
                var master = sync.Masters[i];
                var made = candidates[i];
                master.Width = made.Width; master.Height = made.Height;
                master.Mask = SelectionResample.Any(made.Mask) ? made.Mask : null;
            }
        }

        // A texture whose selection is not linked to masters yet: its selection becomes the
        // masters of its meshes (the old behaviour, where the texture being left won).
        private void AdoptSelection(TexturePaintDocument doc, List<SelectionSite> sites, HashSet<SelectionMaster> touched)
        {
            bool faces = false;
            foreach (var site in sites) faces |= site.Surface.SelectedFaces.Count > 0;
            bool area = doc.ColorSelectionCount > 0 && doc.ColorSelectionMask != null;
            if (!area && !faces) return;
            EnsureWorkspaceGrowth(area ? (long)doc.Width * doc.Height : 0);
            byte[] mask = area ? SelectionResample.Normalized(doc.ColorSelectionMask) : null;
            var sync = new SelectionSync
            {
                Width = doc.Width, Height = doc.Height, Layout = doc.SelectionLayoutRevision, Basis = mask,
                ByBrush = doc.SelectionByBrush, ByColor = doc.SelectionByColor, Enabled = doc.ColorSelectionEnabled
            };
            foreach (var site in sites)
            {
                if (!HasSelectionTransferUvs(site.Surface)) continue;
                var shape = CaptureSelectionTransferMapping(site.Surface);
                if (shape == null || !shape.HasUvs) continue;
                var master = FindSelectionMaster(site.Renderer, site.Slot, site.Material);
                if (master == null)
                {
                    master = new SelectionMaster { Renderer = site.Renderer, Slot = site.Slot, Material = site.Material };
                    selectionMasters.Add(master);
                }
                // Masks are never changed in place (edits make new arrays), so one array can be shared.
                master.Mapping = shape; master.Width = doc.Width; master.Height = doc.Height; master.Mask = mask;
                master.ByBrush = doc.SelectionByBrush; master.ByColor = doc.SelectionByColor; master.Enabled = doc.ColorSelectionEnabled;
                unchecked { master.Version++; }
                sync.Masters.Add(master); sync.Views.Add(shape); sync.Versions.Add(master.Version);
                touched.Add(master);
            }
            if (sync.Masters.Count > 0) doc.SelectionMasterSync = sync;
        }

        // The textures being left: their edits go into the masters (or their selection becomes the
        // masters). "touched" collects the masters they hold, which the textures switched to follow.
        private void KeepLeavingSelections(List<SelectionSite> sites, HashSet<SelectionMaster> touched)
        {
            var done = new HashSet<TexturePaintDocument>();
            foreach (var first in sites)
            {
                var doc = first.Document;
                if (!done.Add(doc) || doc.InStroke) continue;
                var sync = ValidSelectionSync(doc);
                if (sync != null)
                {
                    FlushSelectionEdits(doc);
                    foreach (var master in sync.Masters) touched.Add(master);
                    continue;
                }
                var own = sites.FindAll(site => site.Document == doc);
                AdoptSelection(doc, own, touched);
            }
        }

        // Before a target change: the selection on the texture shown now is kept in the masters.
        private void KeepCurrentSelection()
        {
            if (document == null || !target || surface == null || brushSelecting || selectingColors || document.InStroke) return;
            var sites = new List<SelectionSite>();
            AddSelectionSite(sites, target, slot, LookupOriginalMaskMaterial(target, slot), document, surface);
            if (sites.Count == 0) return;
            try { KeepLeavingSelections(sites, new HashSet<SelectionMaster>()); }
            catch (InvalidOperationException ex) { Plugin.Log.LogWarning("Texture painting: the selection was not kept for the other textures. " + ex.Message); }
        }

        // Edits waiting on other textures of these masters go in first, so every texture sees them.
        private void FlushSelectionEditsFor(HashSet<SelectionMaster> masters)
        {
            var seen = new HashSet<TexturePaintDocument>();
            foreach (DocumentEntry entry in documents.Values)
            {
                var doc = entry.Document;
                if (doc == null || !seen.Add(doc) || doc.InStroke) continue;
                var sync = doc.SelectionMasterSync as SelectionSync;
                if (sync == null || !sync.Masters.Exists(masters.Contains)) continue;
                FlushSelectionEdits(doc);
            }
        }

        // After a texture took its selection from the masters. The link keeps its own copy of what the
        // texture shows now, because painting tools may change the texture's selection in place.
        private static void LinkSelectionToMasters(TexturePaintDocument doc, SelectionSync sync)
        {
            if (doc == null || sync == null || doc.Width != sync.Width || doc.Height != sync.Height) return;
            sync.Basis = SelectionResample.Normalized(doc.ColorSelectionMask);
            sync.ByBrush = doc.SelectionByBrush; sync.ByColor = doc.SelectionByColor; sync.Enabled = doc.ColorSelectionEnabled;
            sync.Layout = doc.SelectionLayoutRevision;
            doc.SelectionMasterSync = sync;
        }

        // Saved selections: the master of a texture, when it is finer than the texture and the texture
        // shows all of it. Saving it keeps the full detail.
        private SelectionMaster SavedSelectionMaster(SlotTarget t, List<SlotTarget> targets)
        {
            var doc = t.Document;
            if (doc == null || !t.Renderer || !t.Original || t.Surface == null || doc.InStroke) return null;
            int sharing = 0;
            foreach (var other in targets) if (other.Document == doc) sharing++;
            if (sharing != 1) return null;
            FlushSelectionEdits(doc);
            var sync = ValidSelectionSync(doc);
            if (sync == null || sync.Masters.Count != 1) return null;
            var master = sync.Masters[0];
            if (master.Renderer != t.Renderer || master.Slot != t.Material || master.Material != t.Original ||
                sync.Versions[0] != master.Version || master.Mask == null || master.Mapping == null || !master.Mapping.HasUvs ||
                !master.Mapping.MatchesTopology(t.Surface))
                return null;
            return (long)master.Width * master.Height > (long)doc.Width * doc.Height ? master : null;
        }

        // Loading a saved selection onto a texture that shows its master: the load is combined with
        // the master at full detail, and the texture shows the result. Returns false to load it the
        // ordinary way onto the texture alone.
        private bool LoadSavedAreasIntoMaster(TexturePaintDocument into, List<SlotTarget> targets, List<SlotArea> areas,
            int mode, long stagedBytes, List<Action> commits, out byte[] shown)
        {
            shown = null;
            if (into == null || areas.Count == 0 || into.InStroke) return false;
            var site = default(SlotTarget);
            int sharing = 0;
            foreach (var t in targets) if (t.Document == into) { site = t; sharing++; }
            if (sharing != 1 || !site.Renderer || !site.Original) return false;
            FlushSelectionEdits(into);
            var sync = ValidSelectionSync(into);
            if (sync == null || sync.Masters.Count != 1) return false;
            var master = sync.Masters[0];
            if (master.Renderer != site.Renderer || master.Slot != site.Material || master.Material != site.Original ||
                sync.Versions[0] != master.Version || master.Mapping == null || !master.Mapping.HasUvs)
                return false;

            var bindings = new List<SlotBinding>();
            int width = master.Width, height = master.Height;
            foreach (var area in areas)
            {
                SlotBinding found = null;
                foreach (var binding in area.Bindings)
                    if (SameSavedBinding(binding, site) && binding.Mapping.HasUvs && binding.Mapping.SameTopology(master.Mapping)) { found = binding; break; }
                if (found == null || area.Packed == null) return false;
                bindings.Add(found);
                // Same UVs: the grid grows to the finer of the two, which loses nothing on either side.
                if (found.Mapping.SameUvs(master.Mapping)) { width = Math.Max(width, area.Width); height = Math.Max(height, area.Height); }
            }
            long pixels = (long)width * height, largest = pixels;
            foreach (var area in areas) largest = Math.Max(largest, (long)area.Width * area.Height);
            EnsureWorkspaceGrowth(stagedBytes + 3 * pixels + 2 * largest + 3L * into.Width * into.Height);

            var loaded = new byte[width * height];
            for (int i = 0; i < areas.Count; i++)
            {
                var area = areas[i];
                var binding = bindings[i];
                byte[] source = SelectionPack.Unpack(area.Packed, area.Width * area.Height);
                byte[] onGrid;
                if (binding.Mapping.SameUvs(master.Mapping))
                    onGrid = SelectionResample.Regrid(source, area.Width, area.Height, width, height);
                else
                {
                    uint[] reached;
                    onGrid = DeriveSelectionView(source, area.Width, area.Height, binding.Mapping, master.Mapping, width, height, out reached);
                }
                if (onGrid == null) return false;
                for (int k = 0; k < loaded.Length; k++) if (onGrid[k] != 0) loaded[k] = 255;
            }
            byte[] before = master.Mask == null ? null : width == master.Width && height == master.Height ? master.Mask :
                SelectionResample.Regrid(master.Mask, master.Width, master.Height, width, height);
            var next = new byte[width * height];
            for (int k = 0; k < next.Length; k++)
            {
                bool add = loaded[k] != 0, had = before != null && before[k] != 0;
                if (mode == 0 ? add : mode == 1 ? add || had : had && !add) next[k] = 255;
            }
            uint[] covered;
            byte[] view = DeriveSelectionView(next, width, height, master.Mapping, sync.Views[0], into.Width, into.Height, out covered);
            if (view == null) return false;
            shown = SelectionResample.Any(view) ? view : null;
            byte[] made = SelectionResample.Any(next) ? next : null;
            var link = sync;
            commits.Add(delegate
            {
                if (into.SelectionMasterSync != link || !selectionMasters.Contains(master)) return;
                master.Width = width; master.Height = height; master.Mask = made;
                master.ByBrush = into.SelectionByBrush; master.ByColor = into.SelectionByColor; master.Enabled = into.ColorSelectionEnabled;
                unchecked { master.Version++; }
                link.Versions[0] = master.Version;
                LinkSelectionToMasters(into, link);
            });
            return true;
        }

        // The textures being switched to: each gets its selection made from the masters of its meshes.
        private void PrepareMasterSelections(List<SelectionSite> sites, HashSet<SelectionMaster> touched,
            Dictionary<TexturePaintDocument, TextureSwitchSelectionEdit> edits, ref long preparedBytes)
        {
            var involved = new HashSet<SelectionMaster>();
            foreach (var site in sites)
            {
                var master = FindSelectionMaster(site.Renderer, site.Slot, site.Material);
                if (master != null) involved.Add(master);
            }
            if (involved.Count == 0) return;
            FlushSelectionEditsFor(involved);

            var done = new HashSet<TexturePaintDocument>();
            foreach (var first in sites)
            {
                var doc = first.Document;
                if (!done.Add(doc) || doc.InStroke) continue;
                var masters = new List<SelectionMaster>();
                var views = new List<SelectionTransferMapping>();
                foreach (var site in sites)
                {
                    if (site.Document != doc || !HasSelectionTransferUvs(site.Surface)) continue;
                    var master = FindSelectionMaster(site.Renderer, site.Slot, site.Material);
                    if (master == null || master.Mapping == null || masters.Contains(master)) continue;
                    var shape = CaptureSelectionTransferMapping(site.Surface);
                    if (shape == null || !shape.HasUvs || !master.Mapping.SameTopology(shape)) continue;
                    masters.Add(master); views.Add(shape);
                }
                if (masters.Count == 0) continue;
                var sync = ValidSelectionSync(doc);
                if (ShowsCurrentMasters(sync, masters)) continue;
                // A texture that never took its selection from the masters keeps its own, unless
                // the selection is following from the texture just left (the old behaviour).
                if (sync == null && !masters.Exists(touched.Contains)) continue;

                long pixels = (long)doc.Width * doc.Height;
                EnsureWorkspaceGrowth(preparedBytes + 3 * pixels);
                uint[] covered;
                byte[] shown = DeriveFromMasters(masters, views, doc.Width, doc.Height, out covered);
                if (shown == null) continue;
                if (!SelectionResample.Any(shown)) shown = null;
                preparedBytes += 3 * pixels; // the selection, its Undo blocks, and the link's copy

                var made = new SelectionSync { Width = doc.Width, Height = doc.Height, Layout = doc.SelectionLayoutRevision, Basis = shown };
                bool byBrush = false, byColor = false, enabled = false;
                for (int i = 0; i < masters.Count; i++)
                {
                    made.Masters.Add(masters[i]); made.Views.Add(views[i]); made.Versions.Add(masters[i].Version);
                    byBrush |= masters[i].ByBrush; byColor |= masters[i].ByColor; enabled |= masters[i].Enabled;
                }
                TextureSwitchSelectionEdit edit;
                if (!edits.TryGetValue(doc, out edit))
                {
                    edit = new TextureSwitchSelectionEdit { Document = doc };
                    edits.Add(doc, edit);
                }
                edit.FromMasters = true;
                edit.Mask = shown;
                edit.ClearMask = shown == null && doc.ColorSelectionMask != null;
                edit.ByBrush = shown != null && byBrush;
                edit.ByColor = shown != null && byColor;
                edit.Enabled = enabled;
                edit.Sync = made;
            }
        }
    }
}
