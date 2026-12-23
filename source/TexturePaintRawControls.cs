using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool rawTextureOn3D;
        private float rawTextureOpacity = 1f;
        private static readonly GUIContent RawTextureToggle = new GUIContent("View raw texture on 3D",
            "Show the selected Preview display on the model. RGB shows hidden colors, individual channels show grayscale, and With transparency lets the shaded model show through. Each checked mesh shows its own texture. To line up your strokes, enable Show guide on 3D and choose a guide placement.");
        private static readonly GUIContent RawOpacityLabel = new GUIContent("Raw texture opacity",
            "Mix the shaded material at 0% with the raw texture colors at 100%. If a guide is showing, adjust Guide strength to fade it separately.");

        private void DrawRawTextureOption()
        {
            if (document == null || !target) return;
            bool next = GUILayout.Toggle(rawTextureOn3D, RawTextureToggle, GUILayout.ExpandWidth(false));
            if (next != rawTextureOn3D)
            {
                rawTextureOn3D = next;
                if (!next && !GarmentGuideWanted) ReleaseModelTexturePreviews();
            }
            if (!rawTextureOn3D) return;
            GUILayout.BeginHorizontal();
            GUILayout.Label(RawOpacityLabel, GUILayout.ExpandWidth(false));
            rawTextureOpacity = GUILayout.HorizontalSlider(rawTextureOpacity, 0f, 1f, GUILayout.MinWidth(50));
            GUILayout.Label(Mathf.RoundToInt(rawTextureOpacity * 100) + "%", GUILayout.Width(42));
            GUILayout.EndHorizontal();
            if (!enabled || !previewEnabled)
                GUILayout.Label("Turn on editing and Preview while editing to see the raw texture on the model.");
        }

        private void RefreshRawTextureView(Camera camera)
        {
            bool showRaw = rawTextureOn3D && rawTextureOpacity > 0f;
            if (!previewEnabled || originalShown || (!showRaw && !GarmentGuideWanted && !HeightPickingWanted()))
            {
                ReleaseModelTexturePreviews();
                return;
            }
            try { UpdateRawTexturePreview(camera); }
            catch (Exception ex)
            {
                rawTextureOn3D = false;
                guideOnGarment = false;
                ReleaseModelTexturePreviews();
                Message("3D texture preview turned off: " + ex.Message);
            }
        }
    }
}
