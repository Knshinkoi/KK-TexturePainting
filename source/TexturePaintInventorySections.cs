using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.152): the project inspector (a saved project selected, not opened) groups its saved
    // edits into Character, Clothes, Accessories and Item sections, one compact row per garment, sorted by
    // slot (design A agreed with the user on 2026-11-30). Each section can be ticked or unticked as a whole.
    // Pointing at a texture shows a 240 px preview; projects saved from 0.50.152 on store previews at that
    // size (older saves keep their 64 px ones until the texture is saved again).
    internal sealed partial class TexturePaintingPanel
    {
        internal const int InventoryPreviewSide = 240;
        internal static readonly string[] InventorySectionNames = { "Character", "Clothes", "Accessories", "Item" };
        private const float InventoryThumbWidth = 96f, InventoryThumbHeight = 30f, InventoryWhereWidth = 74f, InventoryPillWidth = 86f;

        private List<string> pendingSectionToggle;
        private bool pendingSectionInclude;
        private Texture2D inventoryHoverImage;
        private string inventoryHoverCaption;
        private int inventoryHoverFrame = -10;
        private GUIStyle inventoryThumb, inventoryThumbSelected, inventoryHoverText;

        // 0 Character (body, face, hair), 1 Clothes, 2 Accessories, 3 Studio item.
        internal static int InventorySection(TextureProjectEntry e)
        {
            if ((e.ItemKey ?? "").StartsWith("studio-item:", StringComparison.Ordinal)) return 3;
            if (e.IsAccessory) return 2;
            if (e.IsCharacter) return 0;
            return 1;
        }

        // Where the garment sits on the character, shown in the same column for every row.
        internal static string InventoryWhere(TextureProjectEntry e)
        {
            switch (InventorySection(e))
            {
                case 2: return "Slot " + (e.ItemSlot + 1);
                case 0: return e.ItemSlot >= 0 ? "Hair" : "";
                case 1:
                    // A clothing part (a sailor collar, for example) is saved as "Top name / part name".
                    if ((e.Garment ?? "").Contains(" / ")) return "Top part";
                    return e.ItemSlot >= 0 && e.ItemSlot < WorkClothesCategories.Length ? WorkClothesCategories[e.ItemSlot] : "";
                default: return "";
            }
        }

        // Sections in a fixed order; inside each, by slot, then in saved order.
        internal static List<List<List<TextureProjectEntry>>> InventorySections(List<List<TextureProjectEntry>> groups)
        {
            var sections = new List<List<List<TextureProjectEntry>>>();
            for (int s = 0; s < InventorySectionNames.Length; s++) sections.Add(new List<List<TextureProjectEntry>>());
            foreach (var g in groups) if (g != null && g.Count > 0) sections[InventorySection(g[0])].Add(g);
            foreach (var list in sections)
            {
                var saved = new List<List<TextureProjectEntry>>(list);
                list.Sort(delegate(List<TextureProjectEntry> a, List<TextureProjectEntry> b)
                {
                    int c = a[0].ItemSlot.CompareTo(b[0].ItemSlot);
                    return c != 0 ? c : saved.IndexOf(a).CompareTo(saved.IndexOf(b));
                });
            }
            return sections;
        }

        private string GarmentShownState(List<TextureProjectEntry> entries, out bool excluded, out bool loadable, out bool mixed)
        {
            excluded = excludedGarments.Contains(GarmentGroupId(entries));
            loadable = false; mixed = false; string state = null;
            foreach (var e in entries)
            {
                string s; if (!inspectedStatus.TryGetValue(e.Key, out s)) s = "Unavailable";
                if (state == null) state = s; else if (s != state) mixed = true;
                List<Renderer> matches;
                if (inspectedMatches.TryGetValue(e.Key, out matches) && matches.Count > 0) loadable = true;
            }
            return excluded ? "Left out" : mixed ? "Check textures" : state;
        }

        private void ApplyPendingSectionToggle()
        {
            if (pendingSectionToggle == null) return;
            foreach (string id in pendingSectionToggle)
            {
                if (pendingSectionInclude) excludedGarments.Remove(id);
                else excludedGarments.Add(id);
            }
            pendingSectionToggle = null;
        }

        private void DrawInventorySections(UiTheme theme, bool current, string origin)
        {
            var sections = InventorySections(garmentGroups);
            for (int s = 0; s < sections.Count; s++)
            {
                var list = sections[s];
                if (list.Count == 0) continue;
                GUILayout.BeginVertical(theme.ProjectGarmentCard);
                DrawInventorySectionHeader(theme, s, list, current);
                for (int i = 0; i < list.Count; i++) DrawInventoryRow(theme, list[i], current, origin, i > 0);
                GUILayout.EndVertical();
            }
        }

        private static void InventoryLine(Color color)
        {
            Rect line = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            Color before = GUI.color; GUI.color = color;
            GUI.DrawTexture(line, Texture2D.whiteTexture);
            GUI.color = before;
        }

        private void DrawInventorySectionHeader(UiTheme theme, int section, List<List<TextureProjectEntry>> list, bool current)
        {
            int textures = 0, worn = 0, notWorn = 0, check = 0, leftOut = 0;
            var loadableIds = new List<string>(); bool allIn = true;
            foreach (var g in list)
            {
                textures += SharedTextures(g).Count;
                bool excluded, loadable, mixed;
                string shown = GarmentShownState(g, out excluded, out loadable, out mixed);
                if (loadable) { loadableIds.Add(GarmentGroupId(g)); if (excluded) allIn = false; }
                if (excluded) leftOut++;
                else if (shown == "Equipped") worn++;
                else if (shown == "Missing") notWorn++;
                else check++;
            }
            GUILayout.BeginHorizontal();
            if (!current)
            {
                bool before = GUI.enabled; GUI.enabled = before && loadableIds.Count > 0;
                bool on = loadableIds.Count > 0 && allIn;
                bool toggled = GUILayout.Toggle(on, new GUIContent("", loadableIds.Count > 0
                    ? "Tick or untick every " + InventorySectionNames[section].ToLowerInvariant() + " garment that can open. Unticked garments stay in the project and are skipped when opening."
                    : "Nothing in this group can open with the current target."), GUILayout.Width(20));
                // Applied at the next Layout event, like a single garment's checkbox.
                if (toggled != on && loadableIds.Count > 0) { pendingSectionToggle = loadableIds; pendingSectionInclude = !on; }
                GUI.enabled = before;
            }
            GUILayout.Label(InventorySectionNames[section], theme.ProjectStrong, GUILayout.ExpandWidth(false));
            GUILayout.Label(list.Count + (list.Count == 1 ? " item" : " items") + "  ·  " + textures + (textures == 1 ? " texture" : " textures"),
                theme.ProjectSmall, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            bool studio = studioItem != null;
            if (worn > 0) GUILayout.Label(worn + (studio ? " matched" : " worn"), theme.ProjectPillGood, GUILayout.ExpandWidth(false));
            if (check > 0) GUILayout.Label(check + " to check", theme.ProjectPillWarn, GUILayout.ExpandWidth(false));
            if (notWorn > 0) GUILayout.Label(notWorn + (studio ? " missing" : " not worn"), theme.ProjectPillMuted, GUILayout.ExpandWidth(false));
            if (leftOut > 0) GUILayout.Label(leftOut + " left out", theme.ProjectPillMuted, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
            InventoryLine(new Color(.16f, .24f, .35f, 1f));
        }

        private void PrepareInventoryStyles(UiTheme theme)
        {
            if (inventoryThumb != null) return;
            inventoryThumb = new GUIStyle(theme.ProjectChip);
            inventoryThumbSelected = new GUIStyle(theme.ProjectChipSelected);
            foreach (var style in new[] { inventoryThumb, inventoryThumbSelected })
            {
                style.padding = new RectOffset(32, 4, 2, 2);
                style.margin = new RectOffset(2, 2, 3, 3);
                style.fontSize = theme.ProjectSmall.fontSize;
                style.alignment = TextAnchor.MiddleLeft;
                style.wordWrap = false; style.clipping = TextClipping.Clip;
                style.fixedWidth = 0; style.fixedHeight = 0;
            }
            inventoryHoverText = new GUIStyle(theme.ProjectSmall) { wordWrap = true, alignment = TextAnchor.UpperLeft };
        }

        private void DrawInventoryRow(UiTheme theme, List<TextureProjectEntry> entries, bool current, string origin, bool divider)
        {
            PrepareInventoryStyles(theme);
            var first = entries[0];
            string id = GarmentGroupId(entries);
            bool excluded, loadable, mixed;
            string shownState = GarmentShownState(entries, out excluded, out loadable, out mixed);
            if (divider) InventoryLine(new Color(.10f, .15f, .23f, 1f));

            var textures = SharedTextures(entries);
            var labels = new Dictionary<string,int>(StringComparer.Ordinal);
            foreach (var parts in textures) { int n; labels.TryGetValue(parts[0].TextureLabel, out n); labels[parts[0].TextureLabel] = n + 1; }
            float fixedWidth = (current ? 0f : 24f) + InventoryWhereWidth + 8f + InventoryPillWidth + 8f;
            float room = Mathf.Max(120f, projectInspectorWidth - 70f - fixedWidth);
            int perRow = Mathf.Clamp(Mathf.FloorToInt((room - 110f) / (InventoryThumbWidth + 4f)), 1, Math.Max(1, textures.Count));
            int firstRow = Mathf.Min(perRow, textures.Count);
            float nameWidth = Mathf.Max(80f, room - firstRow * (InventoryThumbWidth + 4f) - 6f);

            // Not worn and left-out garments are dimmed so the ones that open stand out.
            Color before = GUI.color;
            if (excluded || shownState == "Missing") GUI.color = new Color(before.r, before.g, before.b, before.a * .6f);
            GUILayout.BeginHorizontal();
            if (!current)
            {
                bool wasEnabled = GUI.enabled; GUI.enabled = wasEnabled && loadable;
                bool include = GUILayout.Toggle(loadable && !excluded, new GUIContent("", loadable
                    ? "Ticked garments open with the project. Untick to leave this garment out this time: it stays closed in Work, including in the multi-mesh checklist, until you tick or choose it there yourself. Its saved textures stay in the project."
                    : "Nothing of this garment can open with the current target."), GUILayout.Width(20));
                if (loadable && include == excluded) pendingGarmentToggle = id;
                GUI.enabled = wasEnabled;
            }
            string where = InventoryWhere(first);
            if (where.Length > 0)
                GUILayout.Label(new GUIContent(where, first.IsAccessory ? "Accessory slot " + (first.ItemSlot + 1) + " on the character." :
                    where == "Hair" ? "A hair part of the character." : "Clothing slot: " + where + "."), theme.ChecklistSlotChip, GUILayout.Width(InventoryWhereWidth));
            else GUILayout.Space(InventoryWhereWidth + 6f);
            string garmentCard = "garment:" + id;
            bool selected = inventoryRemoval.Contains(garmentCard);
            bool ctrl = Event.current.control;
            if (GUILayout.Button(new GUIContent(first.Garment, current ? first.Garment : first.Garment + "\nSelect all saved edits in this garment. Ctrl-click to select several garment or texture cards for removal."),
                selected ? theme.ProjectChipSelected : theme.ProjectStrong, GUILayout.MaxWidth(nameWidth)) && !current)
                ToggleInventoryRemoval(garmentCard, ctrl);
            GUILayout.FlexibleSpace();
            for (int j = 0; j < firstRow; j++) DrawInventoryThumb(theme, textures[j], textures.Count, labels, current, mixed);
            GUILayout.Label(new GUIContent(shownState == "Check textures" ? "Check textures" : StateLabel(shownState),
                shownState == "Check textures" ? "Its saved textures are in different states. Point at each texture to see its own." : StateHint(shownState)),
                excluded ? theme.ProjectPillMuted : mixed ? theme.ProjectPillWarn : StateStyle(theme, shownState), GUILayout.Width(InventoryPillWidth));
            GUILayout.EndHorizontal();
            // More textures than fit on the row continue below it, under the first ones.
            for (int i = firstRow; i < textures.Count; i += perRow)
            {
                GUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                for (int j = i; j < Mathf.Min(textures.Count, i + perRow); j++) DrawInventoryThumb(theme, textures[j], textures.Count, labels, current, mixed);
                GUILayout.Space(InventoryPillWidth + 4f);
                GUILayout.EndHorizontal();
            }
            GUI.color = before;
            var noted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in entries) DrawEntryNotes(theme, e, current, excluded, origin, noted.Add(TextureKey(e)));
        }

        private void DrawInventoryThumb(UiTheme theme, List<TextureProjectEntry> parts, int textureCount, Dictionary<string,int> labels, bool current, bool mixed)
        {
            var e = parts[0];
            bool opens; string state = SharedState(parts, out opens) ?? "Unavailable";
            string layers = e.LayerCount + (e.LayerCount == 1 ? " layer" : " layers");
            // One texture: its layers. Several: what tells them apart, then the layer count.
            string text = textureCount == 1 ? layers :
                (labels[e.TextureLabel] > 1 ? e.Mesh : e.TextureLabel) + " · " + e.LayerCount;
            string originName; inspectedOrigins.TryGetValue(e.Key, out originName);
            var lines = new List<string>();
            foreach (var part in parts)
            {
                string partState; inspectedStatus.TryGetValue(part.Key, out partState);
                lines.Add("Part " + part.Mesh + "  ·  material slot " + (part.Slot + 1) + "  ·  " + part.Material + (mixed ? "  ·  " + StateLabel(partState) : ""));
            }
            string hint = e.Garment + " → " + e.TextureLabel + "  ·  " + layers + (mixed ? "  ·  " + StateLabel(state) : "") +
                (parts.Count > 1 ? "\nOne painted texture used by " + parts.Count + " parts of this garment:" : "") +
                "\n" + String.Join("\n", lines.ToArray()) + (String.IsNullOrEmpty(originName) ? "" : "\nMade for " + originName) +
                (current ? "" : "\nClick to select this texture for Remove selected. Ctrl-click to select several cards" + (parts.Count > 1 ? " (all its parts)." : "."));
            string textureCard = TextureKey(e);
            bool selected = inventoryRemoval.Contains(textureCard);
            bool ctrl = Event.current.control;
            if (GUILayout.Button(new GUIContent(text, hint), selected ? inventoryThumbSelected : inventoryThumb,
                GUILayout.Width(InventoryThumbWidth), GUILayout.Height(InventoryThumbHeight)) && !current)
                ToggleInventoryRemoval(textureCard, ctrl);
            if (Event.current.type != EventType.Repaint) return;
            Rect chip = GUILayoutUtility.GetLastRect();
            Rect box = new Rect(chip.x + 3f, chip.y + 3f, chip.height - 6f, chip.height - 6f);
            Color before = GUI.color;
            GUI.color = new Color(.05f, .08f, .13f, before.a); GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = before;
            var preview = ProjectPreview(inspected, e);
            if (preview) GUI.DrawTexture(box, preview, ScaleMode.ScaleToFit, true);
            else ScaledWindowControls.Label(box, "—", theme.ProjectSmall);
            if (preview && chip.Contains(Event.current.mousePosition))
            {
                inventoryHoverImage = preview;
                inventoryHoverCaption = e.Garment + "  ·  " + e.TextureLabel + "  ·  " + layers +
                    (preview.width < InventoryPreviewSide && preview.height < InventoryPreviewSide ? "\nSaved before 0.50.152. Save this texture again for a sharper preview." : "");
                inventoryHoverFrame = Time.frameCount;
            }
        }

        // Called by the window after its content, in window coordinates, so the preview is drawn on top.
        internal void DrawInventoryHoverPreview(UiTheme theme, Rect window)
        {
            if (Event.current.type != EventType.Repaint || inventoryHoverFrame != Time.frameCount || !inventoryHoverImage) return;
            PrepareInventoryStyles(theme);
            float side = InventoryPreviewSide;
            float captionHeight = inventoryHoverText.CalcHeight(new GUIContent(inventoryHoverCaption), side) + 4f;
            Vector2 m = Event.current.mousePosition;
            // Left of the pointer (the thumbnails sit at the right edge of the inspector), right if there is no room.
            Rect card = new Rect(m.x - 18f - (side + 12f), m.y - (side + captionHeight + 14f) * .5f, side + 12f, side + captionHeight + 14f);
            if (card.x < window.x + 4f) card.x = m.x + 18f;
            card.y = Mathf.Clamp(card.y, window.y + 4f, Mathf.Max(window.y + 4f, window.yMax - card.height - 4f));
            GUI.Box(card, GUIContent.none, theme.ProjectGarmentCard);
            Rect image = new Rect(card.x + 6f, card.y + 6f, side, side);
            Color before = GUI.color;
            GUI.color = new Color(.05f, .08f, .13f, 1f); GUI.DrawTexture(image, Texture2D.whiteTexture);
            GUI.color = before;
            GUI.DrawTexture(image, inventoryHoverImage, ScaleMode.ScaleToFit, true);
            GUI.Label(new Rect(card.x + 6f, image.yMax + 4f, side, captionHeight), inventoryHoverCaption, inventoryHoverText);
        }
    }
}
