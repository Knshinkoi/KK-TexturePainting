using System.Collections.Generic;
using System.Globalization;
using Studio;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private OCIItem studioItem;
        private ProjectItem studioOwner;
        private Transform PaintRoot { get { return character ? character.transform : studioItem != null && studioItem.objectItem ? studioItem.objectItem.transform : null; } }

        private bool OwnsPaintTransform(Transform node)
        {
            Transform root = PaintRoot;
            if (!root || !node || !node.IsChildOf(root)) return false;
            if (studioItem == null) return true;
            // Studio parents independent scene objects under the prop. Their meshes belong to their own project.
            foreach (var child in studioItem.itemInfo.child)
            {
                ObjectCtrlInfo ctrl;
                if (!Studio.Studio.Instance.dicObjectCtrl.TryGetValue(child.dicKey, out ctrl)) continue;
                var item = ctrl as OCIItem;
                if (item != null && item.objectItem && node.IsChildOf(item.objectItem.transform)) return false;
                var folder = ctrl as OCIFolder;
                if (folder != null && folder.objectItem && node.IsChildOf(folder.objectItem.transform)) return false;
                var actor = ctrl as OCIChar;
                if (actor != null && actor.charInfo && node.IsChildOf(actor.charInfo.transform)) return false;
                if (ctrl.guideObject && ctrl.guideObject.transformTarget && node.IsChildOf(ctrl.guideObject.transformTarget)) return false;
            }
            return true;
        }

        private ProjectItem DescribeStudioItem()
        {
            var id = studioItem.itemInfo;
            Dictionary<int, Dictionary<int, Info.ItemLoadInfo>> categories;
            Dictionary<int, Info.ItemLoadInfo> entries;
            Info.ItemLoadInfo asset;
            string key = null, label = studioItem.objectItem.name;
            if (Info.Instance.dicItemLoadInfo.TryGetValue(id.group, out categories) && categories.TryGetValue(id.category, out entries) &&
                entries.TryGetValue(id.no, out asset) && asset != null)
            {
                if (!string.IsNullOrEmpty(asset.name)) label = asset.name;
                if (!string.IsNullOrEmpty(asset.bundlePath) && !string.IsNullOrEmpty(asset.fileName))
                    key = ProjectKey(asset.manifest, asset.bundlePath, asset.fileName);
            }
            if (key == null) key = string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}", id.group, id.category, id.no);
            return new ProjectItem { Root = PaintRoot, Slot = -1, Name = label, Key = "studio-item:" + key };
        }

        private void RefreshStudioItemTargets()
        {
            if (!PaintRoot) return;
            studioOwner = DescribeStudioItem();
            foreach (var renderer in PaintRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || !OwnsPaintTransform(renderer.transform) ||
                    IsProjectGuide(renderer, PaintRoot)) continue;
                var mesh = ClothingUvController.MeshForRenderer(renderer);
                if (!mesh || mesh.vertexCount == 0) continue;
                int materialCount = renderer.sharedMaterials.Length;
                if (materialCount > 0)
                    targets.Add(new Target { Renderer = renderer, Name = renderer.name, MaterialCount = materialCount });
            }
            targets.Sort((a,b) => System.StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name));
        }

        internal void ResolveStudioSelection(ref ChaControl selected, ref OCIItem item)
        {
            // Keep item projects attached to the instance chosen when opened, including while the user selects another prop.
            // Even deleting the active prop leaves the layered documents available to save and close.
            if (ProjectOpen && studioItem != null)
            {
                selected = character;
                item = studioItem;
                NoteStudioSelection(null, null);
                return;
            }
            // By Claude (0.50.226): a character project stays on its own character object (also after it is
            // deleted, until the user saves or discards), whoever is selected; the Work tab shows who that is.
            if (PinsStudioCharacter)
            {
                NoteStudioSelection(selected, item);
                selected = character;
                item = null;
                return;
            }
            NoteStudioSelection(null, null);
        }
    }
}
