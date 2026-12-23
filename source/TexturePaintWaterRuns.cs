using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.248): the Water runs bake tile (user plan). Runs of water and drops flow down the
    // selected meshes with gravity in the current pose and are baked into each Normal map or Detail normal
    // map. "Also draw red on the Detail mask" puts the same runs in red on the material's Detail mask
    // (its red channel makes those parts glossy); both layers are previewed, kept or discarded together,
    // with one Undo. Independent of Wet, so it also serves for sweat on skin.
    internal sealed partial class TexturePaintingPanel
    {
        private const int BakeWaterTile = 16, WaterEffect = -5;
        private int waterSeed, waterCount, waterMapMode;
        private float waterLengthCm, waterWidthMm, waterWiggle, waterDrop, waterDepth, waterRedStrength;
        private bool waterRed;
        private Action waterRequest;
        // By Claude (0.50.249): like Project body normals, start from any texture: the view switches to the
        // chosen normal map (asking which saved one if needed), then the bake carries on.
        private bool waterWaiting, waterWaitingUpdate, waterRequiresSelection;
        private Renderer waterWaitPiece;
        private int waterWaitSlot, waterHops;
        private static readonly GUIContent[] WaterMaps = {
            new GUIContent("Normal map", "Bake the runs into this material's main normal map. The 2D view switches to it."),
            new GUIContent("Detail normal map", "Bake the runs into this material's detail normal map. The 2D view switches to it.")
        };
        private bool WaterPreview { get { return bakePreview != null && bakePreview.Effect == WaterEffect; } }

        private void ResetWaterRunValues()
        {
            waterMapMode = 7; // Detail normal map
            waterCount = 350;
            waterLengthCm = 9f;
            waterWidthMm = 5f;
            waterWiggle = 32f;
            waterDrop = 215f;
            waterDepth = 80f;
            waterSeed = 424242;
            waterRed = false;
            waterRedStrength = 63f;
        }

        private void DrawWaterRunsBake(UiTheme theme)
        {
            if (document == null || !target) { GUILayout.Label("Choose a texture on the model first.", theme.MeshDetail); return; }
            bool before = GUI.enabled, preview = WaterPreview;
            bool available = before && !Busy && !gesture && !finishStroke && !Placing && !HasPendingConfirmation && bakeJob == null && !waterWaiting;
            GUI.enabled = available && waterRequest == null;
            if (GUILayout.Button(new GUIContent("Reset values", "Restore the original Water runs pattern and settings. Use Update preview to see them on an existing preview."), theme.BakeSettingAction))
            {
                ResetWaterRunValues();
                if (preview) ReportBakeStatus(BakeWaterTile, "Water runs settings reset. Press Update preview to apply them.");
            }
            GUI.enabled = available && !preview;
            GUILayout.Label(new GUIContent("Bake into", "The runs are baked as raised water into this normal map. You can start from any texture."), theme.MeshDetail);
            waterMapMode = 6 + GUILayout.Toolbar(waterMapMode - 6, WaterMaps, theme.BakeSetting);
            bool hasMap = SupportsPaintMode(MultiOriginalMaterial(target, slot), target, slot, waterMapMode) || WaterFocus(waterMapMode, false) != null;
            if (!hasMap) GUILayout.Label("No target has a " + Modes[waterMapMode].ToLowerInvariant() + " slot. Choose the other map or another material.", theme.MeshDetail);
            waterCount = Mathf.RoundToInt(PaintSlider("Amount", waterCount, 1, 400, "", "The runs are divided by surface area, with at least one per included mesh.", theme, false));
            waterLengthCm = Mathf.Round(PaintSlider("Length", waterLengthCm, 1, 80, " cm", "How far a run can flow. Short for sweat beads, long for rain. Each run varies a little.", theme, false));
            waterWidthMm = Mathf.Round(PaintSlider("Width", waterWidthMm, .5f, 15, " mm", "How wide a run is on the model.", theme, false) * 10) / 10f;
            waterWiggle = Mathf.Round(PaintSlider("Wiggle", waterWiggle, 0, 100, "%", "0% runs straight down; higher values meander like real water.", theme, false));
            waterDrop = Mathf.Round(PaintSlider("Drop size", waterDrop, 100, 400, "%", "The drop at the end of each run, compared with the run's width.", theme, false));
            waterDepth = Mathf.Round(PaintSlider("Depth", waterDepth, 10, 300, "%", "How raised the water looks in the normal map.", theme, false));
            if (GUILayout.Button(new GUIContent("New pattern", "Place the runs somewhere else with the same settings."), theme.BakeSettingAction))
                unchecked { waterSeed = waterSeed * 1664525 + 1013904223; }
            Material material = MultiOriginalMaterial(target, slot);
            bool hasMask = (material && material.HasProperty("_DetailMask") && material.HasProperty(Properties[waterMapMode])) || WaterFocus(waterMapMode, true) != null;
            GUI.enabled = available && !preview && hasMask;
            waterRed = GUILayout.Toggle(waterRed && hasMask, new GUIContent("Also draw red on the Detail mask",
                hasMask ? "Make the water shiny on each material with a Detail mask. An empty mask slot gets a new image. Materials without that slot still get the water on their normal maps."
                    : "This material has no Detail mask slot."));
            if (waterRed && hasMask) waterRedStrength = Mathf.Round(PaintSlider("Red strength", waterRedStrength, 10, 100, "%", "How strong the red (the gloss) is on the Detail mask.", theme, false));
            GUI.enabled = available && hasMap && (preview ? BakePreviewReplaceable() : bakePreview == null);
            if (GUILayout.Button(new GUIContent(preview ? "Update preview" : "Preview water runs",
                preview ? "Replace the water on all included textures." : "Add water to the checked meshes or the visible pieces sharing this normal map. A selection limits where water appears."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
            {
                bool update = preview;
                waterRequest = delegate { AskWaterRuns(update); }; // By Claude (0.50.297): asks first when a mesh lacks the chosen map
            }
            if (preview)
            {
                GUILayout.BeginHorizontal();
                GUI.enabled = available;
                if (GUILayout.Button(new GUIContent("Keep as layer", "Keep these runs as editable layers. One Undo removes them again."), theme.PendingWrappedButton)) KeepBakePreview();
                if (GUILayout.Button(new GUIContent("Discard", "Remove the runs from the preview."), theme.DangerWrappedButton)) waterRequest = delegate { DiscardBakePreview(); };
                GUILayout.EndHorizontal();
            }
            else if (bakePreview != null) GUILayout.Label("Keep or discard the other bake preview first.", theme.MeshDetail);
            GUI.enabled = before;
        }

        private void TickWaterRuns()
        {
            if (waterWaiting && !Busy && !HasPendingConfirmation)
            {
                // Waiting for the chosen normal map to open; give up if the user went elsewhere or declined.
                waterWaiting = false;
                if (active && InProjectWork && target == waterWaitPiece && slot == waterWaitSlot && waterHops < 4)
                { bool update = waterWaitingUpdate; waterRequest = delegate { StartWaterRuns(update, true); }; }
                else ReportBakeStatus(BakeWaterTile, "Water runs: the normal map was not opened, so nothing was baked.");
            }
            var next = waterRequest; waterRequest = null;
            if (next != null && active && InProjectWork && !Busy && !HasPendingConfirmation)
                try { next(); } catch (Exception ex) { ReportBakeStatus(BakeWaterTile, "Water runs: " + ex.Message); }
        }

        // Keep the 2D focus if possible. A different checked material can still
        // receive water when the one being viewed lacks the requested slot.
        private MultiPaintTarget WaterFocus(int normalMode, bool requireMask)
        {
            if (MultiMeshPainting)
                foreach (var item in multiTargets)
                    if (item.Visible && item.Original && item.Original.HasProperty(Properties[normalMode]) &&
                        (!requireMask || item.Original.HasProperty("_DetailMask"))) return item;
            return null;
        }

        private sealed class WaterPart
        {
            internal BakePiece Shape;
            internal Material Material;
            internal TexturePaintDocument Mask;
            internal Vector2 MaskScale, MaskOffset;
            internal bool MaskRepeat;
            internal string Path;
            internal double Area;
            internal int Count;
            internal List<TextureWaterRuns.Run> Runs;
            // By Claude (0.50.297): a checked mesh that gets the water on its other normal map, and its selected pixels.
            internal bool OtherMap;
            internal byte[] Allowed;
        }

        // A shared image gets one height field and one layer. The mask can be
        // shared differently from the normal map, so group each independently.
        private sealed class WaterMap
        {
            internal TexturePaintDocument Doc;
            internal readonly List<WaterPart> Parts = new List<WaterPart>();
            internal Dictionary<int, byte[]> Tiles;
            internal long Revision;
        }

        private static void AddWaterPart(List<WaterMap> maps, TexturePaintDocument doc, WaterPart part)
        {
            var map = maps.Find(m => m.Doc == doc);
            if (map == null) maps.Add(map = new WaterMap { Doc = doc, Revision = doc.GpuRevision });
            map.Parts.Add(part);
        }

        private void StartWaterRuns(bool update, bool resumed)
        {
            if (!CanStartBakeTile(BakeWaterTile) || Busy || gesture || finishStroke || Placing || bakeJob != null) return;
            var previous = bakePreview;
            if (update ? !WaterPreview || !BakePreviewReplaceable() : previous != null) return;
            if (document == null || !target) throw new InvalidOperationException("choose a texture on the model first");
            if (!resumed)
            {
                waterHops = 0;
                waterRequiresSelection = MultiMeshPainting ? HasCheckedPaintSelection() : HasFormSelection(surface, document);
            }
            Renderer piece = target; int materialSlot = slot, normalMode = waterMapMode;
            if (!SupportsPaintMode(MultiOriginalMaterial(piece, materialSlot), piece, materialSlot, normalMode))
            {
                var other = WaterFocus(normalMode, false);
                if (other == null) throw new InvalidOperationException("no available material has a " + Modes[normalMode].ToLowerInvariant() + " slot");
                piece = other.Renderer; materialSlot = other.Slot;
            }
            if ((mode != normalMode || piece != target || materialSlot != slot) && !WaterHop(piece, materialSlot, normalMode, update)) return;
            if (document == null || !document.IsNormalMap || mode != normalMode || target != piece || slot != materialSlot ||
                (MultiMeshPainting && (multiMode != mode || !HasCheckedPaintFocus)))
                throw new InvalidOperationException("the " + Modes[normalMode].ToLowerInvariant() + " could not be opened");
            // A selected mesh can be unavailable after a texture switch. Never
            // interpret a lost selection as permission to cover the whole group.
            // By Claude (0.50.297): checked meshes without this map get the water on the normal map they have.
            var others = new List<WaterOther>();
            int leftOut = 0;
            if (MultiMeshPainting && !CollectWaterOthers(normalMode, update, others, ref leftOut)) return; // resume after a saved texture choice
            bool othersSelected = others.Exists(o => o.Selected);
            if (othersSelected || (MultiMeshPainting && HasCheckedPaintSelection())) others.RemoveAll(o => !o.Selected);
            if (waterRequiresSelection && !othersSelected && !(MultiMeshPainting ? HasCheckedPaintSelection() : HasFormSelection(surface, document)))
                throw new InvalidOperationException("the selection could not follow to this normal map. Select an area on the map and preview again.");
            if (!MultiMeshPainting)
            {
                // Even when the material has no image assigned yet, the new normal
                // map is shared by the same material on the other garment pieces.
                var mat = SourceMaterial();
                Texture image = AssignedPaintTexture(mat, document.Property);
                var own = ExistingMultiEntry(MultiDocumentKey(target, slot, document.Property), image);
                if (own != null && own.Document == document)
                    AttachUnopenedSiblings(own, mat, document.Property, image, true);
            }
            var parts = new List<WaterPart>();
            int skippedGloss = 0;
            var pieces = CollectBakePieces(false, true, null, false, true, othersSelected);
            int chosenMap = pieces.Count;
            foreach (var other in others)
                pieces.Add(MakeBakePiece(other.Document, other.Piece, other.Slot, other.Surface, other.Material, false));
            for (int n = 0; n < pieces.Count; n++)
            {
                var shape = pieces[n];
                if (shape.UV == null || shape.Triangles == null || (n < chosenMap && shape.Document.Property != Properties[normalMode]))
                    throw new InvalidOperationException(shape.Renderer.name + " has no usable surface for this normal map");
                var part = new WaterPart { Shape = shape, Material = MultiOriginalMaterial(shape.Renderer, shape.Slot),
                    Path = pieces.Count == 1 ? "" : ProjectPath(PaintRoot, shape.Renderer),
                    OtherMap = n >= chosenMap, Allowed = n >= chosenMap ? others[n - chosenMap].Allowed : null };
                if (!PrepareWaterShape(part)) continue;
                if (waterRed)
                {
                    if (!part.Material.HasProperty("_DetailMask")) skippedGloss++;
                    else
                    {
                        if (PaintUvChannel(part.Material, "_DetailMask", uvChannel) != PaintUvChannel(part.Material, shape.Document.Property, uvChannel))
                            throw new InvalidOperationException(shape.Renderer.name + " uses different UVs for the Detail mask. Turn off red on the Detail mask to continue.");
                        Texture image;
                        PaintTextureMapping(part.Material, "_DetailMask", out part.MaskScale, out part.MaskOffset, out image);
                        part.MaskRepeat = !image || image.wrapMode == TextureWrapMode.Repeat;
                        part.Mask = OpenWaterMask(part, update);
                        if (part.Mask == null) return; // resume after a saved texture choice
                    }
                }
                parts.Add(part);
            }
            if (parts.Count == 0) throw new InvalidOperationException("no visible surface in the selected area");
            DivideWaterRuns(parts, waterCount);
            var normals = new List<WaterMap>(); var masks = new List<WaterMap>();
            foreach (var part in parts)
            {
                AddWaterPart(normals, part.Shape.Document, part);
                if (part.Mask != null) AddWaterPart(masks, part.Mask, part);
            }
            jobs.Enqueue(RunWaterRuns(previous, document, parts, normals, masks, skippedGloss, leftOut).GetEnumerator());
            ReportBakeStatus(BakeWaterTile, "Tracing water runs…");
        }

        // Switching the normal map once rebinds the whole checklist. Carry the
        // painted area and face selections across the switch as the texture tabs do.
        private bool WaterHop(Renderer piece, int materialSlot, int toMode, bool update)
        {
            waterHops++;
            // By Claude (0.50.276): No was chosen for an image that is too large; do not ask again.
            if (waterHops > 1 && LargeTextureWaiting(piece, materialSlot, toMode))
            { ReportBakeStatus(BakeWaterTile, "Water runs: the normal map was not opened, so nothing was baked."); return false; }
            ChangeViewedTexture(piece, materialSlot, toMode, !update || waterRequiresSelection);
            if (!HasPendingConfirmation && mode == toMode && target == piece && slot == materialSlot && document != null) return true;
            waterWaiting = true; waterWaitingUpdate = update; waterWaitPiece = piece; waterWaitSlot = materialSlot;
            ReportBakeStatus(BakeWaterTile, HasPendingConfirmation ? "Choose which saved texture to open. Water runs will follow." : "Opening the " + Modes[toMode].ToLowerInvariant() + "…");
            return false;
        }

        // Resolve gloss without switching the entire checklist to Detail mask.
        // Otherwise a material without that slot could lose its normal-map target.
        private TexturePaintDocument OpenWaterMask(WaterPart part, bool update)
        {
            return OpenWaterMap(part.Shape.Renderer, part.Shape.Slot, part.Material, "_DetailMask", update);
        }

        private TexturePaintDocument OpenWaterMap(Renderer piece, int index, Material material, string property, bool update)
        {
            string key = MultiDocumentKey(piece, index, property);
            Texture image = CustomAlphaMaskFromSiblings(piece, index, material, property, AssignedPaintTexture(material, property));
            BindReturningProjectTarget(piece, index, material, property, key, image);
            var entry = ExistingMultiEntry(key, image);
            if (entry == null)
            {
                var sibling = SharedMaterialEntry(piece, index, material, property, image);
                if (sibling != null) entry = AttachSharedMaterial(sibling, piece, index, material, property, key);
            }
            if (entry == null)
            {
                var viewed = document;
                if (ResolveProjectRival(piece, index, material, property, delegate {
                    if (document == viewed && piece && MultiOriginalMaterial(piece, index) == material)
                        waterRequest = delegate { StartWaterRuns(update, true); };
                })) return null;
                entry = ExistingMultiEntry(key, image);
            }
            if (entry == null)
            {
                int w = 1024, h = 1024;
                if (image) { CheckLargeTexture(image); WorkingSize(image, out w, out h); } // By Claude (0.50.276)
                else UnassignedStartSize(property, material, out w, out h); // By Claude (0.50.290)
                EnsureDocumentBudget(w, h);
                byte[] pixels = image ? ReadPaintPixels(image, w, h) : UnassignedStart(property, material, out w, out h);
                var doc = new TexturePaintDocument(w, h, pixels, MaterialIdentity(piece, index, material), property, true);
                RegisterDocumentBudget(doc);
                entry = new DocumentEntry { Document = doc, Renderer = piece, Slot = index };
                RegisterProjectTexture(entry, piece, index, material, property);
                documents.Add(key, entry);
            }
            return entry.Document;
        }

        // Filter geometry before both tracing and rasterization. Limiting only
        // the starting points lets a run cross onto an unselected face.
        private static bool PrepareWaterShape(WaterPart part)
        {
            var p = part.Shape;
            int[] tri = p.Triangles;
            int count = 0;
            double area = 0;
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                if (p.Faces != null && !p.Faces.Contains(i / 3)) continue;
                int a = tri[i], b = tri[i+1], c = tri[i+2];
                area += Vector3.Cross(p.Positions[b] - p.Positions[a], p.Positions[c] - p.Positions[a]).magnitude;
                tri[count++] = a; tri[count++] = b; tri[count++] = c;
            }
            if (!(area > 0) || double.IsInfinity(area)) return false;
            if (count != tri.Length) Array.Resize(ref p.Triangles, count);
            part.Area = area;
            return true;
        }

        private static void DivideWaterRuns(List<WaterPart> parts, int amount)
        {
            // The same pattern must survive changing which mesh is shown in 2D.
            parts.Sort(delegate(WaterPart a, WaterPart b) {
                int cmp = StringComparer.Ordinal.Compare(a.Path, b.Path);
                return cmp != 0 ? cmp : a.Shape.Slot.CompareTo(b.Shape.Slot);
            });
            double total = 0, cumulative = 0;
            foreach (var part in parts) total += part.Area;
            int extra = Math.Max(0, amount - parts.Count), assigned = 0;
            foreach (var part in parts)
            {
                cumulative += part.Area;
                int through = (int)Math.Round(extra * cumulative / total);
                part.Count = 1 + through - assigned;
                assigned = through;
            }
        }

        // Reuse coverage from the normal pass only when the two images receive
        // exactly the same pieces, with the same mapping for each of them.
        private static WaterMap MatchingWaterMask(WaterMap normal, List<WaterMap> masks)
        {
            var mask = normal.Parts[0].Mask;
            if (mask == null || mask.Width != normal.Doc.Width || mask.Height != normal.Doc.Height) return null;
            var map = masks.Find(m => m.Doc == mask);
            if (map == null || map.Parts.Count != normal.Parts.Count) return null;
            foreach (var part in normal.Parts)
            {
                var p = part.Shape;
                if (part.Mask != mask || part.MaskScale.x != p.Scale.x || part.MaskScale.y != p.Scale.y ||
                    part.MaskOffset.x != p.Offset.x || part.MaskOffset.y != p.Offset.y || part.MaskRepeat != p.Repeat) return null;
            }
            return map;
        }

        private static bool WaterSelected(BakePiece p, Vector2 uv, byte[] selected)
        {
            var d = p.Document;
            Vector2 point = Vector2.Scale(uv, p.Scale) + p.Offset;
            int x = Mathf.FloorToInt(point.x * d.Width), y = Mathf.FloorToInt(point.y * d.Height);
            if (p.Repeat) { x = AmbientOcclusionBake.Mod(x, d.Width); y = AmbientOcclusionBake.Mod(y, d.Height); }
            return x >= 0 && x < d.Width && y >= 0 && y < d.Height && selected[y * d.Width + x] != 0;
        }

        private IEnumerable<int> RunWaterRuns(BakePreview previous, TexturePaintDocument viewed, List<WaterPart> parts,
            List<WaterMap> normals, List<WaterMap> masks, int skippedGloss, int leftOut)
        {
            var settings = new TextureWaterRuns.Settings
            {
                Length = waterLengthCm / 100f, Width = waterWidthMm / 1000f,
                Wiggle = waterWiggle / 100f, Drop = waterDrop / 100f
            };
            float depth = waterDepth / 100f, red = waterRedStrength / 100f;
            int seed = waterSeed, total = 0;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            long bytes = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                try
                {
                    var part = parts[i]; var p = part.Shape;
                    settings.Count = part.Count;
                    settings.Seed = unchecked(seed + i * 16777619);
                    // Independent traces keep water off nearby, unrelated garment surfaces.
                    part.Runs = TextureWaterRuns.Trace(p.Positions, p.Triangles, null, Vector3.up, settings, null);
                    total += part.Runs.Count;
                }
                catch (Exception ex) { ReportBakeStatus(BakeWaterTile, "Water runs: " + ex.Message); yield break; }
                if (parts.Count > 1) yield return 1;
            }

            // Only keep the sparse output tiles between maps, not a full-size
            // float buffer for every checked texture.
            foreach (var map in normals)
            {
                try
                {
                    var d = map.Doc;
                    var gloss = MatchingWaterMask(map, masks);
                    bool faces = map.Parts.TrueForAll(part => part.Shape.HasFaceSelection) &&
                        !map.Parts.Exists(part => part.Allowed != null); // By Claude (0.50.297): then the faces join the pixel area below
                    long pixels = (long)d.Width * d.Height;
                    byte[] area = d.HasColorRestriction ? d.ColorSelectionMask : null;
                    if (map.Parts[0].OtherMap) area = WaterOtherArea(map); // By Claude (0.50.297)
                    long bands = 0;
                    foreach (var part in map.Parts) bands = Math.Max(bands, part.Shape.Triangles.LongLength / 3 * 4);
                    EnsureWorkspaceGrowth(bytes + bands + pixels * (4 + (gloss != null ? 1 : 0) + (faces ? 1 : 0)));
                    var height = new float[pixels];
                    var cover = gloss != null ? new byte[pixels] : null;
                    var faceArea = faces ? new byte[pixels] : null;
                    foreach (var part in map.Parts)
                    {
                        var p = part.Shape;
                        TextureWaterRuns.RasterizeLimited(part.Runs, settings.Width, p.Positions, p.Triangles, p.UV,
                            p.Scale, p.Offset, p.Repeat, p.Cutout, d.Width, d.Height, height, cover, null,
                            faceArea ?? (part.OtherMap && part.Allowed == null ? area : null), null);
                    }
                    map.Tiles = ReadBelowBakePreview(previous, d, buffer =>
                        TextureWaterRuns.NormalTilesLimited(height, buffer, d.Width, d.Height, depth, linear, area, faceArea));
                    map.Revision = d.GpuRevision;
                    bytes += (long)map.Tiles.Count * TexturePaintDocument.TileBytes;
                    if (gloss != null)
                    {
                        if (area != null)
                            for (int k = 0; k < cover.Length; k++) if (area[k] == 0) cover[k] = 0;
                        gloss.Tiles = TextureWaterRuns.RedTiles(cover, d.Width, d.Height, red);
                        bytes += (long)gloss.Tiles.Count * TexturePaintDocument.TileBytes;
                    }
                }
                catch (Exception ex) { ReportBakeStatus(BakeWaterTile, "Water runs: " + ex.Message); yield break; }
                yield return 1;
            }
            foreach (var map in masks)
            {
                if (map.Tiles != null) continue;
                try
                {
                    var d = map.Doc;
                    long pixels = (long)d.Width * d.Height;
                    long bands = 0;
                    foreach (var part in map.Parts) bands = Math.Max(bands, part.Shape.Triangles.LongLength / 3 * 4);
                    EnsureWorkspaceGrowth(bytes + bands + pixels);
                    var cover = new byte[pixels];
                    foreach (var part in map.Parts)
                    {
                        var p = part.Shape;
                        Func<Vector2, bool> allows = null;
                        if (part.OtherMap) { if (part.Allowed != null) { var pixels2 = part.Allowed; allows = uv => WaterSelected(p, uv, pixels2); } } // By Claude (0.50.297)
                        else if (p.Document.HasColorRestriction) allows = uv => WaterSelected(p, uv, p.Document.ColorSelectionMask);
                        TextureWaterRuns.RasterizeLimited(part.Runs, settings.Width, p.Positions, p.Triangles, p.UV,
                            part.MaskScale, part.MaskOffset, part.MaskRepeat, p.Cutout, d.Width, d.Height, null, cover, null, null, allows);
                    }
                    map.Tiles = TextureWaterRuns.RedTiles(cover, d.Width, d.Height, red);
                    bytes += (long)map.Tiles.Count * TexturePaintDocument.TileBytes;
                }
                catch (Exception ex) { ReportBakeStatus(BakeWaterTile, "Water runs: " + ex.Message); yield break; }
                yield return 1;
            }
            try
            {
                if (document != viewed || bakePreview != previous)
                    throw new InvalidOperationException("the active texture changed. Preview again.");
                foreach (var part in parts)
                {
                    var p = part.Shape;
                    if (!p.Renderer || !part.Material || MultiOriginalMaterial(p.Renderer, p.Slot) != part.Material ||
                        (MultiMeshPainting && !(part.OtherMap ? WorkChecklistChecked(p.Renderer, p.Slot) : MultiTargetSelected(p.Renderer, p.Slot))))
                        throw new InvalidOperationException("a painting target changed. Preview again.");
                }
                EnsureWorkspaceGrowth(bytes);
                var result = new BakePreview { Effect = WaterEffect, Name = "Water runs", ViewedDocument = viewed };
                var installs = new List<Action>();
                int normalCount = 0, glossCount = 0;
                var outputs = new List<WaterMap>(normals);
                outputs.AddRange(masks);
                foreach (var map in outputs)
                {
                    var d = map.Doc;
                    if (!BakeDocumentOpen(d) || d.GpuRevision != map.Revision)
                        throw new InvalidOperationException("a texture changed. Preview again.");
                    if (map.Tiles.Count == 0) continue;
                    if (!BakeLayerAvailable(previous, d)) throw new InvalidOperationException("a texture already has 16 layers");
                    long added;
                    installs.Add(d.PrepareBakeLayerChange(BakeLayerToken(previous, d),
                        d.IsNormalMap ? "Water runs" : "Water runs (gloss)", map.Tiles, 0, out added));
                    result.Documents.Add(d);
                    if (d.IsNormalMap) normalCount++; else glossCount++;
                }
                if (normalCount == 0) throw new InvalidOperationException("no runs reached this area. Try more Amount or Width.");
                result.Multi = MultiMeshPainting || installs.Count > 1;
                // Validate every layer before committing any. Observe the 2D
                // document even when the selection only touches a different map.
                var removeOld = PrepareBakePreviewRemovals(previous, result.Documents);
                foreach (var remove in removeOld) remove();
                if (result.Multi) multiHistory.ApplyPreparedResizes(result.Documents, installs, HistoryDocument);
                else installs[0]();
                ForgetBakePreviewGroup(previous);
                foreach (var doc in result.Documents) result.Tokens.Add(doc.UndoToken);
                bakePreview = result; rename = viewed.Active.Name; nextUpload = nextMultiUpload = 0;
                ReportBakeStatus(BakeWaterTile, "Previewing " + total + " water runs" +
                    (parts.Count > 1 ? " across " + parts.Count + " surfaces on " + normalCount + (normalCount == 1 ? " normal map" : " normal maps") : "") +
                    (glossCount > 0 ? " (with red on the Detail mask)" : "") + ". Keep as layer to keep them." +
                    (skippedGloss > 0 ? " No Detail mask slot on " + skippedGloss + " of the surfaces." : "") +
                    (leftOut > 0 ? " " + leftOut + (leftOut == 1 ? " checked material is" : " checked materials are") + " left out." : "")); // By Claude (0.50.297)
            }
            catch (Exception ex) { ReportBakeStatus(BakeWaterTile, "Water runs: " + ex.Message); }
        }
    }
}
