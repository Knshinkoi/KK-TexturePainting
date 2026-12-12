using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.213): the Grid bake effect (designed with the user on 2026-12-06). Square,
    // hexagon, triangle or brick grids as lines, filled cells or a checker, laid on the fabric, wrapped
    // around the garment or flat on the texture. Preview grid measures where every texel lies once;
    // after that the shape, size, angle, softness, opacity, color and start point redraw the preview
    // by themselves (live), a few milliseconds of work per frame so the sliders stay smooth. Normal
    // maps (raised or recessed lines) update when Update preview is pressed.
    internal sealed partial class TexturePaintingPanel
    {
        private const int GridEffect = -4;
        private const int GridFabric = 0, GridWrap = 1, GridFlat = 2;
        private const string GridColorId = "texture-paint-bake-grid";

        private static readonly GUIContent[] GridAreaOptions = {
            new GUIContent("Inside mesh UVs", "Draw the grid on every part of the texture the mesh uses. Unused space stays clear."),
            new GUIContent("Current selection", "Draw the grid only on the pixels, faces or UV islands you selected."),
            new GUIContent("Painted area of active layer", "Draw the grid only where the active layer has paint. Faint paint gets a fainter grid.")
        };
        private static readonly GUIContent[] GridScopeOptions = {
            new GUIContent("Checked meshes", "Draw the grid on this type of texture on every checked mesh that has it."),
            new GUIContent("Shown in 2D", "Draw the grid only on the material shown in the 2D view.")
        };
        private static readonly GUIContent[] GridColorInks = {
            new GUIContent("Color", "Draw the grid in Grid color and keep the texture's transparency."),
            new GUIContent("Transparency", "Make the grid see-through instead, like a net or mesh fabric. The color stays.")
        };
        private static readonly GUIContent[] GridNormalInks = {
            new GUIContent("Raised lines", "The grid stands up from the surface, like piping or quilted seams."),
            new GUIContent("Recessed lines", "The grid sinks into the surface, like grooves or the gaps between tiles.")
        };
        private static readonly GUIContent[] GridMaskChannels = {
            new GUIContent("RGB", "Draw the grid on red, green and blue together."),
            new GUIContent("Red", "Draw the grid on the red channel only. The brightness of Grid color is used."),
            new GUIContent("Green", "Draw the grid on the green channel only. The brightness of Grid color is used."),
            new GUIContent("Blue", "Draw the grid on the blue channel only. The brightness of Grid color is used."),
            new GUIContent("Alpha", "Draw the grid on the alpha channel only. The brightness of Grid color is used.")
        };
        private static readonly GUIContent[] GridSwatches = {
            new GUIContent("Black", "Draw the grid with the black value of the clothing color mask."),
            new GUIContent("Red", "Draw the grid with the red value of the clothing color mask."),
            new GUIContent("Green", "Draw the grid with the green value of the clothing color mask."),
            new GUIContent("Blue", "Draw the grid with the blue value of the clothing color mask.")
        };
        private static readonly GUIContent[] GridShapeOptions = {
            new GUIContent("Square", "Square cells in straight rows and columns, like graph paper or a plaid base."),
            new GUIContent("Hexagon", "Six-sided cells that fit together like a honeycomb."),
            new GUIContent("Triangle", "Triangles pointing up and down in rows."),
            new GUIContent("Brick", "Rows of bricks twice as wide as they are tall, every other row shifted by half a brick.")
        };
        private static readonly GUIContent[] GridDrawOptions = {
            new GUIContent("Lines", "Only the lines between cells. The cells keep the texture underneath."),
            new GUIContent("Filled cells", "Fill every cell and leave a gap as wide as Line width between them, like tiles with grout."),
            new GUIContent("Checker", "Fill every other cell. On hexagons, one cell in three, so no two filled cells touch.")
        };
        private static readonly GUIContent[] GridLayoutOptions = {
            new GUIContent("Follow fabric UVs", "Size the cells from the fabric in 3D, following each UV piece. Cells look the same size on sleeves and shoulders; the grid can restart where two pieces meet."),
            new GUIContent("Wrap around", "One continuous grid wrapped around an upright garment. Rows stay level, and the repeat meets itself at the back."),
            new GUIContent("Flat on texture", "Straight on the 2D texture, ignoring the 3D shape. Sizes are in texture pixels, and cells stretch where the texture is stretched.")
        };

        private NoiseArea gridArea;
        private bool gridViewedOnly, gridTransparency, gridRecessed, gridMirror = true;
        private int gridLineDirection; // By Claude (0.50.243): Square + Lines: 0 both, 1 vertical only, 2 horizontal only
        private static readonly GUIContent[] GridLineDirections = {
            new GUIContent("Both directions", "Lines both ways, as a grid."),
            new GUIContent("Vertical lines", "Only the up-and-down lines: stripes. Cell size sets the gap between them; Angle turns them (diagonal stripes)."),
            new GUIContent("Horizontal lines", "Only the side-to-side lines: stripes. Cell size sets the gap between them; Angle turns them (diagonal stripes).") };
        private int GridShapeForLook { get { return gridShape == TextureGridBake.Square && gridDraw == TextureGridBake.Lines && gridLineDirection != 0 ? (gridLineDirection == 1 ? TextureGridBake.VerticalLines : TextureGridBake.HorizontalLines) : Mathf.Clamp(gridShape, 0, 3); } }
        private int gridShape, gridDraw, gridLayout = GridFabric, gridChannel, gridSwatch = 1, gridSettingsMode = -1;
        private float gridCellMm = 20, gridLineMm = 1, gridSoftMm, gridCellPx = 32, gridLinePx = 2, gridSoftPx, gridAngle;
        private float gridOpacity = 100, gridDepth = 50;
        private Color GridColor
        {
            get { return ColorPreferences.Get(GridColorId, new Color(.08f, .08f, .1f, 1f)); }
            set { ColorPreferences.Set(GridColorId, value); }
        }

        // Where the grid starts (a corner of a cell; the middle of a hexagon), clicked on the model.
        private TexturePaintDocument gridPickTarget;
        private TexturePaintSurface gridStartSurface;
        private int gridStartFace = -1, gridStartRevision;
        private Vector3 gridStartPoint;
        private Vector2 gridStartPixel;

        private sealed class GridCapture
        {
            internal NoiseSource Source;
            internal readonly List<GridTexels> Outputs = new List<GridTexels>();
            internal readonly Dictionary<TexturePaintSurface, Vector2[]> Fabric = new Dictionary<TexturePaintSurface, Vector2[]>();
            internal int Layout, Mode;
            internal bool Mirror, WrapFlat, Normals, Overlay;
            internal Vector3 MirrorOrigin, MirrorNormal;
            internal string GeometryKey;
            internal TexturePatternProjection Wrap;
            internal long Bytes;
        }

        private struct GridLook
        {
            internal int Shape, Draw, Channels, Swatch;
            internal bool Wrapped, Transparency, Linear;
            internal double Cell, Cos, Sin, OriginU, OriginV, OriginW, WindX, WindY;
            internal float HalfWidth, Soft, Strength, Sign;
            internal Color32 Color;
            internal TextureNoiseBake.Ink Kind;
        }

        private GridCapture gridCapture;
        private Action gridRequest;
        private bool gridCapturing;
        private long gridScratch;
        private string gridFailedGeometry;
        private IEnumerator<int> gridRender;
        private List<NoiseOutput> gridRendered;
        private int gridRenderKey, gridShownKey;
        private float gridRenderStarted, gridLastInstall;

        private bool GridPreview { get { return bakePreview != null && bakePreview.Effect == GridEffect; } }
        private long GridWorkspaceBytes
        {
            get
            {
                long bytes = gridScratch;
                var capture = gridCapture;
                if (capture == null) return bytes;
                bytes += capture.Bytes + capture.Source.Bytes;
                if (capture.Source.Members != null) foreach (var member in capture.Source.Members) bytes += member.Bytes;
                return bytes;
            }
        }
        private bool PlacingGridStart { get { return gridPickTarget != null && gridPickTarget == document && bakeOpen && bakeEffect == BakeGridTile; } }
        private bool GridMirrorActive { get { return showMirror && gridMirror && gridLayout != GridFlat && PaintRoot; } }
        private bool UseCheckedGrid() { return !gridViewedOnly && CanGroupNoise(); }

        private bool GridShowsColor(int paintMode)
        {
            return !NormalMode(paintMode) && paintMode != ClothingMaskMode && !(paintMode == 0 && gridTransparency);
        }

        // ---- Panel ----

        private void DrawGridBake(UiTheme theme)
        {
            if (document == null || !target) { GUILayout.Label("Choose a texture on the model first.", theme.MeshDetail); return; }
            if (gridSettingsMode != mode)
            {
                gridSettingsMode = mode;
                gridChannel = PaintChannel;
            }
            bool before = GUI.enabled, preview = GridPreview, normals = NormalMode(mode);
            bool available = before && !Busy && !gesture && !finishStroke && !uniformHeld && !Placing && !HasPendingConfirmation && bakeJob == null;
            bool owns = !preview || (gridCapture != null && ViewingNoiseSource(gridCapture.Source));
            GUI.enabled = available && !preview;
            GUILayout.Label("Apply grid to", theme.MeshDetail);
            gridArea = (NoiseArea)GUILayout.Toolbar((int)gridArea, GridAreaOptions, theme.BakeSetting);
            if (preview && gridCapture != null) GUILayout.Label("Preview on " + gridCapture.Source.Label, theme.MeshDetail);
            if (MultiMeshPainting)
            {
                bool grouped = preview ? gridCapture != null && gridCapture.Source.Members != null : CanGroupNoise();
                GUI.enabled = available && !preview && grouped;
                int scope = GUILayout.Toolbar(grouped && !gridViewedOnly ? 0 : 1, GridScopeOptions, theme.BakeSetting);
                if (GUI.enabled) gridViewedOnly = scope == 1;
            }

            // Live settings stay usable while the preview redraws.
            GUI.enabled = before && owns && !HasPendingConfirmation && bakeJob == null && !gridCapturing;
            if (normals) gridRecessed = GUILayout.Toolbar(gridRecessed ? 1 : 0, GridNormalInks, theme.BakeSetting) == 1;
            else if (mode == 0) gridTransparency = GUILayout.Toolbar(gridTransparency ? 1 : 0, GridColorInks, theme.BakeSetting) == 1;
            else if (NoiseChannelChoice(mode)) gridChannel = GUILayout.Toolbar(Mathf.Clamp(gridChannel, 0, 4), GridMaskChannels, theme.BakeSetting);
            else if (mode == ClothingMaskMode) gridSwatch = GUILayout.Toolbar(Mathf.Clamp(gridSwatch, 0, 3), GridSwatches, theme.BakeSetting);
            gridShape = GUILayout.Toolbar(gridShape, GridShapeOptions, theme.BakeSetting);
            gridDraw = GUILayout.Toolbar(gridDraw, GridDrawOptions, theme.BakeSetting);
            if (gridShape == TextureGridBake.Square && gridDraw == TextureGridBake.Lines) // By Claude (0.50.243)
                gridLineDirection = GUILayout.Toolbar(Mathf.Clamp(gridLineDirection, 0, 2), GridLineDirections, theme.BakeSetting);
            gridLayout = GUILayout.Toolbar(gridLayout, GridLayoutOptions, theme.BakeSetting);

            bool flat = gridLayout == GridFlat, lines = gridDraw == TextureGridBake.Lines;
            GridPairBegin();
            if (flat) gridCellPx = GridSlider("Cell size", gridCellPx, 4, 512, 0, " px", "How wide one cell is, in texture pixels. Bricks are twice this wide.", theme);
            else gridCellMm = GridSlider("Cell size", gridCellMm, 2, 300, 0, " mm", "How wide one cell is on the garment. Bricks are twice this wide. Cells keep this size everywhere on the fabric.", theme);
            GridPairNext();
            if (flat) gridLinePx = GridSlider("Line width", gridLinePx, lines ? 1 : 0, 64, 0, " px", lines ? "How thick the lines are, in texture pixels." : "The gap between cells, in texture pixels. 0 leaves no gap.", theme);
            else gridLineMm = GridSlider("Line width", gridLineMm, lines ? .1f : 0, 20, 1, " mm", lines ? "How thick the lines are on the garment." : "The gap between cells on the garment. 0 leaves no gap.", theme);
            GridPairEnd();
            GridPairBegin();
            gridAngle = GridSlider("Angle", gridAngle, -90, 90, 0, "°", "Turn the whole grid. 45° makes squares into diamonds; 30° turns hexagons between pointed and flat tops.", theme);
            GridPairNext();
            if (flat) gridSoftPx = GridSlider("Softness", gridSoftPx, 0, 16, 0, " px", "Soften the edges of the lines and cells, in texture pixels. 0 keeps them crisp.", theme);
            else gridSoftMm = GridSlider("Softness", gridSoftMm, 0, 10, 1, " mm", "Soften the edges of the lines and cells on the garment. 0 keeps them crisp.", theme);
            GridPairEnd();
            GridPairBegin();
            if (normals) gridDepth = GridSlider("Depth", gridDepth, 0, 100, 0, "%", "How deep the grooves are, or how high the raised lines stand.", theme);
            else gridOpacity = GridSlider("Opacity", gridOpacity, 0, 100, 0, "%", "How strong the grid is on the texture.", theme);
            GridPairNext();
            if (GridShowsColor(mode))
            {
                Color chosen = picker.Draw(GridColorId, "Grid color", GridColor, theme, "Display color", false,
                    "Choose the color of the grid. You can use the wheel or enter RGB or hex values. On a single channel, its brightness is used.");
                if (chosen != GridColor) GridColor = chosen;
            }
            GridPairEnd();

            if (showMirror)
            {
                bool before2 = GUI.enabled;
                GUI.enabled = before2 && !flat;
                gridMirror = GUILayout.Toggle(gridMirror, new GUIContent("Follow the painting mirror", flat
                    ? "Flat on texture follows the 2D texture, not the model, so it cannot follow the mirror."
                    : "Make the grid on the far side of the mirror plane a mirror image of the near side, so both sides match."));
                GUI.enabled = before2;
            }

            GUILayout.BeginHorizontal();
            bool armed = PlacingGridStart;
            bool beforePlace = GUI.enabled;
            GUI.enabled = beforePlace && enabled && !UvEditing && placement == null;
            if (GUILayout.Button(new GUIContent(armed ? "Stop placing grid start" : "Place grid start on model",
                "Click the model to put a corner of a cell there (the middle of a hexagon), for example on a seam or the center front. Each click moves it. Backspace stops placing."),
                armed ? theme.BakeSettingOn : theme.BakeSettingAction))
                gridPickTarget = armed ? null : document;
            GUI.enabled = beforePlace && gridStartSurface != null;
            if (GUILayout.Button(new GUIContent("Reset grid start", "Forget the clicked start point. The grid starts from the texture's own origin again."), theme.BakeSettingAction))
            { gridStartSurface = null; gridStartFace = -1; gridStartRevision++; }
            GUI.enabled = beforePlace;
            GUILayout.EndHorizontal();
            if (armed) GUILayout.Label("Click the model to move the grid start. Backspace stops placing.", theme.MeshDetail);
            else if (!enabled) GUILayout.Label("Turn on editing to place the grid start on the model.", theme.MeshDetail);

            GUI.enabled = available;
            bool sourceReady = preview || (UseCheckedGrid() ? multiTargets.Exists(item => item.Visible && EffectAreaAvailable(gridArea, item.Document, item.Surface)) :
                gridArea == NoiseArea.Uvs ? HasSelectionTransferUvsSafe() :
                gridArea == NoiseArea.Selection ? HasViewedEffectSelection() :
                document.Active.Visible && document.Active.Opacity > 0 && document.Active.Tiles.Count > 0);
            if (!sourceReady) GUILayout.Label(gridArea == NoiseArea.Selection ? "Select an area on the texture first." :
                gridArea == NoiseArea.Paint ? "Choose a visible layer with painted pixels." : "This mesh has no usable UVs for this texture.", theme.MeshDetail);
            if (!owns) GUILayout.Label("Return to the previewed texture to change its grid, or keep or discard this preview first.", theme.MeshDetail);
            if (!preview)
            {
                GUI.enabled = available && owns && sourceReady && bakePreview == null && !gridCapturing;
                if (GUILayout.Button(new GUIContent("Preview grid", "Show the grid on the model and in 2D without keeping it yet. After that, the sliders and choices above update it by themselves."), theme.PendingWrappedButton))
                {
                    var doc = document; var layer = doc.Active; var piece = target; int materialSlot = slot;
                    gridRequest = delegate {
                        if (doc != document || doc.Active != layer || piece != target || materialSlot != slot) throw new InvalidOperationException("The active texture or layer changed. Preview again.");
                        StartGridBake(false);
                    };
                }
                if (bakePreview != null) GUILayout.Label("Keep or discard the other bake preview first.", theme.MeshDetail);
            }
            else
            {
                bool stale = normals && gridCapture != null && (GridLookKey() != gridShownKey || GridGeometryKey() != gridCapture.GeometryKey);
                if (normals)
                {
                    GUI.enabled = available && owns && BakePreviewReplaceable();
                    if (GUILayout.Button(new GUIContent("Update preview", "Draw the raised or recessed grid again with the settings above."),
                        stale && GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                        gridRequest = delegate { StartGridBake(true); };
                }
                GUILayout.BeginHorizontal();
                GUI.enabled = available && !gridCapturing;
                if (GUILayout.Button(new GUIContent("Keep as layer", "Keep this grid as an editable layer named Grid. One Undo removes it."), theme.PendingWrappedButton))
                { KeepBakePreview(); ResetGridBake(); }
                if (GUILayout.Button(new GUIContent("Discard", "Remove the grid preview and keep the other layers."), theme.DangerWrappedButton))
                    gridRequest = delegate { DiscardBakePreview(); ResetGridBake(); };
                GUILayout.EndHorizontal();
                GUILayout.Label(normals ? (stale ? "Settings changed: press Update preview to see them." : "Previewing the grid. Change the settings, then press Update preview.")
                    : "The grid on the model follows the settings above as you change them.", theme.MeshDetail);
                if (!enabled || !previewEnabled) GUILayout.Label("Enable editing and Preview while editing to see the result on the model.", theme.MeshDetail);
            }
            GUI.enabled = before;
        }

        // By Claude (0.50.214, 0.50.215): the two columns get a fixed width. Left to expand on their
        // own (0.50.213) they shrank to 40 px, leaving each slider without a track. 0.50.214 measured
        // the row it was drawn in, but wider columns widened that row, so the Work tab grew wider every
        // frame (user video). The width now comes from the window's width, which the columns cannot
        // change, with room for the Layers and Bake effects frames around them (as Paint tools does).
        private bool gridPairs;
        private float gridColumnWidth;
        private const float GridPanelMargin = 120f; // the panel is about 91 px narrower than the window at 100%
        private void GridPairBegin()
        {
            gridColumnWidth = Mathf.Floor((workChooserWidth - GridPanelMargin - 14f) / 2f);
            gridPairs = gridColumnWidth >= 170f;
            if (!gridPairs) return;
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.Width(gridColumnWidth));
        }
        private void GridPairNext()
        {
            if (!gridPairs) return;
            GUILayout.EndVertical();
            GUILayout.Space(14);
            GUILayout.BeginVertical(GUILayout.Width(gridColumnWidth));
        }
        private void GridPairEnd()
        {
            if (!gridPairs) return;
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private float GridSlider(string label, float value, float minimum, float maximum, int decimals, string unit, string explanation, UiTheme theme)
        {
            value = Mathf.Clamp(value, minimum, maximum);
            string shown = value.ToString(decimals == 0 ? "0" : "0.0", CultureInfo.InvariantCulture);
            GUILayout.Label(new GUIContent(label + ": " + shown + unit, explanation));
            float moved = GUILayout.HorizontalSlider(value, minimum, maximum, theme.Skin.horizontalSlider, theme.Skin.horizontalSliderThumb);
            float step = decimals == 0 ? 1f : .1f;
            return Mathf.Clamp(Mathf.Round(moved / step) * step, minimum, maximum);
        }

        // ---- Settings keys ----

        // Everything the live redraw follows.
        private int GridLookKey()
        {
            unchecked
            {
                Color32 c = GridColor;
                int h = GridShapeForLook; // By Claude (0.50.243): the line direction too
                h = h * 31 + gridDraw;
                h = h * 31 + Mathf.RoundToInt((gridLayout == GridFlat ? gridCellPx : gridCellMm) * 100);
                h = h * 31 + Mathf.RoundToInt((gridLayout == GridFlat ? gridLinePx : gridLineMm) * 100);
                h = h * 31 + Mathf.RoundToInt((gridLayout == GridFlat ? gridSoftPx : gridSoftMm) * 100);
                h = h * 31 + Mathf.RoundToInt(gridAngle * 100);
                h = h * 31 + Mathf.RoundToInt(gridOpacity * 10);
                h = h * 31 + Mathf.RoundToInt(gridDepth * 10);
                h = h * 31 + (c.r | c.g << 8 | c.b << 16);
                h = h * 31 + (gridTransparency ? 1 : 0) + (gridRecessed ? 2 : 0) + gridChannel * 4 + gridSwatch * 32;
                h = h * 31 + gridStartRevision;
                return h;
            }
        }

        // Everything that needs the fabric measured again.
        private string GridGeometryKey()
        {
            var c = CultureInfo.InvariantCulture;
            string mirror = "-";
            if (GridMirrorActive)
            {
                Vector3 o = MirrorOrigin, n = MirrorNormal;
                mirror = string.Join(",", new[] { o.x.ToString("0.0000", c), o.y.ToString("0.0000", c), o.z.ToString("0.0000", c),
                    n.x.ToString("0.0000", c), n.y.ToString("0.0000", c), n.z.ToString("0.0000", c) });
            }
            return gridLayout.ToString(c) + "|" + mirror + "|" + mode.ToString(c);
        }

        // ---- Start point ----

        private bool HandleGridPick(Event e, bool overUi)
        {
            if (gridPickTarget == null) return false;
            if (!PlacingGridStart || !enabled || UvEditing)
            {
                gridPickTarget = null;
                return false;
            }
            if (CancelKey.Pressed(e)) // Backspace, never Escape (user rule)
            {
                gridPickTarget = null;
                e.Use();
                return true;
            }
            if (overUi || e.button != 0 || (e.type != EventType.MouseDown && e.type != EventType.MouseDrag && e.type != EventType.MouseUp)) return false;
            if (e.type == EventType.MouseDown)
            {
                GUIUtility.keyboardControl = 0;
                if (!Busy && !gesture && !multiHistory.IsOpen && PaintRoot)
                    Attempt(delegate { PickGridStart(e.mousePosition); });
            }
            e.Use();
            return true;
        }

        private bool DrawGridPlacementCursor(Rect window, Camera camera, Vector2 pointer)
        {
            if (!PlacingGridStart) return false;
            if (AltKey.Held) DrawTextureToolCursor(window, false);
            else if (!inputSuspended && GUIUtility.hotControl == 0 && !PointerOverPaintUi(pointer))
            {
                TexturePaintSurface.Hit hit;
                Color ink = !Busy && PaintRaycast(camera, pointer, out hit) ? FormLightGuideInk : Color.gray;
                Circle(pointer, 7f, FormLightGuideOutline, 3f);
                Circle(pointer, 7f, ink, 1f);
                Circle(pointer, 2f, ink, 1f);
            }
            return true;
        }

        private void PickGridStart(Vector2 pointer)
        {
            Camera camera = Camera.main;
            TexturePaintSurface.Hit hit;
            if (!camera || !PaintRaycast(camera, pointer, out hit))
            {
                Message("Click a visible part of the painting target to place the grid start.");
                return;
            }
            TexturePaintSurface owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
            if (owner == null) return;
            TexturePaintDocument doc = document;
            if (PaintAcrossCheckedMeshes)
            {
                var part = multiTargets.Find(t => t.Surface == owner);
                if (part == null || part.Document == null) return;
                doc = part.Document;
            }
            int a, b, c; float wb, wc;
            if (!owner.FaceWeights(hit.Face, hit.Point, out a, out b, out c, out wb, out wc)) return;
            Vector2 uv = owner.Transform(owner.UV[a] * (1 - wb - wc) + owner.UV[b] * wb + owner.UV[c] * wc);
            gridStartSurface = owner; gridStartFace = hit.Face; gridStartPoint = hit.Point;
            gridStartPixel = new Vector2(uv.x * doc.Width, uv.y * doc.Height);
            gridStartRevision++;
            Message("Grid start placed. Click again to move it, or press Backspace to stop placing.");
        }

        // The start point in the measured coordinates of this capture.
        private void GridOrigin(GridCapture capture, out double u, out double v, out double w)
        {
            u = v = w = 0;
            var owner = gridStartSurface;
            if (owner == null || gridStartFace < 0) return;
            if (capture.Layout == GridFlat) { u = gridStartPixel.x; v = gridStartPixel.y; return; }
            if (capture.Layout == GridFabric)
            {
                Vector2[] coords;
                int a, b, c; float wb, wc;
                if (!capture.Fabric.TryGetValue(owner, out coords) || !owner.FaceWeights(gridStartFace, gridStartPoint, out a, out b, out c, out wb, out wc)) return;
                Vector2 at = coords[a] * (1 - wb - wc) + coords[b] * wb + coords[c] * wc;
                u = at.x; v = at.y;
                return;
            }
            Vector3 point = gridStartPoint;
            if (capture.Mirror && Vector3.Dot(point - capture.MirrorOrigin, capture.MirrorNormal) < 0)
                point = TexturePaintSurface.ReflectPoint(point, capture.MirrorOrigin, capture.MirrorNormal);
            if (capture.WrapFlat) { u = Vector3.Dot(point, capture.Wrap.Right); v = Vector3.Dot(point, capture.Wrap.Up); return; }
            float turn, extension;
            capture.Wrap.WrapParts(point, out turn, out extension);
            u = turn; w = extension; v = point.y;
        }

        private GridLook MakeGridLook(GridCapture capture)
        {
            bool flat = capture.Layout == GridFlat;
            var look = new GridLook
            {
                Shape = GridShapeForLook, Draw = Mathf.Clamp(gridDraw, 0, 2),
                Cell = flat ? gridCellPx : gridCellMm / 1000.0,
                Wrapped = capture.Layout == GridWrap && !capture.WrapFlat,
                Color = GridColor, Channels = 7, Kind = TextureNoiseBake.Ink.Channels,
                Linear = QualitySettings.activeColorSpace == ColorSpace.Linear,
                Strength = capture.Normals ? gridDepth / 100f : gridOpacity / 100f,
                Sign = gridRecessed ? -1 : 1, Swatch = gridSwatch
            };
            look.Cell = Math.Max(1e-5, look.Cell);
            look.HalfWidth = (float)((flat ? gridLinePx : gridLineMm / 1000.0) * .5 / look.Cell);
            look.Soft = (float)((flat ? gridSoftPx : gridSoftMm / 1000.0) / look.Cell);
            double angle = gridAngle * Math.PI / 180;
            look.Cos = Math.Cos(angle); look.Sin = Math.Sin(angle);
            GridOrigin(capture, out look.OriginU, out look.OriginV, out look.OriginW);
            if (look.Wrapped)
            {
                double length = capture.Wrap.WrapLength;
                TextureGridBake.SnapToRepeat(look.Shape, look.Draw, length * look.Cos / look.Cell, length * look.Sin / look.Cell, out look.WindX, out look.WindY);
            }
            int m = capture.Mode;
            if (capture.Normals) look.Kind = TextureNoiseBake.Ink.Normal;
            else if (m == OverlayMode) look.Kind = TextureNoiseBake.Ink.Overlay;
            else if (m == ClothingMaskMode) look.Kind = TextureNoiseBake.Ink.ClothingMask;
            else if (m == 0 && gridTransparency) { look.Channels = 8; look.Transparency = true; }
            else if (NoiseChannelChoice(m) && gridChannel > 0) look.Channels = 1 << (gridChannel - 1);
            return look;
        }

        // ---- Measuring the fabric ----

        private void StartGridBake(bool update)
        {
            if (!CanStartBakeTile(BakeGridTile)) return;
            if (Busy || gesture || finishStroke || Placing || bakeJob != null || gridCapturing) return;
            var previous = bakePreview;
            if (update ? !GridPreview || !BakePreviewReplaceable() || gridCapture == null : previous != null) return;
            var source = update ? gridCapture.Source : CaptureAreaSource(gridArea, UseCheckedGrid());
            if (!ViewingNoiseSource(source) || source.Material != LookupOriginalMaskMaterial(target, slot))
                throw new InvalidOperationException("Return to the texture where you started this preview, or keep or discard it first.");
            var pieces = ResolveNoisePieces(source);
            gridCapturing = true;
            gridRender = null; gridRendered = null;
            jobs.Enqueue(RunGridBake(source, document, pieces, previous).GetEnumerator());
            ReportBakeStatus(BakeGridTile, "Measuring the fabric for the grid…");
        }

        private IEnumerable<int> RunGridBake(NoiseSource src, TexturePaintDocument viewed, List<NoisePiece> pieces, BakePreview previous)
        {
            string failure = null, geometry = GridGeometryKey();
            bool installed = false;
            var capture = new GridCapture { Source = src };
            var outputs = new List<NoiseOutput>();
            long scratchBefore = gridScratch;
            IEnumerator<int> work = null;
            try
            {
                work = BuildGridCapture(capture, pieces, previous).GetEnumerator();
                while (true)
                {
                    if (!active || !InProjectWork || !ViewingNoiseSource(src) || bakePreview != previous) yield break;
                    bool more;
                    try { more = work.MoveNext(); }
                    catch (Exception ex) { failure = ex.Message; yield break; }
                    if (!more) break;
                    yield return 1;
                }
                work.Dispose();
                int key = GridLookKey();
                work = RenderGrid(capture, MakeGridLook(capture), outputs).GetEnumerator();
                while (true)
                {
                    if (!active || !InProjectWork || !ViewingNoiseSource(src) || bakePreview != previous) yield break;
                    bool more;
                    try { more = work.MoveNext(); }
                    catch (Exception ex) { failure = ex.Message; yield break; }
                    if (!more) break;
                    yield return 1;
                }
                try
                {
                    InstallGridOutputs(outputs, previous, viewed);
                    installed = true;
                    gridScratch = scratchBefore;
                    gridCapture = capture;
                    gridShownKey = key;
                    gridLastInstall = Time.realtimeSinceStartup;
                    gridFailedGeometry = null;
                    int count = bakePreview.Documents.Count;
                    ReportBakeStatus(BakeGridTile, "Previewing the grid on " + count + (count == 1 ? " texture." : " textures.") +
                        (capture.Normals ? " Change the settings and press Update preview, or Keep as layer." : " Change the settings to update it, or Keep as layer."));
                }
                catch (Exception ex) { failure = ex.Message; }
            }
            finally
            {
                if (work != null) work.Dispose();
                gridCapturing = false;
                if (!installed)
                {
                    gridScratch = scratchBefore;
                    gridFailedGeometry = geometry;
                    if (failure != null) ReportBakeStatus(BakeGridTile, "Grid: " + failure);
                }
            }
        }

        private IEnumerable<int> BuildGridCapture(GridCapture capture, List<NoisePiece> pieces, BakePreview previous)
        {
            capture.Layout = gridLayout; capture.Mode = mode; capture.Normals = NormalMode(mode); capture.Overlay = mode == OverlayMode;
            capture.Mirror = GridMirrorActive; capture.GeometryKey = GridGeometryKey();
            if (capture.Mirror) { capture.MirrorOrigin = MirrorOrigin; capture.MirrorNormal = MirrorNormal; }
            var surfaces = new List<TexturePaintSurface>();
            foreach (var piece in pieces)
                if (piece.Geometry != null && piece.Geometry.Surface != null && !surfaces.Contains(piece.Geometry)) surfaces.Add(piece.Geometry);
            if (surfaces.Count == 0) throw new InvalidOperationException("Click the garment once so its shape is read, then preview again.");
            if (capture.Layout == GridWrap)
            {
                var wrap = new TexturePatternProjection { Width = 1, Height = 1, Cos = 1, Sin = 0 };
                wrap.FitWrap(surfaces);
                capture.Wrap = wrap; capture.WrapFlat = wrap.FromView;
            }
            else if (capture.Layout == GridFabric)
            {
                var unit = new TexturePatternProjection { Width = 1, Height = 1, Cos = 1, Sin = 0, Fabric = true };
                var groups = new Dictionary<TexturePaintDocument, List<TexturePaintSurface>>();
                foreach (var piece in pieces)
                {
                    if (piece.Geometry == null || piece.Geometry.Surface == null) continue;
                    List<TexturePaintSurface> group;
                    if (!groups.TryGetValue(piece.Destination, out group)) groups[piece.Destination] = group = new List<TexturePaintSurface>();
                    if (!group.Contains(piece.Geometry)) group.Add(piece.Geometry);
                }
                foreach (var group in groups.Values)
                {
                    if (group.Count > 1) TexturePaintFabricPattern.FitShared(group, unit, capture.Fabric);
                    else if (!capture.Fabric.ContainsKey(group[0])) capture.Fabric[group[0]] = TexturePaintFabricPattern.TileCoordinates(group[0], unit);
                    yield return 1;
                }
                if (capture.Mirror) MirrorFabricCoordinates(capture.Fabric, capture.MirrorOrigin, capture.MirrorNormal);
                yield return 1;
            }

            // The chosen area on each destination texture (pieces sharing a texture are merged).
            var masks = new List<NoiseOutput>();
            foreach (var piece in pieces)
            {
                var dst = piece.Destination;
                if (!BakeLayerAvailable(previous, dst)) throw new InvalidOperationException("A destination already has 16 layers.");
                long pixels = (long)dst.Width * dst.Height;
                EnsureWorkspaceGrowth(pixels);
                var mask = NoisePieceCoverage(piece.Source, piece.Geometry, piece.ClipToMesh);
                if (MergeNoiseMask(masks, dst, mask) && mask != piece.Source.Mask) gridScratch += mask.LongLength;
                yield return 1;
            }
            bool wrapped = capture.Layout == GridWrap;
            foreach (var m in masks)
            {
                var dst = m.Doc;
                int count = 0;
                foreach (byte value in m.Mask) if (value != 0) count++;
                if (count == 0) continue;
                long bytes = GridTexels.BytesFor(count, wrapped) + (long)dst.Width * dst.Height;
                EnsureWorkspaceGrowth(bytes);
                gridScratch += bytes;
                var texels = new GridTexels(dst, count, wrapped);
                var taken = new bool[dst.Width * dst.Height];
                foreach (var piece in pieces)
                {
                    if (piece.Destination != dst || piece.Geometry == null) continue;
                    Vector2[] fabric = null;
                    if (capture.Layout == GridFabric && !capture.Fabric.TryGetValue(piece.Geometry, out fabric)) continue;
                    foreach (int step in piece.Geometry.CollectGridTexels(texels, m.Mask, taken, capture.Layout, fabric, capture.Wrap,
                        capture.Mirror, capture.MirrorOrigin, capture.MirrorNormal)) yield return step;
                }
                taken = null;
                gridScratch -= (long)dst.Width * dst.Height;
                if (texels.Count == 0) { gridScratch -= GridTexels.BytesFor(count, wrapped); continue; }
                if (capture.Normals || capture.Overlay)
                {
                    EnsureWorkspaceGrowth(4L * dst.Width * dst.Height);
                    texels.Below = ReadBelowBakePreview(previous, dst, buf => (byte[])buf.Clone());
                    gridScratch += texels.Below.LongLength;
                }
                texels.Revision = dst.GpuRevision;
                capture.Outputs.Add(texels);
                capture.Bytes += texels.Bytes;
                yield return 1;
            }
            if (capture.Outputs.Count == 0) throw new InvalidOperationException("The chosen area has no texels on the mesh.");
        }

        // The far side of the mirror plane copies the fabric places of the matching near-side
        // points, so the grid there is the near side's mirror image.
        private static void MirrorFabricCoordinates(Dictionary<TexturePaintSurface, Vector2[]> fabric, Vector3 origin, Vector3 normal)
        {
            const float cell = .01f;
            var buckets = new Dictionary<long, List<KeyValuePair<Vector3, Vector2>>>();
            foreach (var pair in fabric)
            {
                Vector3[] positions = pair.Key.Positions; Vector2[] coords = pair.Value;
                for (int i = 0; i < positions.Length && i < coords.Length; i++)
                {
                    if (Vector3.Dot(positions[i] - origin, normal) < 0) continue;
                    long key = BucketKey(positions[i], cell, 0, 0, 0);
                    List<KeyValuePair<Vector3, Vector2>> list;
                    if (!buckets.TryGetValue(key, out list)) buckets[key] = list = new List<KeyValuePair<Vector3, Vector2>>();
                    list.Add(new KeyValuePair<Vector3, Vector2>(positions[i], coords[i]));
                }
            }
            foreach (var pair in fabric)
            {
                Vector3[] positions = pair.Key.Positions; Vector2[] coords = pair.Value;
                for (int i = 0; i < positions.Length && i < coords.Length; i++)
                {
                    if (Vector3.Dot(positions[i] - origin, normal) >= 0) continue;
                    Vector3 wanted = TexturePaintSurface.ReflectPoint(positions[i], origin, normal);
                    float best = float.PositiveInfinity; Vector2 found = coords[i];
                    for (int reach = 1; reach <= 3 && float.IsPositiveInfinity(best); reach++)
                        for (int dx = -reach; dx <= reach; dx++)
                            for (int dy = -reach; dy <= reach; dy++)
                                for (int dz = -reach; dz <= reach; dz++)
                                {
                                    List<KeyValuePair<Vector3, Vector2>> list;
                                    if (!buckets.TryGetValue(BucketKey(wanted, cell, dx, dy, dz), out list)) continue;
                                    foreach (var near in list)
                                    {
                                        float d = (near.Key - wanted).sqrMagnitude;
                                        if (d < best) { best = d; found = near.Value; }
                                    }
                                }
                    coords[i] = found;
                }
            }
        }

        private static long BucketKey(Vector3 p, float cell, int dx, int dy, int dz)
        {
            unchecked
            {
                long x = (long)Math.Floor(p.x / cell) + dx, y = (long)Math.Floor(p.y / cell) + dy, z = (long)Math.Floor(p.z / cell) + dz;
                return (x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L);
            }
        }

        // ---- Drawing the grid ----

        private static byte GridByte(float v) { return (byte)Math.Max(0, Math.Min(255, (int)(v + .5f))); }

        private static float GridInkAt(GridTexels t, int k, ref GridLook look)
        {
            double x, y;
            double dv = t.V[k] - look.OriginV;
            if (look.Wrapped)
            {
                double turn = t.U[k] - look.OriginU, de = t.W[k] - look.OriginW;
                x = look.WindX * turn + (de * look.Cos - dv * look.Sin) / look.Cell;
                y = look.WindY * turn + (de * look.Sin + dv * look.Cos) / look.Cell;
            }
            else
            {
                double du = t.U[k] - look.OriginU;
                x = (du * look.Cos - dv * look.Sin) / look.Cell;
                y = (du * look.Sin + dv * look.Cos) / look.Cell;
            }
            float footprint = Math.Max((float)(t.Scale[k] / look.Cell), look.Soft);
            return TextureGridBake.Ink(look.Shape, look.Draw, x, y, look.HalfWidth, footprint);
        }

        private IEnumerable<int> RenderGrid(GridCapture capture, GridLook look, List<NoiseOutput> outputs)
        {
            const int size = TexturePaintDocument.TileSize;
            foreach (var t in capture.Outputs)
            {
                var dst = t.Doc;
                var output = new NoiseOutput { Doc = dst, Revision = dst.GpuRevision };
                outputs.Add(output);
                int columns = (t.Width + size - 1) / size;
                if (look.Kind == TextureNoiseBake.Ink.Normal)
                {
                    foreach (int step in RenderGridNormals(t, look, output, columns)) yield return step;
                    continue;
                }
                byte gray = GridByte(look.Color.r * .299f + look.Color.g * .587f + look.Color.b * .114f);
                for (int k = 0; k < t.Count; k++)
                {
                    if ((k & 2047) == 2047) yield return k;
                    float ink = GridInkAt(t, k, ref look);
                    if (ink <= 0) continue;
                    byte colorWeight = GridByte(ink * look.Strength * t.Weight[k]);
                    if (colorWeight == 0) continue;
                    byte alphaWeight = colorWeight;
                    int bits = look.Channels;
                    byte r = look.Color.r, g = look.Color.g, b = look.Color.b, a = gray;
                    int pixel = t.Pixels[k];
                    if (look.Kind == TextureNoiseBake.Ink.ClothingMask)
                    {
                        r = look.Swatch == 1 ? (byte)255 : (byte)0;
                        g = look.Swatch == 2 ? (byte)255 : (byte)0;
                        b = look.Swatch == 3 ? (byte)255 : (byte)0;
                        bits = 7;
                    }
                    else if (look.Kind == TextureNoiseBake.Ink.Overlay)
                    {
                        // Straight-alpha "over", as Noise does on a skin overlay.
                        bits = 15; a = 255;
                        float below = t.Below == null ? 0 : t.Below[pixel * 4 + 3];
                        float result = colorWeight + below * (1 - colorWeight / 255f);
                        colorWeight = GridByte(255f * colorWeight / Math.Max(1f, result));
                    }
                    else if (look.Transparency) a = 0;
                    else if (bits != 7) r = g = b = a = gray;
                    int x = pixel % t.Width, y = pixel / t.Width;
                    byte[] tile = GridTile(output.Tiles, y / size * columns + x / size);
                    int i = ((y % size) * size + x % size) * 8;
                    if ((bits & 1) != 0) { tile[i] = r; tile[i + 4] = colorWeight; }
                    if ((bits & 2) != 0) { tile[i + 1] = g; tile[i + 5] = colorWeight; }
                    if ((bits & 4) != 0) { tile[i + 2] = b; tile[i + 6] = colorWeight; }
                    if ((bits & 8) != 0) { tile[i + 3] = a; tile[i + 7] = alphaWeight; }
                }
                yield return t.Count;
            }
        }

        private IEnumerable<int> RenderGridNormals(GridTexels t, GridLook look, NoiseOutput output, int columns)
        {
            const int size = TexturePaintDocument.TileSize;
            if (t.Below == null) yield break;
            EnsureWorkspaceGrowth(4L * t.Width * t.Height);
            var height = new float[t.Width * t.Height];
            for (int p = 0; p < height.Length; p++) height[p] = float.NaN;
            for (int k = 0; k < t.Count; k++)
            {
                if ((k & 4095) == 4095) yield return k;
                height[t.Pixels[k]] = GridInkAt(t, k, ref look) * look.Sign * t.Weight[k] / 255f;
            }
            float slope = look.Strength * 4f;
            for (int k = 0; k < t.Count; k++)
            {
                if ((k & 2047) == 2047) yield return k;
                int pixel = t.Pixels[k], x = pixel % t.Width, y = pixel / t.Width;
                float here = height[pixel];
                float left = x > 0 ? height[pixel - 1] : float.NaN, right = x + 1 < t.Width ? height[pixel + 1] : float.NaN;
                float down = y > 0 ? height[pixel - t.Width] : float.NaN, up = y + 1 < t.Height ? height[pixel + t.Width] : float.NaN;
                if (float.IsNaN(left)) left = here; if (float.IsNaN(right)) right = here;
                if (float.IsNaN(down)) down = here; if (float.IsNaN(up)) up = here;
                float gx = (right - left) * .5f, gy = (up - down) * .5f;
                if (gx == 0 && gy == 0) continue;
                Color32 normal = NormalPaintMath.AddSlope(t.Below, pixel * 4, -gx * slope, -gy * slope, look.Linear);
                byte weight = t.Weight[k];
                byte[] tile = GridTile(output.Tiles, y / size * columns + x / size);
                int i = ((y % size) * size + x % size) * 8;
                tile[i + 1] = normal.g; tile[i + 5] = weight;
                tile[i + 3] = normal.a; tile[i + 7] = weight;
            }
            height = null;
            yield return t.Count;
        }

        private byte[] GridTile(Dictionary<int, byte[]> tiles, int key)
        {
            byte[] tile;
            if (tiles.TryGetValue(key, out tile)) return tile;
            EnsureWorkspaceGrowth(TexturePaintDocument.TileBytes);
            gridScratch += TexturePaintDocument.TileBytes;
            tiles.Add(key, tile = new byte[TexturePaintDocument.TileBytes]);
            return tile;
        }

        private void InstallGridOutputs(List<NoiseOutput> outputs, BakePreview previous, TexturePaintDocument viewed)
        {
            var result = new BakePreview { Effect = GridEffect, Name = "Grid", ViewedDocument = viewed, Multi = MultiMeshPainting };
            var installs = new List<Action>();
            if (previous != null)
                for (int i = 0; i < previous.Documents.Count; ++i)
                    if (!BakeDocumentOpen(previous.Documents[i]) || !previous.Documents[i].CanReplaceBakeLayer(previous.Tokens[i]))
                        throw new InvalidOperationException("The previous Grid layer changed. Keep that layer and preview again.");
            foreach (var output in outputs)
            {
                var dst = output.Doc;
                if (dst.InStroke || dst.HasPendingOpacity || dst.GpuRevision != output.Revision || !BakeDocumentOpen(dst))
                    throw new InvalidOperationException("A destination texture changed while the grid was drawn.");
                if (output.Tiles.Count == 0) continue;
                long added;
                // The tiles move into the layer; the layer's own memory counts them from here on.
                gridScratch -= (long)output.Tiles.Count * TexturePaintDocument.TileBytes;
                installs.Add(dst.PrepareBakeLayerChange(BakeLayerToken(previous, dst), "Grid", output.Tiles, 0, out added));
                result.Documents.Add(dst);
            }
            if (installs.Count == 0) throw new InvalidOperationException("The grid makes no visible change here. Try a wider line, more opacity or another area.");
            var removeOld = PrepareBakePreviewRemovals(previous, result.Documents);
            if (result.Multi) multiHistory.ApplyPreparedResizes(result.Documents, installs, HistoryDocument);
            else installs[0]();
            foreach (var remove in removeOld) remove();
            ForgetBakePreviewGroup(previous);
            foreach (var doc in result.Documents) result.Tokens.Add(doc.UndoToken);
            bakePreview = result; rename = viewed.Active.Name; nextUpload = nextMultiUpload = 0;
        }

        // ---- Each frame ----

        private void ResetGridBake()
        {
            if (picker != null && picker.OpenId == GridColorId) picker.Close();
            gridRequest = null; gridCapture = null; gridRender = null; gridRendered = null; gridScratch = 0;
            gridSettingsMode = -1; gridFailedGeometry = null;
        }

        private void TickGridBake()
        {
            if (picker != null && picker.OpenId == GridColorId &&
                (!active || !InProjectWork || !bakeOpen || bakeEffect != BakeGridTile || document == null || !GridShowsColor(mode))) picker.Close();
            if (gridPickTarget != null && !PlacingGridStart) gridPickTarget = null;
            var next = gridRequest; gridRequest = null;
            if (next != null && active && InProjectWork && !Busy && !uniformHeld && !HasPendingConfirmation)
                try { next(); } catch (Exception ex) { ReportBakeStatus(BakeGridTile, "Grid: " + ex.Message); }
            if (gridCapturing) return;
            if (!GridPreview)
            {
                if (!Busy && (gridCapture != null || gridRender != null || gridScratch != 0)) { gridCapture = null; gridRender = null; gridRendered = null; gridScratch = 0; }
                return;
            }
            try { TickGridLive(); }
            catch (Exception ex)
            {
                gridRender = null; gridRendered = null; gridShownKey = gridRenderKey;
                bakeStatusTile = BakeGridTile; bakeStatusText = "Grid: " + ex.Message;
            }
        }

        // Redraw the preview from the measured texels when a live setting changes: a slice of
        // work per frame, the newest settings winning, so a slider can be dragged smoothly.
        private void TickGridLive()
        {
            var capture = gridCapture;
            if (capture == null || capture.Normals) return;
            if (!active || !InProjectWork || bakeEffect != BakeGridTile || !ViewingNoiseSource(capture.Source) ||
                Busy || gesture || HasPendingConfirmation || !BakePreviewReplaceable())
            { gridRender = null; gridRendered = null; return; }
            string geometry = GridGeometryKey();
            if (geometry != capture.GeometryKey)
            {
                gridRender = null; gridRendered = null;
                if (!Input.GetMouseButton(0) && geometry != gridFailedGeometry) gridRequest = delegate { StartGridBake(true); };
                return;
            }
            int key = GridLookKey();
            float now = Time.realtimeSinceStartup;
            if (gridRender != null && key != gridRenderKey && now - gridRenderStarted < .3f) { gridRender = null; gridRendered = null; }
            if (gridRender == null)
            {
                if (key == gridShownKey || now - gridLastInstall < .03f) return;
                gridScratch = 0;
                gridRenderKey = key; gridRenderStarted = now;
                gridRendered = new List<NoiseOutput>();
                gridRender = RenderGrid(capture, MakeGridLook(capture), gridRendered).GetEnumerator();
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool more = true;
            while (more && clock.ElapsedMilliseconds < 12) more = gridRender.MoveNext();
            if (more) return;
            gridRender = null;
            var rendered = gridRendered; gridRendered = null;
            gridShownKey = gridRenderKey;
            try
            {
                InstallGridOutputs(rendered, bakePreview, document);
                gridLastInstall = Time.realtimeSinceStartup;
                bakeStatusTile = BakeGridTile;
                bakeStatusText = "Previewing the grid on " + bakePreview.Documents.Count + (bakePreview.Documents.Count == 1 ? " texture." : " textures.") +
                    " Change the settings to update it, or Keep as layer.";
            }
            catch (InvalidOperationException ex) { bakeStatusTile = BakeGridTile; bakeStatusText = "Grid: " + ex.Message; }
            finally { gridScratch = 0; }
        }
    }
}
