using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.51): a see-through guide in 2D view. While one texture of a
    // material is edited (for example the Line mask), another texture of the same
    // material (for example the Main texture) can be shown on top of it or underneath
    // it, lined up the way the game's shader uses both: each texture's own tiling and
    // offset are applied, so a mark on the guide sits where it sits on the garment.
    // Display only: the guide is never painted into, saved or exported.
    internal sealed partial class TexturePaintingPanel
    {
        private static readonly string[] GuideProperties = { "_MainTex", "_overtex1", "_AlphaMask", "_LineMask", "_DetailMask", "_NormalMap", "_NormalMapDetail", HairGlossProperty };
        private static readonly string[] GuideNames = { "Main texture", "Overlay (overtex1)", "Alpha mask", "Line mask", "Detail mask", "Normal map", "Detail normal map", "Hair gloss" };
        // Larger guides are read at a reduced size; enough to line details up, and
        // at most 16 MB (2048 x 2048 x 4 bytes) while the guide is shown.
        private const int GuideMaximumSize = 2048;

        private bool guideShown, guideOnTop = true;
        private float guideStrength = .4f;
        private string guideProperty;
        private Texture2D guideTexture;
        private byte[] guidePixels; // reused for edited guides (no new array per refresh)
        private Rect guideCoords;
        private string guideProblem;
        // What the current guide texture was built from; rebuilt only when one changes.
        private object guideBuiltFrom;
        private long guideBuiltRevision;
        private string guideBuiltProperty;
        // The guide choices offered for the current material and texture.
        private readonly List<int> guideChoices = new List<int>();
        private readonly List<int> customGuideSlots = new List<int>();
        private GUIContent[] guideChoiceLabels = new GUIContent[0];
        private Material guideChoicesMaterial;
        private TexturePaintDocument guideChoicesDocument;

        private static readonly GUIContent GuideToggleContent = new GUIContent("Guide texture",
            "Show another texture of this material over or under the one you are editing, lined up the way it sits on the garment. Use it to see where a new line or detail lands compared with your other textures. It is only a view: it is never painted into, saved or exported.");
        private static readonly GUIContent[] GuidePlacementContent = {
            new GUIContent("On top", "Show the guide over the painted texture in 2D and on the model. Raise Guide strength to see more of the guide."),
            new GUIContent("Underneath", "Place the whole texture over the guide in 2D and 3D. Transparent areas reveal more of the guide. Raise Guide strength to fade the texture and see more of the reference."),
            // By Claude (0.43.66)
            new GUIContent("Under layers", "Keep painted layers visible over the guide in 2D and 3D, even at 100% guide strength. The guide shows through soft edges. With GPU painting, new strokes update the coverage when you release the brush.")
        };
        private static readonly GUIContent GuideStrengthContent = new GUIContent("Guide strength",
            "Adjust the guide's visibility at its selected position. At 0% the guide is hidden. Under layers keeps your paint visible even at 100%.");

        private void ReleaseInspectionGuide()
        {
            ReleaseModelTexturePreviews();
            ExpireUnderLayersGuides(true); // By Claude (0.43.66)
            if (garmentGuideDraw) UnityEngine.Object.Destroy(garmentGuideDraw);
            garmentGuideDraw = null;
            if (guideTexture) UnityEngine.Object.Destroy(guideTexture);
            guideTexture = null; guidePixels = null; guideBuiltFrom = null; guideBuiltProperty = null; guideBuiltRevision = 0;
            guideChoicesMaterial = null; guideChoicesDocument = null;
        }

        private void RefreshGuideChoices(Material material)
        {
            if (ReferenceEquals(material, guideChoicesMaterial) && ReferenceEquals(document, guideChoicesDocument)) return;
            guideChoicesMaterial = material; guideChoicesDocument = document;
            guideChoices.Clear();
            for (int i = 0; i < GuideProperties.Length; i++)
            {
                string property = GuideProperties[i];
                if (document == null || property == document.Property || !material || !material.HasProperty(property)) continue;
                // This image guide can align affine transforms within a single UV set.
                if (UsesHairGlossShaderMapping(material, document.Property) || UsesHairGlossShaderMapping(material, property)) continue;
                if (AssignedPaintTexture(material, property) == null && FindGuideDocument(property) == null) continue;
                guideChoices.Add(i);
            }
            guideChoiceLabels = new GUIContent[guideChoices.Count];
            for (int i = 0; i < guideChoices.Count; i++)
                guideChoiceLabels[i] = new GUIContent(GuideNames[guideChoices[i]], "Use the " + GuideNames[guideChoices[i]] + " of this material as the guide.");
        }

        // By Claude (0.50.183): the custom guide choices come from the material itself: slots opened on it,
        // and slots used before (remembered between sessions) that it has with an image, plus the current
        // custom guide. A slot never has to be opened for editing, or stay open, to be a guide.
        private void RefreshCustomGuideSlots(Material material)
        {
            customGuideSlots.Clear();
            if (document != null && material && !UsesHairGlossShaderMapping(material, document.Property))
            {
                foreach (int id in openedCustomSlots)
                {
                    CustomSlotNames.Remember(Properties[id]);
                    if (CustomGuideCandidate(material, Properties[id], false)) customGuideSlots.Add(id);
                }
                foreach (string property in CustomSlotNames.All)
                    AddCustomGuideSlot(material, property);
                AddCustomGuideSlot(material, guideProperty);
            }
            int current = Properties.IndexOf(guideProperty);
            if (current >= FirstCustomTextureMode && Array.IndexOf(GuideProperties, guideProperty) < 0 && !customGuideSlots.Contains(current))
                guideProperty = null;
        }

        private void AddCustomGuideSlot(Material material, string property)
        {
            if (!CustomGuideCandidate(material, property, true)) return;
            int id = RegisterCustomTextureMode(property);
            if (!customGuideSlots.Contains(id)) customGuideSlots.Add(id);
        }

        private bool CustomGuideCandidate(Material material, string property, bool needsImage)
        {
            if (!CustomSlotNames.Valid(property) || property == document.Property || !material.HasProperty(property) ||
                Array.IndexOf(GuideProperties, property) >= 0 || UsesHairGlossShaderMapping(material, property)) return false;
            if (!needsImage) return true;
            Texture image = AssignedPaintTexture(material, property);
            return image && (image is Texture2D || image is RenderTexture) && image.width <= 4096 && image.height <= 4096;
        }

        private void DrawInspectionGuideOption(UiTheme theme)
        {
            if (document == null || !target) return;
            Material material = null;
            try { material = SourceMaterial(); }
            catch (InvalidOperationException) { }
            RefreshGuideChoices(material);
            bool hasGuide = guideChoices.Count > 0 || customGuideSlots.Count > 0;
            int selected = guideChoices.IndexOf(Array.IndexOf(GuideProperties, guideProperty));
            bool custom = selected < 0 && customGuideSlots.Contains(Properties.IndexOf(guideProperty));
            if (!custom && selected < 0)
            {
                if (guideChoices.Count > 0) { selected = 0; guideProperty = GuideProperties[guideChoices[0]]; }
                else guideProperty = customGuideSlots.Count == 0 ? null : Properties[customGuideSlots[0]];
                custom = guideProperty != null && selected < 0;
            }
            GUILayout.BeginHorizontal();
            bool before = GUI.enabled;
            GUI.enabled = before && hasGuide;
            GUIContent caption = GuideToggleContent;
            if (guideShown && custom)
            {
                string name = GuideName(guideProperty);
                string shortName = name.Length <= 20 ? name : name.Substring(0, 19) + "…";
                caption = new GUIContent("Guide texture · " + shortName, "Current guide: " + name + ". " + GuideToggleContent.tooltip);
            }
            bool shown = GUILayout.Toggle(guideShown && hasGuide, caption, GUILayout.ExpandWidth(false));
            GUI.enabled = before;
            if (!hasGuide)
            {
                bool hairGloss = UsesHairGlossShaderMapping(material, document.Property);
                GUILayout.Label(hairGloss ? "Other textures use a different layout from Hair gloss." : "No other texture on this material.");
                if (!hairGloss && material) DrawCustomGuideButton(theme); // By Claude (0.50.183): a slot by name can still be the guide
            }
            else if (shown)
            {
                if (guideChoices.Count > 0)
                {
                    int next = GUILayout.SelectionGrid(selected, guideChoiceLabels, Math.Min(4, guideChoiceLabels.Length));
                    if (next >= 0 && next != selected)
                    {
                        guideProperty = GuideProperties[guideChoices[next]];
                        if (slotListPurpose == SlotListPurpose.Guide) slotListPurpose = SlotListPurpose.Closed;
                    }
                }
                DrawCustomGuideButton(theme);
            }
            if (hasGuide) guideShown = shown;
            if (!shown && hasGuide && slotListPurpose == SlotListPurpose.Guide) slotListPurpose = SlotListPurpose.Closed;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (!shown) return;
            GUILayout.BeginHorizontal();
            int placement = GUILayout.Toolbar(guideUnderLayers ? 2 : guideOnTop ? 0 : 1, GuidePlacementContent, GUILayout.Width(300)); // By Claude (0.43.66): Under layers
            guideUnderLayers = placement == 2; if (placement != 2) guideOnTop = placement == 0;
            GUILayout.Space(12);
            GUILayout.Label(GuideStrengthContent, GUILayout.ExpandWidth(false));
            guideStrength = GUILayout.HorizontalSlider(guideStrength, 0f, 1f, GUILayout.MinWidth(80));
            GUILayout.Label(Mathf.RoundToInt(guideStrength * 100) + "%", GUILayout.Width(40));
            GUILayout.EndHorizontal();
            DrawGarmentGuideOption(); // By Claude (0.43.52)
            if (!string.IsNullOrEmpty(guideProblem)) GUILayout.Label(guideProblem);
            else if (uvChannel != 0 && mode != ClothingMaskMode)
                GUILayout.Label("The guide assumes both textures use the same UV set. With Secondary UVs chosen, it may not line up.");
        }

        // An edited version of this material's texture, if one is open in this session.
        private TexturePaintDocument FindGuideDocument(string property) { return FindGuideDocument(target, slot, property); }
        // By Claude (0.43.53): any piece (multi-mesh garment guide).
        private TexturePaintDocument FindGuideDocument(Renderer renderer, int pieceSlot, string property)
        {
            foreach (var entry in documents.Values)
            {
                if (entry == null || entry.Document == null || entry.Renderer != renderer || entry.Slot != pieceSlot) continue;
                if (entry.Document.Property == property) return entry.Document;
                if (entry.Document.Companion != null && entry.Document.Companion.Property == property) return entry.Document.Companion;
            }
            if (renderer && multiAliases.Count > 0)
            {
                MultiPaintAlias alias;
                if (multiAliases.TryGetValue(MultiDocumentKey(renderer, pieceSlot, property), out alias) &&
                    alias.Source == AssignedPaintTexture(LookupOriginalMaskMaterial(renderer, pieceSlot), property))
                    return alias.Entry.Document;
            }
            return null;
        }

        // Guide texture coordinates for the edited image's 0..1 square. A point of the
        // edited image t_e = u * s_e + o_e (u = the mesh UV) is t_g = u * s_g + o_g in the
        // guide, so t_g = t_e * (s_g / s_e) + (o_g - o_e * s_g / s_e).
        internal static bool GuideCoordinates(Vector2 editedScale, Vector2 editedOffset, Vector2 guideScale, Vector2 guideOffset, out Rect coords)
        {
            coords = new Rect(0, 0, 1, 1);
            if (Mathf.Abs(editedScale.x) < 1e-6f || Mathf.Abs(editedScale.y) < 1e-6f) return false;
            float kx = guideScale.x / editedScale.x, ky = guideScale.y / editedScale.y;
            float x = guideOffset.x - editedOffset.x * kx, y = guideOffset.y - editedOffset.y * ky;
            if (float.IsNaN(kx) || float.IsNaN(ky) || float.IsInfinity(kx) || float.IsInfinity(ky) || float.IsNaN(x) || float.IsNaN(y)) return false;
            coords = new Rect(x, y, kx, ky);
            return true;
        }

        // True when the guide is ready to draw. Rebuilds the guide image only when its
        // source, its edits or the chosen texture changed (no per-frame allocation).
        private bool PrepareInspectionGuide()
        {
            guideProblem = null;
            ExpireUnderLayersGuides(false); // By Claude (0.43.66)
            if (!guideShown || guideProperty == null || document == null || document.Property == guideProperty || !target) return false;
            try
            {
                Material material = SourceMaterial();
                if (UsesHairGlossShaderMapping(material, document.Property) || UsesHairGlossShaderMapping(material, guideProperty)) return false;
                if (!material.HasProperty(guideProperty)) { guideProblem = "This material has no " + GuideName(guideProperty) + "."; return false; }
                Vector2 editedScale, editedOffset; Texture editedTexture;
                PaintTextureMapping(material, document.Property, out editedScale, out editedOffset, out editedTexture);
                if (!GuideCoordinates(editedScale, editedOffset, material.GetTextureScale(guideProperty), material.GetTextureOffset(guideProperty), out guideCoords))
                { guideProblem = "The guide cannot be lined up: this texture's tiling is zero."; return false; }
                TexturePaintDocument edited = FindGuideDocument(guideProperty);
                Texture source = AssignedPaintTexture(material, guideProperty);
                object from = edited != null ? (object)edited : source;
                long revision = edited != null ? edited.GpuRevision : 0;
                if (from == null) { guideProblem = "The " + GuideName(guideProperty) + " has no image."; return false; }
                bool changed = !guideTexture || !ReferenceEquals(from, guideBuiltFrom) || revision != guideBuiltRevision || guideProperty != guideBuiltProperty;
                // While paint is still arriving (for example overtex1 painted together with
                // the main texture), keep the current guide and refresh once it settles.
                if (changed && guideTexture && ReferenceEquals(from, guideBuiltFrom) && guideProperty == guideBuiltProperty && (Busy || gesture || composing)) changed = false;
                if (changed)
                {
                    BuildGuideTexture(edited, source);
                    guideBuiltFrom = from; guideBuiltRevision = revision; guideBuiltProperty = guideProperty;
                }
                return guideTexture;
            }
            catch (InvalidOperationException ex) { guideProblem = "Guide unavailable: " + ex.Message; }
            catch (UnityException ex) { guideProblem = "Guide unavailable: " + ex.Message; }
            catch (ArgumentException ex) { guideProblem = "Guide unavailable: " + ex.Message; }
            return false;
        }

        private static string GuideName(string property)
        {
            int index = Array.IndexOf(GuideProperties, property);
            return index >= 0 ? GuideNames[index] : PropertyLabel(property);
        }

        // Guide size: the source size, reduced proportionally to at most GuideMaximumSize.
        internal static void GuideSize(int width, int height, out int guideWidth, out int guideHeight)
        {
            int largest = Math.Max(width, height);
            if (largest <= GuideMaximumSize) { guideWidth = width; guideHeight = height; return; }
            guideWidth = Math.Max(1, (int)((long)width * GuideMaximumSize / largest));
            guideHeight = Math.Max(1, (int)((long)height * GuideMaximumSize / largest));
        }

        // The edited image at width x height, as the 2D view shows it (same byte order and
        // color space), fully opaque. buffer is reused while its size fits.
        private static byte[] OpaqueGuidePixels(TexturePaintDocument edited, int width, int height, ref byte[] buffer)
        {
            byte[] composite = edited.Composite;
            if (buffer == null || buffer.Length != width * height * 4) buffer = new byte[width * height * 4];
            byte[] pixels = buffer;
            for (int y = 0; y < height; y++)
            {
                int sourceRow = (int)((long)y * edited.Height / height) * edited.Width;
                for (int x = 0; x < width; x++)
                {
                    int from = (sourceRow + (int)((long)x * edited.Width / width)) * 4, to = (y * width + x) * 4;
                    pixels[to] = composite[from]; pixels[to + 1] = composite[from + 1]; pixels[to + 2] = composite[from + 2]; pixels[to + 3] = 255;
                }
            }
            return pixels;
        }

        private void BuildGuideTexture(TexturePaintDocument edited, Texture source)
        {
            int width, height; byte[] pixels;
            if (edited != null)
            {
                GuideSize(edited.Width, edited.Height, out width, out height);
                pixels = OpaqueGuidePixels(edited, width, height, ref guidePixels);
            }
            else
            {
                // The game's texture, read the same way a texture is read for editing.
                GuideSize(source.width, source.height, out width, out height);
                pixels = ReadPaintPixels(source, width, height);
                // A guide shows its colors everywhere, including where its own image is
                // transparent; the guide strength controls how much of it is seen.
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            }
            if (!guideTexture || guideTexture.width != width || guideTexture.height != height)
            {
                if (guideTexture) UnityEngine.Object.Destroy(guideTexture);
                guideTexture = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                guideTexture.name = "CF 2D view guide"; guideTexture.hideFlags = HideFlags.HideAndDontSave;
                guideTexture.filterMode = FilterMode.Bilinear;
            }
            // Tiles where the game tiles this texture; otherwise its edge continues, as in game.
            guideTexture.wrapMode = !source || source.wrapMode == TextureWrapMode.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            guideTexture.LoadRawTextureData(pixels);
            guideTexture.Apply(false, false);
            guideBuildCount++; // By Claude (0.43.66)
        }
    }
}
