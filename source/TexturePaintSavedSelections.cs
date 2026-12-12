using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.0): Saved selections. The whole current selection (brushed and color-picked
    // areas of each texture, and picked faces of each mesh; in multi-mesh across every checked mesh)
    // can be kept in a named slot and brought back later: Load replaces the selection, Add and Subtract
    // combine it with what is selected now. Slots are saved with their project; areas are
    // packed (a small area takes a few KB). Each load is one Undo step.
    internal static class SelectionPack
    {
        // Runs of one byte value: the value, then the run length as a 7-bit varint.
        internal static byte[] Pack(byte[] mask)
        {
            var output = new List<byte>(256);
            for (int i = 0; i < mask.Length;)
            {
                byte value = mask[i]; int run = 1;
                while (i + run < mask.Length && mask[i + run] == value) run++;
                output.Add(value);
                uint left = (uint)run;
                while (left >= 0x80) { output.Add((byte)(left | 0x80)); left >>= 7; }
                output.Add((byte)left);
                i += run;
            }
            return output.ToArray();
        }

        internal static byte[] Unpack(byte[] packed, int length)
        {
            var mask = new byte[length];
            Decode(packed, length, mask);
            return mask;
        }

        internal static void Validate(byte[] packed, int pixels, int selected)
        {
            if (Decode(packed, pixels, null) != selected)
                throw new System.IO.IOException("Invalid saved selection pixel count.");
        }

        private static int Decode(byte[] packed, int length, byte[] mask)
        {
            int at = 0, p = 0, selected = 0;
            while (p < packed.Length)
            {
                byte value = packed[p++]; uint run = 0; int shift = 0;
                while (true)
                {
                    if (p >= packed.Length || shift > 28) throw new InvalidOperationException("A saved selection is damaged.");
                    byte b = packed[p++];
                    if (shift == 28 && (b & 0xf0) != 0) throw new System.IO.IOException("Invalid saved selection run.");
                    run |= (uint)(b & 0x7f) << shift;
                    if ((b & 0x80) == 0) break;
                    shift += 7;
                }
                if (run == 0 || run > (uint)(length - at)) throw new InvalidOperationException("A saved selection does not fit this texture.");
                if (value != 0)
                {
                    selected += (int)run;
                    if (mask != null) for (int k = 0; k < run; k++) mask[at + k] = value;
                }
                at += (int)run;
            }
            if (at != length) throw new InvalidOperationException("A saved selection does not fit this texture.");
            return selected;
        }

        // 0 replace, 1 add, 2 subtract. Returns the new mask (a new array), or null when nothing is left.
        internal static byte[] Combine(byte[] current, byte[] saved, int mode)
        {
            byte[] next;
            if (mode == 0) next = saved == null ? null : (byte[])saved.Clone();
            else if (mode == 1)
            {
                if (saved == null) next = current == null ? null : (byte[])current.Clone();
                else if (current == null) next = (byte[])saved.Clone();
                else { next = new byte[current.Length]; for (int i = 0; i < next.Length; i++) next[i] = current[i] >= saved[i] ? current[i] : saved[i]; }
            }
            else
            {
                if (current == null) next = null;
                else { next = (byte[])current.Clone(); if (saved != null) for (int i = 0; i < next.Length; i++) if (saved[i] != 0) next[i] = 0; }
            }
            if (next == null) return null;
            for (int i = 0; i < next.Length; i++) if (next[i] != 0) return next;
            return null;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private sealed class SlotBinding
        {
            internal SelectionTransferMapping Mapping;
            internal string TargetKey;
            private WeakReference lastTriangles, lastSourceFaces;
            private int lastVertexCount = -1;
            private bool lastTopologyFit;

            // Slot tiles check compatibility each GUI pass. The mesh capture replaces these arrays if its topology changes.
            internal bool TopologyFitsForDisplay(TexturePaintSurface into)
            {
                if (into == null || into.Positions == null || into.Triangles == null) return false;
                if (lastVertexCount != into.Positions.Length || lastTriangles.Target != into.Triangles ||
                    (lastSourceFaces == null ? into.SourceFaces != null : lastSourceFaces.Target != into.SourceFaces))
                {
                    lastVertexCount = into.Positions.Length;
                    lastTriangles = new WeakReference(into.Triangles);
                    lastSourceFaces = into.SourceFaces == null ? null : new WeakReference(into.SourceFaces);
                    lastTopologyFit = Mapping.MatchesTopology(into);
                }
                return lastTopologyFit;
            }
        }

        private sealed class SlotArea
        {
            internal WeakReference SourceDocument;
            internal int Width, Height, Count;
            internal byte[] Packed;
            internal bool ByBrush, ByColor;
            internal readonly List<string> TextureKeys = new List<string>();
            internal readonly List<SlotBinding> Bindings = new List<SlotBinding>();
        }

        private sealed class SlotFaces
        {
            internal SlotBinding Binding;
            internal int[] Faces;
        }

        private struct SlotAreaLoad
        {
            internal TexturePaintDocument Document;
            internal byte[] Mask;
            internal bool ByBrush, ByColor;
        }

        private struct SlotFaceLoad
        {
            internal TexturePaintSurface Surface;
            internal int[] Faces;
        }

        private sealed class SelectionSlot
        {
            internal string Name;
            internal readonly List<SlotArea> Areas = new List<SlotArea>();
            internal readonly List<SlotFaces> Faces = new List<SlotFaces>();
            internal long Bytes;
        }
        private readonly List<SelectionSlot> selectionSlots = new List<SelectionSlot>();
        private string selectionSlotName = "";
        private int selectionSlotCount;

        private struct SlotTarget { internal TexturePaintDocument Document; internal TexturePaintSurface Surface; internal Renderer Renderer; internal int Material; internal Material Original; internal string TextureKey, TargetKey; }

        // The textures and meshes the Select tool works on now.
        private List<SlotTarget> SelectionSlotTargets()
        {
            var list = new List<SlotTarget>();
            if (!PaintAcrossCheckedMeshes)
            {
                if (document != null) list.Add(SelectionSlotTarget(document, surface, target, slot, LookupOriginalMaskMaterial(target, slot)));
                return list;
            }
            foreach (var item in multiTargets)
                if (item.Visible && item.Document != null)
                    list.Add(SelectionSlotTarget(item.Document, item.Surface, item.Renderer, item.Slot, item.Original));
            return list;
        }

        private bool SelectionSlotsIdle { get { return !Busy && !gesture && !brushSelecting && !selectingColors && (document == null || !document.InStroke); } }

        private void SaveSelectionSlot()
        {
            var saved = new SelectionSlot();
            var areas = new Dictionary<TexturePaintDocument, SlotArea>();
            var slotTargets = SelectionSlotTargets();
            var fromMaster = new Dictionary<TexturePaintDocument, SelectionMaster>(); // By Claude (0.50.235)
            bool any = false;
            foreach (var t in slotTargets)
            {
                SlotArea area;
                if (!areas.TryGetValue(t.Document, out area))
                {
                    area = new SlotArea { SourceDocument = new WeakReference(t.Document), Width = t.Document.Width, Height = t.Document.Height, ByBrush = t.Document.SelectionByBrush, ByColor = t.Document.SelectionByColor };
                    areas.Add(t.Document, area);
                    saved.Areas.Add(area);
                    // By Claude (0.50.235): a finer master selection is saved instead of this texture's copy of it.
                    var master = SavedSelectionMaster(t, slotTargets);
                    if (master != null)
                    {
                        EnsureWorkspaceGrowth(saved.Bytes + 6L * master.Mask.Length);
                        area.Width = master.Width; area.Height = master.Height;
                        area.Packed = SelectionPack.Pack(master.Mask);
                        int count = 0;
                        foreach (byte value in master.Mask) if (value != 0) count++;
                        area.Count = count;
                        saved.Bytes += area.Packed.Length;
                        fromMaster.Add(t.Document, master);
                        any = true;
                    }
                    else if (t.Document.ColorSelectionMask != null && t.Document.ColorSelectionCount > 0)
                    {
                        EnsureWorkspaceGrowth(saved.Bytes + 6L * t.Document.ColorSelectionMask.Length);
                        area.Packed = SelectionPack.Pack(t.Document.ColorSelectionMask);
                        area.Count = t.Document.ColorSelectionCount;
                        saved.Bytes += area.Packed.Length;
                        any = true;
                    }
                }
                if (string.IsNullOrEmpty(t.TextureKey)) throw new InvalidOperationException("Reopen this painting target before saving its selection.");
                if (!area.TextureKeys.Contains(t.TextureKey)) area.TextureKeys.Add(t.TextureKey);
                if (!t.Renderer || t.Surface == null) continue;
                if (t.Surface.Positions != null && t.Surface.Triangles != null)
                    EnsureWorkspaceGrowth(saved.Bytes + 8L * t.Surface.Positions.Length + 4L * t.Surface.Triangles.Length +
                        4L * (t.Surface.SourceFaces == null ? 0 : t.Surface.SourceFaces.Length) + 4L * t.Surface.SelectedFaces.Count);
                SelectionMaster savedMaster;
                var mapping = fromMaster.TryGetValue(t.Document, out savedMaster) ? savedMaster.Mapping : CaptureSelectionTransferMapping(t.Surface);
                if (mapping == null) continue;
                var binding = new SlotBinding { Mapping = mapping, TargetKey = t.TargetKey };
                area.Bindings.Add(binding);
                var faces = new int[t.Surface.SelectedFaces.Count];
                t.Surface.SelectedFaces.CopyTo(faces);
                if (faces.Length > 0) any = true;
                saved.Faces.Add(new SlotFaces { Binding = binding, Faces = faces });
                saved.Bytes += mapping.RetainedBytes + faces.Length * 4L;
            }
            if (!any) { Message("Nothing is selected to save. Select an area or faces first."); return; }
            string name = (selectionSlotName ?? "").Trim();
            saved.Name = name.Length > 0 ? name : "Selection " + (++selectionSlotCount);
            CheckSelectionSlotCapacity(saved);
            selectionSlots.Add(saved); selectionSlotsDirty = true; selectionSlotName = ""; chosenSlot = selectionSlots.Count - 1; // By Claude (0.50.1): the new tile is chosen
            Message("Added “" + saved.Name + "”. Save the project to keep this selection.");
        }

        private static bool ExactSavedArea(SlotArea area, SlotTarget target)
        {
            return area.Width == target.Document.Width && area.Height == target.Document.Height &&
                ((area.SourceDocument != null && area.SourceDocument.Target == target.Document) || (target.TextureKey != null && area.TextureKeys.Contains(target.TextureKey)));
        }

        private static bool SameSavedBinding(SlotBinding binding, SlotTarget into)
        {
            return binding.TargetKey != null && binding.TargetKey == into.TargetKey;
        }

        private bool SavedAreaFits(SlotArea area, SlotTarget into)
        {
            if (ExactSavedArea(area, into)) return true;
            foreach (var binding in area.Bindings)
                if (SameSavedBinding(binding, into) && binding.Mapping.HasUvs && binding.TopologyFitsForDisplay(into.Surface) && HasSelectionTransferUvs(into.Surface))
                    return true;
            return false;
        }

        private static bool SavedFacesFit(SlotFaces faces, SlotTarget into)
        {
            return SameSavedBinding(faces.Binding, into) && faces.Binding.Mapping.MatchesTopology(into.Surface);
        }

        private int SlotFits(SelectionSlot saved, List<SlotTarget> targets, out int total)
        {
            total = 0; int fits = 0;
            foreach (var area in saved.Areas)
            {
                if (area.Packed == null) continue;
                total++;
                foreach (var t in targets)
                    if (SavedAreaFits(area, t)) { fits++; break; }
            }
            foreach (var faces in saved.Faces)
            {
                if (faces.Faces.Length == 0) continue;
                total++;
                foreach (var t in targets)
                    if (SameSavedBinding(faces.Binding, t) && faces.Binding.TopologyFitsForDisplay(t.Surface)) { fits++; break; }
            }
            return fits;
        }

        private static byte[] UnionSavedAreaMasks(byte[] current, byte[] additional)
        {
            if (current == null) return additional;
            for (int i = 0; i < current.Length; i++)
                if (additional[i] > current[i]) current[i] = additional[i];
            return current;
        }

        private byte[] RemapSavedArea(SlotArea area, TexturePaintDocument into, List<SlotTarget> targets, long stagedBytes, out bool matchedBinding)
        {
            matchedBinding = false;
            byte[] original = null, mapped = null;
            long pixels = (long)into.Width * into.Height;
            foreach (var t in targets)
            {
                if (t.Document != into) continue;
                foreach (var binding in area.Bindings)
                {
                    if (!SameSavedBinding(binding, t)) continue;
                    matchedBinding = true;
                    if (!CanTransferSelectionPixels(binding.Mapping, t.Surface)) continue;
                    // The union, the next mask, the raster coverage bitset and mapped UVs can coexist.
                    EnsureWorkspaceGrowth(stagedBytes + (long)area.Width * area.Height + 2 * pixels + (pixels + 7) / 8
                        + 8L * t.Surface.Positions.Length + 4L * into.Width);
                    if (original == null) original = SelectionPack.Unpack(area.Packed, area.Width * area.Height);
                    byte[] next = TransferSelectionPixels(original, area.Width, area.Height, binding.Mapping, t.Surface, into.Width, into.Height);
                    if (next != null) mapped = UnionSavedAreaMasks(mapped, next);
                }
            }
            return mapped;
        }

        // mode: 0 replace, 1 add, 2 subtract.
        private void LoadSelectionSlot(SelectionSlot saved, int mode)
        {
            if (!SelectionSlotsIdle) return;
            var targets = SelectionSlotTargets();
            targets.RemoveAll(t => t.Document.InStroke);
            int total;
            if (SlotFits(saved, targets, out total) == 0)
            {
                Message("“" + saved.Name + "” has no matching selection for the current textures or meshes.");
                return;
            }

            var faceLoads = new List<SlotFaceLoad>();
            var loadedFaces = new HashSet<SlotFaces>();
            var documentsWithSelectedFaces = new HashSet<TexturePaintDocument>();
            foreach (var t in targets)
            {
                foreach (var faces in saved.Faces)
                {
                    if (!SavedFacesFit(faces, t)) continue;
                    if (faces.Faces.Length > 0)
                    {
                        loadedFaces.Add(faces);
                        documentsWithSelectedFaces.Add(t.Document);
                    }
                    if (faces.Faces.Length > 0 || (mode == 0 && t.Surface.SelectedFaces.Count > 0))
                        faceLoads.Add(new SlotFaceLoad { Surface = t.Surface, Faces = faces.Faces });
                    break;
                }
            }

            var areaLoads = new List<SlotAreaLoad>();
            var masterCommits = new List<Action>(); // By Claude (0.50.235)
            var loadedAreas = new HashSet<SlotArea>();
            var seen = new HashSet<TexturePaintDocument>();
            long stagedBytes = 0;
            foreach (var t in targets)
            {
                TexturePaintDocument into = t.Document;
                if (!seen.Add(into)) continue;
                var contributing = new List<SlotArea>(); // By Claude (0.50.235)
                byte[] mask = null;
                bool byBrush = false, byColor = false;
                bool compatibleEmptyArea = false, failedRemap = false;
                long pixels = (long)into.Width * into.Height;
                foreach (var area in saved.Areas)
                {
                    bool exact = targets.Exists(candidate => candidate.Document == into && ExactSavedArea(area, candidate));
                    if (area.Packed == null)
                    {
                        compatibleEmptyArea |= exact;
                        continue;
                    }

                    byte[] next;
                    if (exact)
                    {
                        EnsureWorkspaceGrowth(stagedBytes + 2 * pixels);
                        next = SelectionPack.Unpack(area.Packed, into.Width * into.Height);
                    }
                    else
                    {
                        bool matchedBinding;
                        next = RemapSavedArea(area, into, targets, stagedBytes + (mask == null ? 0 : mask.Length), out matchedBinding);
                        failedRemap |= next == null && matchedBinding;
                    }
                    if (next == null) continue;
                    loadedAreas.Add(area);
                    contributing.Add(area);
                    mask = UnionSavedAreaMasks(mask, next);
                    byBrush |= area.ByBrush;
                    byColor |= area.ByColor;
                }

                byte[] current = into.ColorSelectionMask;
                if (mask == null)
                {
                    if (mode != 0 || current == null || failedRemap || (!compatibleEmptyArea && !documentsWithSelectedFaces.Contains(into))) continue;
                }
                if (mode == 2 && current == null) continue;
                if (mode != 0) EnsureWorkspaceGrowth(stagedBytes + 2 * pixels);
                byte[] result = mode == 0 ? mask : SelectionPack.Combine(current, mask, mode);
                // By Claude (0.50.235): into the master selection at full detail, when this texture shows one.
                byte[] fromMaster;
                if (LoadSavedAreasIntoMaster(into, targets, contributing, mode, stagedBytes, masterCommits, out fromMaster))
                    result = fromMaster;
                if (result != null) stagedBytes += result.Length;
                areaLoads.Add(new SlotAreaLoad
                {
                    Document = into,
                    Mask = result,
                    ByBrush = mode == 0 ? byBrush : into.SelectionByBrush || (mode == 1 && byBrush),
                    ByColor = mode == 0 ? byColor : into.SelectionByColor || (mode == 1 && byColor)
                });
            }

            int applied = loadedAreas.Count + loadedFaces.Count;
            if (applied == 0)
            {
                Message("“" + saved.Name + "” could not be mapped to the current textures or meshes.");
                return;
            }
            Action change = delegate
            {
                foreach (var load in areaLoads)
                {
                    if (load.Mask != null && load.Document.ColorSelectionMask == null) load.Document.ColorSelectionEnabled = true;
                    load.Document.SetColorSelection(load.Mask);
                    if (load.Mask == null) continue;
                    load.Document.SelectionByBrush = load.ByBrush;
                    load.Document.SelectionByColor = load.ByColor;
                }
                foreach (var load in faceLoads)
                {
                    if (mode == 0) load.Surface.SelectedFaces.Clear();
                    foreach (int face in load.Faces)
                    {
                        if (face < 0 || face >= load.Surface.Triangles.Length / 3) continue;
                        if (mode == 2) load.Surface.SelectedFaces.Remove(face); else load.Surface.SelectedFaces.Add(face);
                    }
                }
                foreach (var commit in masterCommits) commit();
            };
            string verb = mode == 0 ? "Loaded" : mode == 1 ? "Added" : "Subtracted";
            string note = verb + " “" + saved.Name + "”" + (applied < total ? " (" + applied + " of " + total + " parts applied)" : "") + ". " + PaintUndoShortcut.Label + " undoes it.";
            if (PaintAcrossCheckedMeshes) MultiSelectionAction(change, note);
            else
            {
                BeginSelectionRecord();
                change();
                SyncFaceRestriction();
                colorDisplayDirty = true; colorDisplayRefreshAt = 0;
                Message(note);
            }
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
        }

        // By Claude (0.50.1): the grid design (mock-up approved by the user). Square tiles with an icon for
        // what each slot holds; the chosen tile is outlined pink and its actions show in the bar below
        // (rename, Load, Add, Subtract, delete). Double-click a tile to load it. The last tile saves.
        private int chosenSlot = -1, lastSlotClick = -1;
        private float lastSlotClickTime, slotGridWidth = 600;
        // Clicks that add, remove or choose a tile change how many controls the card draws, so they take
        // effect at the start of the next layout pass (IMGUI needs the same controls in each pass).
        private int pendingChosenSlot = -2; private bool pendingSlotSave; private SelectionSlot pendingSlotDelete;

        // 0 brushed area, 1 color-picked area, 2 faces, 3 several meshes or kinds, 4 not open now.
        private int SlotKind(SelectionSlot saved, int fits)
        {
            if (fits == 0) return 4;
            int parts = 0; bool area = false, faces = false, brushed = false, colored = false;
            foreach (var a in saved.Areas) if (a.Packed != null) { parts++; area = true; brushed |= a.ByBrush || !a.ByColor; colored |= a.ByColor; }
            foreach (var f in saved.Faces) if (f.Faces.Length > 0) { parts++; faces = true; }
            if (parts > 1 || (area && faces)) return 3;
            if (faces) return 2;
            return colored && !brushed ? 1 : 0;
        }

        private static readonly string[] SlotKindNames = { "Area", "Color area", "Faces", "Several", "Not open" };
        private Texture2D SlotIcon(UiTheme theme, int kind)
        {
            switch (kind) { case 1: return theme.SlotPicker; case 2: return theme.SlotFaces; case 3: return theme.SlotStack; case 4: return theme.SlotClosed; default: return theme.SlotBrush; }
        }

        private string SlotSummary(SelectionSlot saved, int fits, int total)
        {
            int textures = 0, pixels = 0, meshes = 0, faces = 0;
            foreach (var a in saved.Areas) if (a.Packed != null) { textures++; pixels += a.Count; }
            foreach (var f in saved.Faces) if (f.Faces.Length > 0) { meshes++; faces += f.Faces.Length; }
            var parts = new List<string>();
            if (textures > 0) parts.Add((textures == 1 ? "" : textures + " textures · ") + pixels.ToString("N0") + " pixels");
            if (meshes > 0) parts.Add((meshes == 1 ? "" : meshes + " meshes · ") + faces.ToString("N0") + (faces == 1 ? " face" : " faces"));
            string text = string.Join(" · ", parts.ToArray());
            if (fits == 0) return text + " · no matching texture or mesh is open";
            if (fits < total) return text + " · " + fits + " of " + total + " parts match the current textures or meshes";
            return text + " · double-click a tile to load it";
        }

        private void DrawSavedSelections(UiTheme theme, Color accent)
        {
            theme.PrepareSlotStyles();
            if (Event.current.type == EventType.Layout)
            {
                if (pendingSlotDelete != null) { selectionSlotsDirty |= selectionSlots.Remove(pendingSlotDelete); pendingSlotDelete = null; chosenSlot = -1; }
                if (pendingSlotSave) { pendingSlotSave = false; Attempt(SaveSelectionSlot); }
                if (pendingChosenSlot != -2) { chosenSlot = pendingChosenSlot; pendingChosenSlot = -2; }
            }
            GUILayout.BeginVertical(theme.ToolCard(1, accent));
            GUILayout.Label("Saved selections", theme.ToolTitle(accent));
            bool before = GUI.enabled, idle = SelectionSlotsIdle;
            // By Claude (0.50.236): the green Save current tile is the one way to save (user's choice). The
            // "Save selection" button beside this box did exactly the same, which made it unclear what saves.
            GUILayout.BeginHorizontal();
            UiExplanations.RememberLabel("Selection name", "Name for the next saved selection (for example “left nail”). Nothing is saved until you click the green Save current tile below. Leave it empty to number it.");
            selectionSlotName = GUILayout.TextField(selectionSlotName ?? "", 40, GUILayout.MinWidth(110));
            GUILayout.EndHorizontal();
            // The grid wraps by the card's width, measured on the last repaint from this full-width row.
            if (Event.current.type == EventType.Repaint) { float w = GUILayoutUtility.GetLastRect().width; if (w > 50) slotGridWidth = w; }
            var targets = selectionSlots.Count == 0 ? null : SelectionSlotTargets();
            if (chosenSlot >= selectionSlots.Count) chosenSlot = selectionSlots.Count - 1;
            int perRow = Mathf.Max(1, (int)((slotGridWidth + 8) / 100f)), count = selectionSlots.Count + 1;
            long bytes = 0;
            for (int start = 0; start < count; start += perRow)
            {
                GUILayout.BeginHorizontal();
                for (int i = start; i < count && i < start + perRow; i++)
                {
                    GUILayout.BeginVertical(GUILayout.Width(92));
                    if (i == selectionSlots.Count)
                    {
                        GUI.enabled = before && idle;
                        if (GUILayout.Button(new GUIContent("Save current", theme.SlotPlus, "Save everything selected now (brushed and color-picked areas, and picked faces" + (PaintAcrossCheckedMeshes ? ", on every checked mesh" : "") + ") as a new slot, named with the box above (empty: numbered). You can use it again on another texture map of the same material and mesh. Use Save project to keep it for next time."), theme.SlotTileAdd)) pendingSlotSave = true;
                        GUI.enabled = before;
                        GUILayout.Label(" ", theme.SlotName);
                    }
                    else
                    {
                        var saved = selectionSlots[i]; bytes += saved.Bytes;
                        int total, fits = SlotFits(saved, targets, out total), kind = SlotKind(saved, fits);
                        GUIStyle style = i == chosenSlot ? theme.SlotTileOn : fits == 0 ? theme.SlotTileOff : theme.SlotTile;
                        if (GUILayout.Button(new GUIContent(SlotKindNames[kind], SlotIcon(theme, kind), saved.Name + ": click to choose it and see its options below; double-click to load it."), style))
                        {
                            bool twice = lastSlotClick == i && Time.realtimeSinceStartup - lastSlotClickTime < .4f;
                            pendingChosenSlot = i; lastSlotClick = i; lastSlotClickTime = Time.realtimeSinceStartup;
                            if (twice && fits > 0 && idle) { var current = saved; lastSlotClick = -1; Attempt(delegate { LoadSelectionSlot(current, 0); }); }
                        }
                        GUILayout.Label(saved.Name, fits == 0 ? theme.SlotNameMuted : theme.SlotName, GUILayout.Width(92));
                    }
                    GUILayout.EndVertical();
                    GUILayout.Space(8);
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            if (chosenSlot >= 0 && chosenSlot < selectionSlots.Count)
            {
                var saved = selectionSlots[chosenSlot];
                int total, fits = SlotFits(saved, targets, out total);
                GUILayout.BeginVertical(theme.SlotBar);
                GUILayout.BeginHorizontal();
                UiExplanations.RememberLabel("Saved selection", "The chosen slot's name. Click to rename it.");
                string newName = GUILayout.TextField(saved.Name ?? "", 40, GUILayout.MinWidth(90));
                if (newName != saved.Name) { saved.Name = newName; selectionSlotsDirty = true; }
                GUI.enabled = before && idle && fits > 0;
                if (GUILayout.Button(new GUIContent("Load", "Replace the selection on matching textures and meshes. Selected areas follow the mesh onto other texture maps of the same material. Undo with " + PaintUndoShortcut.Label + "."), GUILayout.ExpandWidth(false))) Attempt(delegate { LoadSelectionSlot(saved, 0); });
                if (GUILayout.Button(new GUIContent("Add", "Add this selection on matching textures and meshes. Undo with " + PaintUndoShortcut.Label + "."), GUILayout.ExpandWidth(false))) Attempt(delegate { LoadSelectionSlot(saved, 1); });
                if (GUILayout.Button(new GUIContent("Subtract", "Remove the saved areas and faces from the selection on matching textures and meshes. Undo with " + PaintUndoShortcut.Label + "."), GUILayout.ExpandWidth(false))) Attempt(delegate { LoadSelectionSlot(saved, 2); });
                GUI.enabled = before;
                if (GUILayout.Button(new GUIContent(theme.SlotTrash, "Delete this saved selection (the selection on the model is not changed). This can't be undone."), theme.DangerWrappedButton, GUILayout.Width(32), GUILayout.Height(24)))
                    pendingSlotDelete = saved;
                GUILayout.EndHorizontal();
                GUILayout.Label(SlotSummary(saved, fits, total), theme.MeshDetail);
                GUILayout.EndVertical();
            }
            if (selectionSlots.Count > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent(" Brushed area", theme.SlotBrushSmall), theme.MeshDetail, GUILayout.ExpandWidth(false));
                GUILayout.Label(new GUIContent(" Color-picked area", theme.SlotPickerSmall), theme.MeshDetail, GUILayout.ExpandWidth(false));
                GUILayout.Label(new GUIContent(" Faces", theme.SlotFacesSmall), theme.MeshDetail, GUILayout.ExpandWidth(false));
                GUILayout.Label(new GUIContent(" Several meshes or kinds", theme.SlotStackSmall), theme.MeshDetail, GUILayout.ExpandWidth(false));
                GUILayout.Label(new GUIContent(" Not open now", theme.SlotClosedSmall), theme.MeshDetail, GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            GUILayout.Label(selectionSlots.Count == 0 ? "No saved selections yet. Save a selection here, then save the project to keep it for next time." :
                selectionSlots.Count + " saved · " + Math.Max(1, (bytes + 1023) / 1024).ToString("N0") + " KB · stored with Save project.", theme.MeshDetail);
            GUILayout.EndVertical();
        }
    }
}
