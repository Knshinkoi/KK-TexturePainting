using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int UvIslandSelectionMethod = 3;
        // By Claude (0.50.211): display order Brush, Select by color, Face, UV island (user's order).
        // The method numbers stay the same; only the row changes.
        private static readonly int[] SelectionMethodOrder = { 0, 2, 1, UvIslandSelectionMethod };
        private static readonly int[] SelectionMethodOrderNoColor = { 0, 1, UvIslandSelectionMethod };
        private int selectionMethod;
        private bool SelectingUvIslands { get { return selectionMethod == UvIslandSelectionMethod; } }
        private bool SelectingFacesOrIslands { get { return selectionMethod == 1 || SelectingUvIslands; } }
        private bool alwaysShowEdges, selectionBoxActive, selectionAdd, selectionRemove;
        private bool faceXray; // By Claude (0.47.2): select and see faces through the mesh
        private Vector2 selectionStart, selectionEnd;
        private TexturePaintSurface selectionSurface;
        private const string SelectedEdgeColorId = "texture-paint-selected-edges";
        private const string UnselectedEdgeColorId = "texture-paint-unselected-edges";
        private Color unselectedEdgeColor = new Color(.22f,.28f,.36f);
        private Color selectedEdgeColor = ColorPreferences.Get(SelectedEdgeColorId, new Color(1,.65f,.05f));
        private readonly List<Vector2> clippedFace = new List<Vector2>(8);
        private readonly List<Vector2> clipScratch = new List<Vector2>(8);
        private void ClearTextureGeometryCaches()
        {
            CancelStampFitHover();
            ClearPaintCutouts();
            companionCache=null;
            primaryCanvasLayout=new CanvasLayoutCache();linkedCanvasLayout=new CanvasLayoutCache();
            canvasLimitCache=null;
            CancelFaceSelection();ClearFaceEdgeMeshes();
            directWrapPreview.Surface=mirrorWrapPreview.Surface=null;
            directWrapPreview.Shape=mirrorWrapPreview.Shape=null;
            directWrapPreview.Lines.Clear();mirrorWrapPreview.Lines.Clear();
            directWrapPreview.Selection.Clear();mirrorWrapPreview.Selection.Clear();
        }

        // By Claude (0.43.72): Capture brush sits under the selection options (main window only).
        private void DrawTextureSelectionOptions(UiTheme theme)
        {
            DrawTextureSelectionMethodOptions(theme);
            if (!UiFlow.Active) DrawSelectionCleanup(theme); // By Claude (0.43.77): Grow / Shrink / Fill holes
            if (!UiFlow.Active) DrawSelectionCapture(theme); // By Claude (0.43.75)
        }

        private void DrawTextureSelectionMethodOptions(UiTheme theme)
        {
            // Face and island selection edit the same set of faces.
            // By Claude (0.50.113): every method that holds part of the selection is lit green.
            bool byBrush, byFaces, byIslands, byColor;
            SelectionMethodsHeld(out byBrush, out byFaces, out byIslands, out byColor);
            DrawSelectionMethods(new[] {
                SelectionMethodButton("Brush selection", "Brush", "Brush a pixel selection or drag a box on the model or in the 2D texture. Painting and Fill stay inside it." + HeldMethodHint, byBrush),
                SelectionMethodButton("Select by color", "By color", "Click directly on the visible mesh or in the 2D view, then adjust tolerance. Select connected pixels or matching colors throughout the texture. Paint, Eraser, Smear and Fill can be restricted to those pixels." + HeldMethodHint, byColor),
                SelectionMethodButton("Face selection", "Faces", "Click directly on a visible face, or drag a box over faces. Turn on X-ray to include faces behind other surfaces. Ctrl adds and Shift removes. Painting and Fill stay on the selected faces." + HeldMethodHint, byFaces),
                UvIslandSelectionButton(byIslands) },
                theme, new[] { byBrush, byColor, byFaces, byIslands }, SelectionMethodOrder); // By Claude (0.50.211)
            if (selectionMethod == 0)
            {
                DrawBrushSelectionControls(theme);
                return;
            }
            if (selectionMethod == 2)
            {
                DrawColorSelectionControls(theme);
                return;
            }
            alwaysShowEdges = GUILayout.Toggle(alwaysShowEdges,new GUIContent("Always show edges","Show the visible edges of this painting target even when they are not selected. Selected faces keep their own edge color. Turning this off leaves only selected edges visible."));
            DrawFaceXrayOption(); // By Claude (0.47.2)
            if(alwaysShowEdges)
                unselectedEdgeColor=picker.Draw(UnselectedEdgeColorId,"Unselected edges",unselectedEdgeColor,theme,"Display color");
            else if(picker.OpenId==UnselectedEdgeColorId)picker.Close();
            DrawSelectedFaceEdgeColor(theme);
        }

        private void DrawSelectedFaceEdgeColor(UiTheme theme)
        {
            selectedEdgeColor = picker.Draw(SelectedEdgeColorId, "Selected edges", selectedEdgeColor, theme, "Display color");
            int current = Mathf.RoundToInt(selectedEdgeColor.a * 100f);
            int opacityPercent = Mathf.RoundToInt(PaintSlider("Selected edge opacity", current, 0, 100, "%",
                "Fade the selected face and UV island edges in 2D and 3D. At 0% the edges are hidden and the selection stays active.", theme, false));
            if (opacityPercent != current)
            {
                selectedEdgeColor.a = opacityPercent / 100f;
                ColorPreferences.Set(SelectedEdgeColorId, selectedEdgeColor);
            }
        }

        private void BeginFaceSelection(Vector2 mouse,bool add,bool remove)
        {
            BeginSelectionRecord(); // By Claude (0.43.34)
            selectionStart=selectionEnd=mouse;selectionAdd=add;selectionRemove=remove;
            selectionSurface=surface;selectionBoxActive=true;
        }
        private void UpdateFaceSelection(Vector2 mouse){if(selectionBoxActive)selectionEnd=mouse;}
        private void CancelFaceSelection(){selectionBoxActive=false;selectionSurface=null;}
        private void CompleteFaceSelection(Camera camera,Vector2 mouse)
        {
            if(!selectionBoxActive||surface==null||surface!=selectionSurface){CancelFaceSelection();return;}
            selectionEnd=mouse;bool box=(selectionEnd-selectionStart).sqrMagnitude>=25;
            var hits = new List<long>();
            if(!box)
            {
                TexturePaintSurface.Hit hit;
                if(faceXray){if(!PointerOverPaintUi(mouse))foreach(int face in FacesUnderPoint(camera,surface,mouse))hits.Add(face);} // By Claude (0.47.2): every face under the point
                else if (!PointerOverPaintUi(mouse) && PickVisibleSelectionPoint(camera, mouse, out hit)) hits.Add(hit.Face);
            }
            else
            {
                Rect rect=SelectionRectangle();
                for(int face=0;face<surface.Triangles.Length/3;face++)
                {
                    int t=face*3;Vector3 a=camera.WorldToScreenPoint(surface.Positions[surface.Triangles[t]]);
                    Vector3 b=camera.WorldToScreenPoint(surface.Positions[surface.Triangles[t+1]]),c=camera.WorldToScreenPoint(surface.Positions[surface.Triangles[t+2]]);
                    if(a.z<=0||b.z<=0||c.z<=0)continue;
                    if(!TexturePaintSelectionGeometry.ClipTriangle(rect,new Vector2(a.x,Screen.height-a.y),new Vector2(b.x,Screen.height-b.y),new Vector2(c.x,Screen.height-c.y),clippedFace,clipScratch))continue;
                    Vector2 center=Vector2.zero;foreach(Vector2 p in clippedFace)center+=p;center/=clippedFace.Count;
                    bool visible=faceXray||SelectionPointHitsFace(camera,center,face); // By Claude (0.47.2): X-ray selects hidden faces too
                    // A partially covered face can still have a visible corner.
                    for(int i=0;!visible&&i<clippedFace.Count;i++)visible=SelectionPointHitsFace(camera,Vector2.Lerp(clippedFace[i],center,.08f),face);
                    if(visible)hits.Add(face);
                }
            }
            var meshes = new List<TexturePaintSurface> { surface };
            AppendMirroredFaceSelectionHits(meshes, hits);
            ApplyFaceSelectionHits(meshes, hits, !selectionAdd && !selectionRemove, selectionRemove);
            CancelFaceSelection();
        }
        // By Claude (0.50.211): the row's order is passed in, because multimesh normal maps leave
        // Select by color out of it; colors follow the method, not its place in the row.
        private void DrawSelectionMethods(GUIContent[] methods, UiTheme theme, bool[] held, int[] order)
        {
            int current = Array.IndexOf(order, selectionMethod);
            int shown = current < 0 || current >= methods.Length ? 0 : current;
            int chosen = GUILayout.Toolbar(shown, methods);
            DrawCategoryToolbarColors(methods, shown, theme, held, order);
            if (!gesture && chosen >= 0 && chosen < methods.Length) selectionMethod = order[chosen];
            if (picker.IsOpen && (SelectingFacesOrIslands
                ? picker.OpenId == SelectionOutlineColorId || picker.OpenId == SelectionGridColorPreference
                : picker.OpenId == SelectedEdgeColorId || picker.OpenId == UnselectedEdgeColorId))
                picker.Close();
        }

        private GUIContent SelectionMethodButton(string label, string shortLabel, string hint, bool selected = false)
        {
            bool compact = workChooserWidth < 520f || (UiFlow.Active && toolbarCompact);
            return new GUIContent((selected ? "✓  " : "") + (compact ? shortLabel : label), hint);
        }

        private GUIContent UvIslandSelectionButton(bool selected = false)
        {
            return SelectionMethodButton("UV island selection", "UV island",
                "Click directly on a visible face on the model, or click a face in the 2D view, to select its whole UV island. In 3D, X-ray lets clicks include hidden faces. Drag a box to select the islands it touches. Ctrl adds and Shift removes. Without a modifier, a new selection replaces the previous one." + HeldMethodHint, selected);
        }

        private void DrawFaceXrayOption()
        {
            faceXray=GUILayout.Toggle(faceXray,new GUIContent("X-ray: select through the mesh", SelectingUvIslands
                ? "In the 3D view, include islands on hidden faces under the click or box, including the far side. Hidden edges are shown dimmer. Turn this off to start selection from visible faces."
                : "Box or click selects every face under it, also faces behind the visible surface and on the far side, so you can select a whole slice of the mesh in one go. Hidden edges are shown dimmer. Off: only the faces you can see."));
            // By Claude (0.49.2): the painting mirror also applies to face selection.
            showMirror=GUILayout.Toggle(showMirror,new GUIContent("Mirror: select the other side too", SelectingUvIslands
                ? "In the 3D view, also select or remove the islands that have matching faces on the other side of the painting mirror plane. Works for clicks, boxes and X-ray, including across checked meshes."
                : "Each face you select or remove also selects or removes the matching face on the other side of the mirror plane (the same Mirror and plane painting uses). Works for clicks, boxes and X-ray, and across the checked meshes. A face with no match on the other side is left alone."));
        }
        // By Claude (0.47.2): every face (front, back or hidden) whose picture on screen covers the point.
        private static List<int> FacesUnderPoint(Camera camera,TexturePaintSurface s,Vector2 point)
        {
            var found=new List<int>();
            if(s==null||s.Positions==null||s.Triangles==null)return found;
            for(int face=0;face*3+2<s.Triangles.Length;face++)
            {
                int t=face*3;Vector3 a=camera.WorldToScreenPoint(s.Positions[s.Triangles[t]]),b=camera.WorldToScreenPoint(s.Positions[s.Triangles[t+1]]),c=camera.WorldToScreenPoint(s.Positions[s.Triangles[t+2]]);
                if(a.z<=0||b.z<=0||c.z<=0)continue;
                if(TexturePaintSelectionGeometry.PointInTriangle(point,new Vector2(a.x,Screen.height-a.y),new Vector2(b.x,Screen.height-b.y),new Vector2(c.x,Screen.height-c.y)))found.Add(face);
            }
            return found;
        }
        // Clicks and color samples identify one visible point. Brush dabs can
        // borrow depth from a nearby face or reach slightly beneath another surface.
        private bool PickVisibleSelectionPoint(Camera camera, Vector2 point, out TexturePaintSurface.Hit hit)
        {
            return RaycastVisibleSelectionPoint(camera, ScreenRay(camera, point), out hit);
        }

        private bool RaycastVisibleSelectionPoint(Camera camera, Ray ray, out TexturePaintSurface.Hit hit)
        {
            if (PaintAcrossCheckedMeshes)
            {
                CollectMultiBlockers(camera);
                return RaycastMultiPoint(ray, out hit, true);
            }
            hit = default(TexturePaintSurface.Hit);
            if (surface == null || surface.MissingHairGlossUvs || !target || !target.enabled ||
                !target.gameObject.activeInHierarchy || (camera.cullingMask & (1 << target.gameObject.layer)) == 0 ||
                !PaintSurfaceVisibility.DrawsPaintSurface(target.shadowCastingMode, null) || !surface.Raycast(ray, out hit))
                return false;
            CollectSingleBlockers(camera, true);
            float limit = Vector3.Dot(hit.Point - ray.origin, ray.direction) - .000015f;
            return !BehindOtherMesh(ray, limit, true);
        }

        private bool SelectionPointHitsFace(Camera camera,Vector2 point,int face)
        {TexturePaintSurface.Hit hit;return !PointerOverPaintUi(point)&&surface.Raycast(ScreenRay(camera,point),out hit)&&hit.Face==face;}
        private Rect SelectionRectangle(){return Rect.MinMaxRect(Mathf.Min(selectionStart.x,selectionEnd.x),Mathf.Min(selectionStart.y,selectionEnd.y),Mathf.Max(selectionStart.x,selectionEnd.x),Mathf.Max(selectionStart.y,selectionEnd.y));}
        private void DrawFaceSelectionBox()
        {
            if(!selectionBoxActive||(selectionEnd-selectionStart).sqrMagnitude<25)return;
            Rect r=SelectionRectangle();Color color=selectedEdgeColor;
            Line(new Vector2(r.xMin,r.yMin),new Vector2(r.xMax,r.yMin),color,1);
            Line(new Vector2(r.xMax,r.yMin),new Vector2(r.xMax,r.yMax),color,1);
            Line(new Vector2(r.xMax,r.yMax),new Vector2(r.xMin,r.yMax),color,1);
            Line(new Vector2(r.xMin,r.yMax),new Vector2(r.xMin,r.yMin),color,1);
        }

    }

}
