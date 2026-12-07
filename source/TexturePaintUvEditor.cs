using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool uvEditActive, uvPickIsland, uvSolo, uvFocus, uvColorsOpen;
        private bool showUvsBeforeEditing, showUvsBeforeReopen;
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
        // By Claude (0.50.123): entries are UV positions (Vector2[]) or a Copy texture step (UvCopyStep).
        private readonly List<object> uvUndo = new List<object>(), uvRedo = new List<object>();
        private int uvActiveChannel { get { return ActivePaintUvChannel; } }
        internal bool UvEditing { get { return uvEditActive; } }

        private Mesh CurrentUvMesh()
        {
            return ClothingUvController.MeshForRenderer(target);
        }

        private void BeginUvEditing()
        {
            OpenUvEditorWithGuide(true);
        }

        private void OpenUvEditorWithGuide(bool showUvs)
        {
            string reason;
            if (!ClothingUvController.CanEdit(character,target,out reason)) throw new InvalidOperationException(reason);
            var mesh = CurrentUvMesh();
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, slot);
            if (submesh < 0 || mesh.GetTopology(submesh) != MeshTopology.Triangles)
                throw new InvalidOperationException("Choose a material slot with triangle faces.");
            var uvs = uvActiveChannel == 1 ? mesh.uv2 : mesh.uv;
            if (uvs.Length != mesh.vertexCount) throw new InvalidOperationException("This mesh has no coordinates in the chosen UV set.");
            var faces = mesh.GetTriangles(submesh);
            EnsureWorkspaceGrowth(48L*uvs.Length + 48L*faces.Length);
            Texture texture;
            PaintTextureMapping(SourceMaterial(),document.Property,out uvScale,out uvOffset,out texture);
            if (Math.Abs(uvScale.x) < 1e-8f || Math.Abs(uvScale.y) < 1e-8f)
                throw new InvalidOperationException("This material samples a single coordinate on one axis. Set a nonzero texture scale before editing its UVs.");
            uvRepeat = !texture || texture.wrapMode == TextureWrapMode.Repeat;
            uvEditRenderer = target; uvEditSlot = slot; uvEditChannel = uvActiveChannel; uvEditMesh = mesh;
            uvSelected.Clear(); uvIsland = -1; uvMirrorPairs.Clear();uvMirrorPool.Clear();uvPickPair=false;
            BuildUvEditParts(mesh, uvs, faces);
            showUvsBeforeEditing = inspectionShowUvs;
            inspectionShowUvs = showUvs;
            uvEditActive = true; uvPickIsland = uvSolo = uvFocus = uvColorsOpen = false;
            uvHandleTool = UvHandleTool.Move;
            uvLineColor=ColorPreferences.Get("uv-edit-lines",new Color(.08f,.94f,1f));
            uvPointColor=ColorPreferences.Get("uv-edit-points",new Color(.87f,.97f,1f));
            uvHighlightColor=ColorPreferences.Get("uv-edit-selected",new Color(1,.66f,.1f));
            LoadOtherUvColors();
            uvOverlayDirty = true; GUIUtility.keyboardControl = 0;
            StartUvCopyTracking(); // By Claude (0.43.21)
            Camera.onPreRender += PrepareUvCheckerCamera;
            Camera.onPostRender += RenderUvModelIslands;
        }

        private void FinishUvDrag()
        {
            if (uvMouseId != 0 && Event.current != null && GUIUtility.hotControl == uvMouseId) GUIUtility.hotControl = 0;
            uvBoxHeld = uvBoxWide = false;
            uvMouseId = 0; uvDragPositions = null; uvPrepareSingle = false; uvClicked = -1; uvOverlayDirty = true;
        }

        internal void EndUvEditing()
        {
            ClearUvOverlapCheck();
            ClearUvModelPick();
            uvRoomReview = null; uvRoomReviewRequested = uvRoomApplyRequested = false; uvRoomNotice = null;
            if (uvCopyReopen)
            {
                uvCopyReopen = false;
                uvCopyKeep = null;
                DropUvHistoryStash();
            }
            if (!uvEditActive) return;
            showUvsBeforeReopen = inspectionShowUvs;
            inspectionShowUvs = showUvsBeforeEditing;
            CancelUvSpread(); FinishUvDrag(); if (uvColorsOpen) picker.Close();
            uvEditActive = false; uvEditMesh = null; uvEditRenderer = null; uvIslands = null;
            uvCursorPositions = null; uvCursorIslands = null;
            resetForPositions = loadedUvPositions = null;
            uvPositions = null; uvTriangles = null; uvIsland = -1;
            uvParts.Clear(); uvVertices = null; uvMainTriangles = uvOtherTriangles = null; uvMainCount = 0;
            uvSelected.Clear(); uvOverlaps.Clear(); uvStacked.Clear(); activeStackedVertex=-1; uvUndo.Clear(); uvRedo.Clear();
            ClearUvCopyTracking(); // By Claude (0.43.21)
            ReleaseUvEditorOverlay();
            CloseUvModelHighlight();
        }

        private bool UvTargetCurrent()
        {
            return character && target && uvEditRenderer == target && slot == uvEditSlot && uvActiveChannel == uvEditChannel
                && CurrentUvMesh() == uvEditMesh && UvPartsCurrent();
        }

        private Renderer uvCheckTarget; private float uvCheckDue; private CharacterUvPart uvCheckPart; private bool uvCheckAvailable; private string uvCheckReason;
        private bool uvCheckAccessory; // By Claude (0.50.162)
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
                uvCheckAccessory = uvCheckPart == CharacterUvPart.None && ClothingUvController.IsAccessoryPiece(character,target);
                uvCheckAvailable = ClothingUvController.CanEdit(character,target,out uvCheckReason);
            }
            var uvPart = uvCheckPart;
            bool bodyTarget = uvPart != CharacterUvPart.None;
            string hint = uvPart == CharacterUvPart.Face
                ? "Move face UVs in this 2D view to reposition textures, makeup and overlays."
                : uvPart == CharacterUvPart.Hair
                ? "Move hair UVs in this 2D view to reposition textures on the hair. Hair UV edits belong to the character, like the body and face."
                : bodyTarget
                ? "Move body UVs in this 2D view to reposition textures and skin overlays."
                : uvCheckAccessory
                ? "Move accessory UVs in this 2D view to reposition textures on the accessory. Accessory UV edits belong to the outfit, like clothing."
                : "Move clothing UVs in this 2D view to reposition textures on the garment.";
            // By Claude (0.50.121): also in multi-mesh painting, which pauses while the editor is open.
            bool available = CanEditTarget && !Busy && !gesture && !makerFraming;
            if (!CanEditTarget) hint = "Choose a visible clothing, accessory, hair, body or face mesh to edit its UV layout.";
            else if (available && !uvEditActive)
            {
                available = uvCheckAvailable;
                if (!available) hint = uvCheckReason;
            }
            if (available && MultiMeshPainting) hint += " Paint across multiple meshes pauses while you edit this mesh's UVs and turns back on when you close the editor.";
            bool previous = GUI.enabled;
            if (BakeDecisionPending) hint = FinishBakeFirst;
            GUI.enabled = previous && ((available && !BakeDecisionPending) || uvEditActive);
            bool clicked = GUILayout.Button(new GUIContent(uvEditActive ? "Close UV editor" : "Open UV editor",
                uvEditActive ? "Return to painting with this UV layout. Save the project to reopen it later, or send the UV changes to keep them on the character." : hint),
                theme.UvEditorButton, GUILayout.Height(30));
            GUI.enabled = previous;
            if (clicked)
            {
                if (!uvEditActive)
                {
                    try { PauseMultiForUvEditing(); BeginUvEditing(); RefreshModelPictureAfterUvChange(); } // By Claude (0.50.121, 0.50.122)
                    catch (Exception ex) { EndUvEditing(); Message("UV editing: " + ex.Message); }
                }
                else CloseUvEditorAsked(); // By Claude (0.43.21): asks when moved UVs were not copied
            }
        }

        private void DrawUvEditorOptions(UiTheme theme)
        {
            if (!uvEditActive) return;
            bool previous = GUI.enabled;
            // By Claude (0.50.141): three cards in working order (1 Select, 2 Edit, 3 Fix the image),
            // then the Make room review, the UV colors and Send UV changes to character as the last step.
            theme.PrepareCardStyles();
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.BeginHorizontal(GUILayout.ExpandWidth(true));
            BeginUvCard(theme.UvCard, theme.CardHeading, "1 · Select",
                "Choose how clicks pick UVs: single vertices or whole islands.");
            int pick = GUILayout.Toolbar(uvPickIsland ? 1 : 0,new[] {
                new GUIContent("Vertices",theme.CardVertexIcon,"Click a vertex or drag a box from empty space to select points. Ctrl-drag adds and Shift-drag removes points. Backspace cancels a box. Drag a selected point to move it. Switch from Islands to pick only within that island."),
                new GUIContent("Islands",theme.CardIslandIcon,"Hover over the model to see the island in both views. Click the model or a vertex in the texture to select it. Use Next overlapping island to cycle through islands sharing that vertex.")},theme.CardToggle); // By Claude (0.50.142): pink when chosen
            if ((pick == 1) != uvPickIsland)
            {
                CancelUvSpread(); FinishUvDrag(); uvSelected.Clear(); uvPickIsland=pick==1;
                uvModelHoverIsland = -1;
                uvFocus=!uvPickIsland && uvIsland>=0;
                if (uvPickIsland && uvIsland>=0) SelectUvIsland(uvIsland);
                uvOverlayDirty=true;
            }
            GUILayout.Label(uvIsland < 0 ? uvIslands.Vertices.Length+" UV islands · "+uvSelected.Count+" vertices selected" :
                "Island "+(uvIsland+1)+" of "+uvIslands.Vertices.Length+" · "+uvSelected.Count+" vertices selected",theme.MeshDetail);
            bool solo=GUILayout.Toggle(uvSolo,new GUIContent("Show only selected island","Hide the other islands while you work. With this off, all islands remain visible."));
            if(solo!=uvSolo){uvSolo=solo;uvOverlayDirty=true;}
            if(uvFocus && GUILayout.Button(new GUIContent("Pick vertices across all islands","Release the island focus so you can select a point from any visible island."),theme.CardButton))
            {uvFocus=false;uvSolo=false;uvOverlayDirty=true;}
            GUI.enabled = previous && !UvSpreadActive && (uvPickIsland ? uvOverlaps.Count > 1 : StackCount() > 1);
            GUIContent next = uvPickIsland ? NextOverlappingIsland : NextStackedVertex;
            if (GUILayout.Button(new GUIContent(next.text, theme.CardStackIcon, next.tooltip), theme.CardButton)) CycleUvPick();
            GUI.enabled=previous;
            GUILayout.Label(uvFocus ? "Click or drag a selection box within the chosen island." : uvPickIsland ? "Click the model or a vertex on the texture to select its island." : "Click a vertex or drag a box from empty space. Ctrl adds; Shift removes.",theme.CardNote);
            if (uvPickIsland && uvShowOverlaps) GUILayout.Label(UvOverlapStatus(), theme.CardNote);
            GUILayout.EndVertical();

            BeginUvCard(theme.UvCard, theme.CardHeading, "2 · Edit",
                "Undo or redo UV changes, turn the selection by quarter turns (Rotate tool) or spread a collapsed island.");
            GUILayout.BeginHorizontal(); GUI.enabled=previous&&!UvSpreadActive&&uvMouseId==0;
            GUI.enabled=GUI.enabled&&uvUndo.Count!=0;
            if(GUILayout.Button(new GUIContent("Undo   " + PaintUndoShortcut.Label,theme.CardUndoIcon,"Undo one UV change in this editing session. After Copy texture to moved UVs, the first Undo removes the copied texture from every texture it went to (the island stays moved); the next one undoes the move."),theme.CardButton))ApplyUvHistory(uvUndo,uvRedo);
            GUI.enabled=previous&&!UvSpreadActive&&uvMouseId==0&&uvRedo.Count!=0;
            if(GUILayout.Button(new GUIContent("Redo   Ctrl+Y",theme.CardRedoIcon,"Restore the last UV change or texture copy you undid."),theme.CardButton))ApplyUvHistory(uvRedo,uvUndo);
            GUI.enabled=previous; GUILayout.EndHorizontal();
            if(uvHandleTool==UvHandleTool.Rotate)
            {
                GUILayout.BeginHorizontal();GUI.enabled=previous&&uvSelected.Count>1&&!UvSpreadActive;
                if(GUILayout.Button(new GUIContent("−90°","Rotate the selected UVs clockwise by one quarter turn in the texture."),theme.CardButton))QuarterTurn(-1);
                if(GUILayout.Button(new GUIContent("+90°","Rotate the selected UVs counterclockwise by one quarter turn in the texture."),theme.CardButton))QuarterTurn(1);
                GUI.enabled=previous;GUILayout.EndHorizontal();
            }
            DrawUvSpreadOptions(theme);
            GUILayout.EndVertical();

            BeginUvCard(theme.UvCardImage, theme.CardHeadingImage, "3 · Fix the image",
                "These buttons change the texture image too, not only the UVs: they copy or move the painted look along with the island.");
            DrawUvTextureCopy(theme); // By Claude (0.43.21)
            DrawUvIslandRoom(theme);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            DrawUvIslandRoomReview(theme);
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
            DrawMeshSendPointer(false, theme); // By Claude (0.50.143): the Send button lives in Save and export only
            GUILayout.EndVertical();
        }

        // By Claude (0.50.141): one of the three option cards. 0.50.142: a minimum width alone also capped
        // each card at that width (the cards stayed narrow and squashed). The same minimum and a large
        // maximum let the three cards share the panel width equally, and still shrink with the window.
        private static readonly GUILayoutOption[] UvCardSize = { GUILayout.MinWidth(150), GUILayout.MaxWidth(10000), GUILayout.ExpandWidth(true) };
        private static void BeginUvCard(GUIStyle card, GUIStyle heading, string title, string hint)
        {
            GUILayout.BeginVertical(card, UvCardSize);
            GUILayout.Label(new GUIContent(title, hint), heading);
        }

        private void SelectUvIsland(int island)
        {
            if (uvIsland!=island) { uvRoomReview=null; uvRoomNotice=null; }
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

        private static readonly GUIContent NextOverlappingIsland = new GUIContent("Next overlapping island", "Click a point shared by two or more islands, then press here to select the next island at that spot.");
        private static readonly GUIContent NextStackedVertex = new GUIContent("Next stacked vertex", "Click a point where two or more separate vertices of this island line up, then press here to select the next one.");

        private void CycleUvPick()
        {
            if (uvPickIsland)
            {
                int current = uvOverlaps.IndexOf(uvIsland);
                SelectUvIsland(uvOverlaps[(current + 1) % uvOverlaps.Count]);
                return;
            }
            int start = uvStacked.IndexOf(activeStackedVertex);
            for (int step = 1; step <= uvStacked.Count; step++)
            {
                int vertex = uvStacked[(start + step) % uvStacked.Count];
                if (uvIslands.IslandOf[vertex] == uvIsland) { ChooseStackedVertex(vertex); break; }
            }
        }

        private void ChooseStackedVertex(int vertex)
        {
            activeStackedVertex=vertex;uvSelected.Clear();uvIslands.SelectCorner(uvSelected,vertex,true);uvOverlayDirty=true;
        }

        private void ApplyUvHistory(List<object> from, List<object> to)
        {
            if (from.Count == 0) return;
            var roomStep = from[from.Count-1] as RoomStep;
            if (roomStep != null)
            {
                if (!MoveRoomStep(roomStep, from == uvRedo)) return;
                from.RemoveAt(from.Count-1); to.Add(roomStep); return;
            }
            var step = from[from.Count-1] as UvCopyStep; // By Claude (0.50.123)
            if (step != null)
            {
                if (!MoveUvCopyStep(step, from == uvRedo)) return;
                from.RemoveAt(from.Count-1); to.Add(step);
                return;
            }
            var prior = uvPositions;
            if (!CommitUvPositions((Vector2[])from[from.Count-1])) return;
            from.RemoveAt(from.Count-1); PushUvUndo(to,prior);
        }
        private static void PushUvUndo(List<object> list, Vector2[] values)
        {
            // Cap history by bytes as well as count for unusually large meshes.
            // By Claude (0.50.123): a Copy texture step is never dropped by this cap.
            int cap = Math.Max(1,Math.Min(12,(4*1024*1024)/Math.Max(8,values.Length*8)));
            int positions = 0; foreach (var entry in list) if (entry is Vector2[]) positions++;
            if (positions >= cap) { int first = list.FindIndex(entry => entry is Vector2[]); if (first >= 0) list.RemoveAt(first); }
            list.Add(values);
        }

        private bool CommitUvPositions(Vector2[] next)
        {
            try
            {
                if (!UvTargetCurrent() || Busy || gesture || !CanEditTarget)
                    throw new InvalidOperationException("The mesh changed or is busy. Open the UV editor again.");
                PrepareModelHandover(); // By Claude (0.50.122): the model keeps a padded picture through the change
                CommitUvParts(next);
                uvRoomReview=null; uvRoomNotice=null;
                uvPositions = next; uvOverlayDirty = true;
                uvOverlaps.Clear();uvStacked.Clear();activeStackedVertex=-1;
                ClearInspectionUvCaches(); ClearTextureGeometryCaches(); InvalidateGpuSeams(); ReleaseGpuTargets();
                CaptureSurface();
                RefreshModelPictureAfterUvChange(); // By Claude (0.50.122)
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
            if(GUI.enabled && uvMouseId==0 && !TextureTextFocused())
            {
                if(PaintUndoShortcut.Take(e))
                { if(uvUndo.Count>0)ApplyUvHistory(uvUndo,uvRedo); return; }
                if(e.type==EventType.KeyDown && e.control && !e.shift && !e.alt && !e.command && e.keyCode==KeyCode.Y)
                { if(uvRedo.Count>0)ApplyUvHistory(uvRedo,uvUndo); e.Use(); return; }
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
