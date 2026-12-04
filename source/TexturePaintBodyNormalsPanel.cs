using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private int bodySourceMode = 6, bodyDestinationMode = 6;
        private float bodyProjectionStrength = 100f, bodyProjectionReachMm = 100f;
        private float bodyProjectionFullMm = 1.1f, bodyProjectionFadeMm = 6f, bodyProjectionSoftness = 100f;
        private bool bodyProjectionFade = true, bodyProjectionFlipGreen;

        private static readonly GUIContent[] BodySourceMaps = {
            new GUIContent("Normal map", "Read the body's main normal map in its current pose."),
            new GUIContent("Detail normal map", "Read the finer surface detail from the body's detail normal map.")
        };
        private static readonly GUIContent[] BodyDestinationMaps = {
            new GUIContent("Normal map", "Add the projected detail as a layer on the garment's main normal map."),
            new GUIContent("Detail normal map", "Add the projected detail as a layer on the garment's detail normal map.")
        };

        private float BodyDistanceSlider(string label, float mm, float minimum, float maximum, string hint, UiTheme theme)
        {
            mm = Mathf.Clamp(mm, minimum, maximum);
            GUILayout.Label(new GUIContent(label + ": " + mm.ToString("0.#") + " mm", hint));
            if (minimum >= maximum) return minimum;
            float value = GUILayout.HorizontalSlider(mm, minimum, maximum, theme.Skin.horizontalSlider, theme.Skin.horizontalSliderThumb);
            return Mathf.Round(value * 10f) / 10f;
        }

        private void DrawBodyNormalsBake(UiTheme theme)
        {
            bool before = GUI.enabled;
            bool preview = BodyNormalsPreview;
            bool ready = before && !Busy && !gesture && !finishStroke && !uniformHeld && !Placing &&
                !HasPendingConfirmation && !BodyNormalsPending && (preview || bakePreview == null);
            GUI.enabled = ready && !preview;
            GUILayout.Label("From body", theme.MeshDetail);
            bodySourceMode = 6 + GUILayout.Toolbar(bodySourceMode - 6, BodySourceMaps, theme.BakeSetting);
            if (target && IsClothingPaintTarget)
            {
                RefreshViewedOwner();
                GUILayout.Label(new GUIContent("Apply to garment · " + captionAddress,
                    "Choose the receiving garment and material in Painting targets. The bake uses the garment shown in 2D."), theme.MeshDetail);
            }
            else GUILayout.Label("Apply to garment", theme.MeshDetail);
            bodyDestinationMode = 6 + GUILayout.Toolbar(bodyDestinationMode - 6, BodyDestinationMaps, theme.BakeSetting);
            GUI.enabled = ready;
            bodyProjectionStrength = PaintSlider("Strength", bodyProjectionStrength, 0, 200, "%",
                "Adjust how strongly the body's surface detail blends with the garment's own detail.", theme, false);
            bodyProjectionReachMm = BodyDistanceSlider("Maximum reach", bodyProjectionReachMm, 5, 300,
                "How far inward to look for the body. Shorten this if detail reaches across a loose fold.", theme);
            bodyProjectionFade = GUILayout.Toggle(bodyProjectionFade, new GUIContent("Fade normal detail with distance",
                "Use full strength where the cloth is close to the skin and less detail where it hangs away."));
            if (bodyProjectionFade)
            {
                bodyProjectionFullMm = BodyDistanceSlider("Full strength up to", bodyProjectionFullMm, 0, bodyProjectionReachMm - 1f,
                    "Keep the full chosen strength within this distance of the body.", theme);
                bodyProjectionFadeMm = BodyDistanceSlider("Fade complete at",
                    Mathf.Clamp(bodyProjectionFadeMm, bodyProjectionFullMm + 1f, bodyProjectionReachMm),
                    bodyProjectionFullMm + 1f, bodyProjectionReachMm, "At this distance only the garment's own detail shows.", theme);
                bodyProjectionSoftness = PaintSlider("Blend edge softness", bodyProjectionSoftness, 0, 100, "%",
                    "Soften the border where projected detail meets untouched fabric.", theme, false);
            }
            bodyProjectionFlipGreen = GUILayout.Toggle(bodyProjectionFlipGreen, new GUIContent("Flip source green",
                "Reverse the up-and-down direction of the body's normal map if its ridges appear lit from the wrong side."));
            string why = BodyNormalsUnavailableReason();
            if (!string.IsNullOrEmpty(why)) GUILayout.Label(why, theme.MeshDetail);
            GUILayout.BeginHorizontal();
            GUI.enabled = ready && string.IsNullOrEmpty(why) && bodyProjectionStrength > 0 &&
                (!preview || BakePreviewReplaceable());
            if (GUILayout.Button(new GUIContent(preview ? "Update preview" : "Preview body normals",
                "Preview the body detail on the chosen garment map using these settings."), theme.PendingWrappedButton))
                RequestBodyNormalsPreview();
            if (preview)
            {
                GUI.enabled = ready;
                if (GUILayout.Button(new GUIContent("Keep as layer", "Keep this projection as its own editable garment layer."), theme.PendingWrappedButton))
                    FinishBodyNormalsPreview(true);
                if (GUILayout.Button(new GUIContent("Discard", "Remove this preview from the garment."), theme.DangerWrappedButton))
                    FinishBodyNormalsPreview(false);
            }
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }
    }
}
