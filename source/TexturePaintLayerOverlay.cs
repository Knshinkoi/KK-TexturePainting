using System;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {

        private string CurrentOverlayKey()
        {
            CheckProjectIdle();
            if (document != null && !document.InStroke && Empty2DViewMessage == null)
                foreach (var row in ProjectExportRows())
                    if (row.Current && !row.Linked) return row.Key;
            throw new IOException("Choose a texture from an equipped item in 2D first.");
        }

        private void RequestLayerOverlayExport()
        {
            string key = CurrentOverlayKey();
            string stem = Path.GetFileNameWithoutExtension(ProjectExportNames()[key]);
            if (stem.Length > 112) stem = stem.Substring(0, 112);
            var plan = TextureProjectPngFiles.Plan(TextureProjectStore.EnsureExportFolder(activeProject),
                new string[] { stem + "_overlay.png" });
            var project = activeProject;
            // Keep only a weak reference while the confirmation is open.
            var origin = new WeakReference(document);
            long revision = document.GpuRevision;
            Action<bool> write = delegate(bool keepBoth)
            {
                if (project != activeProject || key != CurrentOverlayKey() ||
                    !ReferenceEquals(origin.Target, document) || revision != document.GpuRevision)
                    throw new IOException("The displayed texture or its layers changed. Export the overlay again.");
                string[] paths = TextureProjectPngFiles.Write(plan, keepBoth, delegate(int i) { return EncodeLayerOverlay(); });
                lastExport = paths[0];
                browserNote = "Exported the visible layers as an overlay to " + lastExport + ".";
                Message(browserNote);
            };
            if (plan.CollisionCount == 0) { write(false); return; }
            AskProject("Overlay PNG already exists", "Keep both adds a number to the new copy. Replace overwrites the existing overlay.",
                "Keep both", delegate { write(true); }, "Replace existing PNG", delegate { write(false); });
        }

        private byte[] EncodeLayerOverlay()
        {
            EnsureWorkspaceGrowth((long)document.Width * document.Height * 16);
            byte[] rgba = document.RenderLayerOverlay();
            Texture2D scratch = null;
            try
            {
                scratch = new Texture2D(document.Width, document.Height, TextureFormat.RGBA32, false, false);
                scratch.hideFlags = HideFlags.HideAndDontSave;
                scratch.LoadRawTextureData(rgba);
                scratch.Apply(false, false);
                var png = scratch.EncodeToPNG();
                if (png == null || png.Length == 0) throw new IOException("Unity could not encode the overlay PNG.");
                return png;
            }
            finally { if (scratch) UnityEngine.Object.Destroy(scratch); }
        }
    }
}
