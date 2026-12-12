using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Line through Ellipse are passed to the GPU by numeric value.
        private enum DrawMode { Freehand, Line, Curve, Rectangle, Ellipse, Bucket, Spray, BrushShape }
        private static readonly GUIContent[] ShapeStyles = { new GUIContent("Outline"), new GUIContent("Filled") };
        private DrawMode drawMode;
        private DrawMode? nextDrawingMode;
        private bool filledShape;
        private int? pendingStyle;
        private float bucketTolerance = .1f;
        private int bucketPadding = 1;
        private DrawingSession drawing;
        // Paint and Eraser share the current guide. Other tools retain their own stroke options.
        private bool DrawingTool { get { return tool == 0 || tool == 1; } }
        private bool StraightStroke { get { return !DrawingTool && straight; } }
        private bool DrawingMode { get { return DrawingTool && drawMode != DrawMode.Freehand && drawMode != DrawMode.Spray; } }
        private bool StretchDrawing { get { return DrawingTool && drawMode == DrawMode.BrushShape; } }
        private bool SolidDrawing { get { return DrawingMode && (drawMode == DrawMode.Bucket || StretchDrawing || ClosedDrawing && filledShape); } }
        private bool BucketUnavailable { get { return IsNormalTarget && !StrokeErases && !PaintingMask; } }
        private bool ClosedDrawing { get { return drawMode == DrawMode.Rectangle || drawMode == DrawMode.Ellipse; } }
        private string DrawingHelp
        {
            get
            {
                if (drawMode == DrawMode.Bucket) return tool == 1 ? "Erase the connected area of matching color on this layer." : "Click a connected area of matching color to fill it.";
                if (StretchDrawing) return "Drag from the center. Shift keeps the brush proportions.";
                if (drawMode == DrawMode.Curve) return "Drag between endpoints, then drag the pink handle to bend the curve.";
                if (ClosedDrawing) return drawMode == DrawMode.Ellipse ? "Hold Shift for a circle." : "Hold Shift for a square.";
                return tool == 1 ? "Drag between two points to erase a line." : "Drag between two points to draw a line.";
            }
        }

        private void ChooseDrawingMode(DrawMode modeChoice)
        {
            nextDrawingMode = null;
            dragPaintMode = false;
            drawMode = modeChoice;
        }

        // Apply at Layout, before deciding which controls are present this frame.
        private void ApplyDrawingChoice()
        {
            if (nextDrawingMode.HasValue && DrawingTool) ChooseDrawingMode(nextDrawingMode.Value);
            if (pendingStyle.HasValue && DrawingTool)
            {
                filledShape=pendingStyle.Value==1;
                pendingStyle=null;
            }
        }

        // The toolbar must keep its hit targets in place as the hint changes.
        private static bool InlineDrawingHelp(float width) { return width >= 480f; }

        private void DrawDrawingTools(UiTheme theme)
        {
            DrawPaintModeTiles(theme, toolsWidth);
            if (!DrawingMode) return;
            if (ClosedDrawing)
            {
                bool inline=InlineDrawingHelp(toolsWidth);
                if (inline) GUILayout.BeginHorizontal();
                int current=filledShape ? 1 : 0;
                int style=inline ? GUILayout.Toolbar(current, ShapeStyles, GUILayout.Width(168)) : GUILayout.Toolbar(current, ShapeStyles);
                if (current!=style) pendingStyle=style;
                GUILayout.Label(DrawingHelp, theme.MeshDetail);
                if (inline) GUILayout.EndHorizontal();
            }
            if (StretchDrawing) GUILayout.Label(DrawingHelp, theme.MeshDetail);
            if (drawMode == DrawMode.Bucket)
            {
                if (BucketUnavailable) GUILayout.Label("Choose a stroke or shape to paint relief.",theme.MeshDetail);
                else
                {
                    PairBegin();
                    bucketTolerance = PaintSlider("Tolerance", bucketTolerance * 100, 0, 100, "%", DrawingHelp, theme, false) / 100;
                    PairNext();
                    bucketPadding = Mathf.RoundToInt(PaintSlider(tool == 1 ? "Erase padding" : "Fill padding", bucketPadding, 0, 8, " px",
                        "Extend the affected area to cover thin gaps along soft edges. Set to 0 for an exact match. High values can cover thin outlines.", theme, false));
                    PairEnd();
                }
            }
            if (drawMode == DrawMode.Curve)
            {
                DrawCurveButtons(theme,true);
                GUILayout.Label(DrawingHelp, theme.MeshDetail);
            }
            if (!preferGpu) GUILayout.Label("Choose GPU under Painting engine to use the drawing tools.", theme.MeshDetail);
        }

        private void DrawCurveButtons(UiTheme theme,bool allowed)
        {
            bool was=GUI.enabled;
            GUILayout.BeginHorizontal();
            GUI.enabled=allowed && drawing!=null && drawing.Adjusting && !drawing.Dragging && !HasPendingConfirmation;
            if (GUILayout.Button("Apply curve")) FinishDrawing();
            if (GUILayout.Button("Cancel",theme.DangerWrappedButton)) CancelJobs();
            GUI.enabled=was;
            GUILayout.EndHorizontal();
        }

        private sealed class DrawingSession
        {
            internal DrawMode Mode;
            internal bool Canvas, Group, Wrap, Linked, Dragging, Adjusting, Done, Filled;
            internal bool LiningOnly, LiningFound;
            internal float LiningMaximum;
            internal bool Stretch { get { return Mode == DrawMode.BrushShape; } }
            internal float Pressure;
            internal Vector2 StampFraction = Vector2.one;
            internal int Revision, Control;
            internal Vector2 Start, End, Bend;
            internal Rect Image;
            internal Camera Camera;
            internal TexturePaintSurface Main, Companion;
            internal TextureBrushShape Tip;
            internal readonly List<PaintSample> Samples = new List<PaintSample>();
            internal readonly List<GpuPaintTarget> Targets = new List<GpuPaintTarget>();
            internal readonly List<DrawingBatch> Batches = new List<DrawingBatch>();
            internal float Units, Reach, Depth;
            internal Dictionary<TexturePaintDocument,BucketBounds> FillBounds;
            internal readonly Dictionary<int,PaintLining> LiningPairs = new Dictionary<int,PaintLining>();
            internal readonly Dictionary<int,TexturePaintWrapPatch> Charts=new Dictionary<int,TexturePaintWrapPatch>();
            internal readonly Dictionary<int,MultiWrapGeometry.PreparedPatch> GroupCharts=new Dictionary<int,MultiWrapGeometry.PreparedPatch>();
        }

        private void BeginDrawing(Event e, int control, Camera view, TexturePaintSurface.Hit hit, Rect image)
        {
            if (!preferGpu || gpuFailed)
            {
                Message("Drawing tools need GPU painting. Check Surface and engine.");
                return;
            }
            if (drawMode == DrawMode.Bucket && BucketUnavailable)
            {
                Message("Choose a stroke or shape to paint relief.");
                return;
            }
            LoadGpuApi();
            TexturePaintGpuNative.RequireDrawing();
            bool canvas = view == null;
            bool group = !canvas && PaintAcrossCheckedMeshes;
            bool only = !canvas && LiningTool && LiningPreferences.Only;
            bool lining = !canvas && LiningTool && LiningPreferences.Enabled && PrepareLining(group);
            // A failed lining-only request changes the next stroke to Outer.
            // Don't put the current shape onto the outside by surprise.
            if (only && !lining) return;
            var state = new DrawingSession {
                Mode = drawMode, Filled = ClosedDrawing && filledShape,
                LiningOnly = only, LiningMaximum = lining ? LiningPreferences.Millimeters * .001f : 0f,
                Pressure = PenPressure.Enabled ? PenPressure.Current : 1f, Canvas = canvas, Camera = view,
                Image = image, Group = group, Wrap = !canvas && wrapSurface, Main = canvas ? canvasMesh : surface,
                Start = e.mousePosition, End = e.mousePosition, Bend = e.mousePosition, Control = control,
                Units = canvas ? 1f/image.height : WorldRadius(view, hit.Point) / radius,
                Depth = canvas || view.orthographic ? 0 : view.WorldToScreenPoint(hit.Point).z
            };
            if (drawMode != DrawMode.Bucket && !state.Filled && brushShape != null)
            {
                state.Tip = StrokeShape(group, state.Stretch);
                // Filtering uses the same square texture as Freehand, even for a
                // flipped or recolored image. Keep the original bounds for sizing.
                if (state.Stretch) state.StampFraction = new Vector2(brushShape.Width,brushShape.Height) / brushShape.Side;
            }
            var first = new PaintSample {
                OwnerSurface = group ? multiHitSurface : state.Main, Hit = hit,
                Right = canvas ? Vector3.right : view.transform.right, Up = canvas ? Vector3.up : view.transform.up,
                View = canvas ? new Vector3(0,0,5) : view.transform.position
            };
            state.Samples.Add(first);
            if (canvas) AppendImageMirrors(state.Samples, first, true);
            else if (showMirror)
            {
                TexturePaintSurface.Hit other;
                TexturePaintSurface receiver;
                if (MirrorDabHit(hit, radius * state.Units, out other, out receiver, brushSource:first.OwnerSurface))
                {
                    var second = first;
                    second.Hit = other;
                    second.OwnerSurface = group ? receiver : surface;
                    second.View = TexturePaintSurface.ReflectPoint(first.View, MirrorOrigin, MirrorNormal);
                    second.Right = TexturePaintSurface.ReflectDirection(first.Right, MirrorNormal);
                    second.Up = TexturePaintSurface.ReflectDirection(first.Up, MirrorNormal);
                    state.Samples.Add(second);
                }
            }
            string label = drawMode == DrawMode.Bucket ? (tool == 1 ? "Bucket erase" : "Bucket fill") :
                (tool == 1 ? "Erase " : "Draw ") + (state.Stretch ? "brush shape" : drawMode.ToString().ToLowerInvariant());
            try
            {
                if (group) BeginMultiStroke(label);
                else
                {
                    state.Linked = canvas ? canvasCompanion != null : PrepareCompanion();
                    if (state.Linked) state.Companion = canvas ? canvasCompanion : companionSurface;
                    if (canvas) BeginCanvasPaintStroke(label);
                    else BeginModelPaintStroke(label);
                }
                finishStroke = false;
                if (state.Mode == DrawMode.Bucket)
                {
                    jobs.Enqueue(DrawBucket(state).GetEnumerator());
                    finishStroke = true;
                    return;
                }
                if (state.LiningOnly) ApplyLiningProtection(group);
                drawing = state;
                state.Dragging = gesture = true;
                canvasStroke = canvas;
                paintHotControl = GUIUtility.hotControl = control;
                jobs.Enqueue(DrawShapes(state).GetEnumerator());
            }
            catch { CancelJobs(); throw; }
        }

        private void FinishDrawing()
        {
            drawing.Done = true;
            drawing = null;
            gesture = false;
            finishStroke = true;
            ReleasePaintControl();
        }

        private void ContinueDrawing(Event e)
        {
            var state = drawing;
            if (!state.Dragging)
            {
                if (state.Adjusting && !HasPendingConfirmation && e.type == EventType.MouseDown && e.button == 0 &&
                    (e.mousePosition-state.Bend).sqrMagnitude <= 144 && GUIUtility.hotControl == 0 &&
                    (state.Canvas || !PointerOverPaintUi(e.mousePosition)))
                {
                    state.Dragging = true;
                    GUIUtility.hotControl = paintHotControl = state.Control;
                    e.Use();
                }
                return;
            }
            bool repaint = e.type == EventType.Repaint;
            bool up = repaint ? !Input.GetMouseButton(0) : e.rawType == EventType.MouseUp && e.button == 0;
            if (!(up || repaint || (e.rawType == EventType.MouseDrag && e.button == 0))) return;
            Vector2 point = e.mousePosition;
            if (state.Adjusting)
            {
                if (point != state.Bend) { state.Bend = point; state.Revision++; }
            }
            else
            {
                // The stylus reports zero as it lifts. Keep the last preview,
                // including while the user is adjusting a curve's midpoint.
                if (!up && PenPressure.Enabled && PenPressure.PenNear)
                {
                    float pressure=PenPressure.Current;
                    if (pressure>0 && pressure!=state.Pressure) { state.Pressure=pressure; state.Revision++; }
                }
                if (e.shift && (state.Stretch || state.Mode == DrawMode.Rectangle || state.Mode == DrawMode.Ellipse))
                {
                    var delta = point-state.Start;
                    Vector2 ratio=state.StampFraction;
                    float side = Mathf.Max(Mathf.Abs(delta.x)/ratio.x, Mathf.Abs(delta.y)/ratio.y);
                    point = state.Start + new Vector2(Mathf.Sign(delta.x)*ratio.x, Mathf.Sign(delta.y)*ratio.y)*side;
                }
                if (point != state.End)
                {
                    state.End = point;
                    state.Bend = (point+state.Start)*.5f;
                    state.Revision++;
                }
            }
            if (up)
            {
                if (state.Mode != DrawMode.Curve) FinishDrawing();
                else
                {
                    state.Adjusting = true;
                    state.Dragging = false;
                    if (GUIUtility.hotControl == paintHotControl) GUIUtility.hotControl = 0;
                }
            }
            if (!repaint && e.type != EventType.Used) e.Use();
        }

        private void DrawCurveHandle()
        {
            if (!drawing.Adjusting || Event.current.type != EventType.Repaint) return;
            Vector2 p = drawing.Bend;
            var color = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(p.x-6,p.y-6,12,12),Texture2D.whiteTexture);
            GUI.color = new Color(1,.52f,.75f);
            GUI.DrawTexture(new Rect(p.x-5,p.y-5,10,10),Texture2D.whiteTexture);
            GUI.color = color;
        }
    }
}
