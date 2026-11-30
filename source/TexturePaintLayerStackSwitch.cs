using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.113 design, 0.50.114): arrows beside "Layer stack, top first" step through the
    // layer stacks of the checked meshes in multimesh editing. Meshes that share a texture share one
    // stack, so the arrows go texture by texture. An arrow opens that texture (the same as choosing
    // the mesh), keeps each texture's own active layer, and selects the linked partner of the layer
    // you were on when that texture has it. The switch runs on the next frame, outside the GUI event.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class LayerStackEntry
        {
            internal TexturePaintDocument Document;
            internal int TargetIndex;
            internal string Material = "";
            internal readonly List<string> Meshes = new List<string>();
            // By Claude (0.50.115): one entry per garment (not per mesh) whose meshes use this texture.
            internal readonly List<object> GarmentKeys = new List<object>();
            internal readonly List<string> GarmentNames = new List<string>(), GarmentCategories = new List<string>();
        }

        // By Claude (0.50.115): the garment a mesh belongs to, like the 2D view caption.
        private void AddStackGarment(LayerStackEntry entry, Renderer piece)
        {
            if (!piece) return;
            var item = WorkItemFor(piece);
            object key; string name, category;
            if (item != null) { key = item; name = item.AccessorySlot >= 0 ? PartLabel(item) : item.Name; category = item.Category; }
            else
            {
                var owner = ProjectOwner(piece);
                name = owner == null ? piece.name : ProjectLabels.Display(owner.Name);
                category = "Other"; key = name;
            }
            if (entry.GarmentKeys.Contains(key)) return;
            entry.GarmentKeys.Add(key); entry.GarmentNames.Add(name); entry.GarmentCategories.Add(category);
        }

        // Garment names; a name used by two garments gets its category, e.g. "Loafers (Indoor Shoes)".
        private static string StackGarments(LayerStackEntry entry)
        {
            var parts = new List<string>();
            for (int i = 0; i < entry.GarmentNames.Count; i++)
            {
                string name = entry.GarmentNames[i];
                bool twice = entry.GarmentNames.FindAll(n => n == name).Count > 1;
                parts.Add(twice ? name + " (" + entry.GarmentCategories[i] + ")" : name);
            }
            return string.Join(", ", parts.ToArray());
        }

        // As many mesh names as fit; the rest are counted.
        internal static string FitStackNames(List<string> names, float width, Func<string, float> measure)
        {
            if (names.Count == 0) return "";
            for (int shown = names.Count; shown >= 1; shown--)
            {
                string text = string.Join(", ", names.GetRange(0, shown).ToArray()) + (shown < names.Count ? " +" + (names.Count - shown) + " more" : "");
                if (shown == 1 || measure(text) <= width) return text;
            }
            return names[0];
        }

        private LayerStackEntry singleStack;
        private int singleStackFrame = -1;

        // Single-mesh painting: the texture being painted, for the same header.
        private LayerStackEntry CurrentLayerStack()
        {
            if (singleStackFrame == Time.frameCount) return singleStack;
            singleStackFrame = Time.frameCount;
            singleStack = null;
            if (!target || document == null) return null;
            singleStack = new LayerStackEntry { Document = document, TargetIndex = -1, Material = CleanMultiMaterialName(PaintingMaterialName()) };
            singleStack.Meshes.Add(target.name + (slot > 0 ? " (slot " + (slot + 1) + ")" : ""));
            AddStackGarment(singleStack, target);
            return singleStack;
        }

        private readonly List<LayerStackEntry> layerStacks = new List<LayerStackEntry>();
        private int layerStacksFrame = -1;
        private int pendingStackStep;

        // The checked textures, in checklist order, one entry per texture.
        private List<LayerStackEntry> CheckedLayerStacks()
        {
            if (layerStacksFrame == Time.frameCount) return layerStacks;
            layerStacksFrame = Time.frameCount;
            layerStacks.Clear();
            if (!MultiMeshPainting) return layerStacks;
            for (int i = 0; i < multiTargets.Count; i++)
            {
                var item = multiTargets[i];
                if (item.Document == null || !item.Renderer || item.Property != MultiProperty) continue;
                if (!WorkChecklistChecked(item.Renderer, item.Slot) || !MultiTargetCurrent(item)) continue;
                LayerStackEntry entry = null;
                foreach (var e in layerStacks) if (e.Document == item.Document) { entry = e; break; }
                if (entry == null)
                {
                    entry = new LayerStackEntry { Document = item.Document, TargetIndex = i, Material = item.Original ? CleanMultiMaterialName(item.Original.name) : "" };
                    layerStacks.Add(entry);
                }
                string name = item.Renderer.name + (item.Slot > 0 ? " (slot " + (item.Slot + 1) + ")" : "");
                if (!entry.Meshes.Contains(name)) entry.Meshes.Add(name);
                AddStackGarment(entry, item.Renderer); // By Claude (0.50.115)
            }
            return layerStacks;
        }

        private static string StackMeshes(LayerStackEntry entry)
        {
            int n = entry.Meshes.Count;
            if (n == 0) return "Texture";
            if (n <= 2) return string.Join(", ", entry.Meshes.ToArray());
            return entry.Meshes[0] + ", " + entry.Meshes[1] + " +" + (n - 2) + " more";
        }

        private static int PaintingLayerCount(TexturePaintDocument doc)
        {
            int count = 0;
            foreach (var layer in doc.Layers) if (!layer.IsOriginal && !layer.IsMask) count++;
            return count;
        }

        private static string StackSummary(LayerStackEntry entry)
        {
            int layers = PaintingLayerCount(entry.Document);
            return StackMeshes(entry) + ", " + layers + (layers == 1 ? " layer" : " layers");
        }

        // The link of the layer being worked on (the owner layer while its mask is painted).
        private string ActiveLinkGroup()
        {
            if (document == null || document.Layers.Count == 0) return null;
            int owner = document.OwnerIndex(document.ActiveLayer);
            if (owner < 0 || owner >= document.Layers.Count) return null;
            string id = document.Layers[owner].LinkGroupId;
            return string.IsNullOrEmpty(id) ? null : id;
        }

        private void TickLayerStackSwitch()
        {
            int step = pendingStackStep;
            pendingStackStep = 0;
            if (step == 0 || !active || !InProjectWork || Busy || gesture || HasPendingConfirmation || !MultiMeshPainting) return;
            Attempt(delegate { SwitchLayerStack(step); });
        }

        private void SwitchLayerStack(int step)
        {
            layerStacksFrame = -1;
            var stacks = CheckedLayerStacks();
            if (stacks.Count < 2) return;
            int at = -1;
            for (int i = 0; i < stacks.Count; i++) if (stacks[i].Document == document) at = i;
            int next = at < 0 ? (step > 0 ? 0 : stacks.Count - 1) : ((at + step) % stacks.Count + stacks.Count) % stacks.Count;
            var chosen = stacks[next];
            int total = stacks.Count;
            string link = ActiveLinkGroup();
            SelectMultiPreview(chosen.TargetIndex);
            if (document != chosen.Document) return;
            emptyViewReason = null;
            SyncWorkBrowserTo2D(target, slot);
            ResumeSelectedMaterial();
            string partner = "";
            if (link != null)
            {
                int index = document.LinkedLayerIndex(link);
                if (index >= 0) { ActivateLayerAt(document, index); partner = " (linked partner)"; }
            }
            layerStacksFrame = -1;
            StartStackFlash(document); // By Claude (0.50.116): show where the arrow went
            ShowLayerToast(StackMeshes(chosen), "Texture " + (next + 1) + " of " + total + " · " + document.Layers[document.OwnerIndex(document.ActiveLayer)].Name + partner);
        }

        // Replaces the old "Layer stack, top first" caption. By Claude (0.50.115): the caption text is gone;
        // the mesh names use the space and the garments' icons sit on the right, also in single-mesh painting.
        private void DrawLayerStackHeader(UiTheme theme)
        {
            const string stackTip = "This texture's layer stack, top first: the top layer covers the ones below it. Click a layer's name to work on it; the eye shows or hides it and the lock protects it.";
            var stacks = MultiMeshPainting ? CheckedLayerStacks() : null;
            bool cycle = stacks != null && stacks.Count > 1;
            int at = -1;
            if (stacks != null) for (int i = 0; i < stacks.Count; i++) if (stacks[i].Document == document) at = i;
            // By Claude (0.50.128): a checked mesh's Color mask or skin overlay is painted on that mesh only, so
            // it is not among the checked textures. Show its own stack instead of "not one of the checked meshes".
            bool ownOnly = at < 0 && MultiMeshPainting && document != null && target && mode != multiMode && WorkChecklistChecked(target, slot);
            LayerStackEntry shown = at >= 0 ? stacks[at] : !MultiMeshPainting || ownOnly ? CurrentLayerStack() : null;
            bool ready = cycle && !Busy && !gesture && !HasPendingConfirmation;
            string offTip = MultiMeshPainting
                ? "Check meshes that use two or more different textures to switch between their layer stacks here."
                : "When you paint several meshes at once, these arrows switch between the checked meshes' layer stacks.";
            LayerStackEntry previous = cycle ? stacks[at < 0 ? stacks.Count - 1 : (at - 1 + stacks.Count) % stacks.Count] : null;
            LayerStackEntry following = cycle ? stacks[at < 0 ? 0 : (at + 1) % stacks.Count] : null;
            float height = cycle ? 44f : 36f;
            int icons = shown == null ? 0 : Math.Min(3, shown.GarmentCategories.Count);
            bool moreIcons = shown != null && shown.GarmentCategories.Count > 3;

            GUILayout.BeginHorizontal();
            bool before = GUI.enabled;
            GUI.enabled = before && ready;
            if (GUILayout.Button(new GUIContent(theme.IconStackPrevious, cycle ? "Previous: " + StackSummary(previous) + ". Opens its texture in 2D; the layer you were on stays selected there if it is linked." : offTip),
                theme.LayerStackArrow, GUILayout.Width(34), GUILayout.Height(height)) && ready) pendingStackStep = -1;
            GUI.enabled = before;

            GUILayout.BeginHorizontal(cycle ? theme.LayerStackLabelOn : theme.LayerStackLabel, GUILayout.Height(height));
            GUILayout.BeginVertical();
            if (shown == null)
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label(new GUIContent(cycle ? "This texture is not one of the checked meshes · " + stacks.Count + " checked textures" : "Layer stack, top first", stackTip), theme.LayerStackTitleMuted);
                GUILayout.FlexibleSpace();
            }
            else
            {
                string tip = stackTip + (cycle ? " The arrows switch between the layer stacks of the checked meshes, one texture at a time." : "") +
                    " Meshes using this texture: " + string.Join(", ", shown.Meshes.ToArray()) + ".";
                float width = layersWidth - 2 * 38f - icons * 30f - (moreIcons ? 26f : 0f) - 24f;
                GUIStyle titleStyle = theme.LayerStackTitle;
                string title = FitStackNames(shown.Meshes, width, text => titleStyle.CalcSize(new GUIContent(text)).x);
                string garments = StackGarments(shown);
                string detail = (garments.Length > 0 ? garments : "Material: " + (shown.Material.Length > 0 ? shown.Material : "unnamed")) +
                    (shown.Meshes.Count > 1 ? " · these meshes share this texture" : "") + (cycle && at >= 0 ? " · " + (at + 1) + " of " + stacks.Count : "");
                if (ownOnly)
                {
                    detail = OwnOnlyStackDetail(PropertyLabel(document.Property), Modes[multiMode]);
                    tip += " " + detail + ". The arrows go to the checked textures.";
                }
                if (!cycle) GUILayout.FlexibleSpace();
                GUILayout.Label(new GUIContent(title, tip), titleStyle);
                GUILayout.Label(new GUIContent(detail, tip), theme.LayerStackDetail);
                if (cycle && stacks.Count <= 12) DrawStackDots(stacks.Count, at, theme);
                if (!cycle) GUILayout.FlexibleSpace();
            }
            GUILayout.EndVertical();
            if (icons > 0)
            {
                GUILayout.BeginVertical(GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                GUILayout.BeginHorizontal();
                for (int i = 0; i < icons; i++)
                    GUILayout.Label(new GUIContent(theme.WardrobeIcon(shown.GarmentCategories[i]), shown.GarmentNames[i] + ": this texture belongs to it. The icon matches its category in Painting targets."),
                        theme.LayerStackIcon, GUILayout.Width(26), GUILayout.Height(26));
                if (moreIcons)
                {
                    var rest = shown.GarmentNames.GetRange(3, shown.GarmentNames.Count - 3);
                    GUILayout.Label(new GUIContent("+" + rest.Count, "Also: " + string.Join(", ", rest.ToArray()) + "."), theme.LayerStackDetail, GUILayout.Width(22), GUILayout.Height(26));
                }
                GUILayout.EndHorizontal();
                GUILayout.FlexibleSpace();
                GUILayout.EndVertical();
            }
            GUILayout.EndHorizontal();
            NoteStackHeaderHover(GUILayout.GetLastRect(), shown == null ? null : shown.Document); // By Claude (0.50.116): green light on the model

            GUI.enabled = before && ready;
            if (GUILayout.Button(new GUIContent(theme.IconStackNext, cycle ? "Next: " + StackSummary(following) + ". Opens its texture in 2D; the layer you were on stays selected there if it is linked." : offTip),
                theme.LayerStackArrow, GUILayout.Width(34), GUILayout.Height(height)) && ready) pendingStackStep = 1;
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        // By Claude (0.50.128)
        internal static string OwnOnlyStackDetail(string shownLabel, string groupLabel)
        {
            return shownLabel + " is painted on this mesh only · the checked meshes paint their " + groupLabel;
        }

        private void DrawStackDots(int count, int current, UiTheme theme)
        {
            Rect row = GUILayout.GetRect(10f, 7f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            const float size = 5f, gap = 5f;
            float width = count * size + (count - 1) * gap, x = row.x + Mathf.Round((row.width - width) / 2f);
            Color before = GUI.color;
            for (int i = 0; i < count; i++)
            {
                GUI.color = i == current ? UiTheme.LayerStackOrange : new Color(.29f, .33f, .40f, 1f);
                GUI.DrawTexture(new Rect(x + i * (size + gap), row.y + 1, size, size), Texture2D.whiteTexture);
            }
            GUI.color = before;
        }
    }
}
