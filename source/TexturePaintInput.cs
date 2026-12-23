using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Rect inputWindow;
        private int paintHotControl;
        private bool inputSuspended;
        private const float RapidToolPressSeconds = 1f;
        private float lastEraserShortcut = -10f;
        private int lastEraserShortcutFrame = -1;

        private void HandleEraserShortcut(bool freshPress, int frame, float now)
        {
            if (!freshPress || frame == lastEraserShortcutFrame) return;
            lastEraserShortcutFrame = frame;
            bool toggle = mode == 0 && now - lastEraserShortcut < RapidToolPressSeconds;
            lastEraserShortcut = mode == 0 ? now : -10f;
            tool = toggle ? 0 : 1;
            if (toggle) SetMainPaintTransparency(!mainTransparency);
        }

        private readonly TextureBrushSpacing imageStrokeSpacing=new TextureBrushSpacing();
        private readonly List<float> imageStrokeFractions=new List<float>();
        private PointerEventData paintUiPointer;
        private EventSystem paintUiSystem;
        private readonly List<RaycastResult> paintUiHits = new List<RaycastResult>();
        private void ReleasePaintControl()
        {
            if (brushBoxPress != null && brushBoxPress.Stroke != null) brushBoxPress.Stroke.ReleasePreview();
            brushBoxPress = null;
            canvasStroke = false;
            canvasMesh = canvasCompanion = canvasFootprint = null;
            CancelFaceSelection();
            if (paintHotControl != 0 && GUIUtility.hotControl == paintHotControl) GUIUtility.hotControl = 0;
            paintHotControl = 0;
        }
        private static bool TextureTextFocused()
        {
            if (GUIUtility.keyboardControl != 0) return true;
            EventSystem system = EventSystem.current;
            GameObject selected = system ? system.currentSelectedGameObject : null;
            if (!selected) return false;
            foreach (string name in new[] { "InputField", "TMP_InputField" })
            {
                Component field = selected.GetComponent(name); if (!field) continue;
                PropertyInfo focused = field.GetType().GetProperty("isFocused", BindingFlags.Public | BindingFlags.Instance);
                if (focused != null && focused.PropertyType == typeof(bool) && (bool)focused.GetValue(field, null)) return true;
            }
            return false;
        }
        private bool PointerOverPaintUi(Vector2 point)
        {
            if (inputWindow.Contains(point) || checklistBounds.Contains(point) || ToolbarContains(point)) return true;
            EventSystem system = EventSystem.current; if (!system) return false;
            // By Claude (0.41.8): this check ran several times per frame and asked
            // every raycaster, including the scene's physics ones, which painting
            // ignores. Now only screen/canvas UI is asked, once per frame and pixel.
            if (paintUiFrame != Time.frameCount || paintUiSystem != system) { paintUiFrame = Time.frameCount; paintUiAnswers.Clear(); }
            long key = ((long)Mathf.RoundToInt(point.x) << 32) | (uint)Mathf.RoundToInt(point.y);
            bool answer;
            if (paintUiAnswers.TryGetValue(key, out answer)) return answer;
            if (paintUiPointer == null || paintUiSystem != system) { paintUiPointer = new PointerEventData(system); paintUiSystem = system; }
            paintUiPointer.Reset(); paintUiPointer.position = new Vector2(point.x, Screen.height - point.y);
            answer = false;
            // By Claude (0.41.10): a point outside every clickable UI element's
            // screen box cannot be hit by any raycaster, so the full (costly)
            // raycast is only run for points inside one of those boxes.
            // By Claude (0.41.11): collecting the boxes cost about 2.5 ms, so it is
            // refreshed once per second (or when the screen size changes) instead
            // of every frame. A window that appears within that second may briefly
            // be painted under; accepted for the frame-rate gain.
            RefreshPaintUiRects();
            // By Claude (0.43.43): only the UI layers (raycasters) that have an element box
            // under this point are asked. A layer with no box here cannot report a hit,
            // so the answer is the same; a stroke's first frame can test dozens of points.
            paintUiCandidates.Clear();
            if (!paintUiRectsUnbounded)
            {
                Vector2 position = paintUiPointer.position;
                foreach (var group in paintUiGroups)
                {
                    if (group.Unbounded) { paintUiCandidates.Add(group.Owner); continue; }
                    if (!group.Bounds.Contains(position)) continue;
                    for (int i = group.First; i < group.End; i++)
                        if (paintUiRects[i].Contains(position)) { paintUiCandidates.Add(group.Owner); break; }
                }
                if (paintUiCandidates.Count == 0) { paintUiAnswers[key] = false; return false; }
            }
            else paintUiCandidates.AddRange(PaintUiRaycasters());
            foreach (var raycaster in paintUiCandidates)
            {
                if (!raycaster || !raycaster.IsActive()) continue;
                paintUiHits.Clear(); raycaster.Raycast(paintUiPointer, paintUiHits);
                if (paintUiHits.Count > 0) { answer = true; break; }
            }
            paintUiCandidates.Clear();
            paintUiHits.Clear();
            paintUiAnswers[key] = answer;
            return answer;
        }
        private int paintUiFrame = -1;
        private float paintUiRectsDue;
        private Vector2 paintUiRectsScreen;
        private bool paintUiRectsUnbounded;
        private readonly List<Rect> paintUiRects = new List<Rect>();
        private struct PaintUiGroup
        {
            internal UnityEngine.UI.GraphicRaycaster Owner;
            internal Rect Bounds;
            internal int First, End;
            internal bool Unbounded;
        }
        private readonly List<PaintUiGroup> paintUiGroups = new List<PaintUiGroup>();
        private readonly List<UnityEngine.UI.GraphicRaycaster> paintUiCandidates = new List<UnityEngine.UI.GraphicRaycaster>();
        private readonly Vector3[] paintUiCorners = new Vector3[4];

        private void RefreshPaintUiRects()
        {
            if (Time.realtimeSinceStartup < paintUiRectsDue && paintUiRectsScreen.x == Screen.width && paintUiRectsScreen.y == Screen.height) return;
            paintUiRectsDue = Time.realtimeSinceStartup + 1f;
            paintUiRectsScreen = new Vector2(Screen.width, Screen.height);
            CollectPaintUiRects();
        }

        // Screen boxes of every graphic a GraphicRaycaster could report: the same
        // skips it applies (depth -1, not a raycast target, culled), enlarged by a
        // pixel. When a box cannot be computed safely, every point is raycast.
        private void CollectPaintUiRects()
        {
            paintUiRects.Clear(); paintUiGroups.Clear(); paintUiRectsUnbounded = false;
            try
            {
                foreach (var raycaster in PaintUiRaycasters())
                {
                    if (!raycaster || !raycaster.IsActive()) continue;
                    Canvas canvas = raycaster.GetComponent<Canvas>();
                    var group = new PaintUiGroup { Owner = raycaster, First = paintUiRects.Count };
                    if (!canvas) { group.Unbounded = true; paintUiGroups.Add(group); continue; }
                    Camera camera = raycaster.eventCamera;
                    IList<UnityEngine.UI.Graphic> graphics = UnityEngine.UI.GraphicRegistry.GetGraphicsForCanvas(canvas);
                    if (graphics == null) continue;
                    for (int g = 0; g < graphics.Count; g++)
                    {
                        var graphic = graphics[g];
                        if (!graphic || graphic.depth == -1 || !graphic.raycastTarget || graphic.canvasRenderer.cull) continue;
                        graphic.rectTransform.GetWorldCorners(paintUiCorners);
                        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                        for (int c = 0; c < 4; c++)
                        {
                            Vector3 p = paintUiCorners[c];
                            if (camera) { p = camera.WorldToScreenPoint(p); if (p.z < 0) { group.Unbounded = true; break; } }
                            if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.x) || float.IsInfinity(p.y)) { group.Unbounded = true; break; }
                            minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y); maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y);
                        }
                        if (group.Unbounded) break;
                        Rect box = Rect.MinMaxRect(minX - 1f, minY - 1f, maxX + 1f, maxY + 1f);
                        group.Bounds = paintUiRects.Count == group.First ? box : Rect.MinMaxRect(
                            Mathf.Min(group.Bounds.xMin, box.xMin), Mathf.Min(group.Bounds.yMin, box.yMin),
                            Mathf.Max(group.Bounds.xMax, box.xMax), Mathf.Max(group.Bounds.yMax, box.yMax));
                        paintUiRects.Add(box);
                    }
                    group.End = paintUiRects.Count;
                    if (group.Unbounded || group.End > group.First) paintUiGroups.Add(group);
                }
            }
            catch (Exception) { paintUiRectsUnbounded = true; }
        }
        private readonly Dictionary<long, bool> paintUiAnswers = new Dictionary<long, bool>();
        private static IList<BaseRaycaster> paintUiRegistered;
        private static bool paintUiRegistryChecked;
        private readonly List<UnityEngine.UI.GraphicRaycaster> paintUiGraphic = new List<UnityEngine.UI.GraphicRaycaster>();
        private float paintUiGraphicRefresh;
        private List<UnityEngine.UI.GraphicRaycaster> PaintUiRaycasters()
        {
            if (!paintUiRegistryChecked)
            {
                paintUiRegistryChecked = true;
                try
                {
                    Type manager = typeof(BaseRaycaster).Assembly.GetType("UnityEngine.EventSystems.RaycasterManager");
                    MethodInfo get = manager == null ? null : manager.GetMethod("GetRaycasters", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    paintUiRegistered = get == null ? null : get.Invoke(null, null) as IList<BaseRaycaster>;
                }
                catch (Exception) { paintUiRegistered = null; }
            }
            if (paintUiRegistered != null)
            {
                // Unity keeps this list current as raycasters are enabled and disabled.
                paintUiGraphic.Clear();
                for (int i = 0; i < paintUiRegistered.Count; i++) { var g = paintUiRegistered[i] as UnityEngine.UI.GraphicRaycaster; if (g) paintUiGraphic.Add(g); }
            }
            else if (Time.realtimeSinceStartup >= paintUiGraphicRefresh)
            {
                paintUiGraphicRefresh = Time.realtimeSinceStartup + 1f;
                paintUiGraphic.Clear(); paintUiGraphic.AddRange(UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.GraphicRaycaster>());
            }
            return paintUiGraphic;
        }
        // By Claude (0.41.15): Fade > 0 marks a round-brush dab narrower than a texture
        // pixel. It is widened to one pixel and painted fully soft at Fade times
        // the opacity, so very thin lines stay continuous (anti-aliased).
        // By Claude (0.43.22): OpacityScale and FlowScale carry pen pressure; 0 means unchanged.
        private struct PaintSample
        {
            internal TexturePaintSurface.Hit Hit, PreviousSmearHit;
            internal TexturePaintSurface OwnerSurface, PreviousSmearSurface;
            internal Vector3 View, Right, Up, Delta;
            internal float Radius, Fade, OpacityScale, FlowScale, LiningMaximum;
            internal bool StableRound, LiningOnly;
            internal PaintLining Lining;
        }
        private static float DabOpacity(PaintSample s,float value){if(s.OpacityScale>0)value*=s.OpacityScale;return s.Fade>0?value*s.Fade:value;}
        private static float DabFlow(PaintSample s,float value){return s.FlowScale>0?value*s.FlowScale:value;}
        private static float DabSoftness(PaintSample s,float value){return s.Fade>0?Mathf.Max(1f,value):value;}
        // World size of one texture pixel on this face; 0 when unknown.
        private static float TexelWorldSize(TexturePaintSurface s,int face,int width,int height)
        {
            if(s==null||s.Triangles==null||s.Positions==null||s.UV==null||face<0||face*3+2>=s.Triangles.Length||width<1||height<1)return 0f;
            int at=face*3,ia=s.Triangles[at],ib=s.Triangles[at+1],ic=s.Triangles[at+2];
            if(ia>=s.UV.Length||ib>=s.UV.Length||ic>=s.UV.Length)return 0f;
            float world=Vector3.Cross(s.Positions[ib]-s.Positions[ia],s.Positions[ic]-s.Positions[ia]).magnitude;
            Vector2 ua=Vector2.Scale(s.UV[ia],s.Scale),ub=Vector2.Scale(s.UV[ib],s.Scale),uc=Vector2.Scale(s.UV[ic],s.Scale);
            float uv=Mathf.Abs((ub.x-ua.x)*(uc.y-ua.y)-(ub.y-ua.y)*(uc.x-ua.x))*width*height;
            if(!(uv>1e-12f)||!(world>0f))return 0f;
            float size=Mathf.Sqrt(world/uv);
            return float.IsNaN(size)||float.IsInfinity(size)?0f:size;
        }
        // Widen a dab narrower than one texture pixel (round brush, not Smear).
        private void ApplyThinBrush(ref PaintSample s,float texel)
        {
            if(brushShape!=null||tool==4||tool==5||!(texel>0f)||s.Radius>=texel)return;
            s.Fade=Mathf.Clamp(2f*s.Radius/texel,.02f,1f);s.Radius=texel;
        }
        private PaintSample WorldPaintDab(float worldRadius, TexturePaintSurface owner, int face, TexturePaintDocument ownerDoc)
        {
            var sample = new PaintSample { Radius = worldRadius, LiningOnly = LiningTool && LiningPreferences.Only,
                LiningMaximum = LiningTool && LiningPreferences.Enabled ? LiningPreferences.Millimeters * .001f : 0f, StableRound = brushShape == null &&
                Mathf.Abs(brushAspect - 1f) <= .001f && (tool == 0 || tool == 1) && !IsNormalTarget };
            if (!sample.StableRound && ownerDoc != null)
                ApplyThinBrush(ref sample, TexelWorldSize(owner, face, ownerDoc.Width, ownerDoc.Height));
            return sample;
        }

        private void CenterMirror()
        {
            if (!PaintRoot || surface == null) return;
            mirrorPosition = PaintRoot.InverseTransformPoint(surface.Bounds.center);
            mirrorPosition.x = 0; mirrorRotation = Vector3.zero;
        }
        private Vector3 MirrorOrigin { get { return PaintRoot.TransformPoint(mirrorPosition); } }
        private Quaternion MirrorOrientation { get { return PaintRoot.rotation * Quaternion.Euler(mirrorRotation); } }
        private Vector3 MirrorNormal { get { return MirrorOrientation * Vector3.right; } }
        private void AdjustBrushSize(Vector2 wheel)
        {
            float delta = wheel.y != 0 ? wheel.y : wheel.x;
            radius = Mathf.Clamp(radius - delta * Mathf.Max(1f,radius * .05f), 4f, MaximumPaintRadius);
        }

        internal void HandleInput(Rect window) { HandleInput(window, false); }
        internal void HandleInput(Rect window, bool suspended)
        {
            Event e = Event.current;
            inputWindow = window; inputSuspended = suspended;
            if (disposed || !active || e == null) return;
            if (drawing != null)
            {
                if (!drawing.Canvas) ContinueDrawing(e);
                return;
            }
            if (brushBoxPress != null)
            {
                if (!brushBoxPress.OnCanvas)
                    ContinueBrushBox(e,new Rect(0,0,Screen.width,Screen.height),new Rect(),
                        !suspended && brushBoxPress.View && brushBoxPress.View == Camera.main);
                // The canvas owns its hot control inside the window's GUI scope.
                else if (e.alt || AltKey.Held)
                {
                    CancelBrushBoxPress();
                }
                return;
            }
            if (e.rawType == EventType.MouseDown ||
                (e.rawType == EventType.KeyDown && e.keyCode != KeyCode.None && e.keyCode != KeyCode.W))
                lastEraserShortcut = -10f;
            if (HasPendingConfirmation) return;
            if(IsNormalTarget&&tool==3)tool=0;
            if (makerFraming) return;
            if (UvEditing)
            {
                if (picker.HandleOutsideInput(window)) CancelUvModelPointer();
                else HandleUvModelPointer(e, suspended);
                return;
            }
            if (QuickPointerEvent(e))
                ObserveQuickClick(e, false, !suspended && !PointerOverPaintUi(e.mousePosition));
            if (ConsumeBrushAdjustEvent(e)) return;
            int control = GUIUtility.GetControlID(19304781, FocusType.Passive);
            if (canvasStroke)
            {
                // A held click inside the window suspends world input (windowDrag),
                // including while painting the preview. Only the canvas owns its
                // gesture and release; world suspension must not end that stroke.
                return;
            }
            if (e.rawType == EventType.MouseUp && e.button == 0 && gesture)
            {
                if(tool==2 && SelectingFacesOrIslands && !suspended && !e.alt && Camera.main)
                {
                    if(PaintAcrossCheckedMeshes){Vector2 released=e.mousePosition;Camera view=Camera.main;Attempt(delegate{CompleteMultiFaceSelection(view,released);});} // By Claude (0.43.89)
                    else
                    {
                        Vector2 released = e.mousePosition;
                        Camera view = Camera.main;
                        Attempt(delegate { CompleteFaceSelection(view, released); });
                    }
                }
                if (!suspended && !e.alt && !TextureTextFocused() && !PointerOverPaintUi(e.mousePosition) && (tool < 2 || tool == 4 || tool == 5 || tool == CloneTool) && !Spraying && (StraightStroke || Vector2.Distance(lastStrokePoint,e.mousePosition)>.1f))
                    Attempt(delegate { QueueLine(StraightStroke ? lineStart : lastStrokePoint, e.mousePosition); });
                if (tool == CloneTool && !suspended && !e.alt) { Vector2 end = e.mousePosition; Camera view = Camera.main; Attempt(delegate { EndCloneModelStroke(view, end); }); } // By Claude (0.50.77)
                gesture = false; finishStroke = true; ReleasePaintControl(); if (e.type != EventType.Used) e.Use(); return;
            }
            // By Claude (0.50.238): a 2D-view path drag also ends when the button is up and the 2D view no longer saw it.
            if (pathDragKind != 0 && pathDragOnCanvas && (!Input.GetMouseButton(0) || tool != PathTool)) { pathDragOnCanvas = false; EndPathDrag(); }
            // By Claude (0.43.62): a Path drag ends wherever the button is released.
            if (pathDragKind != 0 && !pathDragOnCanvas && (suspended || tool != PathTool || (e.rawType == EventType.MouseUp && e.button == 0))) { EndPathDrag(); if (!suspended && e.type == EventType.MouseUp) e.Use(); return; } // By Claude (0.50.238): a 2D-view drag ends in the 2D view
            // By Claude (0.46.0): a Normals stroke ends wherever the button is released.
            if ((normalsStroke || normalsGizmoDrag) && (suspended || tool != NormalsTool || (e.rawType == EventType.MouseUp && e.button == 0))) { Attempt(EndNormalsStroke); if (!suspended && e.type == EventType.MouseUp) e.Use(); return; }
            if (HandleProjectionInput(e, control)) return; // By Claude (0.50.167)
            if (HandleOmbrePoints(e, control)) return;
            if (suspended) { if (gesture) { gesture = false; finishStroke = true; ReleasePaintControl(); } return; }
            if (picker.HandleOutsideInput(window)) return;
            if (PickingReliefColor && !picker.IsOpen && !AltKey.Held && !Busy && !gesture && CanEditTarget && textureGeometryReady &&
                e.type == EventType.MouseDown && e.button == 0 && GUIUtility.hotControl == 0 && !PointerOverPaintUi(e.mousePosition))
            {
                TexturePaintSurface.Hit picked;
                Camera view=Camera.main;
                if(view && PickVisibleSelectionPoint(view,e.mousePosition,out picked))
                {
                    var owner=PaintAcrossCheckedMeshes?multiHitSurface:surface;
                    if(owner!=null && (!PaintAcrossCheckedMeshes || MultiDocumentFor(owner)==document))
                        PickReliefColor(Vector2.Scale(picked.UV,owner.Scale)+owner.Offset,owner.Repeat);
                    else Message("Pick artwork on the texture shown in 2D.");
                }
                e.Use();return;
            }
            // Switching paint mode can queue a fresh mesh capture. The next W only
            // changes the tool or mode and can be handled while that capture is pending.
            bool mainPaintKey = mode == 0 && e.type == EventType.KeyDown && e.keyCode == KeyCode.W;
            if (picker.IsOpen || !enabled || !CanEditTarget || document == null || surface == null || (!textureGeometryReady && !mainPaintKey)) return;
            if (AltKey.Held)
            { if (gesture) { gesture = false; finishStroke = true; ReleasePaintControl(); } CameraInputGuard.Release(this); return; }
            if (GUIUtility.hotControl != 0 && GUIUtility.hotControl != paintHotControl) return;
            bool overUi = PointerOverPaintUi(e.mousePosition);
            bool text = TextureTextFocused();
            if (placement == null && HandleGlossPick(e, overUi)) return;
            if (placement == null && HandleGridPick(e, overUi)) return; // By Claude (0.50.213)
            // Bake point pickers have first use of a model click. An ordinary paint
            // or selection press must never start a stroke on the temporary layer.
            if (BakeDecisionPending && !overUi && e.type == EventType.MouseDown && e.button == 0 &&
                tool != PathTool && tool != 3)
            {
                Message(FinishBakeFirst);
                e.Use();
                return;
            }
            // While an image is being placed, the model only shows the preview:
            // painting, tools and their shortcuts wait until Place or Cancel.
            // By Claude (0.41.3): the Select tool keeps working on the model, so faces
            // and colors can be added to the selection while the image follows it.
            if (placement != null)
            {
                if (!text && HandlePlacementKeys(e)) return;
                if (!text && e.type == EventType.KeyDown && !e.control && !e.shift && !e.command && !Busy && !gesture && e.keyCode == KeyCode.S && (!overUi || inputWindow.Contains(e.mousePosition) || ToolbarContains(e.mousePosition)))
                { tool = 2; e.Use(); return; }
                if (tool != 2 || e.type == EventType.KeyDown) return;
            }
            if ((e.type == EventType.KeyDown || PaintUndoShortcut.Pending(e)) && !text && !Busy && !gesture && (!overUi || inputWindow.Contains(e.mousePosition) || ToolbarContains(e.mousePosition)))
            {
                // By Claude (0.43.65): with the Path tool, Ctrl+Z / Ctrl+Y also undo and redo path changes.
                // By Claude (0.46.0): with the Normals tool, Ctrl+Z / Ctrl+Y undo and redo normal strokes.
                if (tool == NormalsTool && e.control && !e.shift && !e.command && e.keyCode == KeyCode.Y) { Attempt(RedoNormals); e.Use(); return; }
                if (PaintUndoShortcut.Take(e)) { if(tool == NormalsTool) Attempt(UndoNormals); else if(PathUndoReady)UndoPathEdit(); else if(CanMultiUndo){Attempt(MultiUndo);AfterPaintUndo();} return; }
                if (e.control && !e.shift && !e.command && e.keyCode == KeyCode.Y) { if(PathRedoReady)RedoPathEdit(); else if(CanMultiRedo){Attempt(MultiRedo);AfterPaintRedo();} e.Use(); return; }
                // By Claude (0.43.62): Backspace removes the Path tool's last point.
                if (tool == PathTool && !e.control && !e.command && e.keyCode == KeyCode.Backspace) { RemoveLastPathPoint(); e.Use(); return; }
                if (!e.control && !e.shift && !e.command)
                {
                    // By Claude (0.43.65): keys follow the user's layout Q W E / A S D / Z X C
                    // (R reset the game camera): Paint Q, Eraser W, Smear E, Blur A, Select area S,
                    // Eyedropper D, Path tool Z.
                    // By Claude (0.50.109): F / V move the active layer up / down the stack.
                    if (e.keyCode == KeyCode.F || e.keyCode == KeyCode.V)
                    {
                        int step = e.keyCode == KeyCode.F ? 1 : -1;
                        if (!BakeDecisionPending) Attempt(delegate { SwitchLayerByKey(step); });
                        e.Use(); return;
                    }
                    if (e.keyCode == KeyCode.Z && PathToolAvailable) tool = PathTool;
                    else if (e.keyCode == KeyCode.C && CloneToolAvailable) tool = CloneTool; // By Claude (0.50.77)
                    else if (e.keyCode == KeyCode.X && NormalsToolAvailable) tool = NormalsTool; // By Claude (0.46.0)
                    else if (e.keyCode == KeyCode.Q) { NotePaintShortcut(); tool = 0; }
                    else if (e.keyCode == KeyCode.W) HandleEraserShortcut(Input.GetKeyDown(KeyCode.W), Time.frameCount, Time.realtimeSinceStartup);
                    else if (e.keyCode == KeyCode.E) tool = 4; else if (e.keyCode == KeyCode.A) tool = 5; else if (e.keyCode == KeyCode.S) tool = 2; else if (e.keyCode == KeyCode.D && !IsNormalTarget) tool = 3; else return;
                    e.Use(); return;
                }
            }
            if (overUi) return;
            if(!PaintAcrossCheckedMeshes && TiledPaintTarget && (tool==0||tool==1||tool==4||tool==5||tool==CloneTool))return;
            if (e.type == EventType.MouseDown && e.button == 0) { GUIUtility.keyboardControl = 0; text = TextureTextFocused(); }
            if (text) return;
            if (BeginBrushAdjust(e, false)) return;
            lastPointer = e.mousePosition;
            Camera camera = Camera.main; if (!camera) return;
            if (e.type == EventType.ScrollWheel) { if(!UsingBrushBox && !SolidDrawing)AdjustBrushSize(e.delta); e.Use(); return; }
            if (tool == PathTool) { HandlePathInput(e, camera, control); return; } // By Claude (0.43.62)
            if (tool == NormalsTool) { HandleNormalsInput(e, camera, control); return; } // By Claude (0.46.0)
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (Busy || multiHistory.IsOpen) { Message("Let the current stroke finish before starting another."); e.Use(); return; }
                if (MaskToolBlocked()) { e.Use(); return; } // By Claude (0.50.109)
                GUIUtility.keyboardControl = 0;
                if (tool == 3) { Attempt(delegate { PickEyedropper3D(camera, e.mousePosition); }); e.Use(); return; }
                if (UsingBrushBox || UsingFreehandBrushXray) { Attempt(delegate { BeginBrushBox(e,control,camera,false); }); e.Use(); return; }
                // By Claude (0.43.88): Select area across the checked meshes.
                if (PaintAcrossCheckedMeshes && tool == 2)
                {
                    if (SelectingFacesOrIslands)
                    {
                        Vector2 start = e.mousePosition; bool addFaces = e.control, removeFaces = e.shift; bool began = false;
                        Attempt(delegate { BeginMultiFaceSelection(start, addFaces, removeFaces); began = true; });
                        if (began) { gesture = true; paintHotControl = control; GUIUtility.hotControl = control; }
                        e.Use(); return;
                    }
                    if (selectionMethod == 2 && IsNormalTarget) selectionMethod = 0; // By Claude (0.50.13): no color picking on normal maps
                    if (selectionMethod == 2)
                    {
                        Vector2 at = e.mousePosition; bool add = e.control, remove = e.shift;
                        Attempt(delegate
                        {
                            CaptureSurface(); CaptureMultiSurfaces();
                            TexturePaintSurface.Hit picked;
                            if (PickVisibleSelectionPoint(camera, at, out picked)) PickMultiSelectionColor(picked, add, remove);
                        });
                        e.Use(); return;
                    }
                    bool startedMulti = false; bool shiftDown = e.shift;
                    Attempt(delegate { startedMulti = BeginMultiBrushSelection(shiftDown); });
                    if (startedMulti)
                    {
                        brushSelectionLast = e.mousePosition; QueueMultiBrushSelection(camera, e.mousePosition, e.mousePosition);
                        gesture = true; paintHotControl = control; GUIUtility.hotControl = control;
                    }
                    e.Use(); return;
                }
                if (PaintAcrossCheckedMeshes && !BrushLikeTool) {e.Use();return;}
                // The gloss can move when the camera is unlocked. Use the
                // current projection when the first mark lands on any mesh.
                bool captured = PaintAcrossCheckedMeshes && multiMode != HairGlossMode;
                if(!captured)Attempt(delegate
                {
                    CaptureSurface();
                    if(PaintAcrossCheckedMeshes)CaptureMultiSurfaces();
                    captured = true;
                });
                if (!captured) { e.Use(); return; }
                if(!PaintAcrossCheckedMeshes && surface != null && surface.MissingHairGlossUvs)
                {
                    Message(MissingHairGlossUvsMessage); e.Use(); return;
                }
                if(tool==2 && SelectingFacesOrIslands)
                {
                    BeginFaceSelection(e.mousePosition,e.control,e.shift);gesture=true;paintHotControl=control;GUIUtility.hotControl=control;e.Use();return;
                }
                TexturePaintSurface.Hit hit;
                bool colorPick = PickingSelectionColor;
                if (!(colorPick ? PickVisibleSelectionPoint(camera, e.mousePosition, out hit) : PaintRaycast(camera, e.mousePosition, out hit))) { e.Use(); return; }
                if (colorPick)
                {
                    Vector2 uv = Vector2.Scale(hit.UV,surface.Scale)+surface.Offset;
                    Attempt(delegate { PickSelectionColor(uv,e.control,e.shift,SelectionChannelBits); }); // By Claude (0.43.76)
                    e.Use(); return;
                }
                // By Claude (0.50.77): Clone. Ctrl+click sets the source; a stroke needs one on screen.
                if (tool == CloneTool)
                {
                    TexturePaintSurface owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
                    if (WantsCloneSource(e.control)) { TexturePaintSurface.Hit picked = hit; Attempt(delegate { SetCloneSourceOnModel(picked, owner, true); }); e.Use(); return; }
                    if (!BeginCloneModelStroke(camera, e.mousePosition)) { e.Use(); return; }
                }
                if (tool == 2)
                {
                    // By Claude (0.43.18): Brush selection paints a pixel area, not faces.
                    bool started = false;
                    Attempt(delegate { started = BeginBrushSelection(e.shift, true); }); // By Claude (0.48.1): on the model
                    if (started)
                    {
                        brushSelectionLast = e.mousePosition; QueueBrushSelection(camera, e.mousePosition, e.mousePosition);
                        gesture = true; paintHotControl = control; GUIUtility.hotControl = control;
                    }
                    e.Use(); return;
                }
                if(!PaintAcrossCheckedMeshes && document.HasColorRestriction&&document.ColorSelectionCount==0)
                {Message("The color selection is empty. Choose a color or clear the color selection before painting.");e.Use();return;}
                if (!PaintAcrossCheckedMeshes && (document.Active.Locked || !document.Active.Visible)) { Message("Choose an unlocked, visible painting layer."); e.Use(); return; }
                if (DrawingMode)
                {
                    Attempt(delegate { BeginDrawing(e, control, camera, hit, new Rect()); });
                    e.Use();
                    return;
                }
                Attempt(delegate {
                    bool only = LiningTool && LiningPreferences.Only;
                    if (LiningTool && LiningPreferences.Enabled && !PrepareLining(PaintAcrossCheckedMeshes) && only) return;
                    if(PaintAcrossCheckedMeshes){BeginMultiStroke();BeginStampFitStroke();}
                    else {PrepareCompanion(); BeginModelPaintStroke();}
                    if (only) ApplyLiningProtection(PaintAcrossCheckedMeshes);
                    imageStrokeSpacing.Reset(); gesture = true; paintHotControl = control; GUIUtility.hotControl = control; finishStroke = false; lineStart = lastStrokePoint = e.mousePosition;
                    if (Spraying) SprayBegin(lastStrokePoint);
                    else { PenStrokeStart(lastStrokePoint); if (!StraightStroke) QueueStamp(lastStrokePoint); }
                });
                e.Use(); return;
            }
            if (e.type == EventType.MouseDrag && e.button == 0 && gesture)
            {
                if (tool == 2)
                {
                    if(SelectingFacesOrIslands)UpdateFaceSelection(e.mousePosition);
                    else if(PaintAcrossCheckedMeshes){if(brushSelecting && jobs.Count < 96){QueueMultiBrushSelection(camera, brushSelectionLast, e.mousePosition); brushSelectionLast = e.mousePosition;}} // By Claude (0.43.88)
                    else if(brushSelecting && jobs.Count < 96){QueueBrushSelection(camera, brushSelectionLast, e.mousePosition); brushSelectionLast = e.mousePosition;}
                }
                else if (Spraying) sprayPointer = e.mousePosition; // By Claude (0.43.96): Tick sprays around it
                else if (!StraightStroke && jobs.Count < 96)
                {
                    Vector2 next = FollowStroke(e.mousePosition);
                    if (SmoothingStroke && (next - lastStrokePoint).sqrMagnitude < .0001f) { e.Use(); return; }
                    Attempt(delegate { QueueLine(lastStrokePoint, next); lastStrokePoint = next; });
                }
                e.Use();
            }
        }
        private static Ray ScreenRay(Camera camera, Vector2 point) { return camera.ScreenPointToRay(new Vector3(point.x, Screen.height - point.y, 0)); }
        private float WorldRadius(Camera camera, Vector3 point)
        {
            Vector3 screen = camera.WorldToScreenPoint(point); Vector3 second = camera.ScreenToWorldPoint(new Vector3(screen.x + radius, screen.y, screen.z));
            return Mathf.Max(.00001f, (second - point).magnitude);
        }
        private void QueueLine(Vector2 from, Vector2 to)
        {
            Camera camera=Camera.main;if(!camera||surface==null)return;
            float penFrom,penTo;PenSegment(from==to,out penFrom,out penTo); // By Claude (0.43.22)
            float spacedRadius=radius*PenSpacingScale(penFrom,penTo);
            float distance = Vector2.Distance(from, to); int count = Mathf.Clamp(Mathf.CeilToInt(distance / Mathf.Max(1, spacedRadius * brushSpacing)), 1, 4096);
            bool image=brushShape!=null;
            if(image){imageStrokeSpacing.Positions(distance,spacedRadius*2*Mathf.Max(1.5f,imageSpacing),imageStrokeFractions);count=imageStrokeFractions.Count;if(count==0)return;}
            var samples=new List<PaintSample>();
            bool grouped = PaintAcrossCheckedMeshes;
            bool groupedSmear = grouped && tool == 4;
            bool joinedSmear = groupedSmear && !IsNormalTarget;
            TexturePaintSurface.Hit previousHit = default(TexturePaintSurface.Hit);
            bool hasPrevious = (!groupedSmear || !PointerOverPaintUi(from)) && PaintRaycast(camera,from,out previousHit);
            var previousOwner = groupedSmear && hasPrevious ? multiHitSurface : null;
            Quaternion turn=Quaternion.AngleAxis(brushRotation,camera.transform.forward);
            Vector3 brushRight=turn*camera.transform.right,brushUp=turn*camera.transform.up;
            // Resolve screen positions while the camera has its current pose.
            // Queued raster work must not reinterpret them after Alt-camera use.
            for (int i=1;i<=count;i++)
            {
                float along=image?imageStrokeFractions[i-1]:i/(float)count,pen=Mathf.Lerp(penFrom,penTo,along);
                Vector2 screen=Vector2.Lerp(from,to,along);
                if (PointerOverPaintUi(screen))
                {
                    if (groupedSmear) hasPrevious = false;
                    continue;
                }
                TexturePaintSurface.Hit hit;if(!PaintRaycast(camera,screen,out hit)){hasPrevious=false;continue;}
                float worldRadius=WorldRadius(camera,hit.Point)*PenPressure.SizeScale(pen);
                TexturePaintSurface owner=surface;TexturePaintDocument ownerDoc=document;
                if(grouped){owner=multiHitSurface;ownerDoc=null;foreach(var t in multiTargets)if(t.Surface==owner){ownerDoc=t.Document;break;}}
                var thin = WorldPaintDab(worldRadius, owner, hit.Face, ownerDoc);
                bool continuous = hasPrevious && (!groupedSmear || joinedSmear || HasMultiSmearDelta(previousOwner, owner));
                Vector3 delta=continuous?hit.Point-previousHit.Point:Vector3.zero;
                // Do not smear across a screen-space gap or jump to a distant fold.
                if(delta.magnitude>worldRadius*2)delta=Vector3.zero;
                var dab=new PaintSample{Hit=hit,OwnerSurface=owner,View=camera.transform.position,Radius=thin.Radius,Fade=thin.Fade,StableRound=thin.StableRound,LiningOnly = thin.LiningOnly, LiningMaximum = thin.LiningMaximum,Right=brushRight,Up=brushUp,Delta=delta};
                if (joinedSmear && continuous)
                {
                    dab.PreviousSmearSurface = previousOwner;
                    dab.PreviousSmearHit = previousHit;
                }
                ApplyPen(ref dab,pen);samples.Add(dab);
                if(showMirror) // By Claude (0.50.2): also across several meshes
                {
                    TexturePaintSurface.Hit mirror;TexturePaintSurface mirrorOwner;
                    if(MirrorDabHit(hit,worldRadius,out mirror,out mirrorOwner,brushSource:owner))
                    {
                        var mirrored=new PaintSample{Hit=mirror,OwnerSurface=PaintAcrossCheckedMeshes?mirrorOwner:null,View=TexturePaintSurface.ReflectPoint(camera.transform.position,MirrorOrigin,MirrorNormal),Radius=thin.Radius,Fade=thin.Fade,StableRound=thin.StableRound,LiningOnly = thin.LiningOnly, LiningMaximum = thin.LiningMaximum,Right=TexturePaintSurface.ReflectDirection(brushRight,MirrorNormal),Up=TexturePaintSurface.ReflectDirection(brushUp,MirrorNormal),Delta=TexturePaintSurface.ReflectDirection(delta,MirrorNormal)};
                        if (joinedSmear && delta.sqrMagnitude > 1e-14f)
                        {
                            TexturePaintSurface.Hit previousMirror;
                            TexturePaintSurface previousMirrorOwner;
                            if (MirrorDabHit(previousHit, worldRadius, out previousMirror, out previousMirrorOwner, brushSource:previousOwner) &&
                                (mirror.Point - previousMirror.Point).sqrMagnitude <= 4f * worldRadius * worldRadius)
                            {
                                mirrored.PreviousSmearSurface = previousMirrorOwner;
                                mirrored.PreviousSmearHit = previousMirror;
                            }
                            else mirrored.Delta = Vector3.zero;
                        }
                        ApplyPen(ref mirrored,pen);samples.Add(mirrored);
                    }
                }
                previousHit=hit;hasPrevious=true;previousOwner=owner;
            }
            if(samples.Count==0)return;
            float feather=brushShape==null&&Mathf.Abs(brushAspect-1f)>.001f?0:softness;
            // By Claude (0.43.5): across meshes the brush paints the texture type shown in 2D view.
            if(grouped)jobs.Enqueue(CloneJob(RunMultiSamples(samples,WorldBrushColor,MultiPaintsMainColor&&!PaintingMask?7:ChannelBits,tool==4||tool==5?1:flow,opacity,feather,StrokeErases,StrokeShape(true),
                MultiPaintsMainColor?GroupBrushHasColors:UsesOriginalBrushColors,wrapSurface,EffectiveWrapMaximumBend,
                tool==5?BlurRadius:0,stampFitStrokeEnabled && CanFitImageStamp,brushAspect,groupedSmear).GetEnumerator()));
            else
            {
                bool linked = PrepareCompanion() && tool != CloneTool; // By Claude (0.50.77): Clone copies one texture's colors
                // Only ordinary 3D image impressions opt in. Spray and Path
                // also call RunSamples, but retain its default existing path.
                bool fitStamp = stampFitStrokeEnabled && CanFitImageStamp && !linked;
                jobs.Enqueue(CloneJob(RunSamples(samples,paintColor,ChannelBits,tool==4||tool==5?1:flow,opacity,feather,StrokeErases,tool==4,StrokeShape(),linked,wrapSurface,EffectiveWrapMaximumBend,UsesOriginalBrushColors,tool==5?BlurRadius:0,fitStamp?new StampFitTarget(surface,document):null,brushAspect).GetEnumerator()));
            }
        }
        private bool UsesOriginalBrushColors
        { get { return tool == 0 && !DragPainting && (!SolidDrawing || StretchDrawing) && OriginalColorBrush; } }
        private bool OriginalColorBrush
        { get { return !IsNormalTarget && mode!=4 && brushShape!=null && brushShape.HasColors && (ChannelBits & 7)!=0 && (mode!=1 || unlockAlphaColors); } }
        private bool GroupBrushHasColors { get { return tool==0 && (!SolidDrawing || StretchDrawing) && brushShape!=null && brushShape.HasColors; } }
        private Color WorldBrushColor
        {
            get { return PaintAcrossCheckedMeshes && MultiPaintsMainColor ? ColorPreferences.Get(SharedInkPreference,DefaultColorInk) : paintColor; }
        }

        private IEnumerable<int> RunSamples(List<PaintSample> samples,Color color,int bits,float strokeFlow,float strokeOpacity,float strokeSoftness,bool erase,bool smear,TextureBrushShape shape,bool linked,bool wrap,float wrapMaximumBend,bool useOriginalColors,int blur=0,StampFitTarget fitTarget=null,float stampAspect=1f)
        {
            if (fitTarget!=null && !fitTarget.Matches(surface,document)) yield break;
            bool liningEnabled = samples[0].LiningMaximum > 0f;
            bool gpu=(blur==0||TexturePaintGpuNative.SupportsGpuBlur)&&TexturePaintGpuNative.PaintsShape(shape)&&TryPrepareGpu(linked,null,null,wrap,samples[0].StableRound,liningEnabled);
            if(gpu)foreach(int work in WaitGpuReady())yield return work;
            gpu=gpuStroke;
            foreach (var mainSample in samples)
            {
                // overtex1 may use subdivided faces and different UVs. Resolve each
                // lining on the same surface as its outer dab, then paint both sides
                // through the same coverage, selection and shared-UV checks.
                int targetCount = linked && companionSurface != null && document.Companion != null ? 2 : 1;
                for (int index = 0; index < targetCount; index++)
                {
                    bool overlay = index == 1;
                    var geometry = overlay ? companionSurface : surface;
                    var paintDocument = overlay ? document.Companion : document;
                    var gpuTarget = overlay ? gpuLinked : gpuMain;
                    int channels = overlay ? 7 : bits;
                    var sample = mainSample;
                    if (overlay)
                    {
                        float offset = Mathf.Max(.0005f, sample.Radius * .1f);
                        var ray = new Ray(sample.Hit.Point + sample.Hit.Normal * offset, -sample.Hit.Normal);
                        if (!geometry.Raycast(ray, out sample.Hit)) continue;
                        sample.OwnerSurface = geometry;
                    }
                    var lining = liningEnabled ? PairLining(sample,false) : null;
                    if (sample.LiningOnly && lining == null) { NoteLiningMiss(); continue; }
                    TexturePaintWrapPatch fittedPatch = null, liningPatch = null;
                    if (fitTarget!=null)
                    {
                        if (!fitTarget.Matches(geometry,paintDocument)) yield break;
                        if (!sample.LiningOnly)
                        {
                            var fitted = new StampFitOutcome();
                            foreach (int work in PrepareImageStampFit(geometry,sample,shape,stampAspect,wrapMaximumBend,fitted)) yield return work;
                            if (fitted.Cancelled || !fitTarget.Matches(geometry,paintDocument)) yield break;
                            fittedPatch = fitted.Patch;
                        }
                        if (lining != null)
                        {
                            var reverseFit = new StampFitOutcome();
                            foreach (int work in PrepareImageStampFit(lining.Inner,LiningSample(sample,lining),shape,stampAspect,wrapMaximumBend,reverseFit)) yield return work;
                            if (reverseFit.Cancelled || !fitTarget.Matches(geometry,paintDocument)) yield break;
                            liningPatch = reverseFit.Patch;
                        }
                    }
                    if (lining != null && wrap && liningPatch == null)
                        liningPatch = TexturePaintWrapPatch.Create(lining.Inner,lining.Hit,sample.Radius,sample.Right,sample.Up,
                            wrapMaximumBend,null,ResolveWrapModeRequest(shape),delegate(int face,Vector3 bary){return WrapReceiverVisible(lining.Inner,face,bary);});
                    if(gpu) {
                        bool outerSent=false;
                        if (!sample.LiningOnly)
                            foreach(int work in SubmitGpuSample(gpuTarget,geometry,sample,color,channels,strokeFlow,strokeOpacity,strokeSoftness,erase,smear,shape,wrap,wrapMaximumBend,useOriginalColors,blur,fittedPatch)) { if(work==1)outerSent=true; yield return work; }
                        if(lining!=null)
                            foreach(int work in SubmitGpuSample(gpuTarget,geometry,LiningSample(sample,lining),color,channels,strokeFlow,strokeOpacity,strokeSoftness,erase,false,shape,wrap,wrapMaximumBend,useOriginalColors,0,liningPatch,outerSent)) yield return work;
                    }
                    else
                    {
                        if (!sample.LiningOnly)
                        {
                            // A rejected fit falls back before either engine receives any pixels.
                            var patch=fittedPatch ?? (wrap?TexturePaintWrapPatch.Create(geometry,sample.Hit,sample.Radius,sample.Right,sample.Up,wrapMaximumBend,null,ResolveWrapModeRequest(shape),delegate(int f,Vector3 bary){return WrapReceiverVisible(geometry,f,bary);}):null);
                            if (fittedPatch == null) RememberWrapMode(patch);
                            foreach(int work in geometry.StampWithCoverage(paintDocument,sample.Hit,sample.View,sample.Radius,color,channels,DabFlow(sample,strokeFlow),DabOpacity(sample,strokeOpacity),DabSoftness(sample,strokeSoftness),erase,shape,sample.Right,sample.Up,sample.Delta,smear,wrap,wrapMaximumBend,useOriginalColors,null,wrap?null:SingleTexelBlocker(sample,shape),patch,blur,sample.StableRound))yield return work;
                        }
                        if(lining!=null)
                            foreach(int work in geometry.StampLiningCoverage(paintDocument,lining.Hit,sample.View,sample.Radius,color,channels,DabFlow(sample,strokeFlow),DabOpacity(sample,strokeOpacity),DabSoftness(sample,strokeSoftness),erase,shape,sample.Right,sample.Up,Vector3.zero,false,wrap,wrapMaximumBend,useOriginalColors,sample.LiningOnly?null:geometry,null,liningPatch,0,sample.StableRound,lining)) yield return work;
                    }
                }
            }
        }
        private void QueueStamp(Vector2 screen)
        {
            QueueLine(screen,screen);
        }
        internal void DrawOverlay(Rect window)
        {
            if (Event.current != null && Event.current.type == EventType.Repaint) liningHoverOwner = null;
            cursorUsesExtraStretching=false;
            paintRayTiledBlocked=false;
            inputWindow = window;
            DrawBrushAdjustLabel(false);
            DrawFormLightGuide();
            if (UvEditing) { hasHover = hasMirroredHover = false; return; }
            if (!active || !enabled || !CanEditTarget || !textureGeometryReady || pickingScreenColor || disposed || Event.current == null || Event.current.type != EventType.Repaint || surface == null || picker.IsOpen)
            {DrawTextureToolCursor(window,false);return;}
            Camera camera = Camera.main; if (!camera){DrawTextureToolCursor(window,false);return;}
            Vector2 mouse = Event.current.mousePosition;
            if (drawing != null)
            {
                if (!drawing.Canvas)
                {
                    DrawCurveHandle();
                    if (LiningTool && !inputSuspended && !AltKey.Held && !HasPendingConfirmation &&
                        !PointerOverPaintUi(mouse) && !TextureTextFocused())
                        DrawSideLabel(mouse,false,false);
                }
                return;
            }
            if (DrawProjectionHandles(camera, mouse)) { hasHover = hasMirroredHover = false; return; } // By Claude (0.50.167)
            if (DrawOmbrePoints(camera, mouse)) { hasHover = hasMirroredHover = false; return; }
            if (DrawGlossPlacementCursor(window, camera, mouse)) { hasHover = hasMirroredHover = false; return; }
            if (DrawGridPlacementCursor(window, camera, mouse)) { hasHover = hasMirroredHover = false; return; } // By Claude (0.50.213)
            bool pointSelection = tool == 2 && (SelectingFacesOrIslands || PickingSelectionColor);
            bool canHover = tool != 3 && (!BakeDecisionPending || tool == PathTool || PickingReliefColor) &&
                !UsingBrushBox && !inputSuspended && !TextureTextFocused() &&
                (GUIUtility.hotControl == 0 || GUIUtility.hotControl == paintHotControl) && !PointerOverPaintUi(mouse);
            hasHover = canHover && ((pointSelection || tool == PathTool) ? PickVisibleSelectionPoint(camera, mouse, out hover) : PaintRaycast(camera, mouse, out hover, tool == NormalsTool));
            if (UsingFreehandBrushXray && canHover && !hasHover && brushBoxPress == null)
                Circle(mouse,radius,selectedEdgeColor,2f);
            hasMirroredHover = false;
            if (tool == NormalsTool) DrawNormalsGizmo(camera); // By Claude (0.47.0)
            if (hasHover)
            {
                hoverRadius = WorldRadius(camera, hover.Point);
                if (showLiningPreview && LiningTool && LiningPreferences.Enabled)
                    liningHoverOwner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
                TexturePaintSurface normalHoverSurface = tool == NormalsTool ? (PaintAcrossCheckedMeshes ? multiHitSurface : surface) : null;
                if (tool == NormalsTool) DrawNormalLines(camera, hover.Point, hoverRadius); // By Claude (0.46.0)
                bool brushCursor = tool != 2 || (selectionMethod == 0 && !SelectingBrushBox);
                if (brushCursor && brushBoxPress == null) DrawBrushBoundary(mouse, radius, tool == 1 ? new Color(1,.6f,.4f) : WorldBrushColor, 2);
                if (PaintAcrossCheckedMeshes && wrapSurface && showMultiBrushCoverage && (tool==0 || tool==1))
                    DrawMultiWrappedBrushPreview(camera, multiHitSurface, hover, hoverRadius);
                else if (PaintAcrossCheckedMeshes && showMultiBrushCoverage && brushCursor && tool != NormalsTool)
                    DrawMultiFootprint(camera, mouse);
                else if (tool < 2 || tool == 4 || tool == 5 || tool == CloneTool)
                {
                    if (!PaintAcrossCheckedMeshes && wrapSurface) DrawWrappedBrushPreview(camera, hover, hoverRadius, false);
                    else DrawShapePreview(mouse, tool == 1 ? Color.white : WorldBrushColor, false);
                }
                TexturePaintSurface mirrorHoverOwner = null;
                if (showMirror && showMirroredCursor && brushCursor)
                    hasMirroredHover = tool == NormalsTool
                        ? TryMirrorNormalsDab(hover, normalHoverSurface, hoverRadius, out mirroredHover, out mirrorHoverOwner)
                        : MirrorDabHit(hover, hoverRadius, out mirroredHover, out mirrorHoverOwner, brushSource:PaintAcrossCheckedMeshes ? multiHitSurface : surface);
                if (hasMirroredHover)
                {
                    Vector3 point = camera.WorldToScreenPoint(mirroredHover.Point);
                    if (point.z > 0)
                    {
                        Vector2 mirrorPoint = new Vector2(point.x, Screen.height-point.y);
                        DrawBrushBoundary(mirrorPoint,radius,mirrorColor,2);
                        if (tool < 2 || tool == 4 || tool == 5 || tool == CloneTool)
                        {
                            if (wrapSurface && !PaintAcrossCheckedMeshes)
                                DrawWrappedBrushPreview(camera,mirroredHover,hoverRadius,true);
                            else if (wrapSurface && showMultiBrushCoverage && (tool == 0 || tool == 1))
                                DrawMultiWrappedBrushPreview(camera,mirrorHoverOwner,mirroredHover,hoverRadius,true);
                            else DrawShapePreview(mirrorPoint,mirrorColor,true);
                        }
                    }
                }
            }
            if (gesture && StraightStroke && !UsingBrushBox && !Spraying && (tool < 2 || tool == 4 || tool == 5 || tool == CloneTool)) Line(lineStart, lastPointer, paintColor, 2);
            DrawCloneMarker(camera, mouse); // By Claude (0.50.77)
            DrawFaceSelectionBox();
            if (brushBoxPress != null && brushBoxPress.Stroke != null)
                DrawBrushXrayTrace(brushBoxPress.Stroke, brushBoxPress.Remove);
            else if (brushBoxPress != null && !brushBoxPress.OnCanvas)
                OutlineCanvasRect(brushBoxPress.Start,brushBoxPress.End,selectedEdgeColor);
            if (tool == PathTool) DrawPathOverlay(camera, mouse, !inputSuspended && !PointerOverPaintUi(mouse)); // By Claude (0.43.62)
            DrawTextureToolCursor(window,hasHover);
            // The mirror guide is drawn once in RenderMirrorPlane against scene
            // depth. GUI lines here would redraw its edges through the character.
        }
        private Vector2 WrappedCursorOffset(Camera camera, TexturePaintSurface owner, Vector3 center, bool mirrored)
        {
            if (mirrored || displacedSurface == null || displacedSurface != owner || Event.current == null)
                return Vector2.zero;
            Vector3 projected = camera.WorldToScreenPoint(center);
            return Event.current.mousePosition - new Vector2(projected.x, Screen.height-projected.y);
        }
        private void DrawWorldLine(Camera camera, Vector3 a, Vector3 b, Color color, Vector2 shift)
        {
            Vector3 sa = camera.WorldToScreenPoint(a), sb = camera.WorldToScreenPoint(b); if (sa.z <= 0 || sb.z <= 0) return;
            Line(new Vector2(sa.x, Screen.height-sa.y)+shift, new Vector2(sb.x, Screen.height-sb.y)+shift, color, 1);
        }
        private void Circle(Vector2 center, float size, Color color, float thickness)
        {
            Vector2 old = center + new Vector2(size,0);
            for (int i = 1; i <= 64; i++) { float a = i * Mathf.PI * 2 / 64; Vector2 next = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * size; Line(old,next,color,thickness); old=next; }
        }
        private void Line(Vector2 a, Vector2 b, Color color, float thickness)
        {
            Vector2 d = b - a;
            float start,end;
            if (customSlotBounds.width > 0 && CrossesPanel(a,d,customSlotBounds,thickness,out start,out end))
            {
                if (start > 0) LineOutsideChecklist(a,a+d*start,color,thickness);
                if (end < 1) LineOutsideChecklist(a+d*end,b,color,thickness);
                return;
            }
            LineOutsideChecklist(a,b,color,thickness);
        }
        private void LineOutsideChecklist(Vector2 a,Vector2 b,Color color,float thickness)
        {
            Vector2 d = b - a;
            float start,end;
            if (checklistBounds.width > 0 && CrossesPanel(a,d,checklistBounds,thickness,out start,out end))
            {
                if (start > 0) LineOutsideToolbar(a,a+d*start,color,thickness);
                if (end < 1) LineOutsideToolbar(a+d*end,b,color,thickness);
                return;
            }
            LineOutsideToolbar(a,b,color,thickness);
        }
        // By Claude (0.43.27): brush outlines also stay off the Paint toolbar.
        private void LineOutsideToolbar(Vector2 a, Vector2 b, Color color, float thickness)
        {
            Vector2 d = b - a;
            float start,end;
            if (toolbarBounds.width > 0 && CrossesPanel(a,d,toolbarBounds,thickness,out start,out end))
            {
                if (start > 0) LineOutsideToolbarPanel(a,a+d*start,color,thickness);
                if (end < 1) LineOutsideToolbarPanel(a+d*end,b,color,thickness);
                return;
            }
            LineOutsideToolbarPanel(a,b,color,thickness);
        }
        // By Claude (0.43.30): and off the toolbar's drop-down panel (brushes, layers, color).
        private void LineOutsideToolbarPanel(Vector2 a, Vector2 b, Color color, float thickness)
        {
            Vector2 d = b - a;
            float start,end;
            if (toolbarPopupBounds.width > 0 && CrossesPanel(a,d,toolbarPopupBounds,thickness,out start,out end))
            {
                if (start > 0) DrawOutsideMainWindow(a,a+d*start,color,thickness);
                if (end < 1) DrawOutsideMainWindow(a+d*end,b,color,thickness);
                return;
            }
            DrawOutsideMainWindow(a,b,color,thickness);
        }
        private static bool CrossesPanel(Vector2 a,Vector2 d,Rect rect,float margin,out float lo,out float hi)
        {
            lo=0; hi=1;
            return Clip(-d.x,a.x-rect.xMin+margin,ref lo,ref hi) && Clip(d.x,rect.xMax-a.x+margin,ref lo,ref hi) &&
                Clip(-d.y,a.y-rect.yMin+margin,ref lo,ref hi) && Clip(d.y,rect.yMax-a.y+margin,ref lo,ref hi);
        }
        private void DrawOutsideMainWindow(Vector2 a,Vector2 b,Color color,float thickness)
        {
            Vector2 d=b-a;
            float lo,hi;
            if (!CrossesPanel(a,d,inputWindow,thickness,out lo,out hi))
            { RawLine(a, b, color, thickness); return; }
            if (lo > 0) RawLine(a, a + d * lo, color, thickness);
            if (hi < 1) RawLine(a + d * hi, b, color, thickness);
        }
        private static bool Clip(float p, float q, ref float lo, ref float hi)
        {
            if (Mathf.Abs(p) < 1e-8f) return q >= 0;
            float r = q / p;
            if (p < 0) { if (r > hi) return false; lo = Mathf.Max(lo, r); }
            else { if (r < lo) return false; hi = Mathf.Min(hi, r); }
            return true;
        }
        private static bool rawLineKeepsAlpha; // By Claude (0.50.19): Normals tool lines keep their own opacity
        private static void RawLine(Vector2 a, Vector2 b, Color color, float thickness)
        {
            Matrix4x4 old = GUI.matrix; Color oldColor = GUI.color;
            try { Vector2 delta = b-a; GUI.color = new Color(color.r,color.g,color.b,rawLineKeepsAlpha?color.a:1); PreviewGuiGeometry.Rotate(Mathf.Atan2(delta.y,delta.x)*Mathf.Rad2Deg,a); GUI.DrawTexture(new Rect(a.x,a.y-thickness*.5f,delta.magnitude,thickness),Texture2D.whiteTexture); }
            finally { GUI.matrix=old; GUI.color=oldColor; }
        }

        private static void DrawClippedPreviewLine(Rect clip, Vector2 a, Vector2 b, Color color, float thickness)
        {
            if (CanvasPreviewGeometry.ClipLine(clip, ref a, ref b)) RawLine(a,b,color,thickness);
        }
    }
}
