using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private int normalAction; private float normalRelief = .35f; private bool normalRounded = true, normalImageShading;
        private bool IsNormalTarget
        {
            get
            {
                return mode == 6 || mode == 7;
            }
        }
        private void ConfigureNormalDocument() { ConfigureNormalDocuments(QualitySettings.activeColorSpace == ColorSpace.Linear); }
        // By Claude (0.50.13): painting across meshes uses each checked texture's own settings
        // (the GPU and CPU brushes read them per texture), so every checked normal map gets them.
        private void ConfigureNormalDocuments(bool linear)
        {
            if (document != null) ConfigureNormalDocument(document, linear);
            if (PaintAcrossCheckedMeshes)
                foreach (var item in multiTargets)
                    if (item.Document != null && item.Document != document && item.Document.IsNormalMap) ConfigureNormalDocument(item.Document, linear);
        }
        private void ConfigureNormalDocument(TexturePaintDocument target, bool linear)
        {
            target.NormalAction = normalAction;
            target.Relief = normalRelief;
            target.RoundedRelief = normalRounded;
            target.ImageRelief = normalImageShading;
            target.NormalLinear = linear;
        }
        private void DrawNormalPaintOptions(UiTheme theme)
        {
            normalAction = GUILayout.Toolbar(normalAction, new[] { new GUIContent("Raise", "Add raised relief over existing visible detail. The bump and upward arrow beside the pointer show Raise is active."), new GUIContent("Recess", "Add recessed relief over existing visible detail. The hollow and downward arrow beside the pointer show Recess is active."), new GUIContent("Strengthen detail", "Accentuate all detail visible at the start of this stroke. The adjustment is painted on the active layer. Ridges with a plus beside the pointer identify Strengthen detail."), new GUIContent("Weaken detail", "Reduce the visible detail toward flat, recording the adjustment on the active layer. Later changes to lower layers do not recalculate this stroke. Ridges with a minus beside the pointer identify Weaken detail.") });
            normalRelief = PaintSlider("Relief strength", normalRelief * 100, 0, 200, "%", "How pronounced the added relief or detail adjustment is. Hold middle mouse and move up or down to adjust it; also hold Left Shift over the 2D preview. Flow and stroke opacity control its buildup. This changes lighting detail, not actual mesh shape.", theme, false) / 100;
            if (normalAction < 2)
            {
                if (brushShape == null)
                    normalRounded = GUILayout.Toolbar(normalRounded ? 0 : 1, new[] { new GUIContent("Rounded", "Round brush impressions form smooth bumps or dimples."), new GUIContent("Flat top", "Round brush impressions have a flatter center with a softened border.") }) == 0;
                // By Claude (0.43.69): relief brushes only make sense with their shading.
                if (brushShape != null && brushShape.IsRelief)
                {
                    normalImageShading = true;
                    GUILayout.Label(new GUIContent(brushShape.SignedRelief ? "Relief brush · raises and sinks detail" : "Relief brush · uses its height image",
                        "This brush was made from a normal map. Its brightness is the height, so it always uses image shading. Raise or Recess sets the direction; Relief strength sets how deep."), theme.MeshDetail);
                }
                else if (brushShape != null && brushShape.HasColors)
                    normalImageShading = GUILayout.Toolbar(normalImageShading ? 1 : 0, new[] { new GUIContent("Shape only", "Use the brush outline as relief, ignoring its colors."), new GUIContent("Use image shading", "Use image brightness inside the brush to vary relief height.") }) == 1;
            }
            if (tool == 0 && !UiFlow.Active) { DrawNormalBrushImportButton(); DrawNormalBrushImport(theme); } // By Claude (0.43.68): main window only, not the floating toolbar
            GUILayout.Label(new GUIContent(PaintAcrossCheckedMeshes ? "Normal-map editing on every checked mesh" : "Normal-map editing",
                "Changes lighting detail without moving the mesh. Uses the material’s normal texture format. Custom shader formats need in-game verification." +
                (PaintAcrossCheckedMeshes ? " While painting across meshes, the brush adds relief to the " + Modes[mode] + " of every checked mesh; a checked mesh without one starts a new flat one. Switch the 2D view between Normal map and Detail normal map to choose which one is painted." : "")), theme.MeshDetail);
            ConfigureNormalDocument();
        }
    }
}
