using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.109): F and V step the active layer up and down the stack, with the layer's
    // name shown at the bottom centre of the game screen. In multimesh painting with Link layer
    // creation and deletion on, they step through linked layers that have a match on another
    // checked texture, and activate the matching layer on every checked texture.
    // Also: a Linked # label counts only while another layer of its group is left in the project.
    internal sealed partial class TexturePaintingPanel
    {
        private string layerToastName, layerToastDetail;
        private bool successToast;
        private static readonly Color SuccessToastColor = new Color(.50f, .88f, .65f, 1f);
        private float layerToastTime = -100f;
        private GUIStyle layerToastTitle, layerToastSmall;
        private const float LayerToastHold = 1.6f, LayerToastFade = .4f;

        // ------------------------------------------------------------------ linked liveness

        private int linkedHoldersFrame = -1;
        private readonly Dictionary<string, int> linkedHolders = new Dictionary<string, int>(StringComparer.Ordinal);

        // How many textures in the project hold a layer of this group: open stacks (unsaved edits
        // included; meshes sharing a texture count once) plus closed or unequipped project entries.
        private int LinkedLayerHolders(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return 0;
            if (linkedHoldersFrame != Time.frameCount) { linkedHolders.Clear(); linkedHoldersFrame = Time.frameCount; }
            int count;
            if (linkedHolders.TryGetValue(groupId, out count)) return count;
            var docs = new HashSet<TexturePaintDocument>();
            if (document != null && document.LinkedLayerIndex(groupId) >= 0) docs.Add(document);
            foreach (var record in namedTextures.Values)
                if (!record.CleanupHidden && record.Edit.Document != null && record.Edit.Document.LinkedLayerIndex(groupId) >= 0)
                    docs.Add(record.Edit.Document);
            count = docs.Count;
            if (activeProject != null)
            {
                Guid id;
                try { id = new Guid(groupId); } catch (FormatException) { id = Guid.Empty; }
                if (id != Guid.Empty)
                    foreach (var entry in activeProject.Entries)
                    {
                        if (!entry.HasLayerLinks || namedTextures.ContainsKey(entry.Key) || removedEmptyKeys.Contains(entry.Key) ||
                            replacedProjectKeys.ContainsValue(entry.Key)) continue;
                        foreach (var link in entry.LayerLinks)
                            if (link.Id == id) { count++; break; }
                    }
            }
            linkedHolders[groupId] = count;
            return count;
        }

        // The label and linked behaviour apply only while another layer of the group still exists.
        // The group id itself is kept, so Undo that brings a peer back also brings the label back.
        private bool LinkLive(TexturePaintLayer layer)
        {
            return layer != null && !string.IsNullOrEmpty(layer.LinkGroupId) && LinkedLayerHolders(layer.LinkGroupId) >= 2;
        }

        // ------------------------------------------------------------------ F / V

        private static bool SwitchableLayer(TexturePaintLayer layer)
        {
            return layer != null && !layer.IsOriginal && !layer.IsMask;
        }

        // step +1 = up (F), -1 = down (V). The stack is stored bottom first.
        private void SwitchLayerByKey(int step)
        {
            if (document == null) return;
            if (PaintAcrossCheckedMeshes && LinkingCheckedLayers) { SwitchLinkedLayer(step); return; }
            var order = new List<int>();
            for (int i = 0; i < document.Layers.Count; i++) if (SwitchableLayer(document.Layers[i])) order.Add(i);
            if (order.Count == 0) { ShowLayerToast("No painting layers", "Add a layer first"); return; }
            int current = document.ActiveLayer;
            if (current >= 0 && current < document.Layers.Count && document.Layers[current].IsMask) current--;
            int at = order.IndexOf(current);
            if (at < 0) at = step > 0 ? -1 : order.Count;
            int next = Mathf.Clamp(at + step, 0, order.Count - 1);
            ActivateLayerAt(document, order[next]);
            ShowLayerToast(document.Layers[order[next]].Name, PositionText(next, order.Count));
        }

        private void SwitchLinkedLayer(int step)
        {
            var docs = new List<TexturePaintDocument>();
            int slotsTotal = 0;
            foreach (var item in multiTargets)
            {
                if (item.Property != MultiProperty || item.Document == null || item.Document.Property != MultiProperty) continue;
                if (!MultiTargetCurrent(item) || !WorkChecklistChecked(item.Renderer, item.Slot)) continue;
                slotsTotal++;
                if (!docs.Contains(item.Document)) docs.Add(item.Document);
            }
            var order = new List<int>();
            for (int i = 0; i < document.Layers.Count; i++)
            {
                var layer = document.Layers[i];
                if (!SwitchableLayer(layer) || string.IsNullOrEmpty(layer.LinkGroupId)) continue;
                foreach (var doc in docs)
                    if (doc != document && doc.LinkedLayerIndex(layer.LinkGroupId) >= 0) { order.Add(i); break; }
            }
            if (order.Count == 0) { ShowLayerToast("No linked layers", "None of this texture's linked layers has a match on another checked mesh"); return; }
            int current = document.ActiveLayer;
            if (current >= 0 && current < document.Layers.Count && document.Layers[current].IsMask) current--;
            int at = order.IndexOf(current);
            if (at < 0) at = step > 0 ? -1 : order.Count;
            int next = Mathf.Clamp(at + step, 0, order.Count - 1);
            var chosen = document.Layers[order[next]];
            string id = chosen.LinkGroupId;
            int meshes = 0;
            foreach (var item in multiTargets)
            {
                if (item.Property != MultiProperty || item.Document == null || item.Document.Property != MultiProperty) continue;
                if (!MultiTargetCurrent(item) || !WorkChecklistChecked(item.Renderer, item.Slot)) continue;
                if (item.Document.LinkedLayerIndex(id) >= 0) meshes++;
            }
            foreach (var doc in docs)
            {
                int index = doc.LinkedLayerIndex(id);
                if (index >= 0) ActivateLayerAt(doc, index);
            }
            ShowLayerToast(chosen.Name, "Linked #" + chosen.LinkGroupNumber + " · on " + meshes + (meshes == 1 ? " mesh · " : " meshes · ") + PositionText(next, order.Count));
        }

        // The same as clicking the layer's row.
        private void ActivateLayerAt(TexturePaintDocument doc, int index)
        {
            if (doc == null || index < 0 || index >= doc.Layers.Count) return;
            doc.EndStroke();
            doc.ActiveLayer = index;
            if (doc.Companion != null && index < doc.Companion.Layers.Count) doc.Companion.ActiveLayer = index;
            if (doc == document) { rename = doc.Layers[index].Name; layerRenaming = false; }
        }

        // Counted from the top, as the Layers list shows them.
        private static string PositionText(int indexBottomFirst, int count)
        {
            int fromTop = count - indexBottomFirst;
            string edge = count < 2 ? "" : fromTop == 1 ? " · top" : fromTop == count ? " · bottom" : "";
            return fromTop + " of " + count + edge;
        }

        private void ShowLayerToast(string name, string detail)
        {
            successToast = false;
            layerToastName = string.IsNullOrEmpty(name) ? "Layer" : name;
            layerToastDetail = detail;
            layerToastTime = Time.realtimeSinceStartup;
        }

        private void ClearSuccessToast()
        {
            if (!successToast) return;
            layerToastName = null;
            successToast = false;
        }

        private void ShowSuccessToast(string detail)
        {
            ShowLayerToast("Success", detail);
            successToast = true;
        }

        // Drawn by the plugin after its windows, in screen coordinates.
        internal void DrawLayerSwitchToast(UiTheme theme)
        {
            if (Event.current.type != EventType.Repaint || layerToastName == null) return;
            float age = Time.realtimeSinceStartup - layerToastTime;
            if (age < 0f || age > LayerToastHold + LayerToastFade || !InProjectWork) return;
            float alpha = age <= LayerToastHold ? 1f : 1f - (age - LayerToastHold) / LayerToastFade;
            if (layerToastTitle == null)
            {
                layerToastTitle = new GUIStyle(theme.Skin.label) { fontSize = 20, alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Clip };
                layerToastSmall = new GUIStyle(theme.Skin.label) { fontSize = 12, alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Clip };
                layerToastSmall.normal.textColor = new Color(.62f, .69f, .80f, 1f);
            }
            var title = new GUIContent(layerToastName);
            var small = new GUIContent(layerToastDetail ?? "");
            float width = Mathf.Min(Screen.width - 32f, Mathf.Max(220f, Mathf.Max(layerToastTitle.CalcSize(title).x, layerToastSmall.CalcSize(small).x) + 40f));
            float height = string.IsNullOrEmpty(layerToastDetail) ? 44f : 62f;
            var box = new Rect(Mathf.Round((Screen.width - width) / 2f), Screen.height - 56f - height, width, height);
            Color before = GUI.color;
            GUI.color = new Color(.04f, .07f, .11f, .92f * alpha);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            Color accent = successToast ? SuccessToastColor : theme.Accent; accent.a = alpha;
            DrawFrame(box, 1f, accent);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            layerToastTitle.normal.textColor = successToast ? SuccessToastColor : Color.white;
            GUI.Label(new Rect(box.x + 12f, box.y + 6f, box.width - 24f, 30f), title, layerToastTitle);
            if (!string.IsNullOrEmpty(layerToastDetail))
                GUI.Label(new Rect(box.x + 12f, box.y + 36f, box.width - 24f, 18f), small, layerToastSmall);
            GUI.color = before;
        }
    }
}
