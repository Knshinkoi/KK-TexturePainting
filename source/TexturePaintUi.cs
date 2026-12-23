using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool targetSection = true, layersSection = true, toolsSection = true, saveSection = true;

        private bool unlockAlphaColors;
        private float fillPreserveDetail;
        private float FillDetailStrength { get { return mode==0&&!mainTransparency?fillPreserveDetail:0f; } }
        // Use the established main-color preference for every full-color target.
        private const string SharedInkPreference = "texture-paint-0-color-0";
        private string PaintColorPreferenceId
        {
            get
            {
                if(mode==0 && mainTransparency)return "texture-paint-0-transparency-0";
                if(mode==1 && !unlockAlphaColors)return "texture-paint-1-color-0";
                return SharedInkPreference;
            }
        }
        private Action confirmationAction;
        private string confirmationMessage;
        private bool confirmationResumeEditing, confirmationUvReset;
        internal bool HasPendingConfirmation { get { return BorderEditorOpen || brushEditor!=null || confirmationAction != null || projectPromptAction != null || startForm != null; } }

        private static bool SectionHeader(string title, ref bool expanded, GUIStyle style)
        {
            if (GUILayout.Button(new GUIContent((expanded ? "▼  " : "▶  ") + title,
                "Click to show or hide these controls. Your settings and work are kept."), style)) expanded = !expanded;
            if (expanded) GUILayout.Space(6);
            return expanded;
        }

        internal void Draw(UiTheme theme, ChaControl current, bool interactionAllowed, float windowWidth, Studio.OCIItem item = null)
        {
            if (disposed) return;
            if (character != current || studioItem != item) Tick(current, true, item);
            if (!InProjectWork)
            {
                OptionHighlight.At(OptionPlace.Projects); // By Claude (0.50.283)
                DrawProjectBrowser(theme, interactionAllowed, windowWidth);
                return;
            }
            OptionHighlight.At(OptionPlace.Project);
            DrawProjectWorkBar(theme, interactionAllowed, windowWidth);
            if(!InProjectWork)return;
            DrawStudioPinBar(theme); // By Claude (0.50.226)
            GUILayout.Label(studioItem != null ? "Close this project to paint a different Studio item." : "Save your project before changing Uniform Type.",theme.TargetLabel);
            bool before = GUI.enabled;
            GUI.enabled = before && interactionAllowed && !Busy && !gesture && !HasPendingConfirmation;
            if (!PaintRoot) { DrawBakeDecisionWithoutTarget(theme); GUILayout.Label(studioItem != null ? "This Studio item was removed. Save your project to keep its layers, then close it." :
                characterLostHeld ? (projectCharacterNameSeen ?? "This project's character") + " was removed from the scene. Save your project to keep its layers, then close it." : // By Claude (0.50.226)
                "Load a character in Maker, or select a character or item in Studio."); GUI.enabled = before; return; }
            workChooserWidth=windowWidth;
            OptionHighlight.At(OptionPlace.Targets);
            DrawWorkMultiToggle(theme);
            DrawWorkWardrobe(theme);
            if(MultiMeshPainting)DrawWorkGroupSummary(theme);
            OptionHighlight.At(OptionPlace.Preview);
            DrawModelPreviewControls(theme);
            OptionHighlight.At(OptionPlace.Reference);
            ReferenceOverlay.DrawControls(theme); // By Claude (0.50.24)

            OptionHighlight.At(OptionPlace.View);
            GUILayout.BeginVertical(theme.PaintSectionPanel(PaintSection.TextureView));
            string targetTitle="1. Texture and 2D view";
            if(!targetSection && target && Empty2DViewMessage==null)targetTitle+="  ·  "+WorkPaintingCaption();
            if (SectionHeader(targetTitle, ref targetSection, theme.PaintSectionHeader(PaintSection.TextureView))) DrawPaintingTarget(theme);
            GUILayout.EndVertical();
            OptionHighlight.At(OptionPlace.Editing);
            if (!targetSection || !showInspect) { EndUvEditing(); ReleaseInspectionControl(); }
            bool hasViewedTexture=document!=null && Empty2DViewMessage==null;
            if (document == null || (!PaintAcrossCheckedMeshes &&
                (!hasViewedTexture || (MultiMeshPainting && !HasCheckedPaintFocus))))
            {
                DrawBakeDecisionWithoutTarget(theme);
                bool hasTextures = LoadedExportCount > 0;
                bool hasMeshEdits = character && studioItem == null && projectUv != null && (projectUvDirty || projectUv.Records.Count != 0);
                if(hasTextures || hasMeshEdits)
                {
                    GUILayout.BeginVertical(theme.PaintSectionPanel(PaintSection.SaveExport));
                    OptionHighlight.At(OptionPlace.Save);
                    if(SectionHeader("4. Save and export",ref saveSection,theme.PaintSectionHeader(PaintSection.SaveExport)))
                        DrawSaveExportSection(theme,false);
                    GUILayout.EndVertical();
                }
                if(target || hasTextures || hasMeshEdits)GUILayout.Label(message,theme.MeshDetail);
                GUI.enabled=before;
                return;
            }

            if (!hasViewedTexture) DrawBakeDecisionWithoutTarget(theme);
            if (UvEditing)
            {
                if (GUILayout.Button(new GUIContent("Disable UV editing to enable the rest of the tools", "Close the UV editor to use painting tools, layers, and texture saving again."), theme.DangerWrappedButton, GUILayout.Height(38), GUILayout.ExpandWidth(true)))
                    CloseUvEditorAsked();
                DrawShortcutFoldout(theme);
                GUI.enabled=before;
                return;
            }
            if(hasViewedTexture && !DrawMaskActiveLine(theme))GUILayout.Label("Active layer · " + document.Active.Name + (document.Modified ? "  • unsaved" : ""), theme.MeshHeading); // By Claude (0.50.109): mask line
            // By Claude (0.43.27): with the paint toolbar detached, the editing switch,
            // Undo, Redo and Hold to show original live in the toolbar instead.
            if (toolbarDetached) DrawToolbarNotice(theme);
            else DrawEditingSwitch(theme);
            if (!toolbarDetached)
            {
                GUILayout.BeginHorizontal();
                bool actions = GUI.enabled;
                GUI.enabled = actions && CanMultiUndo;
                if (GUILayout.Button("Undo   " + PaintUndoShortcut.Label)) Attempt(MultiUndo);
                GUI.enabled = actions && CanMultiRedo;
                if (GUILayout.Button("Redo   Ctrl+Y")) Attempt(MultiRedo);
                GUI.enabled = actions;
                PaintUndoShortcut.Alternative = GUILayout.Toggle(PaintUndoShortcut.Alternative, PaintUndoShortcut.Option);
                GUILayout.EndHorizontal();
            }

            if (ShowUndoHistory) DrawUndoHistory(theme);
            OptionHighlight.At(OptionPlace.Layers);
            GUILayout.BeginVertical(theme.PaintSectionPanel(PaintSection.Layers));
            if (SectionHeader("2. Layers", ref layersSection, theme.PaintSectionHeader(PaintSection.Layers)))
            {
                // By Claude (0.50.20): the layers can live in their own window, like the paint tools.
                if (layersFloating) DrawFloatingLayersNote(theme);
                else
                {
                    DrawLayersFloatButton(theme);
                    if(hasViewedTexture)DrawPaintLayers(theme);
                    else GUILayout.Label("Choose a checked material to work on its layers.",theme.MeshDetail);
                }
            }
            GUILayout.EndVertical();
            OptionHighlight.At(OptionPlace.Tools);
            GUILayout.BeginVertical(theme.PaintSectionPanel(PaintSection.Tools));
            if (SectionHeader("3. Paint tools", ref toolsSection, theme.PaintSectionHeader(PaintSection.Tools)))
            {
                // By Claude (0.43.27): the tools are shown in one place only.
                if (toolbarDetached) DrawToolbarSectionNote(theme);
                else if (toolsFloating) DrawFloatingToolsNote(theme); // By Claude (0.45.0)
                else
                {
                    DrawDetachButton(theme);
                    bool uvChoiceAllowed = GUI.enabled;
                    using (new EditingUi.ToolScope(enabled)) DrawPaintTools(theme, uvChoiceAllowed);
                }
                // By Claude (0.43.67): the old Painting guide text is replaced by the Shortcut guide.
                DrawShortcutFoldout(theme);
            }
            GUILayout.EndVertical();
            if (!PaintAcrossCheckedMeshes && hasViewedTexture) DrawBrushMaker(theme);
            GUILayout.BeginVertical(theme.PaintSectionPanel(PaintSection.SaveExport));
            OptionHighlight.At(OptionPlace.Save);
            if (SectionHeader("4. Save and export", ref saveSection, theme.PaintSectionHeader(PaintSection.SaveExport))) DrawSaveExportSection(theme, true); // By Claude (0.44.0)
            GUILayout.EndVertical();

            GUI.enabled = before;
            GUILayout.Label(message, theme.MeshDetail);
        }

        // By Claude (0.43.27): moved out of Draw unchanged, so the main window
        // shows it while the paint tools are docked.
        private void DrawEditingSwitch(UiTheme theme)
        {
            bool nextEnabled = enabled;
            if (PaintTargetsHidden)
            {
                bool editingControls = GUI.enabled; GUI.enabled = false;
                GUILayout.Button(new GUIContent("OFF — Mesh is hidden", "Painting is paused while the mesh is hidden. If editing was on, it resumes when the mesh becomes visible."), theme.DangerWrappedButton, GUILayout.Height(34));
                Rect hiddenRect=GUILayoutUtility.GetLastRect();
                if(Event.current.type==EventType.Repaint)
                {
                    bool wasEnabled=GUI.enabled;Color wasColor=GUI.color;
                    GUI.enabled=true;GUI.color=new Color(.84f,.25f,.32f,1f);
                    GUI.DrawTexture(new Rect(hiddenRect.x,hiddenRect.y,hiddenRect.width,1),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(hiddenRect.x,hiddenRect.yMax-1,hiddenRect.width,1),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(hiddenRect.x,hiddenRect.y,1,hiddenRect.height),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(hiddenRect.xMax-1,hiddenRect.y,1,hiddenRect.height),Texture2D.whiteTexture);
                    GUI.color=wasColor;GUI.enabled=wasEnabled;
                }
                GUI.enabled = editingControls;
            }
            else if (MultiMeshPainting && !PaintAcrossCheckedMeshes && !HasCheckedPaintFocus)
            {
                bool available=GUI.enabled; GUI.enabled=false;
                GUILayout.Button(new GUIContent("OFF — Choose a mesh to paint on","Check a visible material slot above to paint on it."),theme.WrappedButton,GUILayout.Height(34));
                GUI.enabled=available;
            }
            else if (PaintSourceBlocked)
            {
                bool available=GUI.enabled; GUI.enabled=false;
                GUILayout.Button(new GUIContent("OFF — Material changed",paintSourceNotice),theme.WrappedButton,GUILayout.Height(34));
                GUI.enabled=available;
            }
            else nextEnabled = EditingUi.ToggleEditing(enabled, true);
            if (nextEnabled != enabled) ApplyEditingChoice(nextEnabled);
        }

        private void ApplyEditingChoice(bool nextEnabled)
        {
            Attempt(delegate {
                editingWanted=nextEnabled;
                if(nextEnabled)ResumeSelectedMaterial();else StopEditing();
            });
        }

        // Shared by the main window and the toolbar; only one of them draws it.
        private void DrawHoldOriginal(GUIContent content, params GUILayoutOption[] options)
        {
            DrawHoldOriginal(content, null, options);
        }

        private void DrawHoldOriginal(GUIContent content, GUIStyle style, params GUILayoutOption[] options)
        {
            HoldOriginal(style == null ? GUILayout.RepeatButton(content, options) : GUILayout.RepeatButton(content, style, options));
        }

        private void HoldOriginal(bool holdingOriginal)
        {
            if (Event.current.type == EventType.Repaint || Event.current.rawType == EventType.MouseUp)
            {
                bool showOriginal = Event.current.rawType != EventType.MouseUp && holdingOriginal;
                if (originalShown != showOriginal) { originalShown = showOriginal; SetPreviewTexture(showOriginal); }
            }
        }

        internal void DrawPaintProgress(UiTheme theme, bool interactionAllowed)
        {
            // Outside the scrolling tools, so a long target/layer panel cannot
            // strand the Cancel action off screen while controls are disabled.
            if (drawing != null)
            {
                if (drawing.Adjusting && !toolsFloating) DrawCurveButtons(theme,interactionAllowed);
                return;
            }
            if (!Busy && !composing) return;
            bool before = GUI.enabled;
            GUILayout.BeginVertical(theme.MeshPanel);
            if (Busy)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label((selectingColors?"Selecting matching colors":"Applying paint") + new string('.', (int)(Time.realtimeSinceStartup * 2) % 4) + (selectingColors?"":"  — catching up with your stroke"), theme.Heading);
                GUI.enabled = before && interactionAllowed && !HasPendingConfirmation;
                if (GUILayout.Button(new GUIContent("Cancel", "Stop the current color-selection calculation and keep its previous selection, or stop the unfinished stroke or fill and remove what it has painted so far, including linked overtex1 paint. Earlier strokes, layers and Undo history are kept."), theme.DangerWrappedButton, GUILayout.Width(100))) Attempt(CancelCurrentPaint);
                GUI.enabled = before;
                GUILayout.EndHorizontal();
            }
            if (composing) GUILayout.Label("Updating 2D view...", theme.MeshDetail);
            GUILayout.EndVertical();
            GUI.enabled = before;
        }

        private void SetMainPaintTransparency(bool transparency)
        {
            if (mainTransparency == transparency) return;
            mainTransparency = transparency;
            if (transparency) inspect = 5;
            Attempt(delegate {
                if (MultiMeshPainting) { ReleaseMultiPreviews(); textureGeometryReady = false; }
                RestorePreview();
                if (enabled && previewEnabled) ApplyPreview();
            });
        }

        private void DrawPaintingTarget(UiTheme theme)
        {
            string empty=Empty2DViewMessage;
            if (empty!=null || !target)
            {
                DrawTargetInspection(theme,empty??"No mesh material selected.");
                return;
            }
            GUILayout.Label(WorkPaintingCaption(),theme.MeshHeading);
            int nextMode = DrawPaintingTargetModes(theme);
            if (nextMode != mode) Attempt(delegate { ChangeViewedTexture(target, slot, nextMode, fromTextureTab:true); });
            // New skin edits start in Layers. Existing direct-edit documents retain their actions.
            DrawOverlayActions(theme);
            if (mode == 0 && document != null)
            {
                int content = JewelToolbar(mainTransparency ? 1 : 0, new[] {
                    new GUIContent("Paint color", PaintAcrossCheckedMeshes
                        ? "Changes the color under your brush on checked materials. Linked overtex1 painting is available when one material slot is checked."
                        : "Changes the color under your brush. Turn a red flower blue and it stays just as visible as before."),
                    new GUIContent("Paint transparency", (PaintAcrossCheckedMeshes
                        ? "Changes how see-through the main texture is on every checked mesh you paint across, keeping its color. Choose 50% Target opacity to make a red flower sheer. Its appearance on the clothing depends on the shader."
                        : "Changes how see-through the main texture is. Choose 50% Target opacity to make a red flower sheer while keeping its color. Its appearance on the clothing depends on the shader.")
                        + " To reach the inside of a garment, choose Both sides or Lining only under Stroke behavior.") },new[]{0,1},theme,"Paint mode");
                SetMainPaintTransparency(content == 1);
            }
            if (document == null) return;
            if (mode == 0 && !mainTransparency && !PaintAcrossCheckedMeshes)
            {
                paintOvertex1 = GUILayout.Toggle(paintOvertex1, new GUIContent("Paint overtex1 too",
                    "Also apply Paint, Eraser, Smear and Fill to the assigned overtex1 texture using its own mapping. On a body, overtex1 can contain the nipple texture, for example. Turn this off to edit only Main texture color and skip overlay preparation. Existing overtex1 edits stay visible and are kept when saving or exporting. This does not affect Alpha mask, Line mask, Detail mask or main-texture transparency. Finish the current stroke before changing this option."));
            }
            DrawTargetInspection(theme,null);
            if(document==null || Empty2DViewMessage!=null)return;
            // By Claude (0.43.5): the brush on the model follows the texture type shown here.
            if(PaintAcrossCheckedMeshes && document!=null && !MultiModeSupported(mode))
                GUILayout.Label(new GUIContent(Modes[mode]+" can't be painted across meshes. Paint it here in the 2D view.",
                    "Choose a shared painting mode or an opened custom texture slot to paint across checked meshes on the model."),theme.MeshDetail);
            else if (PaintAcrossCheckedMeshes && document != null && mode == ClothingMaskMode)
                GUILayout.Label(new GUIContent("Paint Color masks on the checked meshes. Shared masks receive each stroke once.",
                    "Paint directly on each checked piece to change its material or Maker clothing mask. The checklist shows which slots have an editable mask. One Undo reverses the stroke across the affected masks."), theme.MeshDetail);
            else if(PaintAcrossCheckedMeshes && document!=null && mode==HairGlossMode)
                GUILayout.Label(new GUIContent("Painting Hair gloss on checked materials with an assigned map.",
                    "Each supported material uses its own Hair gloss map and active layer. Checked materials without a paintable Hair gloss map are paused, and the checklist shows why."),theme.MeshDetail);
            else if(MultiMeshPainting && mode >= FirstCustomTextureMode && mode == multiMode)
                GUILayout.Label(new GUIContent("Painting " + Modes[mode] + " on " + multiTargets.Count +
                    (multiTargets.Count == 1 ? " compatible checked slot." : " compatible checked slots."),
                    "Each checked material uses its assigned " + Properties[mode] + " image, or a blank white one if the slot is empty. The checklist explains skipped slots. Meshes sharing a working texture receive each stroke once."), theme.MeshDetail);
            else if(PaintAcrossCheckedMeshes && document!=null && mode!=0)
                GUILayout.Label(new GUIContent("On the model, the brush paints "+Modes[mode]+" on every checked mesh.",
                    "Each checked material's own "+Modes[mode]+" is painted, on its active layer. A checked material without an image in this slot starts a new blank one"+(mode==6||mode==7?" (flat, with no relief)":"")+"; one without this slot is left out and the checklist shows why."),theme.MeshDetail);
            if (mode == 1 && document != null)
                GUILayout.Label("Editing " + document.Property + (unlockAlphaColors ? " with colors unlocked. The material determines how they are used." : ". Black hides and white reveals."), theme.MeshDetail);
            if (mode == ClothingMaskMode && document != null && (!IsMaterialMaskTarget || activeMaskBinding.HasSource))
                GUILayout.Label(IsMaterialMaskTarget
                    ? "Source: this material’s ColorMask (Material Editor)."
                    : ClothingMaskCanPreviewOnMesh ? "Source: Maker clothing mask. 2D view shows the mask itself."
                    : "This Maker mask has no live garment recolor preview. Turn on View raw texture on 3D to see the mask while painting.", theme.MeshDetail);
            if(mode==0 && !mainTransparency && !PaintAcrossCheckedMeshes)
            {
                if (!paintOvertex1) GUILayout.Label("New strokes affect Main texture only. Existing overtex1 edits are kept.", theme.MeshDetail);
                else if (!string.IsNullOrEmpty(companionStatus)) GUILayout.Label(companionStatus, theme.MeshDetail);
            }
            if (mode==1 || (mode==0 && mainTransparency))
            {
                string hint=TexturePaintMaterialMapping.TransparencyHint(LookupOriginalMaskMaterial(target,slot),true);
                if (hint!=null) GUILayout.Label(hint,theme.MeshDetail);
            }
            if(PaintSourceBlocked) GUILayout.Label(paintSourceNotice,theme.MeshDetail);
            DrawBlankMaskNote(theme);
        }

        private void DrawTargetInspection(UiTheme theme,string empty)
        {
            GUILayout.Space(8+inspectionTopSlack);
            if (GUILayout.Button(new GUIContent("2D view" + (showInspect ? "  ▲" : "  ▼"), "Open the image to paint, inspect channels or edit clothing UVs. Collapse it to pause the flat display while painting on the model. Reopen it to see your latest edits."), theme.PendingWrappedButton)) showInspect = !showInspect;
            if (showInspect)
            {
                if(Event.current.type==EventType.Repaint) ObserveInspectionAnchor(GUILayoutUtility.GetLastRect(),empty);
                GUILayout.Space(6);
                DrawViewNavigation(theme);
                bool before=GUI.enabled;
                // By Claude (0.50.124): also in Paint across multiple meshes; the hover text names the texture and the checked targets it reaches.
                UpdateActionScope();
                string refreshBlocked=BakeDecisionPending ? FinishBakeFirst : RefreshBlockReason(empty==null && document!=null,ViewingOverlay,MultiMeshPainting,HasCheckedPaintFocus,MultiMeshPainting && ChangingCheckedTargetsBlocked);
                GUI.enabled=before && refreshBlocked==null;
                if (GUILayout.Button(new GUIContent("Refresh texture",refreshBlocked ?? RefreshScopeText(scopeName,scopeSharers,scopeOthers)))) Attempt(RefreshSourceTexture);
                GUI.enabled=before && empty==null && document!=null;
                DrawInspection(theme,empty);
                GUI.enabled=before;
            }
        }

        private void DrawBlankMaskNote(UiTheme theme)
        {
            if (document == null || mode == 0 || mode == HairGlossMode) return;
            Material source = LookupOriginalMaskMaterial(target, slot);
            if (!source || !source.HasProperty(document.Property)) return;
            if (mode == ClothingMaskMode)
            {
                if (!IsMaterialMaskTarget || activeMaskBinding.HasSource) return;
            }
            else if (AssignedPaintTexture(source, document.Property)) return;
            string name = Properties[mode].Substring(1);
            if(IsNormalTarget){GUILayout.Label(new GUIContent("No normal image assigned. You’re painting a new flat normal map.","A flat 1024 by 1024 working image is created automatically. Use the existing resize controls if needed, then send your edits to Material Editor."),theme.MeshDetail);return;}
            string color = mode == 1 || mode >= FirstCustomTextureMode ? "white" : "black"; // By Claude (0.50.275): custom slots start white
            GUILayout.Label(new GUIContent("No " + name + " assigned. You’re painting a new " + color + " mask.",
                "Paint on a layer above the blank mask. When you're finished, export the PNG and assign it to " + name + " in Material Editor."), theme.MeshDetail);
        }

        private string PaintingMaterialName()
        {
            if(!target)return "Choose material";
            Material[] materials=target.sharedMaterials;
            return slot>=0&&slot<materials.Length&&materials[slot]?(previewMaterial&&originalMaterial?originalMaterial.name:materials[slot].name):"Choose material";
        }
        private static int JewelToolbar(int current,GUIContent[] labels,int[] colors,UiTheme theme,string caption=null,bool inspectDisplay=false)
        {
            GUILayout.BeginHorizontal();
            if(caption!=null)
                GUILayout.Label(new GUIContent(caption,inspectDisplay
                    ? "Choose how the 2D view displays the texture. Your brush uses the paint mode above."
                    : "Choose whether the brush changes the main texture’s color or its opacity."),theme.TargetLabel,GUILayout.ExpandWidth(false));
            for(int i=0;i<labels.Length;i++)
            {
                GUIStyle style=current==i ? (inspectDisplay?theme.InspectionButtonsSelected[colors[i]]:theme.JewelButtonsSelected[colors[i]]) : theme.JewelButtons[colors[i]];
                if(GUILayout.Button(labels[i],style))current=i;
            }
            GUILayout.EndHorizontal();return current;
        }

        private static int PaintTargetTint(int index)
        {
            // Custom slot IDs grow as properties are opened. Give them all the silver tint.
            if (index >= FirstCustomTextureMode || index == HairGlossMode) return 4;
            if (index == ClothingMaskMode) return 6;
            if (index == 6 || index == 7) return index + 1;
            return index;
        }

        private int DrawPaintingTargetModes(UiTheme theme)
        {
            Material source = LookupOriginalMaskMaterial(target, slot);
            bool showColorMask = mode == ClothingMaskMode || (source && source.HasProperty(ClothingMaskProperty)) || IsClothingPaintTarget;
            string colorMaskProblem = null;
            if (showColorMask) TryGetClothingMaskProblem(out colorMaskProblem);
            bool hasHairGlossSlot = source && source.HasProperty(HairGlossProperty);
            Texture hairGloss = hasHairGlossSlot ? AssignedPaintTexture(source, HairGlossProperty) : null;
            bool hasHairGlossEdit = hasHairGlossSlot && !hairGloss && HasWorkingHairGloss(target, slot, hairGloss);
            bool showHairGloss = hasHairGlossSlot && (hairGloss || hasHairGlossEdit);
            int next = mode;
            bool enabledBefore = GUI.enabled;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < PaintTargetButtons.Length; i++)
            {
                if(i==OverlayMode || i==ClothingMaskMode&&!showColorMask || i==HairGlossMode&&!showHairGloss)continue;
                string problem = i == ClothingMaskMode ? colorMaskProblem :
                    i == HairGlossMode ? (!hairGloss && hasHairGlossEdit ? null : HairGlossSourceProblem(hairGloss)) :
                    source && source.HasProperty(Properties[i]) ? null : "This material has no " + Properties[i].Substring(1) + " slot. Choose another material to paint this texture.";
                bool available = problem == null;
                GUI.enabled = enabledBefore && available;
                int tint = PaintTargetTint(i);
                GUIContent label = available ? PaintTargetButtons[i] : new GUIContent(Modes[i], problem);
                GUIStyle style = available ? (mode == i ? theme.JewelButtonsSelected[tint] : theme.JewelButtons[tint]) : theme.WrappedButton;
                if (GUILayout.Button(label, style))
                {
                    if (mode == i && document == null)
                        Attempt(delegate {
                            Action open = delegate { ChooseTarget(target, slot, mode,true); };
                            if (!AskToReduceView(target, slot, mode, open)) open(); // By Claude (0.50.276)
                        });
                    else next = i;
                }
                DrawTargetPaintBadge(Properties[i]);
                if (!available && UiExplanations.Enabled && Event.current.type == EventType.Repaint)
                {
                    // Let disabled targets explain themselves using the button's clipped bounds.
                    GUI.enabled = true;
                    GUI.Label(GUILayoutUtility.GetLastRect(), new GUIContent("", problem), GUIStyle.none);
                    GUI.enabled = false;
                }
            }
            GUI.enabled = enabledBefore;
            DrawCustomSlotButton(theme, source);
            GUILayout.EndHorizontal();
            if (mode == ClothingMaskMode && colorMaskProblem != null) GUILayout.Label(colorMaskProblem, theme.MeshDetail);
            return DrawCustomTextureSlot(theme, source, next);
        }

        private const string SelectionCarryTooltip = " A compatible selection follows when you switch textures on this mesh and material.";
        private const string ReferenceRetentionTooltip = " In project-wide preview, unchanged previews on other materials can stay visible while you switch textures.";
        private static readonly GUIContent[] PaintTargetButtons = {
            new GUIContent("Main texture","Paint the main image's colors or its transparency. An empty MainTex slot starts with a white image." + SelectionCarryTooltip + ReferenceRetentionTooltip),
            new GUIContent("Alpha mask","Paint the clothing's visibility mask. Black usually hides fabric and white reveals it. You can paint a hidden area white to bring it back. An empty slot starts white. Choose Unlock colors for a colored mask." + SelectionCarryTooltip + ReferenceRetentionTooltip),
            new GUIContent("Line mask","Paint the LineMask image or any of its channels. An empty slot starts with a black mask." + SelectionCarryTooltip + ReferenceRetentionTooltip),
            new GUIContent("Detail mask","Paint the DetailMask image or any of its channels. An empty slot starts with a black mask." + SelectionCarryTooltip + ReferenceRetentionTooltip),
            new GUIContent("Color mask","Paint the ColorMask image assigned to this material. If the slot has no image, Texture Painting looks for a Maker clothing mask. With an empty material slot and no Maker mask to use, painting starts with a black mask." + SelectionCarryTooltip),
            new GUIContent("Skin overlay"),
            new GUIContent("Normal map","Paint raised or recessed relief, or strengthen and weaken existing detail. Empty slots start flat. This edits lighting detail, not mesh geometry." + SelectionCarryTooltip + ReferenceRetentionTooltip),
            new GUIContent("Detail normal map","Edit the material’s detail normal texture. Empty slots start flat. Non-unit texture scale disables 3D painting; 2D editing remains available." + SelectionCarryTooltip + ReferenceRetentionTooltip),
            new GUIContent("Hair gloss","Paint the gloss texture assigned to this material. The shader uses this image for hair highlights. You can edit its colors or individual channels, use layers and export or send the result to Material Editor. Use the 2D view if the texture is tiled." + SelectionCarryTooltip + ReferenceRetentionTooltip)
        };
        private static readonly Color[] clothingMaskSwatches = { Color.black, Color.red, Color.green, Color.blue };
        private bool IsMaterialMaskTarget { get { return activeMaskBinding != null && activeMaskBinding.IsMaterialMask; } }
        private static readonly GUIContent[] materialMaskLabels = {
            new GUIContent("Black","Set all three mask channels to zero."),
            new GUIContent("Red","Paint the red channel at full strength. The material's shader controls its appearance."),
            new GUIContent("Green","Paint the green channel at full strength."),
            new GUIContent("Blue","Paint the blue channel at full strength.")
        };
        private void DrawColorMaskSwatches(UiTheme theme)
        {
            string red = RedMaskUsesFourthColor ? "Color 4" : "Color 1";
            var labels = IsMaterialMaskTarget || MixedMaskSwatches ? materialMaskLabels : new[] {
                new GUIContent("Original","Paint black to keep the original fabric color in this area. The fabric stays visible."),
                new GUIContent(red,"Paint red to assign this area to Maker's " + red + " control."),
                new GUIContent("Color 2","Paint green to assign this area to Maker's Color 2 control."),
                new GUIContent("Color 3","Paint blue to assign this area to Maker's Color 3 control.")
            };
            Color current = paintColor;
            int selected = Array.FindIndex(clothingMaskSwatches, c => c.r == current.r && c.g == current.g && c.b == current.b);
            int next = JewelToolbar(selected,labels,new[]{4,5,6,7},theme);
            if (next >= 0 && next != selected)
            {
                current = clothingMaskSwatches[next]; picker.Close(); ColorPreferences.Set(PaintColorPreferenceId,current);
            }
            paintColor = picker.Draw(PaintColorPreferenceId, "Mask value", current, theme,
                MaskPickerContext, true);
        }

        // By Claude (0.43.80): DrawPaintLayers moved to TexturePaintLayersPanel.cs (redesigned).

        // By Claude (0.37.0): an orange notice under the 2D view, so a shared texture is
        // noticed without scrolling to the layers. The count is fixed during Layout.
        private void DrawSharedTextureNotice()
        {
            if (Event.current.type == EventType.Layout) shownSharedMeshCount = PaintAcrossCheckedMeshes ? 0 : sharedMeshCount;
            if (shownSharedMeshCount <= 0) return;
            string meshes = shownSharedMeshCount == 1 ? "1 other mesh" : shownSharedMeshCount + " other meshes";
            string plain = "Shared texture · also used by " + meshes + ". Edits appear on all of them.";
            if (sharedNoticeLabel == null) sharedNoticeLabel = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            GUILayout.Label(new GUIContent("<color=#FF9F2E>Shared texture · also used by " + meshes + ".</color> Edits appear on all of them.",
                "These meshes belong to the same item, use a material with the same name and show the same image, so the game and Material Editor treat them as one texture. Edits made here appear on all of them and are exported once." +
                (sharedMeshNames.Length == 0 ? "" : " (" + sharedMeshNames + ")")), // By Claude (0.50.172): which meshes
                sharedNoticeLabel);
            UiExplanations.RememberLabel(plain);
        }
        private GUIStyle sharedNoticeLabel;

        private GUIStyle layerOpacityLabel;
        // "Layer" is orange so this slider reads as the whole layer's opacity,
        // not the brush's stroke opacity further down. The hover explanation and
        // the slider's own hint still use the plain label text.
        private void DrawLayerSliderLabel(string setting, int percent, string explanation)
        {
            string plain = "Layer " + setting + ": " + percent + "%";
            if (layerOpacityLabel == null) layerOpacityLabel = new GUIStyle(GUI.skin.label) { richText = true };
            GUIContent hint = UiExplanations.Content(plain);
            GUILayout.Label(new GUIContent("<color=#FF9F2E>Layer</color> " + setting + ": " + percent + "%", explanation ?? hint.tooltip), layerOpacityLabel);
            UiExplanations.RememberLabel(plain, explanation ?? hint.tooltip);
        }

        // By Claude (0.43.27): the paint tools are split into named pieces. The
        // main window draws them in this exact order; the detached toolbar draws
        // the same pieces in its own rows, so both stay equally dynamic.
        // By Claude (0.43.84): DrawPaintTools and DrawToolChoice moved to TexturePaintToolsPanel.cs (redesigned).

        private void DrawEditBrushButton(params GUILayoutOption[] options)
        {
            if(GUILayout.Button(new GUIContent("Edit brush","Draw your own brush, load a PNG, create multiline text, or warp the artwork. Save creates a new copy and equips it; Equip is temporary; Cancel keeps the original."),options))Attempt(OpenBrushEditor);
        }

        private void DrawChannelChoice(UiTheme theme)
        {
            PaintChannel = JewelToolbar(PaintChannel, new[] { new GUIContent("RGB","Paint the red, green and blue channels together."),new GUIContent("Red","Paint only the red channel; other channels are kept."),new GUIContent("Green","Paint only the green channel; other channels are kept."),new GUIContent("Blue","Paint only the blue channel; other channels are kept."),new GUIContent("Alpha","Paint only this texture's alpha data channel; its meaning depends on the material.") },new[]{4,5,6,7,8},theme);
        }

        private void DrawAlphaUnlock()
        {
            bool unlocked = GUILayout.Toggle(unlockAlphaColors, new GUIContent("Unlock colors", "Use the same brush color as Main texture, Line mask, Detail mask and Color mask. Turn this off to return to the separate grayscale visibility setting."));
            if (unlocked != unlockAlphaColors) { unlockAlphaColors = unlocked; picker.Close(); }
        }

        private bool HasPaintColorChoice
        {
            get { return (IsNormalTarget && tool==0) || (!IsNormalTarget && UsesOriginalBrushColors) || (!IsNormalTarget && (tool == 0 || tool == 2 || tool == 3)); }
        }

        private void DrawPaintColorChoice(UiTheme theme)
        {
            if(IsNormalTarget && tool==0)DrawNormalPaintOptions(theme);
            else if (!IsNormalTarget && UsesOriginalBrushColors)
                GUILayout.Label(new GUIContent("Paint color · From brush", StretchDrawing ? "Use the colors stored in this brush. Stamp opacity controls their strength." : "Each impression uses the colors stored in this brush. Stroke opacity and flow control how strongly they are applied."), theme.MeshDetail);
            else if (!IsNormalTarget && (tool == 0 || tool == 2 || tool == 3))
            {
                if (mode == 4) DrawColorMaskSwatches(theme);
                else if (mode == 1 && !unlockAlphaColors)
                {
                    Color value = picker.Draw(PaintColorPreferenceId, "Mask visibility", new Color(paintColor.r, paintColor.r, paintColor.r, paintColor.r), theme, "Alpha",true);
                    paintColor = new Color(value.a, value.a, value.a, value.a);
                }
                else paintColor = picker.Draw(PaintColorPreferenceId, PlainColorLabel, paintColor, theme, PlainColorContext,true);
            }
        }

        // By Claude (0.43.30): the ordinary color case, named so the toolbar's
        // color swatch uses exactly the same label and picker.
        private string PlainColorLabel { get { return mode == 0 && mainTransparency ? "Target opacity" : mode >= 2 && mode != OverlayMode && PaintChannel == 4 ? "Alpha channel value" : "Paint color"; } }
        private string PlainColorContext { get { return mode == 0 && mainTransparency ? "Alpha" : mode >= 2 && mode != OverlayMode && PaintChannel == 4 ? "Mask alpha" : Modes[mode]; } }
        private bool PlainPaintColor
        {
            get { return !IsNormalTarget && !UsesOriginalBrushColors && (tool == 0 || tool == 2 || tool == 3) && mode != 4 && !(mode == 1 && !unlockAlphaColors); }
        }

        internal bool ShowUndoHistory;
        private Vector2 undoHistoryScroll;
        private readonly System.Collections.Generic.List<TexturePaintDocument.HistoryLine> pastRows =
            new System.Collections.Generic.List<TexturePaintDocument.HistoryLine>();
        private readonly System.Collections.Generic.List<TexturePaintDocument.HistoryLine> futureRows =
            new System.Collections.Generic.List<TexturePaintDocument.HistoryLine>();
        private float historyReadTime = -1f;
        private object displayedUndoToken, displayedRedoToken;
        private void DrawUndoHistory(UiTheme theme)
        {
            var doc = HistoryDocument;
            if (Event.current.type == EventType.Layout && doc != null &&
                (historyReadTime < 0f || Time.realtimeSinceStartup - historyReadTime >= .25f ||
                 doc.UndoToken != displayedUndoToken || doc.RedoToken != displayedRedoToken))
            {
                multiHistory.ReadHistory(doc, false, pastRows);
                multiHistory.ReadHistory(doc, true, futureRows);
                displayedUndoToken = doc.UndoToken;
                displayedRedoToken = doc.RedoToken;
                historyReadTime = Time.realtimeSinceStartup;
            }
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.Label(new GUIContent("Texture undo history", "Each texture keeps up to " + TexturePaintDocument.MaxHistorySteps + " edits for Undo and Redo together. Large edits can shorten the history. One stroke across checked textures appears once."), theme.MeshHeading);
            if (doc == null || pastRows.Count + futureRows.Count == 0)
                GUILayout.Label("No texture edits in history.", theme.MeshDetail);
            else
            {
                int height = Mathf.Min(132, 28 + 24 * (pastRows.Count + futureRows.Count));
                undoHistoryScroll = GUILayout.BeginScrollView(undoHistoryScroll, GUILayout.Height(height));
                foreach (var row in futureRows) GUILayout.Label("Redo  ·  " + row.Text, theme.MeshDetail);
                for (int i = 0; i < pastRows.Count; i++)
                    GUILayout.Label((i == 0 ? "Current  ·  " : "") + pastRows[i].Text, i == 0 ? theme.MeshHeading : theme.MeshDetail);
                GUILayout.EndScrollView();
            }
            GUILayout.EndVertical();
        }

        private void DrawBrushSizeSlider(UiTheme theme,string label)
        {
            radius = PaintSlider(label, radius, 4, MaximumPaintRadius, " px","Change the brush radius up to 600 px. Use the wheel over the model or Shift + wheel over the preview image.",theme);
        }

        private void DrawOpacitySlider(UiTheme theme,string label)
        {
            opacity = PaintSlider(label, opacity * 100, 0, 100, "%",tool==4?"How strongly the stroke pulls existing paint along the surface. The base texture is kept.":tool==5?"How strongly each brush mark blends existing paint with its neighbours. The base texture is kept.":tool==1?"The maximum amount this stroke can erase. Lower it to erase more gently.":"The maximum amount of paint this stroke can apply. Lower it for a more subtle result.",theme) / 100;
        }

        private void DrawFlowSlider(UiTheme theme,string label)
        {
            flow = PaintSlider(label, flow * 100, 1, 100, "%","How quickly paint builds up during a stroke. Low flow adds paint more gradually.",theme) / 100;
        }

        private void DrawSoftnessSlider(UiTheme theme,string label,bool shortSuffix)
        {
            string softnessSuffix=mode==1?"% (your shader's alpha cutoff setting affects this)":"%";
            if(shortSuffix)softnessSuffix="%";
            softness = PaintSlider(label, softness * 100, 0, 200, softnessSuffix,SolidDrawing?"Soften the edges of the shape or stretched brush. Set to zero for a crisp edge.":mode==1?"Fade the brush's edges into the surrounding mask. The material's alpha cutoff determines whether those gray mask values look like a soft fade or a hard cutout in the game.":"Fade the brush's edges into the surrounding texture. Above 100%, the center also fades for a lighter touch.",theme) / 100;
        }

        private bool HasToolNote { get { return tool == 4 || tool == 3; } }

        internal const string EyedropperToolHint = "Pick a paint color. In 3D, click a painting target for its texture color or click elsewhere for the displayed color. Choose Screen color (with lighting) to pick the displayed color everywhere in the game view. The 2D canvas always samples the texture.";
        private static readonly GUIContent[] EyedropperSources = {
            new GUIContent("Texture color", "On a visible painting target, pick the same color or channel value as the 2D canvas. Elsewhere in the game view, pick the displayed color."),
            new GUIContent("Screen color (with lighting)", "Pick the displayed color anywhere in the game view, including on a painting target. Lighting and material shading are included.")
        };

        private void DrawToolNote(UiTheme theme)
        {
            if (tool == 4) GUILayout.Label("Drag to pull paint across the current layer. The base texture stays protected.", theme.MeshDetail);
            if (tool == 3)
            {
                GUILayout.Label("3D color source", theme.MeshDetail);
                eyedropperScreenColorOnly = GUILayout.Toolbar(eyedropperScreenColorOnly ? 1 : 0, EyedropperSources) == 1;
                GUILayout.Label(eyedropperScreenColorOnly
                    ? "Click the game view for its displayed color, or the 2D canvas for the texture color."
                    : "Click a painting target for its texture color. Click elsewhere in the game view for the color you see there.", theme.MeshDetail);
            }
        }

        private void DrawMultiCoverageOptions()
        {
            bool coverage = GUILayout.Toggle(showMultiBrushCoverage, new GUIContent("Show brush coverage on the mesh",
                wrapSurface ? "Show the wrapped design's outline over connected checked meshes. This is a surface guide: unrelated objects may hide parts of it and still block the actual paint. It can lower frame rate while hovering. Turn it off for the regular brush outline or image; painting stays the same."
                : "Preview which parts of the checked meshes the brush can reach. This can lower frame rate while hovering. Turn it off for the regular brush outline or image. Both cursors apply the same stroke."));
            if (coverage != showMultiBrushCoverage)
            {
                showMultiBrushCoverage = coverage;
                nextMultiCursor = 0;
            }
            DrawCheckedAlphaToggle();
        }

        private void DrawMultiContactOptions(UiTheme theme)
        {
            DrawBodyContactSlider(theme);
            DrawMeshContactSlider(theme);
        }

        private void DrawMultiStatus(UiTheme theme)
        {
            if (!string.IsNullOrEmpty(multiGpuStatus))
                GUILayout.Label(new GUIContent("Last 3D stroke · " + multiGpuStatus,
                    "Shows the engine used for your last multi-mesh stroke. If it used the CPU, the reason appears here."),theme.MeshDetail);
        }

        private void DrawFaceSelection(UiTheme theme)
        {
            // By Claude (0.43.18): selected faces always limit painting; the
            // old "Paint only selected faces" checkbox is gone.
            SyncFaceRestriction();
            // By Claude (0.50.115): the buttons are the shared row of Face / UV island selection.
            // Other methods and tools only say what is selected.
            if (tool == 2 && SelectingFacesOrIslands)
            {
                GUILayout.Label(SelectingUvIslands
                    ? "Click a face or drag a box to select whole UV islands. Ctrl adds. Shift removes. Painting and Fill stay on the selected faces."
                    : "Click a face, or drag a box and release to select faces. Ctrl adds; Shift removes. Painting and Fill stay on the selected faces.");
                DrawSelectionActionRow(theme, true);
                GUILayout.Label((surface == null ? 0 : surface.SelectedFaces.Count).ToString("N0") + " faces selected");
            }
            else if (restrict)
                GUILayout.Label(surface.SelectedFaces.Count.ToString("N0") + " faces selected: painting stays on them. Change them in Face selection; Clear all selections, at the top, removes everything.", theme.MeshDetail);
        }

        private void DrawFillAction(UiTheme theme)
        {
            if (document.HasColorRestriction && restrict)
                GUILayout.Label("Fill uses only the part where the selected faces and the selected area overlap.", theme.MeshDetail);
            opacity=PaintSlider("Fill opacity",opacity*100,0,100,"%","How strongly the current color fills the area. This uses the same opacity value as painting; lower it for a lighter fill.",theme,false)/100;
            if(mode==0&&!mainTransparency)
                fillPreserveDetail=PaintSlider("Preserve texture detail",fillPreserveDetail*100,0,100,"%","Keep the current texture's light and dark variations when filling with a new color. Zero is a flat fill. At 100%, brightness is preserved while the new color supplies its hue and saturation. Strong preservation can make bright or dark fill colors look different. Applies to Main texture color and linked overtex1, with Undo. Set this before pressing Fill. Undo an earlier flat fill first if it has already removed the detail.",theme,false)/100;
            bool fillEnabled=GUI.enabled;
            GUI.enabled=fillEnabled&&(!restrict||(surface!=null&&surface.SelectedFaces.Count>0))&&(!document.HasColorRestriction||document.ColorSelectionCount>0);
            // By Claude (0.43.18): the label follows whatever selection limits the fill.
            bool fillPixels=document.HasColorRestriction;
            string fillLabel=fillPixels&&restrict?"Fill where selections overlap":restrict?"Fill selected faces":fillPixels?"Fill selected area":"Fill current area";
            string fillHelp=fillPixels&&restrict?"Fill the pixels that are inside both the selected faces and the selected area. Uses fill opacity; Undo is available.":
                restrict?"Fill the selected faces with the current paint color on the active layer. Uses fill opacity; Undo is available.":
                fillPixels?"Fill the selected area (from Brush selection or Select by color) on the active layer. Uses fill opacity; Undo is available.":
                "Nothing is selected, so this fills the whole material with the current paint color and fill opacity. Undo is available.";
            // By Claude (0.43.30): in the toolbar, Fill is a button in the first row.
            if(!toolbarFlow&&GUILayout.Button(new GUIContent(fillLabel,fillHelp),theme.PendingWrappedButton))Attempt(delegate{BeginFill();});
            GUI.enabled=fillEnabled;
        }

        private void DrawUvChannelChoice(UiTheme theme)
        {
            if (mode == ClothingMaskMode)
                GUILayout.Label(new GUIContent("Primary UVs", "This mask uses the clothing's first UV layout."),theme.MeshDetail);
            else if (mode == HairGlossMode && target &&
                UsesHairGlossShaderMapping(LookupOriginalMaskMaterial(target, slot), HairGlossProperty))
            {
                string label = surface != null && surface.MissingHairGlossUvs ? MissingHairGlossUvsMessage : "Secondary UVs · Hair gloss";
                GUILayout.Label(new GUIContent(label, "Hair gloss uses the secondary UVs and the shader's current gloss shift."),theme.MeshDetail);
            }
            else
            {
                int uvNext = GUILayout.Toolbar(uvChannel, new[] { "Primary UVs", "Secondary UVs" });
                if (uvNext != uvChannel) Attempt(delegate { ChangePaintUvChannel(uvNext); });
            }
        }

        private float PaintSlider(string label,float value,float minimum,float maximum,string suffix,string explanation,UiTheme theme,bool followPaintColor=true)
        {
            // By Claude (0.43.30): the toolbar's first row gives sliders an exact place.
            Rect place;bool shortValue;
            if(UiFlow.TakeSlider(out place,out shortValue))
            {
                ScaledWindowControls.Label(new Rect(place.x,place.y,place.width,19f),UiExplanations.Content(new GUIContent(label,explanation)),UiFlow.SingleLine(GUI.skin.label));
                ScaledWindowControls.Label(new Rect(place.x,place.y,place.width,19f),Mathf.RoundToInt(value)+(shortValue?(suffix.StartsWith("%")?"%":""):suffix),UiFlow.ValueStyle);
                Rect track=new Rect(place.x,place.y+20f,place.width,UiFlow.SliderHeight);
                float moved=GUI.HorizontalSlider(track,value,minimum,maximum,UiFlow.SlimTrack(theme.Skin.horizontalSlider),
                    UiFlow.SlimThumb(theme.Skin.horizontalSliderThumb)); // By Claude (0.43.73): sliders no longer take the brush color
                bool live=GUI.enabled;GUI.enabled=true;
                GUI.Label(track,UiExplanations.Content(new GUIContent("",explanation)),GUIStyle.none);
                GUI.enabled=live;
                if(OptionHighlight.On)OptionHighlight.Seen(label,place); // By Claude (0.50.283)
                return moved;
            }
            GUILayout.Label(new GUIContent(label+": "+Mathf.RoundToInt(value)+suffix,explanation));
            return GUILayout.HorizontalSlider(value,minimum,maximum,theme.Skin.horizontalSlider,theme.Skin.horizontalSliderThumb); // By Claude (0.43.73): always the normal slider color
        }

        private float PaintSliderTrack(float value, float minimum, float maximum, UiTheme theme)
        {
            // By Claude (0.43.73): the user asked that sliders no longer follow the brush color.
            return GUILayout.HorizontalSlider(value,minimum,maximum,theme.Skin.horizontalSlider,theme.Skin.horizontalSliderThumb);
        }
        private Color PaintThumbColor
        {
            get { return mode==1&&!unlockAlphaColors?new Color(paintColor.r,paintColor.r,paintColor.r,1f):mode==0&&mainTransparency?new Color(paintColor.a,paintColor.a,paintColor.a,1f):paintColor; }
        }



        internal void MinimizeWorkWindow()
        {
            // The 2D controls go away, but keep the 3D editor, preview materials and brushes live.
            picker.Close();
            EndCanvasStroke();
            if(UvEditing)FinishUvDrag();
            if(makerFraming)EndMakerFrame();
            ReleaseInspectionControl();
            inspectionVisibleFrame=-10;
            GUIUtility.keyboardControl=0;
        }

        private string ColorMaskExportHint
        {
            get { return IsMaterialMaskTarget ? "Import the PNG into this material’s ColorMask slot in Material Editor, then save the card or scene." :
                "Import the PNG under Color mask for this piece in Clothes Overlay, then save the card or coordinate."; }
        }

        private void RequestConfirmation(string explanation, Action confirmed, bool uvReset = false)
        {
            if (Busy || gesture || confirmed == null) return;
            confirmationChoice = 0;
            confirmationUvReset = uvReset;
            confirmationResumeEditing = !uvReset && enabled;
            if (!uvReset) StopEditing();
            ReleaseInspectionControl();
            confirmationMessage = explanation; confirmationAction = confirmed;
            TakeVisiblePromptInput();
        }
        private void TakeVisiblePromptInput()
        {
            if (!active) return;
            GUIUtility.keyboardControl = 0;
            CameraInputGuard.Set(this, true);
        }
        private void ClearConfirmation()
        { confirmationAction = null; confirmationMessage = null; confirmationResumeEditing = confirmationUvReset = false; confirmationChoice = 0; CloseStartingTemplate(); CameraInputGuard.Release(this); }

        // Keep the result until the host has finished drawing its windows.
        // Unity may invoke window callbacks during a later IMGUI pass.
        private int confirmationChoice;

        // A normal GUI.Box is rendered behind GUI.Window regardless of source
        // order. A separate full-screen modal window places both the dimmer and
        // confirmation above our main window and intercepts outside clicks.
        internal void DrawConfirmation(UiTheme theme, bool explanations = false)
        {
            if (!HasPendingConfirmation || disposed) return;
            if (projectPromptAction != null) { DrawProjectPrompt(theme); return; }
            if (confirmationAction == null && startForm != null) { DrawStartingTemplateWindow(theme, explanations); return; } // By Claude (0.50.290)
            const int modalId = 0x4346502;
            bool previousEnabled = GUI.enabled;
            int previousDepth = GUI.depth;
            try
            {
                GUI.enabled = true;
                GUI.depth = previousDepth - 1;
                GUI.ModalWindow(modalId, new Rect(0, 0, Screen.width, Screen.height), delegate(int id)
                {
                    Color old = GUI.color;
                    GUI.color = new Color(0, 0, 0, .55f);
                    GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                    GUI.color = old;
                    float width = Mathf.Min(560, Mathf.Max(160, Screen.width - 32));
                    float bodyHeight = Mathf.Max(46, theme.Skin.label.CalcHeight(new GUIContent(confirmationMessage), width - 32));
                    float height = bodyHeight + 150;
                    var bounds = new Rect((Screen.width - width) * .5f, Mathf.Max(12, (Screen.height - height) * .5f), width, height);
                    GUI.Box(bounds, GUIContent.none, theme.MeshPanel);
                    var heading = new Rect(bounds.x + 16, bounds.y + 12, width - 32, 26);
                    var body = new Rect(bounds.x + 16, heading.yMax + 10, width - 32, bodyHeight);
                    GUI.Label(heading, confirmationUvReset ? "Reset UVs to the loaded layout?" : "Discard unsaved texture edits?", theme.Heading);
                    GUI.Label(body, confirmationMessage, theme.Skin.label);
                    var keepBounds = new Rect(bounds.x + 16, body.yMax + 12, width - 32, 36);
                    var discardBounds = new Rect(bounds.x + 16, keepBounds.yMax + 8, width - 32, 36);
                    if (GUI.Button(keepBounds, new GUIContent("Keep editing", confirmationUvReset ? "Keep this UV layout and return to editing it." : "Keep all unsaved changes and return to your texture."), theme.PendingWrappedButton)) confirmationChoice = 1;
                    if (GUI.Button(discardBounds, new GUIContent(confirmationUvReset ? "Reset UVs" : "Discard edits", confirmationUvReset ? "Apply the reset described above. Undo UV restores the previous state." : "Discard the unsaved changes for this texture. Saved files are kept."), theme.DangerWrappedButton)) confirmationChoice = 2;
                    Event e = Event.current;
                    if (e != null && e.type == EventType.KeyDown && ((e.keyCode == KeyCode.Backspace && GUIUtility.keyboardControl == 0) || e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) // By Claude (0.43.68): Backspace, not Escape
                    { confirmationChoice = 1; e.Use(); }
                    if (e != null && (e.type == EventType.MouseDown || e.type == EventType.MouseUp || e.type == EventType.MouseDrag || e.type == EventType.ScrollWheel || e.type == EventType.KeyDown || e.type == EventType.KeyUp)) e.Use();
                }, "", GUIStyle.none);
                GUI.BringWindowToFront(modalId);
            }
            finally { GUI.enabled = previousEnabled; GUI.depth = previousDepth; }
            if (confirmationChoice == 1)
            {
                bool resume = confirmationResumeEditing; ClearConfirmation();
                if (resume && CanEditTarget)
                    Attempt(delegate { enabled = true; nextUpload = 0; nextCapture = 0; if (previewEnabled) ApplyPreview(); });
            }
            else if (confirmationChoice == 2) { Action apply = confirmationAction; ClearConfirmation(); Attempt(apply); }
        }
    }
}
