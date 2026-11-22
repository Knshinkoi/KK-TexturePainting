using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool uvEditActive, uvPickIsland, uvSolo, uvFocus, uvColorsOpen;
        private UvHandleTool uvHandleTool;
        private Vector2 uvPivot, uvPivotScreen, uvPointerStart;
        private bool uvPrepareSingle;
        private int uvClicked = -1;
        private readonly List<int> uvStacked = new List<int>();
        private readonly HashSet<int> uvPickedCorners = new HashSet<int>();
        private int activeStackedVertex=-1;
        private Color uvLineColor, uvPointColor, uvHighlightColor;
        private enum UvHandleTool { Move, Rotate, Scale }
        private Mesh uvEditMesh;
        private Renderer uvEditRenderer;
        private int uvEditSlot, uvEditChannel, uvIsland = -1, uvMouseId;
        private TextureUvIslands uvIslands;
        private int[] uvTriangles;
        private Vector2[] uvPositions, uvDragPositions;
        private Vector2 uvScale, uvOffset, uvDragStart;
        private bool uvRepeat;
        private readonly HashSet<int> uvSelected = new HashSet<int>();
        private readonly List<int> uvOverlaps = new List<int>();
        private readonly List<Vector2[]> uvUndo = new List<Vector2[]>(), uvRedo = new List<Vector2[]>();
        private int uvActiveChannel { get { return ActivePaintUvChannel; } }
        internal bool UvEditing { get { return uvEditActive; } }

        private Mesh CurrentUvMesh()
        {
            return ClothingUvController.MeshForRenderer(target);
        }

        private void BeginUvEditing()
        {
            string reason;
            if (!ClothingUvController.CanEdit(character,target,out reason)) throw new InvalidOperationException(reason);
            var mesh = CurrentUvMesh();
            if (!mesh || slot < 0 || slot >= mesh.subMeshCount || mesh.GetTopology(slot) != MeshTopology.Triangles)
                throw new InvalidOperationException("Choose a material slot with triangle faces.");
            var uvs = uvActiveChannel == 1 ? mesh.uv2 : mesh.uv;
            if (uvs.Length != mesh.vertexCount) throw new InvalidOperationException("This mesh has no coordinates in the chosen UV set.");
            var faces = mesh.GetTriangles(slot);
            EnsureWorkspaceGrowth(48L*uvs.Length + 48L*faces.Length);
            Texture texture;
            PaintTextureMapping(SourceMaterial(),document.Property,out uvScale,out uvOffset,out texture);
            if (Math.Abs(uvScale.x) < 1e-8f || Math.Abs(uvScale.y) < 1e-8f)
                throw new InvalidOperationException("This material samples a single coordinate on one axis. Set a nonzero texture scale before editing its UVs.");
            uvRepeat = !texture || texture.wrapMode == TextureWrapMode.Repeat;
            uvEditRenderer = target; uvEditSlot = slot; uvEditChannel = uvActiveChannel; uvEditMesh = mesh;
            uvSelected.Clear(); uvIsland = -1; uvMirrorPairs.Clear();uvMirrorPool.Clear();uvPickPair=false;
            BuildUvEditParts(mesh, uvs, faces);
            uvEditActive = true; uvPickIsland = uvSolo = uvFocus = uvColorsOpen = false;
            uvHandleTool = UvHandleTool.Move;
            uvLineColor=ColorPreferences.Get("uv-edit-lines",new Color(.08f,.94f,1f));
            uvPointColor=ColorPreferences.Get("uv-edit-points",new Color(.87f,.97f,1f));
            uvHighlightColor=ColorPreferences.Get("uv-edit-selected",new Color(1,.66f,.1f));
            LoadOtherUvColors();
            uvOverlayDirty = true; GUIUtility.keyboardControl = 0;
            StartUvCopyTracking(); // By Claude (0.43.21)
        }

        private void FinishUvDrag()
        {
            if (uvMouseId != 0 && Event.current != null && GUIUtility.hotControl == uvMouseId) GUIUtility.hotControl = 0;
            uvBoxHeld = uvBoxWide = false;
            uvMouseId = 0; uvDragPositions = null; uvPrepareSingle = false; uvClicked = -1; uvOverlayDirty = true;
        }

        internal void EndUvEditing()
        {
            if (!uvEditActive) return;
            CancelUvSpread(); FinishUvDrag(); if (uvColorsOpen) picker.Close();
            uvEditActive = false; uvEditMesh = null; uvEditRenderer = null; uvIslands = null;
            uvCursorPositions = null; uvCursorIslands = null;
            resetForPositions = loadedUvPositions = null;
            uvPositions = null; uvTriangles = null; uvIsland = -1;
            uvParts.Clear(); uvVertices = null; uvMainTriangles = uvOtherTriangles = null; uvMainCount = 0;
            uvSelected.Clear(); uvOverlaps.Clear(); uvStacked.Clear(); activeStackedVertex=-1; uvUndo.Clear(); uvRedo.Clear();
            ClearUvCopyTracking(); // By Claude (0.43.21)
            ReleaseUvEditorOverlay();
        }

        private bool UvTargetCurrent()
        {
            return character && target && uvEditRenderer == target && slot == uvEditSlot && uvActiveChannel == uvEditChannel
                && CurrentUvMesh() == uvEditMesh && UvPartsCurrent();
        }

        private Renderer uvCheckTarget; private float uvCheckDue; private CharacterUvPart uvCheckPart; private bool uvCheckAvailable; private string uvCheckReason;
        private void DrawUvEditorButton(UiTheme theme)
        {
            if (uvEditActive && (MultiMeshPainting || !UvTargetCurrent() || !CanEditTarget)) EndUvEditing();
            ReopenUvEditorAfterCopy(); // By Claude (0.43.21)
            // By Claude (0.47.3): the mesh checks below walk the object tree and read names (new
            // strings each time); they ran on every UI event. Kept for half a second per target.
            float now = Time.realtimeSinceStartup;
            if (uvCheckTarget != target || now >= uvCheckDue)
            {
                uvCheckTarget = target; uvCheckDue = now + .5f;
                uvCheckPart = ClothingUvController.PartOf(character,target);
                uvCheckAvailable = ClothingUvController.CanEdit(character,target,out uvCheckReason);
            }
            var uvPart = uvCheckPart;
            bool bodyTarget = uvPart != CharacterUvPart.None;
            string hint = uvPart == CharacterUvPart.Face
                ? "Move face UVs in this 2D view. This changes where this face mesh reads its textures, including makeup and overlays. Save the character card or Studio scene to keep the layout."
                : bodyTarget
                ? "Move body UVs in this 2D view. This changes where this body mesh reads its textures, including skin overlays. Save the character card or Studio scene to keep the layout."
                : "Move clothing UVs in this 2D view. This changes where this clothing mesh reads its textures. Save the card or coordinate to keep the layout with this outfit.";
            bool available = !MultiMeshPainting && CanEditTarget && !Busy && !gesture && !makerFraming;
            if (MultiMeshPainting) hint = "Turn off Paint across multiple meshes to edit the UV layout of one mesh.";
            else if (!CanEditTarget) hint = "Choose a visible clothing, body or face mesh to edit its UV layout.";
            else if (available && !uvEditActive)
            {
                available = uvCheckAvailable;
                if (!available) hint = uvCheckReason;
            }
            bool previous = GUI.enabled;
            GUI.enabled = previous && (available || uvEditActive);
            bool clicked = GUILayout.Button(new GUIContent(MultiMeshPainting ? "Open UV editor (Multi-mesh editing is on)" : uvEditActive ? "Close UV editor" : "Open UV editor",
                uvEditActive ? (bodyTarget ? "Return to painting. Body and face UV edits are kept with this character." : "Return to painting. UV edits are kept with the current outfit.") : hint),
                theme.UvEditorButton, GUILayout.Height(30));
            GUI.enabled = previous;
            if (clicked)
            {
                if (!uvEditActive)
                {
                    try { BeginUvEditing(); }
                    catch (Exception ex) { EndUvEditing(); Message("UV editing: " + ex.Message); }
                }
                else CloseUvEditorAsked(); // By Claude (0.43.21): asks when moved UVs were not copied
            }
        }

        private void DrawUvEditorOptions(UiTheme theme)
        {
            if (!uvEditActive) return;
            bool previous = GUI.enabled;
            GUILayout.BeginVertical(theme.MeshPanel);
            DrawKeepUvToggle();
            int pick = GUILayout.Toolbar(uvPickIsland ? 1 : 0,new[] {
                new GUIContent("Vertices","Click a vertex or drag a box from empty space to select points. Ctrl-drag adds and Shift-drag removes points. Backspace cancels a box. Drag a selected point to move it. Switch from Islands to pick only within that island."),
                new GUIContent("Islands","Click a vertex to select its whole connected island. Other islands stay visible. Use Next overlapping island for islands at exactly the same spot.")});
            if ((pick == 1) != uvPickIsland)
            {
                CancelUvSpread(); FinishUvDrag(); uvSelected.Clear(); uvPickIsland=pick==1;
                uvFocus=!uvPickIsland && uvIsland>=0;
                if (uvPickIsland && uvIsland>=0) SelectUvIsland(uvIsland);
                uvOverlayDirty=true;
            }
            GUILayout.Label(uvIsland < 0 ? uvIslands.Vertices.Length+" UV islands · "+uvSelected.Count+" vertices selected" :
                "Island "+(uvIsland+1)+" of "+uvIslands.Vertices.Length+" · "+uvSelected.Count+" vertices selected",theme.MeshDetail);
            GUILayout.BeginHorizontal();
            bool solo=GUILayout.Toggle(uvSolo,new GUIContent("Show only selected island","Hide the other islands while you work. With this off, all islands remain visible."));
            if(solo!=uvSolo){uvSolo=solo;uvOverlayDirty=true;}
            if(uvFocus && GUILayout.Button(new GUIContent("Pick vertices across all islands","Release the island focus so you can select a point from any visible island.")))
            {uvFocus=false;uvSolo=false;uvOverlayDirty=true;}
            GUI.enabled = previous && uvOverlaps.Count>1 && !UvSpreadActive;
            if (GUILayout.Button(new GUIContent("Next overlapping island","Cycle through the islands with vertices at the last picked location.")))
            {
                int i=uvOverlaps.IndexOf(uvIsland); SelectUvIsland(uvOverlaps[(i+1)%uvOverlaps.Count]);
                if(!uvPickIsland)
                {
                    uvFocus=true;
                    foreach(int vertex in uvStacked) if(uvIslands.IslandOf[vertex]==uvIsland){ChooseStackedVertex(vertex);break;}
                }
            }
            GUI.enabled=previous;GUILayout.EndHorizontal();
            if(!uvPickIsland && StackCount()>1 &&
                GUILayout.Button(new GUIContent("Next stacked vertex","Pick the next independent vertex at the last clicked point within this island. Only this point becomes selected.")))
            {
                int start=uvStacked.IndexOf(activeStackedVertex);
                for(int step=1;step<=uvStacked.Count;step++)
                {
                    int v=uvStacked[(start+step)%uvStacked.Count];
                    if(uvIslands.IslandOf[v]==uvIsland){ChooseStackedVertex(v);break;}
                }
            }
            GUILayout.Label(uvFocus ? "Click or drag a selection box within the chosen island." : uvPickIsland ? "Click a vertex to select its island." : "Click a vertex or drag a box from empty space. Ctrl adds; Shift removes.",theme.MeshDetail);
            GUILayout.BeginHorizontal(); GUI.enabled=previous&&!UvSpreadActive&&uvMouseId==0;
            GUI.enabled=GUI.enabled&&uvUndo.Count!=0;
            if(GUILayout.Button(new GUIContent("Undo UV edit   Ctrl+Z","Undo one UV change in this editing session.")))ApplyUvHistory(uvUndo,uvRedo);
            GUI.enabled=previous&&!UvSpreadActive&&uvMouseId==0&&uvRedo.Count!=0;
            if(GUILayout.Button(new GUIContent("Redo UV edit   Ctrl+Y","Restore the last UV change you undid.")))ApplyUvHistory(uvRedo,uvUndo);
            GUI.enabled=previous; GUILayout.EndHorizontal();
            DrawUvTextureCopy(theme); // By Claude (0.43.21)
            if(uvHandleTool==UvHandleTool.Rotate)
            {
                GUILayout.BeginHorizontal();GUI.enabled=previous&&uvSelected.Count>1&&!UvSpreadActive;
                if(GUILayout.Button(new GUIContent("−90°","Rotate the selected UVs clockwise by one quarter turn in the texture.")))QuarterTurn(-1);
                if(GUILayout.Button(new GUIContent("+90°","Rotate the selected UVs counterclockwise by one quarter turn in the texture.")))QuarterTurn(1);
                GUI.enabled=previous;GUILayout.EndHorizontal();
            }
            if(uvColorsOpen)
            {
                Color line=picker.Draw("uv-edit-lines","UV lines",uvLineColor,theme,"UV lines");
                Color point=picker.Draw("uv-edit-points","UV vertices",uvPointColor,theme,"UV vertices");
                Color selected=picker.Draw("uv-edit-selected","UV selection",uvHighlightColor,theme,"UV selection");
                if(line!=uvLineColor || point!=uvPointColor || selected!=uvHighlightColor){uvOverlayDirty=true;uvLineColor=line;uvPointColor=point;uvHighlightColor=selected;}
                picker.Draw("image-mirror-lines", "2D mirror lines", ColorPreferences.Get("image-mirror-lines", new Color(.2f,.8f,1,.8f)), theme, "2D mirror lines");
                picker.Draw("uv-mirror-unmatched", "Unmatched UV vertices", ColorPreferences.Get("uv-mirror-unmatched", new Color(1,.6f,.1f)), theme, "Unmatched UV vertices");
                if(otherUvsOffered)
                {
                    Color otherLine=picker.Draw("uv-edit-other-lines","Other meshes · UV lines",uvOtherLineColor,theme,"Other meshes UV lines");
                    Color otherPoint=picker.Draw("uv-edit-other-points","Other meshes · UV vertices",uvOtherPointColor,theme,"Other meshes UV vertices");
                    if(otherLine!=uvOtherLineColor || otherPoint!=uvOtherPointColor){uvOverlayDirty=true;ClearInspectionUvCaches();uvOtherLineColor=otherLine;uvOtherPointColor=otherPoint;}
                }
            }
            DrawUvSpreadOptions(theme);
            GUILayout.EndVertical();
        }

        private void SelectUvIsland(int island)
        {
            uvIsland=island; uvSelected.Clear();
            if(uvPickIsland)foreach(int v in uvIslands.Vertices[island])uvSelected.Add(v);
            uvOverlayDirty=true;
        }

        private bool ApplyUvEdit(Vector2[] next)
        {
            var prior=uvPositions;
            if(next==null || prior==null || next.Length!=prior.Length) return false;
            bool changed=false;for(int i=0;i<next.Length;i++)if(!next[i].Equals(prior[i])){changed=true;break;}
            if(!changed || !CommitUvPositions(next))return false;
            PushUvUndo(uvUndo,prior);uvRedo.Clear();return true;
        }

        private int StackCount()
        {
            if(uvStacked.Count<2)return uvStacked.Count;
            int n=0; foreach(int id in uvStacked)if(uvIslands.IslandOf[id]==uvIsland)n++;
            return n;
        }

        private void ChooseStackedVertex(int vertex)
        {
            activeStackedVertex=vertex;uvSelected.Clear();uvIslands.SelectCorner(uvSelected,vertex,true);uvOverlayDirty=true;
        }

        private void ApplyUvHistory(List<Vector2[]> from, List<Vector2[]> to)
        {
            var prior = uvPositions;
            if (!CommitUvPositions(from[from.Count-1])) return;
            from.RemoveAt(from.Count-1); PushUvUndo(to,prior);
        }
        private static void PushUvUndo(List<Vector2[]> list, Vector2[] values)
        {
            // Cap history by bytes as well as count for unusually large meshes.
            int cap = Math.Max(1,Math.Min(12,(4*1024*1024)/Math.Max(8,values.Length*8)));
            if (list.Count >= cap) list.RemoveAt(0);
            list.Add(values);
        }

        private bool CommitUvPositions(Vector2[] next)
        {
            try
            {
                if (!UvTargetCurrent() || Busy || gesture || !CanEditTarget)
                    throw new InvalidOperationException("The mesh changed or is busy. Open the UV editor again.");
                CommitUvParts(next);
                uvPositions = next; uvOverlayDirty = true;
                uvOverlaps.Clear();uvStacked.Clear();activeStackedVertex=-1;
                ClearInspectionUvCaches(); ClearTextureGeometryCaches(); InvalidateGpuSeams(); ReleaseGpuTargets();
                CaptureSurface();
                return true;
            }
            catch (Exception ex) { EndUvEditing(); Message("UV editing: "+ex.Message); return false; }
        }

        private int PickUvVertex(Vector2 screen,Rect image,List<int> matches)
        { return FindUvVertex(screen,image,matches); }

        // A null results list is a read-only hover query. Keep its nearest-point
        // and overlapping-island choices identical to the actual click picker.
        private int FindUvVertex(Vector2 screen,Rect image,List<int> matches)
        {
            float best=12f*12f;int closest=-1;
            Vector2 cursor=InspectionUv(screen,image),bestPoint=Vector2.zero;
            bool limited=uvIsland>=0 && (uvFocus||uvSolo);
            int first=limited?uvIsland:0, end=limited?uvIsland+1:uvIslands.Vertices.Length;
            if(matches!=null){matches.Clear();uvStacked.Clear();uvPickedCorners.Clear();}
            for(int island=first;island<end;island++) foreach(int vertex in uvIslands.Vertices[island])
            {
                Vector2 p=VisiblePoint(uvPositions[vertex],cursor);
                Vector2 at=new Vector2(image.x+p.x*image.width,image.yMax-p.y*image.height);
                float dist=(at-screen).sqrMagnitude;
                bool stacked=closest>=0 && (at-bestPoint).sqrMagnitude<=.001f;
                if(dist>12f*12f || (!stacked && dist>=best))continue;
                if(matches!=null)
                {
                    if(!stacked){matches.Clear();uvStacked.Clear();uvPickedCorners.Clear();}
                    if(uvPickedCorners.Add(uvIslands.CornerKey(vertex)))uvStacked.Add(vertex);
                    if(!matches.Contains(island))matches.Add(island);
                }
                if(!stacked || island==uvIsland && uvIslands.IslandOf[closest]!=island)
                {best=dist;closest=vertex;bestPoint=at;}
            }
            if(matches!=null)activeStackedVertex=closest;
            return closest;
        }

        // For an integer tiled coordinate prefer the image edge nearest the cursor.
        private Vector2 VisiblePoint(Vector2 raw,Vector2 cursor)
        {
            Vector2 p=Vector2.Scale(raw,uvScale)+uvOffset;
            if(uvRepeat)
                for(int axis=0;axis<2;axis++)
                {
                    p[axis] -= Mathf.Floor(p[axis]);
                    if(p[axis]==0 && cursor[axis]>.5f)p[axis]=1;
                }
            return p;
        }

        private void HandleUvEditorInput(Rect viewport,Rect image,Event e)
        {
            if (!uvEditActive || !UvTargetCurrent()) return;
            int control=GUIUtility.GetControlID(0x43555645,FocusType.Passive,viewport);
            if(HasPendingConfirmation || picker.IsOpen)return;
            if(PickUvSymmetryPair(viewport,image,e))return;
            bool overToolbar=UvCornerContains(viewport,e.mousePosition);
            if(!overToolbar || GUIUtility.hotControl!=0)
            {if(HandleUvSpreadInput(viewport,image,e))return;}
            else if(UvSpreadActive)return;
            if (uvMouseId != 0 && (CancelKey.Pressed(e) || e.type==EventType.Ignore)) // By Claude (0.43.68): Backspace, not Escape
            { FinishUvDrag(); if(e.type!=EventType.Ignore)e.Use(); return; }
            if (uvMouseId!=0 && GUIUtility.hotControl!=uvMouseId) FinishUvDrag();
            if (uvBoxHeld) { ContinueUvBox(viewport,image,e); return; }
            if(GUI.enabled&&uvMouseId==0&&e.type==EventType.KeyDown&&e.control&&!e.shift&&!e.alt&&!e.command&&!TextureTextFocused() &&
                (e.keyCode==KeyCode.Z||e.keyCode==KeyCode.Y))
            {
                bool undo=e.keyCode==KeyCode.Z;var from=undo?uvUndo:uvRedo;
                if(from.Count>0)ApplyUvHistory(from,undo?uvRedo:uvUndo);
                e.Use();return;
            }
            bool release=e.rawType==EventType.MouseUp && e.button==0;
            if(uvMouseId!=0 && (e.type==EventType.MouseDrag || release))
            {
                float travel=(e.mousePosition-uvPointerStart).sqrMagnitude;
                if(uvDragPositions!=null||travel>=4f)
                {
                    UpdateUvTransform(image,e.mousePosition);
                    uvOverlayDirty=true;
                }
                if(release)
                {
                    var moved=uvDragPositions;
                    if(moved==null && uvPrepareSingle && uvClicked>=0){uvSelected.Clear();uvIslands.SelectCorner(uvSelected,uvClicked,true);}
                    FinishUvDrag();
                    if(moved!=null)ApplyUvEdit(moved);
                }
                if(e.type!=EventType.Used)e.Use();return;
            }
            if(!GUI.enabled || GUIUtility.hotControl!=0 || e.type!=EventType.MouseDown || e.button!=0 ||
               e.alt || !viewport.Contains(e.mousePosition) || overToolbar)return;
            GUIUtility.keyboardControl=0;
            if(uvSelected.Count!=0 && HitUvHandle(image,e.mousePosition))
            {BeginUvTransform(control,image,e.mousePosition);e.Use();return;}
            var hits=new List<int>();
            int vertex=image.Contains(e.mousePosition) ? PickUvVertex(e.mousePosition,image,hits) : -1;
            if(vertex>=0)
            {
                int island=uvIslands.IslandOf[vertex];
                if(!(uvFocus||uvSolo)||uvIsland<0){uvOverlaps.Clear();uvOverlaps.AddRange(hits);}
                if(uvPickIsland)SelectUvIsland(island);
                else
                {
                    bool prior=uvSelected.Contains(vertex);uvPrepareSingle=false;
                    if(e.shift)uvIslands.SelectCorner(uvSelected,vertex,false);
                    else if(e.control)uvIslands.SelectCorner(uvSelected,vertex,!prior);
                    else if(prior){uvPrepareSingle=uvSelected.Count>1;uvClicked=vertex;}
                    else{uvSelected.Clear();uvIslands.SelectCorner(uvSelected,vertex,true);}
                    uvIsland=island;
                }
                if(!e.control && !e.shift && uvSelected.Contains(vertex) && (uvHandleTool==UvHandleTool.Move || uvSelected.Count>1))
                    BeginUvTransform(control,image,e.mousePosition);
                else uvPrepareSingle=false;
            }
            else if(!uvPickIsland)
            {
                BeginUvBox(control,e);
            }
            else if(!e.control && image.Contains(e.mousePosition))
            {
                uvSelected.Clear(); if(!uvFocus&&!uvSolo){uvIsland=-1;uvOverlaps.Clear();}
            }
            uvOverlayDirty=true;
            e.Use();
        }
    }
}
