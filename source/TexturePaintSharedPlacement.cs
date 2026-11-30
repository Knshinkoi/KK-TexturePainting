using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.111): placing an image (and Transform) in multimesh painting when every checked
    // mesh, for the map being painted, uses the texture shown in 2D: one texture, one new layer.
    // Crop to mesh UVs and Only inside the selection then use all of those checked meshes.
    // By Claude (0.50.126): checked meshes on other textures no longer block it (user rule): the image
    // or the transform goes on the texture shown in 2D, the checked meshes sharing it show it too, and
    // the other checked targets are not touched.
    internal sealed partial class TexturePaintingPanel
    {
        // Why the checklist stops Image file or Transform now, or null when it allows them.
        private string SharedPlacementBlock
        {
            get
            {
                if (!PaintAcrossCheckedMeshes || document == null) return null;
                bool sameType = document.Property == MultiProperty, prepared = true, shown = false;
                if (sameType)
                    foreach (var item in multiTargets)
                    {
                        if (item.Property != MultiProperty || !WorkChecklistChecked(item.Renderer, item.Slot)) continue;
                        if (item.Document == null || !MultiTargetCurrent(item)) prepared = false;
                        else if (item.Document == document) shown = true;
                    }
                return PlacementBlockReason(sameType, prepared, shown, PropertyLabel(document.Property), Modes[multiMode]);
            }
        }

        private bool CheckedMeshesAllowPlacement { get { return SharedPlacementBlock == null; } }

        internal static string PlacementBlockReason(bool sameType, bool prepared, bool shownChecked, string shownLabel, string groupLabel)
        {
            if (!sameType)
                return "While painting several meshes, Image file and Transform work on the texture the checked meshes paint (" + groupLabel +
                    "). Show one of those in the 2D view, or turn off Paint across multiple meshes, to use them on the " + shownLabel + ".";
            if (!prepared) return "The checked meshes are still being prepared for this texture. Try again in a moment.";
            if (!shownChecked) return "Show a checked painting target in the 2D view to place an image or transform a layer.";
            return null;
        }

        // What an Image file or Transform reaches while several targets are checked.
        internal static string PlacementScopeText(bool transform, string shown, IList<string> sharers, int others)
        {
            string text = transform ? "Changes the selected layer of " + shown + "." : "Places the image on " + shown + ".";
            if (sharers != null && sharers.Count > 0)
                text += " The checked " + JoinNames(sharers) + (sharers.Count == 1 ? " uses" : " use") + " the same image and show" + (sharers.Count == 1 ? "s" : "") +
                    (transform ? " the change too." : " it too.");
            if (others > 0)
                text += others == 1 ? " The other checked target is not touched." : " The other " + others + " checked targets are not touched.";
            return text;
        }

        private string PlacementScopeNote(bool transform)
        {
            if (!PaintAcrossCheckedMeshes) return "";
            UpdateActionScope();
            return " " + PlacementScopeText(transform, scopeName, scopeSharers, scopeOthers);
        }

        // The meshes whose UVs and selected faces shape a placement on the shown texture.
        private readonly List<TexturePaintSurface> placementSources = new List<TexturePaintSurface>();
        private List<TexturePaintSurface> PlacementSurfaces
        {
            get
            {
                placementSources.Clear();
                if (surface != null) placementSources.Add(surface);
                if (PaintAcrossCheckedMeshes && document != null)
                    foreach (var item in multiTargets)
                        if (item.Document == document && item.Surface != null && !placementSources.Contains(item.Surface) &&
                            WorkChecklistChecked(item.Renderer, item.Slot) && MultiTargetCurrent(item))
                            placementSources.Add(item.Surface);
                return placementSources;
            }
        }

        private static bool HasUsableUvs(TexturePaintSurface s)
        {
            return s != null && s.UV != null && s.UV.Length > 0 && s.Triangles != null && s.Triangles.Length >= 3;
        }

        // Changes whenever any source's UVs, tiling or mesh set change.
        private string PlacementGeometryKey(List<TexturePaintSurface> sources)
        {
            var b = new System.Text.StringBuilder();
            foreach (var s in sources)
                b.Append(RuntimeHelpers.GetHashCode(s)).Append(':').Append(s.UV == null ? 0 : RuntimeHelpers.GetHashCode(s.UV)).Append(':')
                 .Append(s.Triangles == null ? 0 : RuntimeHelpers.GetHashCode(s.Triangles)).Append(':').Append(s.Scale).Append(s.Offset).Append(s.Repeat ? 'r' : 'c').Append(';');
            return b.ToString();
        }
    }
}
