using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.219): Guide grid for Place image and Transform layer (user request). Only for the
    // eye: square cells in texture pixels, starting at the texture's bottom-left corner like the X and Y
    // position values. Drawn over 2D view and over the model, above View raw texture on 3D and the guide
    // texture. It never changes the texture, the layers or the result.
    internal static class PlacementGridMath
    {
        internal const int MinCell = 4, MaxCell = 2048;

        internal static int ClampCell(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return 128;
            return Mathf.Clamp(Mathf.RoundToInt(value), MinCell, MaxCell);
        }

        // Draw every step-th line so lines on screen stay at least minGap pixels apart when zoomed out.
        internal static int LineStep(float cellOnScreen, float minGap)
        {
            int step = 1;
            while (cellOnScreen * step < minGap && step < (1 << 20)) step <<= 1;
            return step;
        }

        // Positions of the lines along one side, in texture pixels: 0, cell, 2 * cell ... up to size.
        internal static int LineCount(int size, int cell) { return cell <= 0 ? 0 : size / cell + 1; }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool placementGrid, placementGridFailed;
        private int placementGridCell = 128;
        private readonly NumberBox placeGridCell = new NumberBox();
        private const string PlacementGridColorId = "texture-paint-placement-grid";

        private static Color PlacementGridColor
        {
            get { Color c = ColorPreferences.Get(PlacementGridColorId, new Color(.35f, 1f, .45f, 1f)); c.a = 1f; return c; }
        }

        private bool PlacementGridShown { get { return placementGrid && Placing && placement.Projector == null; } }

        // ---- Controls (View only card) ----

        private void DrawPlacementGridOptions(UiTheme theme)
        {
            bool on = GUILayout.Toggle(placementGrid, new GUIContent("Guide grid",
                "Draw a grid of straight lines over 2D view and over the model to help you line things up while you move them. " +
                "It shows on top of everything, including View raw texture on 3D and the guide texture. It is only for viewing: the texture and the result do not change. " +
                "The lines start at the bottom-left corner of the texture, so they match the X and Y position values."));
            if (on != placementGrid)
            {
                placementGrid = on; placementGridFailed = false;
                if (!on && picker != null && picker.OpenId == PlacementGridColorId) picker.Close();
            }
            if (!placementGrid) return;

            const string cellHint = "The width of one square of the grid, in texture pixels. Type any size, or drag the slider for 4, 8, 16 ... 2048. " +
                "When 2D view is zoomed out, only every second (or fourth ...) line is drawn so the lines do not blur together.";
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Cell size", cellHint), theme.CardAxis, GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(true));
            GUILayout.FlexibleSpace();
            placementGridCell = PlacementGridMath.ClampCell(NumberField(placeGridCell, placementGridCell, "F0", 52));
            GUILayout.Label("px", theme.CardAxis, PlacementAxis);
            GUILayout.EndHorizontal();
            float log = Mathf.Log(placementGridCell, 2f);
            float slid = GUILayout.HorizontalSlider(log, 2f, 11f);
            if (Mathf.Abs(slid - log) > 1e-3f)
            {
                int snapped = PlacementGridMath.ClampCell(Mathf.Pow(2f, Mathf.Round(slid)));
                if (snapped != placementGridCell) placementGridCell = snapped;
            }

            Color current = PlacementGridColor;
            Color chosen = picker.Draw(PlacementGridColorId, "Grid color", current, theme, "Display color", false,
                "Choose the color of the guide grid lines, in 2D view and on the model. Pick a color that stands out from the texture. You can use the wheel or enter RGB or hex values.");
            if (chosen.r != current.r || chosen.g != current.g || chosen.b != current.b)
                ColorPreferences.Set(PlacementGridColorId, new Color(chosen.r, chosen.g, chosen.b, 1f));
            if (placementGridFailed) GUILayout.Label("The grid could not be shown on the model. It still shows in 2D view. Turn Guide grid off and on to try again.", theme.MeshDetail);
        }

        // ---- 2D view ----

        private void DrawPlacementGrid2D(Rect viewport, Rect image)
        {
            if (!PlacementGridShown || Event.current.type != EventType.Repaint || document == null) return;
            int width = document.Width, height = document.Height, cell = placementGridCell;
            if (width <= 0 || height <= 0 || image.width <= 0 || image.height <= 0) return;
            float left = Mathf.Max(viewport.x, image.x), right = Mathf.Min(viewport.xMax, image.xMax);
            float top = Mathf.Max(viewport.y, image.y), bottom = Mathf.Min(viewport.yMax, image.yMax);
            if (right <= left || bottom <= top) return;
            float sx = image.width / width, sy = image.height / height;
            int stepX = PlacementGridMath.LineStep(cell * sx, 6f), stepY = PlacementGridMath.LineStep(cell * sy, 6f);
            Color before = GUI.color;
            try
            {
                GUI.color = PlacementGridColor;
                int count = PlacementGridMath.LineCount(width, cell);
                int first = Mathf.Max(0, Mathf.FloorToInt((left - image.x) / (cell * sx)) - 1);
                first -= first % stepX;
                for (int k = first; k < count; k += stepX)
                {
                    float x = Mathf.Floor(image.x + (float)k * cell * sx);
                    if (x > right) break;
                    if (x < left - 1) continue;
                    GUI.DrawTexture(new Rect(Mathf.Min(x, right - 1), top, 1, bottom - top), Texture2D.whiteTexture);
                }
                count = PlacementGridMath.LineCount(height, cell);
                first = Mathf.Max(0, Mathf.FloorToInt((image.yMax - bottom) / (cell * sy)) - 1);
                first -= first % stepY;
                for (int k = first; k < count; k += stepY)
                {
                    float y = Mathf.Floor(image.yMax - (float)k * cell * sy);
                    if (y < top - 1) break;
                    if (y > bottom) continue;
                    GUI.DrawTexture(new Rect(left, Mathf.Min(y, bottom - 1), right - left, 1), Texture2D.whiteTexture);
                }
            }
            finally { GUI.color = before; }
        }

        // ---- On the model ----

        private readonly List<RawTextureSource> gridSources = new List<RawTextureSource>();
        private readonly Dictionary<long, RawDrawPiece> gridPieces = new Dictionary<long, RawDrawPiece>();
        private readonly List<long> gridStalePieces = new List<long>();
        private Camera gridCamera;
        private CommandBuffer gridOpaque, gridTransparent, gridLastRaw;
        private Shader gridShader;
        private Material gridWriter;
        private RenderTexture gridImage;
        private int gridImageWidth, gridImageHeight, gridImageCell, gridPass;
        private Color gridImageColor;
        private bool gridImageRepeat;

        private void RefreshPlacementGrid3D(Camera camera)
        {
            if (!PlacementGridShown || placementGridFailed || disposed || !camera)
            {
                ReleasePlacementGrid3D();
                return;
            }
            try
            {
                CollectGridSources(gridSources);
                if (gridSources.Count == 0) { ReleaseGridCommands(); return; }
                // Our draws must come after the raw texture and guide draws on the same camera events.
                if (gridCamera != camera || gridOpaque == null || gridLastRaw != rawOpaque)
                {
                    ReleaseGridCommands();
                    gridCamera = camera; gridLastRaw = rawOpaque;
                    gridOpaque = new CommandBuffer { name = "Texture Painting - guide grid (opaque)" };
                    gridTransparent = new CommandBuffer { name = "Texture Painting - guide grid (transparent)" };
                    camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, gridOpaque);
                    camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, gridTransparent);
                }
                gridOpaque.Clear(); gridTransparent.Clear();
                if (!gridShader) gridShader = Shader.Find("Sprites/Default");
                if (!gridShader || !gridShader.isSupported) throw new InvalidOperationException("The unlit shader for the grid is unavailable.");
                Texture grid = PlacementGridImage();
                ++gridPass;
                // The same small depth offset as the raw texture preview: the grid lies on the garment's own faces.
                gridOpaque.SetGlobalDepthBias(-2f, -.01f);
                gridTransparent.SetGlobalDepthBias(-2f, -.01f);
                foreach (var source in gridSources) DrawGridOn(camera, source, grid);
                gridOpaque.SetGlobalDepthBias(0f, 0f);
                gridTransparent.SetGlobalDepthBias(0f, 0f);
                gridStalePieces.Clear();
                foreach (var pair in gridPieces) if (pair.Value.Pass != gridPass) gridStalePieces.Add(pair.Key);
                foreach (long key in gridStalePieces) { gridPieces[key].Release(); gridPieces.Remove(key); }
            }
            catch (Exception ex)
            {
                ReleasePlacementGrid3D();
                placementGridFailed = true;
                Message("Guide grid on the model turned off: " + ex.Message);
            }
        }

        // The meshes that show the texture being moved (the checked meshes in multimesh).
        private void CollectGridSources(List<RawTextureSource> results)
        {
            results.Clear();
            if (!target || document == null) return;
            if (MultiMeshPainting && (emptyViewReason != null || !WorkChecklistChecked(target, slot))) return;
            if (!MultiMeshPainting || mode != multiMode)
                AddGridSource(results, target, slot, LookupOriginalMaskMaterial(target, slot), surface, document);
            else foreach (var item in multiTargets)
            {
                if (!item.Visible || item.Property != document.Property || item.Document != document || !WorkChecklistChecked(item.Renderer, item.Slot)) continue;
                AddGridSource(results, item.Renderer, item.Slot, item.Original, IsPrimaryGroupPreview(item) ? surface : item.Surface, item.Document);
            }
        }

        private void AddGridSource(List<RawTextureSource> results, Renderer renderer, int index, Material original,
            TexturePaintSurface geometry, TexturePaintDocument working)
        {
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || working == null || geometry == null ||
                geometry.MissingHairGlossUvs || !PaintSurfaceVisibility.DrawsPaintSurface(renderer, original)) return;
            results.Add(new RawTextureSource {
                Renderer = renderer, Slot = index, Original = original, Document = working,
                Scale = geometry.Scale, Offset = geometry.Offset, UvChannel = geometry.UvChannel,
                Surface = geometry, UseSurfaceUvs = UsesHairGlossShaderMapping(original, working.Property)
            });
        }

        private void DrawGridOn(Camera camera, RawTextureSource source, Texture grid)
        {
            Renderer renderer = source.Renderer;
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) return;
            Mesh mesh = ClothingUvController.MeshForRenderer(renderer);
            if (!mesh) return;
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, source.Slot);
            if (submesh < 0) return;
            long key = GarmentGuideKey(renderer, source.Slot);
            RawDrawPiece piece;
            if (!gridPieces.TryGetValue(key, out piece)) gridPieces.Add(key, piece = new RawDrawPiece());
            piece.Pass = gridPass;
            if (!piece.Material) piece.Material = new Material(gridShader) { hideFlags = HideFlags.HideAndDontSave, name = "Texture Painting - guide grid" };
            piece.Material.mainTexture = grid;
            piece.Material.color = Color.white;
            var draws = source.Original && source.Original.renderQueue > 2500 ? gridTransparent : gridOpaque;
            DrawRawSurface(draws, piece, source, mesh, submesh, piece.Material);
        }

        // A see-through image of the grid lines over the texture's 0..1 square, at most 2048 pixels on a side.
        private Texture PlacementGridImage()
        {
            int width = document.Width, height = document.Height, cell = placementGridCell;
            Color color = PlacementGridColor;
            bool repeat = surface != null && surface.Repeat;
            if (gridImage && gridImage.IsCreated() && gridImageWidth == width && gridImageHeight == height &&
                gridImageCell == cell && gridImageColor == color && gridImageRepeat == repeat) return gridImage;
            float shrink = Mathf.Min(1f, 2048f / Mathf.Max(width, height));
            int w = Mathf.Max(8, Mathf.RoundToInt(width * shrink)), h = Mathf.Max(8, Mathf.RoundToInt(height * shrink));
            if (gridImage && (gridImage.width != w || gridImage.height != h)) ReleaseGridImage();
            if (!gridImage)
            {
                gridImage = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                gridImage.name = "Texture Painting - guide grid";
                gridImage.hideFlags = HideFlags.HideAndDontSave;
                gridImage.useMipMap = true;           // far away, lines fade instead of breaking up
                gridImage.autoGenerateMips = true;
                gridImage.filterMode = FilterMode.Trilinear;
                gridImage.anisoLevel = 4;
            }
            gridImage.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            if (!gridImage.IsCreated() && !gridImage.Create()) throw new InvalidOperationException("There is not enough graphics memory for the grid.");
            if (!gridWriter)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                if (!shader) throw new InvalidOperationException("The grid drawing shader is unavailable.");
                gridWriter = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                gridWriter.SetInt("_SrcBlend", 1); gridWriter.SetInt("_DstBlend", 0);
                gridWriter.SetInt("_Cull", 0); gridWriter.SetInt("_ZWrite", 0); gridWriter.SetInt("_ZTest", 8);
            }
            RenderTexture previous = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            try
            {
                RenderTexture.active = gridImage;
                GL.sRGBWrite = gridImage.sRGB;
                // Clear to the line color with no opacity so softened line edges do not turn dark.
                GL.Clear(false, true, new Color(color.r, color.g, color.b, 0f));
                GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    if (!gridWriter.SetPass(0)) throw new InvalidOperationException("Could not draw the grid.");
                    GL.Begin(GL.QUADS);
                    try
                    {
                        GL.Color(color);
                        // Lines are 3 pixels of a 2048 image wide (2 pixels on smaller images).
                        float hx = Mathf.Max(1f / w, 1.5f / 2048f), hy = Mathf.Max(1f / h, 1.5f / 2048f);
                        int count = PlacementGridMath.LineCount(width, cell);
                        for (int k = 0; k < count; k++) GridQuad((float)k * cell / width - hx, 0f, (float)k * cell / width + hx, 1f);
                        count = PlacementGridMath.LineCount(height, cell);
                        for (int k = 0; k < count; k++) GridQuad(0f, (float)k * cell / height - hy, 1f, (float)k * cell / height + hy);
                    }
                    finally { GL.End(); }
                }
                finally { GL.PopMatrix(); }
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
            gridImageWidth = width; gridImageHeight = height; gridImageCell = cell; gridImageColor = color; gridImageRepeat = repeat;
            return gridImage;
        }

        private static void GridQuad(float x0, float y0, float x1, float y1)
        {
            GL.Vertex3(x0, y0, 0); GL.Vertex3(x1, y0, 0); GL.Vertex3(x1, y1, 0); GL.Vertex3(x0, y1, 0);
        }

        private void ReleaseGridCommands()
        {
            if (gridOpaque != null)
            {
                if (gridCamera) gridCamera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, gridOpaque);
                gridOpaque.Release(); gridOpaque = null;
            }
            if (gridTransparent != null)
            {
                if (gridCamera) gridCamera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, gridTransparent);
                gridTransparent.Release(); gridTransparent = null;
            }
            gridCamera = null; gridLastRaw = null;
        }

        private void ReleaseGridImage()
        {
            if (gridImage) { gridImage.Release(); UnityEngine.Object.Destroy(gridImage); }
            gridImage = null; gridImageWidth = 0;
        }

        private void ReleasePlacementGrid3D()
        {
            if (gridOpaque == null && gridPieces.Count == 0 && !gridImage && !gridWriter) return;
            ReleaseGridCommands();
            foreach (var piece in gridPieces.Values) piece.Release();
            gridPieces.Clear(); gridStalePieces.Clear(); gridSources.Clear();
            ReleaseGridImage();
            if (gridWriter) UnityEngine.Object.Destroy(gridWriter);
            gridWriter = null;
        }
    }
}
