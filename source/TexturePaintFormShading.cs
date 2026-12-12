using System;
using System.Collections.Generic;
using System.Globalization;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool formShading;
        private bool formMeshShape = true, formNormalMap, formDetailNormalMap;
        private bool FormSourceSelected { get { return formMeshShape || formNormalMap || formDetailNormalMap; } }
        private float formLightAround = 25f, formLightHeight = 45f;
        private float formWidthMm = 24f, formTaperMm = 35f;
        private static readonly GUIContent[] ShadingModes =
        {
            new GUIContent("Ambient occlusion", "Darken folds and areas where other surfaces are close."),
            new GUIContent("Form shading", "Add directional shadows from the shape of the mesh, its normal textures, or both.")
        };

        private void DrawShadingMode(UiTheme theme)
        {
            formShading = GUILayout.Toolbar(formShading ? 1 : 0, ShadingModes, theme.BakeSetting) == 1;
            if (!formShading) return;
            GUILayout.Label("Shading sources", theme.MeshDetail);
            GUILayout.BeginHorizontal();
            formMeshShape = GUILayout.Toggle(formMeshShape, new GUIContent("Mesh shape",
                "Shade raised shapes and folds in the mesh. Turn this off to use texture relief by itself."));
            formNormalMap = GUILayout.Toggle(formNormalMap, new GUIContent("Normal map",
                "Include relief from the material's normal map. Meshes without this map contribute no relief from this source."));
            formDetailNormalMap = GUILayout.Toggle(formDetailNormalMap, new GUIContent("Detail normal map",
                "Include relief from the material's second normal map, using its own tiling and offset."));
            GUILayout.EndHorizontal();
            formLightAround = Mathf.Round(PaintSlider("Light from", formLightAround, -180, 180, "°",
                "Where the light comes from around the character. 0 is the front, 90 is the character's left, and -90 is the right.", theme, false));
            formLightHeight = Mathf.Round(PaintSlider("Light height", formLightHeight, -90, 90, "°",
                "How high the light is. 90 is straight above, 0 is level, and negative angles put it below.", theme, false));
            DrawFormLightGuideToggle(theme);
            if (formMeshShape)
                formWidthMm = Mathf.Round(PaintSlider("Shadow width", formWidthMm, 5, 120, " mm",
                    "Use a smaller width for thin shadows along a bump or a larger width for broader bands over rounded mesh shapes.", theme, false));
            formTaperMm = Mathf.Round(PaintSlider("Taper", formTaperMm, 0, 120, " mm", formMeshShape ?
                "Soften and shorten the mesh shadow's ends and fade shading inward from the edge of a selection. 0 turns the taper off." :
                "Fade the shading inward from the edge of a selection. 0 keeps the edge sharp.", theme, false));
        }

        private Vector3 FormLightDirection()
        {
            Transform frame = PaintRoot;
            return BakeLightDirection(frame ? frame.up : Vector3.up, frame ? frame.forward : Vector3.forward,
                frame ? frame.right : Vector3.right, formLightAround, formLightHeight);
        }

        private static Vector3 BakeLightDirection(Vector3 up, Vector3 forward, Vector3 right, float aroundDegrees, float heightDegrees)
        {
            float around = aroundDegrees * Mathf.Deg2Rad, height = heightDegrees * Mathf.Deg2Rad;
            Vector3 flat = forward * Mathf.Cos(around) - right * Mathf.Sin(around);
            return (flat * Mathf.Cos(height) + up * Mathf.Sin(height)).normalized;
        }

        private static bool HasPartialPixelSelection(TexturePaintDocument doc)
        {
            return doc.HasColorRestriction && doc.ColorSelectionCount < doc.Width * doc.Height;
        }

        private static bool HasFormSelection(TexturePaintSurface mesh, TexturePaintDocument doc)
        {
            return doc.HasColorRestriction || (mesh != null && mesh.SelectedFaces.Count > 0);
        }

        private static bool BakeableMultiTarget(MultiPaintTarget item, bool normalMap = false)
        {
            return item.Visible && item.Document != null && item.Document.IsNormalMap == normalMap &&
                item.Surface != null && item.Surface.Positions != null && !item.Surface.MissingHairGlossUvs;
        }

        private bool HasMultiFormSelection()
        {
            foreach (var item in multiTargets)
                if (BakeableMultiTarget(item) && HasFormSelection(item.Surface, item.Document)) return true;
            return false;
        }

        private string FormGeometryKey(CultureInfo culture)
        {
            int sources = (formMeshShape ? 1 : 0) | (formNormalMap ? 2 : 0) | (formDetailNormalMap ? 4 : 0);
            return "form/" + sources.ToString(culture) + "/" + formLightAround.ToString(culture) + "/" + formLightHeight.ToString(culture) +
                "/" + formWidthMm.ToString(culture) + "/" + formTaperMm.ToString(culture) + "/" + BakeSelectionKey(false).ToString(culture);
        }

        private ulong BakeSelectionKey(bool useStoredPixels)
        {
            unchecked
            {
                ulong selection = 0;
                if (PaintAcrossCheckedMeshes)
                {
                    foreach (var item in multiTargets)
                        if (BakeableMultiTarget(item))
                        {
                            selection = (selection * 397) ^ (uint)item.Renderer.GetInstanceID();
                            selection = (selection * 397) ^ (uint)item.Slot;
                            selection = (selection * 397) ^ FormSelectionKey(item.Surface, item.Document, useStoredPixels);
                        }
                }
                else if (document != null) selection = FormSelectionKey(surface, document, useStoredPixels);
                return selection;
            }
        }

        private static ulong FormSelectionKey(TexturePaintSurface mesh, TexturePaintDocument doc, bool useStoredPixels = false)
        {
            unchecked
            {
                ulong faces = 0;
                if (mesh != null)
                    foreach (int face in mesh.SelectedFaces)
                    {
                        // Independent of iteration order, so restoring the same set gives the same key.
                        ulong bits = ((ulong)(uint)face + 1) * 0x9e3779b97f4a7c15UL;
                        bits = (bits ^ (bits >> 30)) * 0xbf58476d1ce4e5b9UL;
                        faces += bits ^ (bits >> 27);
                    }
                bool hasPixels = useStoredPixels ? doc.ColorSelectionCount > 0 : doc.HasColorRestriction;
                return (faces * 397) ^ (hasPixels ? ((ulong)(uint)doc.SelectionRevision << 1) | 1UL : 0);
            }
        }

        private static FormShadeSelection.PixelTaper MakeFormPixelTaper(BakeTexture texture, float taper, Func<bool> cancel)
        {
            if (texture.Selection == null) return null;
            // Shared textures normally have the same wrap mode. With mixed modes avoid
            // wrapping the selection around the edge of any clamped mesh.
            bool repeat = texture.Pieces.TrueForAll(piece => piece.Repeat);
            int maxDistance = taper > 0 ? texture.Width + texture.Height : 0;
            return FormShadeSelection.PixelDistances(texture.Selection, texture.Width, texture.Height, maxDistance, repeat, cancel);
        }

        private static float[] FormTaperByFace(BakePiece piece, int w, int h, float taper, Func<bool> cancel)
        {
            var pixels = new float[piece.Triangles.Length / 3];
            float scale = Mathf.Abs(piece.Scale.x * piece.Scale.y) * w * h;
            for (int face = 0; face < pixels.Length; face++)
            {
                if ((face & 1023) == 0 && cancel()) throw new OperationCanceledException();
                if (piece.Faces != null && !piece.Faces.Contains(face)) continue;
                int a = piece.Triangles[face * 3], b = piece.Triangles[face * 3 + 1], c = piece.Triangles[face * 3 + 2];
                Vector2 u = piece.UV[b] - piece.UV[a], v = piece.UV[c] - piece.UV[a];
                float area = Vector3.Cross(piece.Positions[b] - piece.Positions[a], piece.Positions[c] - piece.Positions[a]).magnitude;
                if (area > 1e-12f) pixels[face] = taper * Mathf.Sqrt(Mathf.Abs(u.x * v.y - u.y * v.x) * scale / area);
            }
            return pixels;
        }

        private static float[] RasterizeFormShading(BakePiece piece, BakeTexture texture, Vector3 light, float width, float taper,
            FormShadeSelection.PixelTaper pixelTaper, Func<bool> cancel, Action<float> progress)
        {
            var sample = FormShadingSampler(piece, light, width, taper, cancel);
            progress(.35f);
            AmbientOcclusionBake.TexelWeight weight = null;
            if (pixelTaper != null)
            {
                if (taper > 0)
                {
                    var faceTaper = FormTaperByFace(piece, texture.Width, texture.Height, taper, cancel);
                    weight = (face, x, y) => pixelTaper.Weight(x, y, faceTaper[face]);
                }
                else weight = (face, x, y) => pixelTaper.Allows(x, y) ? 1f : 0f;
            }
            float[] image = AmbientOcclusionBake.RasterizeWeightedSamples(piece.UV, piece.Triangles, piece.Faces, null, texture.Width, texture.Height,
                piece.Scale, piece.Offset, piece.Repeat, sample, cancel, weight);
            progress(1f);
            return image;
        }

        private static AmbientOcclusionBake.TexelSample FormShadingSampler(BakePiece piece, Vector3 light, float width, float taper, Func<bool> cancel)
        {
            bool hasMap = piece.FormMaps != null;
            var mesh = piece.IncludeFormMesh ? BakeFormShading.Analyze(piece.Positions, piece.Normals, piece.Triangles, piece.Faces,
                piece.TopologyFaces, piece.HasFaceSelection && !hasMap, width, taper, cancel).Sampler(light, hasMap ? null : piece.Cutout, cancel) : null;
            if (!hasMap) return mesh;
            var mapped = piece.FormMaps.Sampler(light, cancel);
            var faceTaper = piece.HasFaceSelection && taper > 0 ?
                FormShadeSelection.FaceDistances(piece.Positions, piece.Triangles, piece.Faces, piece.TopologyFaces, taper, cancel) : null;
            var cutout = piece.Cutout;
            return (face, a, b, c, bary) =>
            {
                if (cutout != null && !cutout.IsVisible(a, b, c, bary.y, bary.z)) return -1f;
                float broad = mesh != null ? mesh(face, a, b, c, bary) : 0f;
                float shade = broad + (1f - broad) * mapped(face, a, b, c, bary);
                if (shade > 0f && faceTaper != null) shade *= faceTaper.Weight(face, a, b, c, bary);
                return shade;
            };
        }
    }
}
