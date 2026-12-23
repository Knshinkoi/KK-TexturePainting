using System;
using System.Collections.Generic;
using UnityEngine;
using NativeLayout=UnityEngine.GUILayout;

namespace ClothingFitPreview
{
    // Native GUIContent tooltips respect Unity's nested scroll clipping. Do not
    // register screen-space hit boxes for hidden rows behind another panel.
    internal static class UiExplanations
    {
        private static bool enabled,suppressed,collectHints;
        internal static bool BakeControls;
        private static int hoverContext;
        // Labels repeat across frames, but slider values and target names can change.
        // Bound the cache and invalidate it when a tab changes the meaning of a label.
        private static readonly Dictionary<string,string> hintCache=new Dictionary<string,string>(StringComparer.Ordinal);
        private static int tab,contentIndex;
        private static readonly List<GUIContent> contents=new List<GUIContent>();
        private sealed class HoverState
        {
            internal string Text;
            internal string ControlHint;
            private float since;
            private Vector2 anchor;
            private int frame;

            internal bool Ready(string tip, Vector2 mouse, int currentFrame, float now)
            {
                bool stale = currentFrame - frame > 2;
                frame = currentFrame;
                if (stale || Text != tip || (mouse - anchor).sqrMagnitude > 36f)
                {
                    Text = tip;
                    anchor = mouse;
                    since = now;
                    return false;
                }
                return now - since >= .55f;
            }
        }
        internal const int DetachedTools = 2, DetachedLayers = 3;
        private static readonly HoverState[] hoverStates = { new HoverState(), new HoverState(), new HoverState(), new HoverState() };
        private static string lastLabel, lastHint;
        internal static bool Enabled {get{return enabled;}}
        internal static void BeginFrame(bool explanationsEnabled,bool suppress,int currentTab,Rect window,int context=0)
        {
            hoverContext=context;
            hoverStates[context].ControlHint=null;
            BakeControls=false;
            if(tab!=currentTab)hintCache.Clear();
            enabled=explanationsEnabled;suppressed=suppress;tab=currentTab;contentIndex=0;lastLabel=lastHint=null;
            collectHints=enabled && !suppress && Event.current.type==EventType.Repaint &&
                window.Contains(Event.current.mousePosition) && GUIUtility.hotControl==0 &&
                !Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2);
            GUI.tooltip=string.Empty;
            if(!enabled||suppressed||Event.current.rawType==EventType.KeyDown||Event.current.rawType==EventType.KeyUp)
                hoverStates[context].Text=null;
        }
        // Window callbacks run with their own local mouse position and GUI scale.
        // Start collecting there so a repaint of the main window cannot clear a detached panel's hover timer.
        internal static void BeginDetachedWindow(int context, Rect bounds, bool allowed)
        {
            hoverContext=context;
            hoverStates[context].ControlHint=null;
            BakeControls=false;
            collectHints = enabled && !suppressed && allowed && Event.current.type == EventType.Repaint &&
                bounds.Contains(Event.current.mousePosition) && GUIUtility.hotControl == 0 &&
                !Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2);
            lastLabel = lastHint = null;
            GUI.tooltip = string.Empty;
            if (!allowed || !enabled || suppressed || Event.current.rawType == EventType.KeyDown || Event.current.rawType == EventType.KeyUp ||
                Event.current.type == EventType.Repaint && !collectHints) hoverStates[context].Text = null;
        }
        internal static GUIContent Content(string label)
        {return Rent(label,null,collectHints?HintFor(label):null);}
        internal static GUIContent Content(GUIContent original)
        {
            if(original==null)return GUIContent.none;
            if(!collectHints)return original;
            string hint=original.tooltip;
            // Existing editing toolbars use a single-letter key as the tooltip.
            // Keep that key visible in the button and replace its unhelpful hint.
            if(string.IsNullOrEmpty(hint)||hint.Length<=3)hint=HintFor(original.text);
            else return original;
            if(string.IsNullOrEmpty(hint))return original;
            return Rent(original.text,original.image,hint);
        }
        private static GUIContent Rent(string label,Texture image,string hint)
        {
            GUIContent content;
            if(contentIndex==contents.Count){content=new GUIContent();contents.Add(content);}else content=contents[contentIndex];
            contentIndex++;content.text=label;content.image=image;content.tooltip=hint;return content;
        }
        internal static void RememberLabel(string label,string hint=null){lastLabel=label;lastHint=hint;}
        internal static void HintLastControl()
        {
            if(!collectHints||string.IsNullOrEmpty(lastLabel))return;
            Rect rect=UiFlow.Active?UiFlow.LastRect:GUILayoutUtility.GetLastRect();
            if(!rect.Contains(Event.current.mousePosition))return;
            string hint=lastHint ?? HintFor(lastLabel);if(string.IsNullOrEmpty(hint))return;
            // An empty, non-interactive label supplies a tooltip to sliders and
            // text fields. It adds no control ID or layout entry and is clipped
            // by the same native GUI clip stack as the actual control.
            HintRect(rect,hint,BakeControls);
        }

        // Ask a native label inside the current scroll clip to confirm the hit.
        // A disabled button can still explain itself, and closing the scroll
        // group later in this repaint cannot erase the confirmed explanation.
        internal static void HintRect(Rect rect,string hint,bool remember)
        {
            if (!collectHints || string.IsNullOrEmpty(hint) || !rect.Contains(Event.current.mousePosition)) return;
            bool before=GUI.enabled;
            string previous=remember ? GUI.tooltip : null;
            try
            {
                GUI.enabled=true;
                if (remember) GUI.tooltip=string.Empty;
                GUI.Label(rect,Rent(string.Empty,null,hint),GUIStyle.none);
                if (remember)
                {
                    if (GUI.tooltip==hint) hoverStates[hoverContext].ControlHint=hint;
                    else GUI.tooltip=previous;
                }
            }
            finally { GUI.enabled=before; }
        }

        internal static void HintButton(GUIContent content)
        {
            if (BakeControls && collectHints && content!=null)
                HintRect(ExplainedGUILayout.GetLastRect(),content.tooltip,true);
        }

        internal static void HintToolbar(GUIContent[] choices)
        {
            if (!BakeControls || !collectHints || choices.Length==0) return;
            Rect row=ExplainedGUILayout.GetLastRect();
            Vector2 mouse=Event.current.mousePosition;
            if (row.width<=0 || !row.Contains(mouse)) return;
            // Keep the native toolbar's own hit where available. The equal-width
            // fallback also supplies help on disabled and already-selected cells.
            string nativeHint=GUI.tooltip;
            foreach (GUIContent choice in choices)
                if (!string.IsNullOrEmpty(choice.tooltip) && choice.tooltip==nativeHint)
                { HintRect(row,nativeHint,true); return; }
            int column=(int)((mouse.x-row.x)/row.width*choices.Length);
            if (column>=0 && column<choices.Length) HintRect(row,choices[column].tooltip,true);
        }
        // By Claude (0.43.27): the Paint toolbar shows its explanation in a small
        // window above the pointer. It keeps its own hover timer, so the main
        // window's popup check cannot restart it every frame.
        private static string toolbarHovered;
        private static float toolbarSince;
        private static int toolbarFrame;
        private static Vector2 toolbarAnchor;
        internal static string ReadyToolbarTip(Rect localWindowBounds)
        {
            if(Event.current.type!=EventType.Repaint)return null;
            bool blocked=!enabled||suppressed||GUIUtility.hotControl!=0||Input.GetMouseButton(0)||Input.GetMouseButton(1)||Input.GetMouseButton(2);
            string tip=GUI.tooltip;
            Vector2 mouse=Event.current.mousePosition;
            // The toolbar and its drop-down panels share this timer; a window
            // the pointer is not over leaves it alone.
            if(!localWindowBounds.Contains(mouse))return null;
            bool stale=Time.frameCount-toolbarFrame>2;toolbarFrame=Time.frameCount;
            if(blocked||string.IsNullOrEmpty(tip)){toolbarHovered=null;return null;}
            if(stale||toolbarHovered!=tip||(mouse-toolbarAnchor).sqrMagnitude>36f)
            {toolbarHovered=tip;toolbarSince=Time.realtimeSinceStartup;toolbarAnchor=mouse;return null;}
            return Time.realtimeSinceStartup-toolbarSince<.55f?null:tip;
        }

        // Narrow controls need room for their explanation outside their own window.
        internal static void DrawFloatingTip(int windowId,UiTheme theme,string tip,Vector2 point)
        {
            if (string.IsNullOrEmpty(tip) || theme == null || Screen.width < 25) return;
            GUIStyle style = theme.Explanation;
            float width = Mathf.Min(370f,Screen.width - 24f);
            GUIContent content = new GUIContent(tip);
            float height = style.CalcHeight(content,width);
            if (height > Screen.height - 24f) return;
            float x = Mathf.Clamp(point.x + 17f,6f,Screen.width - width - 6f);
            float y = point.y - height - 14f;
            if (y < 6f) y = Mathf.Min(Screen.height - height - 6f,point.y + 24f);
            Rect rect = new Rect(x,y,width,height);
            GUI.Window(windowId,rect,delegate(int id)
            {
                bool before = GUI.enabled; GUI.enabled = true;
                GUI.Box(new Rect(0,0,rect.width,rect.height),content,style);
                GUI.enabled = before;
            },GUIContent.none,GUIStyle.none);
            GUI.BringWindowToFront(windowId);
        }

        internal static void DrawPopup(Rect localWindowBounds,UiTheme theme,int context=0)
        {
            if(Event.current.type!=EventType.Repaint)return;
            bool blocked=!enabled||suppressed||GUIUtility.hotControl!=0||Input.GetMouseButton(0)||Input.GetMouseButton(1)||Input.GetMouseButton(2);
            string tip=hoverStates[context].ControlHint ?? GUI.tooltip;
            hoverStates[context].ControlHint=null;
            if(blocked||string.IsNullOrEmpty(tip)||!localWindowBounds.Contains(Event.current.mousePosition))
            {hoverStates[context].Text=null;return;}
            Vector2 mouse=Event.current.mousePosition;
            if(!hoverStates[context].Ready(tip,mouse,Time.frameCount,Time.realtimeSinceStartup))return;
            // The plugin window may deliberately be dragged partly off screen.
            // Keep its explanation inside both the window and the game view.
            Vector2 screenStart=GUIUtility.ScreenToGUIPoint(Vector2.zero);
            Vector2 screenEnd=GUIUtility.ScreenToGUIPoint(new Vector2(Screen.width,Screen.height));
            localWindowBounds=Rect.MinMaxRect(Math.Max(localWindowBounds.xMin,screenStart.x),Math.Max(localWindowBounds.yMin,screenStart.y),
                Math.Min(localWindowBounds.xMax,screenEnd.x),Math.Min(localWindowBounds.yMax,screenEnd.y));
            if(localWindowBounds.width<100||localWindowBounds.height<50)return;
            GUIStyle style=theme==null?GUI.skin.box:theme.Explanation;
            float width=Math.Min(370f,localWindowBounds.width-24f);
            GUIContent content=new GUIContent(tip);
            float height=style.CalcHeight(content,width);
            if(height>localWindowBounds.height-12)return;
            float x=Mathf.Clamp(mouse.x+17,localWindowBounds.xMin+6,localWindowBounds.xMax-width-6);
            float y=mouse.y+24;
            if(y+height>localWindowBounds.yMax-6)y=mouse.y-height-12;
            y=Math.Max(localWindowBounds.yMin+6,y);
            bool before=GUI.enabled;Color color=GUI.color,background=GUI.backgroundColor,foreground=GUI.contentColor;
            GUI.enabled=true;GUI.color=GUI.backgroundColor=GUI.contentColor=Color.white;
            GUI.Box(new Rect(x,y,width,height),content,style);
            GUI.enabled=before;GUI.color=color;GUI.backgroundColor=background;GUI.contentColor=foreground;
        }

        private static string HintFor(string label)
        {
            if(string.IsNullOrEmpty(label))return null;
            string hint;
            if(hintCache.TryGetValue(label,out hint))return hint;
            hint=Explain(label);
            if(hintCache.Count>=512)hintCache.Clear();
            hintCache.Add(label,hint);
            return hint;
        }

        internal static string Explain(string raw)
        {
            if(string.IsNullOrEmpty(raw))return null;
            string label=raw.TrimStart(' ','\t','▶','►','▼','▲','✓');
            int shortcut=label.IndexOf("<color=",StringComparison.OrdinalIgnoreCase);
            if(shortcut>=0)label=label.Substring(0,shortcut).TrimEnd();
            if(label.Length>3&&char.IsDigit(label[0])&&label[1]=='.')label=label.Substring(2).TrimStart();
            if(label=="Restore")return "Restore the full Texture Painting window.";
            if(label=="—")return "Minimize Texture Painting to its title bar. Your work stays available.";
            if(label=="X")return "Close the painting window and stop mouse editing.";
            if(label=="0%"||label=="100%")return "Set this color or opacity control to the displayed value.";
            if(Start(label,"Copy export path"))return "Copy the exported image's location so you can paste it into another tool's file picker.";
            if(label=="Cancel paint"||label=="Cancel painting"||label=="Cancel stroke")return "Stop the paint that is still being applied and undo this unfinished stroke, including linked overtex1 paint. Earlier completed strokes and layers are kept.";
            if(Start(label,"Applying paint"))return "The plugin is finishing your stroke. Cancel stops and removes this unfinished stroke; earlier edits are kept.";
            // Specific states must precede broad tool-name matches.
            if(Start(label,"OFF")&&label.IndexOf("hidden",StringComparison.OrdinalIgnoreCase)>=0)return "This mesh is hidden. Show it with the game's clothing or visibility controls, then turn editing on again. Your layers can still be saved or exported.";
            if(Start(label,"OFF")&&label.IndexOf("unavailable",StringComparison.OrdinalIgnoreCase)>=0)return "The previous painting target is no longer available. Choose a visible mesh and a supported texture before turning editing on.";
            if(label=="Show UVs")return "Draw the selected material's mesh edges over 2D view. The guide follows the UV set chosen in Paint tools, the material's tiling, and preview zoom and pan. It does not change the mesh, paint or exported image.";
            if(Start(label,"Refresh texture"))return "Read the texture currently assigned to this material again, including changes made in MaterialEditor. Compatible painting layers are kept. A different image size needs your decision before replacing work.";
            if(Start(label,"Find source")||Start(label,"Find material"))return "Type part of a name to narrow these choices. You can keep the source and material lists open together.";
            if(Start(label,"Blur strength"))return "Choose how strongly each brush mark blends existing paint with its neighbouring pixels. Lower values soften gently. The protected base texture is not changed.";
            if(Start(label,"Blur amount"))return "How far each pixel blends with its neighbours, in texture pixels. Small values soften jagged edges and noise; large values make soft, wide transitions. Over the model, hold the middle mouse button and move up or down to change it while you paint (in 2D view, hold Left Shift too).";
            if(Start(label,"Path line color"))return "Color of the path's line on the model. Pick one that stands out from the texture you are painting. Display only; it is never painted."; // By Claude (0.43.64)
            if(Start(label,"Path point color"))return "Color of the path's square points on the model. Pick one that stands out from the texture. Display only.";
            if(Start(label,"Path diamond color"))return "Color of the diamonds that bend the path's lines. Pick one that stands out from the texture. Display only.";
            if(Start(label,"Path tool"))return "Click points on the model to draw straight lines between them, and drag the small diamond in the middle of a line to bend it into a curve. Then paint along the path (Stroke path) or select the area inside it (Make selection)."; // By Claude (0.43.62)
            if(Start(label,"Blur"))return "Drag to soften paint already on the active layer: hard edges, jagged lines, noise and harsh color borders. It blends neighbouring pixels instead of adding new paint, and works on the checked pieces in multi-mesh painting too. Softness and Smooth brush edges only shape new paint; Blur changes what is already there.";
            if(Start(label,"Smear strength"))return "Choose how strongly Smear pulls existing paint along your stroke. Lower values blend gently. The protected base texture is not changed.";
            if(Start(label,"Smear"))return "Drag paint already on the active layer along your stroke to blend colors and soften edges. Empty parts of that layer do not supply paint. The fingertip symbol beside the pointer identifies this tool. Undo is available.";
            if(Start(label,"Brush shape"))return "Choose the round brush, a PNG shape, or a saved motif. Grayscale shapes apply your paint color. A motif saved with its original colors can paint those colors together.";
            if(Start(label,"Brush rotation")||Start(label,"Stamp rotation"))return "Turn the loaded brush image. The brush guide shows its current orientation on the model.";
            if(Start(label,"Image spacing"))return "Choose how far you must drag before another image is placed, measured in image widths. A click places one image; holding still does not repeat it. A minimum gap keeps the images separate.";
            if(Start(label,"Brush spacing")||Start(label,"Stamp spacing"))return "Set the gap between the round brush's repeated paint marks while dragging. Smaller gaps make a more continuous stroke.";
            if(Start(label,"Load brush")||Start(label,"Load shape"))return "Choose a grayscale shape or a saved motif from the painting brushes folder.";
            if(Start(label,"Refresh brushes"))return "Look again in the painting brushes folder for PNG brush shapes you added.";
            if(Start(label,"Open brushes folder")||Start(label,"Open brush folder"))return "Open the painting brushes folder. It holds your grayscale PNG shapes and any motifs you chose to save.";
            if(label=="Round"||label=="Round brush")return "Use the regular circular brush with the chosen size and softness.";
            if(Start(label,"Smooth radius")||Start(label,"Drag radius"))return "Change the brush size. Highlighted vertices show its reach; stronger color shows stronger influence.";
            if(Start(label,"Smooth strength")||Start(label,"Drag strength"))return "Change how strongly the brush moves eligible vertices. The colored points show the influence before you press.";
            if(Start(label,"Disable body dynamic bones"))return "Pause this character's bust and bottom (siri) physics while editing. Clothing physics stays paused automatically. Uncheck this or stop editing to restore the previous body physics state.";
            if(Start(label,"Wrap around surface"))return "Follow connected curves and grooves within the brush's reach along the surface. Round brushes cover reachable areas without needing to flatten the surface into a picture. Alternative image stamp wrapping fits individual designs around folds. Allow extra brush stretching gives the usual wrap more freedom to reshape the design. That option can reduce gaps by reshaping the artwork and its outline; it starts off. The choice is kept for each stroke: release and start again to adapt to a different surface. Checked meshes share one design across matching whole boundary edges. Real gaps and ambiguous joins stay separate. Wrapped paint also reaches parts covered by an arm, hair or other meshes, in single-mesh and multi-mesh painting; start the stroke on a visible part of the surface. The outline is an approximate guide. A small stretched-grid badge appears only when the current brush preview or stroke actually uses the extra-stretch mapping. Limit total bending is optional and starts off.";
            if(Start(label,"Always show edges"))return "Show the current painting mesh's face edges while selecting faces or UV islands. Selected edges keep their own color. X-ray shows hidden edges in a dimmer color. Turn this off to see only selected edges.";
            if(label=="Unselected edges")return "Color of the unselected face edges while Always show edges is on. Hidden with that checkbox off; your color is kept for next time. Does not change the texture.";
            if(label=="Selection grid color")return "Choose a readable color for the selected-area grid on the 3D model and in the 2D view. Shared by Brush selection and Select by color. This changes only the guide, not the selection or paint. Kept between game sessions. Selection grid opacity controls how strongly it shows.";
            if(label=="Selected edges")return "Set the edge color for selected faces and UV islands. Selection boxes, the 2D selection brush outline and the X-ray selection trail also use this color.";
            if(Start(label,"Brush selection"))return "Paint, erase or drag a box to select texture pixels on the model or in 2D. Painting and Fill stay inside the selected area.";
            if(Start(label,"Face selection"))return "Click a face to select it, or drag a box and release to select the visible faces inside. Ctrl adds and Shift removes; the pointer shows a plus or minus. Selection is shown using edges, without covering the texture.";
            if(Start(label,"Show mirror plane"))return "Show the mirror's grid, tint and outline. In multi-mesh mode the guide fits all visible checked meshes. Nearer surfaces hide the guide behind them. Hiding the guide keeps the same mirror position and rotation for painting.";
            if(Start(label,"Fill opacity"))return "Choose how strongly the fill color is applied to the active layer. Fill stays inside your current selection when there is one.";
            if(Start(label,"Main texture transparency")||label=="Paint transparency")return "Paint the main image's alpha channel while keeping its colors. Choose With transparency in the 2D view to see the fade. On the model, your material's own shader controls how it looks.";
            if(label=="Alpha mask")return "Paint the material's separate AlphaMask image: black usually hides, white reveals, and gray is intermediate. Unlock colors permits colored masks when your material uses them. This is different from the main texture's own transparency.";
            if(Start(label,"Mask value")||Start(label,"Mask visibility"))return "Choose the value to paint into AlphaMask: black hides and white reveals. Intermediate gray may appear as partial transparency or a cutoff, depending on the material. Hold middle mouse and move up or down to adjust visibility; also hold Left Shift over the 2D preview. Available while painting with Unlock colors off. The eye badge beside the pointer shows this target visibility as a percentage, not stroke opacity.";
            if(Start(label,"Editing: AlphaMask"))return "This is the material's separate black-and-white visibility mask, not the main image's alpha channel.";
            if(label=="Paint overtex1 too")return "Apply color painting, erasing, smearing and filling to a supported assigned overtex1 texture too. On the body, this can contain the nipple texture, for example. Turn this off to affect only Main texture and skip overlay preparation. Existing overlay edits stay visible and are saved and exported. Finish the current stroke before changing this setting.";
            if(label=="Color")return "Paint the main texture's color channels. When Paint overtex1 too is enabled, a supported assigned overlay is painted alongside it with its own mapping. Transparency stays unchanged.";
            if(Start(label,"OFF")||Start(label,"Turn editing on"))return "Enable mouse editing on the model. The small symbol beside the pointer identifies the current tool; a red crossed mark means its action is currently unavailable. Hold Alt whenever you want to move the camera instead.";
            if(Start(label,"ON")||Start(label,"Turn editing off"))return "Stop mouse editing and release the camera and dynamic bones. Your edits are kept.";
            if(Start(label,"Undo"))return "Undo the last edit. " + PaintUndoShortcut.Label + " does the same thing. In texture painting this also steps back through selection changes, in the order you made them. It is unavailable when there is nothing to undo or an operation is still running.";
            if(Start(label,"Redo"))return "Reapply an edit you undid. Ctrl+Y does the same thing. Making a new edit clears the redo history.";
            if(Start(label,"Solid background"))return "Give this window an opaque background so the game does not show through it.";
            if(Start(label,"Enable explanations"))return "Show these short explanations when you rest the pointer over a feature. Turn this off if you prefer a quieter interface.";
            if(Start(label,"Show latest event"))return "Show the latest message and troubleshooting controls. Hiding it gives the tools more room; messages still update.";
            if(Start(label,"Copy message"))return "Copy the latest event and plugin version so you can share an error or result.";
            if(label=="Texture Painting")return "Paint colors, transparency and masks directly on the model, with editable layers and image export.";
            if(Start(label,"Refresh"))return "Scan the current character again and update the available meshes or shapes.";
            if(Start(label,"Search"))return "Type part of a name to narrow this list. Searching does not delete anything or change an existing selection.";
            if(label=="Clear")return "Clear this search text and show the unfiltered list again.";
            if(label=="All")return "Show all categories in this list.";
            if(label=="Clothing")return "Show clothing meshes. Blue rows identify this category.";
            if(label=="Accessories")return "Show accessory meshes. Purple rows identify this category.";
            if(Start(label,"Body / face")||Start(label,"Body, face"))return "Show the body, face and other character meshes. Gray rows identify this category.";
            if(Start(label,"Select listed")||Start(label,"Select all listed"))return "Select all entries currently shown by this list's search and filters.";
            if(Start(label,"Select all"))return "Select everything allowed by the current editing area and selection filters.";
            if(Start(label,"Select none"))return "Clear the current selection. This does not discard edits already made.";
            if(Start(label,"Invert selection"))return "Swap selected and unselected elements inside the current editing area.";
            if(Start(label,"Show hidden meshes"))return "Include meshes currently hidden by clothing state or visibility settings.";
            if(Start(label,"Include other character meshes"))return "Also list body, face and other meshes, beyond clothing and accessories.";
            if(Start(label,"Highlight selected meshes"))return "Show a green overlay above the selected visible meshes to help you identify them, including surfaces behind other objects. Hidden meshes stay hidden. This only changes the display, not the mesh, material or exported textures.";
            if(Start(label,"Show original")||Start(label,"Hold to show original"))return "Hold to compare the base texture with your edits.";
            if(Start(label,"X-ray"))return "Allow selection and painting through visible surfaces. For Drag, this changes the display only; its sphere already affects all eligible vertices inside it.";
            if(Start(label,"Mirror across")||Start(label,"Mirror painting across the character"))return "Repeat the edit on its matching opposite side of the character.";
            if(Start(label,"Paint")&&(label=="Paint"||Start(label,"Paint   ")))return "Paint on the active texture layer. Turn editing on first and select an unlocked layer.";
            if(Start(label,"Eraser"))return "Remove paint from the active layer, revealing the layers and base texture underneath. The eraser symbol beside the pointer identifies this tool.";
            if(Start(label,"Select area"))return "Limit texture painting and filling by brushing an area, selecting faces or UV islands, or selecting by color.";
            if(Start(label,"Select")&&(label=="Select"||Start(label,"Select   ")))return "Choose the area to paint or fill using a brush, faces, UV islands or color.";
            if(Start(label,"Eyedropper"))return TexturePaintingPanel.EyedropperToolHint;
            if(Start(label,"Click"))return "Click an element or drag a selection box. Ctrl adds to the selection; Shift removes from it. The selection pointer shows a plus or minus for that choice.";
            if(Start(label,"Lasso"))return "Draw a freehand loop around the elements you want to select. Ctrl adds; Shift removes. The selection pointer shows a plus or minus for that choice.";
            if(Start(label,"Vertices"))return "Select and edit individual mesh points.";
            if(Start(label,"Edges"))return "Select mesh edges and edit their connected vertices.";
            if(Start(label,"Faces")||Start(label,"Whole faces"))return "Select mesh faces and edit their connected vertices.";
            if(label=="Off")return "Hide the selection's movement and rotation handles. The selection and its edits are kept.";
            if(label=="Move")return "Move the selected vertices, edges or faces with the axis handles. An arrows symbol beside the pointer identifies movement when using a handle. Move is the default selection transform; it needs an editable selection.";
            if(label=="Rotate")return "Show rotation handles for turning the selection around its center. A curved-arrow symbol beside the pointer identifies rotation when using a handle. A single point has no useful rotation.";
            if(Start(label,"Use camera orientation"))return "Use axes from the camera orientation captured for the selection. They do not constantly follow camera movement.";
            if(Start(label,"Brush radius")||Start(label,"Brush size")||Start(label,"Smooth radius")||Start(label,"Drag radius"))return "Change the size of the brush circle. The mouse wheel also changes brush size when you are not holding a drag.";
            if(Start(label,"Strength")||Start(label,"Smooth strength")||Start(label,"Drag strength"))return "Control how strongly the brush changes the areas it touches.";
            if(Start(label,"Softness"))return "Make the effect fade more gently toward the edge of the brush.";
            if(Start(label,"Show mesh edges"))return "Draw mesh edges over the clothing as an editing reference.";
            if(Start(label,"Show vertex markers"))return "Show the editable mesh points on the clothing.";
            if(Start(label,"Vertex marker size"))return "Change the size of the displayed vertex points without changing the mesh.";
            if(Start(label,"Brush circle thickness"))return "Change the line thickness of the brush outline.";
            if(label=="2D mirror lines")return "Choose the color of mirror guides in the 2D preview for painting and UV editing. Saved between game sessions.";
            if(label=="Unmatched UV vertices")return "Choose the color of UV vertices that have no mirrored partner. They move only when you select them directly. Saved between game sessions.";
            if(label=="Paint color")return "Choose the color to paint onto the active texture layer. Your color choice is remembered between game sessions. The wheel also explains mask channels when editing a line or detail mask.";
            if(label.IndexOf("color",StringComparison.OrdinalIgnoreCase)>=0||label=="Selected points"||label=="Unselected points"||label=="Mesh lines")return "Choose the display color. This changes the editing guide, not the clothing material. Your choice is remembered between game sessions.";
            if(Start(label,"Source mesh:")||Start(label,"Mesh:"))return "Choose the mesh that supplies the texture or the mesh you want to paint.";
            if(Start(label,"Material slot")||Start(label,"Materials slots"))return "Choose a material on the selected mesh. A mesh can use several materials on different faces.";
            if(label=="Normal map")return "Use the main normal map, which adds small shading details without changing the mesh shape.";
            if(label=="Normal map detail"||label=="Detail normal map")return "Use the second normal texture that adds finer surface detail.";
            if(label=="Main texture")return "Edit the main image. Choose Color to paint its colors, or Transparency to paint its alpha channel. Paint overtex1 too controls whether color strokes also change the supported overlay texture.";
            if(label=="Line mask")return "Edit or project the texture channels used for drawn lines and related shading. The color picker explains the main channels.";
            if(label=="Detail mask")return "Edit or project the texture channels used for detail shading. The color picker explains the main channels.";
            if(label=="Alpha")return "View or edit the selected image's alpha data channel. This is separate from the material's Alpha mask texture.";
            if(label=="RGB")return "Work with or inspect all three color channels together.";
            if(label=="Red"||label=="Green"||label=="Blue")return "Work with or inspect only this color channel. Other channels are kept.";
            if(label=="Transparency")return "Use the image's own alpha channel. In the preview this shows transparent areas over a checkerboard; in Main texture painting it changes opacity while keeping RGB colors.";
            if(label=="Body UV0"||label=="Primary UVs")return "Use the mesh's first texture-coordinate layout, the usual choice for most textures.";
            if(label=="Body UV1"||label=="Secondary UVs")return "Use the mesh's second texture-coordinate layout when the texture uses it. If the mesh has only a primary layout, painting stays on Primary UVs.";
            if(Start(label,"Export all"))return "Write every generated texture to the export folder.";
            if(Start(label,"Export selected"))return "Write the currently selected generated texture to the export folder.";
            if(Start(label,"Open export folder"))return "Open the folder containing your painting project's exported images.";
            if(Start(label,"Settings")||Start(label,"Advanced settings"))return "Expand or collapse the additional settings. Collapsing them keeps their current values.";
            if(Start(label,"Texture edits"))return "See the texture edits currently kept in memory. Each item includes all its layers and any linked overtex1 edits. Loading a different character closes these edits without a warning, so save any work you want to keep first.";
            if(Start(label,"Working data"))return "Estimated memory held by the painting images, layers and Undo data. This is not disk space or total game memory.";
            if(label=="Current")return "This is the texture you are currently working on. The dim green button is an indicator, so it does not need to be pressed again.";
            if(label=="Continue")return "Return to this texture and all of its current layers.";
            if(Start(label,"Save edits for this texture"))return "Save this listed texture with all of its layers and linked overtex1 edits so you can continue later. This does not save other listed textures.";
            if(Start(label,"Save edits for current texture"))return "Save the texture you are currently editing, including every layer and linked overtex1 edits. This is not limited to the selected layer.";
            if(Start(label,"Add saved layers"))return "Add layers from saved texture edits above the layers already open. Your base texture and existing layers are kept. The saved layers must match this texture's type and size. Undo removes the addition.";
            if(Start(label,"Close texture edits"))return "Remove this texture's editing data from memory. Unsaved changes require confirmation; files already saved remain on disk.";
            if(Start(label,"Keep editing"))return "Cancel closing and keep these unsaved edits.";
            if(Start(label,"Discard edits"))return "Close these texture edits and discard changes that have not been saved.";
            if(Start(label,"2D view"))return "Expand the image you are about to paint, with separate views of its color and alpha channels.";
            if(Start(label,"Add layer"))return "Add an empty painting layer above the current layers. The base texture stays protected underneath.";
            if(label=="Move up"||label=="Move up ▲")return "Move the active layer higher in the stack so it is drawn over more layers.";
            if(label=="Move down"||label=="Move down ▼")return "Move the active layer lower in the stack.";
            if(Start(label,"Delete layer"))return "Remove the active layer. Undo can restore it.";
            if(label=="Rename")return "Apply the name typed beside this button to the active layer.";
            if(label=="Lock")return "Prevent painting, erasing or smearing on this layer. Unlock it when you want to edit it again.";
            if(Start(label,"Layer opacity"))return "Fade the whole active layer without erasing its paint. At zero it is invisible but can be restored.";
            if(Start(label,"Stroke opacity"))return "Limit how opaque a single brush stroke can become, even if you pass over the same spot repeatedly while holding the mouse.";
            if(Start(label,"Flow"))return "Control how quickly paint builds up as you move. Lower values build up more gradually within the stroke's opacity limit.";
            if(Start(label,"Stroke stabilizer"))return "Smooth small hand movements by letting the brush follow a little behind your mouse or pen.";
            if(Start(label,"Straight-line strokes"))return "Paint a straight line from where you press to where you release the mouse.";
            if(Start(label,"Fill current area")||Start(label,"Fill selected faces"))return "Fill the allowed texture area on the active layer using the chosen color and fill opacity. Selected faces and a selected area both limit the fill. Undo is available.";
            if(Start(label,"Mirror painting across an adjustable plane"))return TexturePaintingPanel.MirrorActionsHelp;
            if(Start(label,"Reset mirror"))return "Return the mirror to its default center and left/right orientation, clearing its rotation.";
            if(Start(label,"Center on character"))return "Move the mirror's center back onto the character.";
            if(label=="Left / right")return "Orient the mirror to reflect the character's left and right sides.";
            if(label=="Front / back")return "Orient the mirror to reflect the character's front and back.";
            if(label=="Top / bottom")return "Orient the mirror to reflect above and below the plane.";
            if(Start(label,"Side to side")||Start(label,"Up / down")||Start(label,"Forward / back"))return "Move the editing plane along this character-relative direction.";
            if(Start(label,"Rotation X")||Start(label,"Rotation Y")||Start(label,"Rotation Z"))return "Turn the editing plane around this axis.";
            if(Start(label,"Mirror plane opacity")||Start(label,"Mirror tint opacity"))return "Change how strongly the mirror guide is tinted. It does not change the amount of paint.";
            if(Start(label,"Preview while editing"))return "Show live paint on the model. Use Show all material edits to see other painted materials alongside it. Turning preview off restores the original appearance.";
            if(Start(label,"Pad texture edges"))return "Extend painted colors a little beyond texture-island edges in the exported image to help hide thin seams. Your editable layers stay unchanged.";
            if(Start(label,"Export PNG"))return "Save the combined painting result as an image to apply yourself. Linked overtex1 edits get their own matching image. Save texture edits too if you want to keep editable layers.";
            if(Start(label,"Show saved paths"))return "Show where the most recent texture-edit file and exported image were saved.";
            if(Start(label,"Reset brightness and contrast"))return "Put this layer's brightness back to 0% and contrast to 100%. Undo restores them."; // By Claude (0.43.71)
            if(Start(label,"Saturation"))return "Choose how vivid or gray the color is.";
            if(Start(label,"Brightness"))return "Choose how light or dark the color is.";
            if(Start(label,"Transparency:"))return "Choose the alpha value: transparent at zero, opaque at full value.";
            if(Start(label,"Alpha channel value"))return "Set the alpha data value without changing the RGB color channels.";
            if(Start(label,"Target opacity"))return "Choose the transparency you want to paint into the main texture. Hold middle mouse and move up or down to adjust it; also hold Left Shift over the 2D preview. Brush opacity and flow control how quickly a stroke approaches this value. The eye badge beside the pointer shows the target percentage.";
            if(label=="Done")return "Close the color picker and keep the selected color.";
            if(label.IndexOf("guide",StringComparison.OrdinalIgnoreCase)>=0||Start(label,"How "))return "Expand or collapse the guide for this tool.";
            if(label.IndexOf("Appearance",StringComparison.Ordinal)>=0)return "Show or hide display colors and editing-guide sizes. These options do not change the actual mesh or texture.";
            if(Start(label,"Help and refresh"))return "Show the editing guide and the option to refresh the brush after a pose change.";
            if(label=="Choose the source"||label=="Choose clothing"||label=="Choose textures"||label=="Create and save")return "Expand or collapse this section. Complete the required choices to reveal the next step. Your settings are kept, and any generated textures remain accessible when earlier choices change.";
            if(label=="Painting target"||label=="Layers"||label=="Paint tools"||label=="Save and export")return "Expand or collapse this section. Its settings and edits are kept.";
            return null;
        }
        private static bool Start(string value,string prefix){return value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);}
    }

    // Alias this only in the plugin's UI files. Every call still goes through
    // Unity's layout and control handling. This layer adds help text.
    // By Claude (0.43.30): every control first checks UiFlow. While the Paint
    // toolbar's option row is being drawn, UiFlow places the control itself.
    internal static class ExplainedGUILayout
    {
        private static GUIContent C(string text){return UiExplanations.Content(text);}
        private static GUIContent C(GUIContent content){return UiExplanations.Content(content);}
        private static GUIContent[] C(string[] texts){var result=new GUIContent[texts.Length];for(int i=0;i<texts.Length;i++)result[i]=C(texts[i]);return result;}
        private static GUIContent[] C(GUIContent[] texts){var result=new GUIContent[texts.Length];for(int i=0;i<texts.Length;i++)result[i]=C(texts[i]);return result;}
        private static bool F{get{return UiFlow.Active;}}
        public static bool Button(string text,params GUILayoutOption[] options){bool drawn=F?UiFlow.Button(C(text),null,options):ScaledWindowControls.LayoutButton(C(text),null,options);if(OptionHighlight.On)OptionHighlight.Control(text);return drawn;}
        public static bool Button(string text,GUIStyle style,params GUILayoutOption[] options){bool drawn=F?UiFlow.Button(C(text),style,options):ScaledWindowControls.LayoutButton(C(text),style,options);if(OptionHighlight.On)OptionHighlight.Control(text);return drawn;}
        public static bool Button(GUIContent content,params GUILayoutOption[] options)
        {
            GUIContent c=C(content);bool clicked=F?UiFlow.Button(c,null,options):ScaledWindowControls.LayoutButton(c,null,options);
            UiExplanations.HintButton(c);if(OptionHighlight.On)OptionHighlight.Control(c.text);return clicked;
        }
        public static bool Button(GUIContent content,GUIStyle style,params GUILayoutOption[] options)
        {
            GUIContent c=C(content);bool clicked=F?UiFlow.Button(c,style,options):ScaledWindowControls.LayoutButton(c,style,options);
            UiExplanations.HintButton(c);if(OptionHighlight.On)OptionHighlight.Control(c.text);return clicked;
        }
        public static bool RepeatButton(string text,params GUILayoutOption[] options){bool drawn=F?UiFlow.RepeatButton(C(text),null,options):NativeLayout.RepeatButton(C(text),options);if(OptionHighlight.On)OptionHighlight.Control(text);return drawn;}
        public static bool RepeatButton(GUIContent content,params GUILayoutOption[] options){bool drawn=F?UiFlow.RepeatButton(C(content),null,options):NativeLayout.RepeatButton(C(content),options);if(OptionHighlight.On)OptionHighlight.Control(content.text);return drawn;}
        public static bool RepeatButton(GUIContent content,GUIStyle style,params GUILayoutOption[] options){bool drawn=F?UiFlow.RepeatButton(C(content),style,options):NativeLayout.RepeatButton(C(content),style,options);if(OptionHighlight.On)OptionHighlight.Control(content.text);return drawn;} // By Claude (0.43.27)
        public static bool Toggle(bool value,string text,params GUILayoutOption[] options){bool drawn=F?UiFlow.Toggle(value,C(text),null,options):ScaledWindowControls.LayoutToggle(value,C(text),null,options);if(OptionHighlight.On)OptionHighlight.Control(text);return drawn;}
        public static bool Toggle(bool value,string text,GUIStyle style,params GUILayoutOption[] options){bool drawn=F?UiFlow.Toggle(value,C(text),style,options):ScaledWindowControls.LayoutToggle(value,C(text),style,options);if(OptionHighlight.On)OptionHighlight.Control(text);return drawn;}
        public static bool Toggle(bool value,GUIContent content,params GUILayoutOption[] options)
        {
            GUIContent c=C(content);bool result=F?UiFlow.Toggle(value,c,null,options):ScaledWindowControls.LayoutToggle(value,c,null,options);
            UiExplanations.HintButton(c);if(OptionHighlight.On)OptionHighlight.Control(c.text);return result;
        }
        public static bool Toggle(bool value,GUIContent content,GUIStyle style,params GUILayoutOption[] options){bool drawn=F?UiFlow.Toggle(value,C(content),style,options):ScaledWindowControls.LayoutToggle(value,C(content),style,options);if(OptionHighlight.On)OptionHighlight.Control(content.text);return drawn;}
        public static void Label(string text,params GUILayoutOption[] options){UiExplanations.RememberLabel(text);if(F)UiFlow.Label(C(text),null);else ScaledWindowControls.LayoutLabel(C(text),null,options);if(OptionHighlight.On)OptionHighlight.Label(text);}
        public static void Label(string text,GUIStyle style,params GUILayoutOption[] options){UiExplanations.RememberLabel(text);if(F)UiFlow.Label(C(text),style);else ScaledWindowControls.LayoutLabel(C(text),style,options);if(OptionHighlight.On)OptionHighlight.Label(text);}
        public static void Label(GUIContent content,params GUILayoutOption[] options){UiExplanations.RememberLabel(content.text,content.tooltip);if(F)UiFlow.Label(C(content),null);else ScaledWindowControls.LayoutLabel(C(content),null,options);if(OptionHighlight.On)OptionHighlight.Label(content.text);}
        public static void Label(GUIContent content,GUIStyle style,params GUILayoutOption[] options){UiExplanations.RememberLabel(content.text,content.tooltip);if(F)UiFlow.Label(C(content),style);else ScaledWindowControls.LayoutLabel(C(content),style,options);if(OptionHighlight.On)OptionHighlight.Label(content.text);}
        public static void Label(Texture texture,params GUILayoutOption[] options){if(F)UiFlow.Label(texture,null);else NativeLayout.Label(texture,options);}
        public static void Label(Texture texture,GUIStyle style,params GUILayoutOption[] options){if(F)UiFlow.Label(texture,style);else NativeLayout.Label(texture,style,options);}
        public static float HorizontalSlider(float value,float left,float right,params GUILayoutOption[] options){float result=F?UiFlow.HorizontalSlider(value,left,right,null,null):NativeLayout.HorizontalSlider(value,left,right,options);UiExplanations.HintLastControl();if(OptionHighlight.On)OptionHighlight.Track();return result;}
        public static float HorizontalSlider(float value,float left,float right,GUIStyle slider,GUIStyle thumb,params GUILayoutOption[] options){float result=F?UiFlow.HorizontalSlider(value,left,right,slider,thumb):NativeLayout.HorizontalSlider(value,left,right,slider,thumb,options);UiExplanations.HintLastControl();if(OptionHighlight.On)OptionHighlight.Track();return result;}
        public static string TextField(string text,params GUILayoutOption[] options){string result=F?UiFlow.TextField(text,0,null):NativeLayout.TextField(text,options);UiExplanations.HintLastControl();if(OptionHighlight.On)OptionHighlight.Track();return result;}
        public static string TextField(string text,int max,params GUILayoutOption[] options){string result=F?UiFlow.TextField(text,max,null):NativeLayout.TextField(text,max,options);UiExplanations.HintLastControl();if(OptionHighlight.On)OptionHighlight.Track();return result;}
        public static string TextField(string text,GUIStyle style,params GUILayoutOption[] options){string result=F?UiFlow.TextField(text,0,style):NativeLayout.TextField(text,style,options);UiExplanations.HintLastControl();if(OptionHighlight.On)OptionHighlight.Track();return result;}
        public static string TextField(string text,int max,GUIStyle style,params GUILayoutOption[] options){string result=F?UiFlow.TextField(text,max,style):NativeLayout.TextField(text,max,style,options);UiExplanations.HintLastControl();if(OptionHighlight.On)OptionHighlight.Track();return result;}
        public static int Toolbar(int selected,string[] texts,params GUILayoutOption[] options){int picked=F?UiFlow.Toolbar(selected,C(texts),null,options):NativeLayout.Toolbar(selected,C(texts),options);if(OptionHighlight.On)OptionHighlight.Choices(C(texts));return picked;}
        public static int Toolbar(int selected,string[] texts,GUIStyle style,params GUILayoutOption[] options){int picked=F?UiFlow.Toolbar(selected,C(texts),style,options):NativeLayout.Toolbar(selected,C(texts),style,options);if(OptionHighlight.On)OptionHighlight.Choices(C(texts));return picked;}
        public static int Toolbar(int selected,GUIContent[] texts,params GUILayoutOption[] options)
        {
            GUIContent[] choices=C(texts);int result=F?UiFlow.Toolbar(selected,choices,null,options):NativeLayout.Toolbar(selected,choices,options);
            UiExplanations.HintToolbar(choices);if(OptionHighlight.On)OptionHighlight.Choices(choices);return result;
        }
        public static int Toolbar(int selected,GUIContent[] texts,GUIStyle style,params GUILayoutOption[] options){int picked=F?UiFlow.Toolbar(selected,C(texts),style,options):NativeLayout.Toolbar(selected,C(texts),style,options);if(OptionHighlight.On)OptionHighlight.Choices(C(texts));return picked;}
        public static int SelectionGrid(int selected,string[] texts,int columns,params GUILayoutOption[] options){int picked=F?UiFlow.SelectionGrid(selected,C(texts),columns,null):NativeLayout.SelectionGrid(selected,C(texts),columns,options);if(OptionHighlight.On)OptionHighlight.Choices(C(texts));return picked;}
        public static int SelectionGrid(int selected,string[] texts,int columns,GUIStyle style,params GUILayoutOption[] options){int picked=F?UiFlow.SelectionGrid(selected,C(texts),columns,style):NativeLayout.SelectionGrid(selected,C(texts),columns,style,options);if(OptionHighlight.On)OptionHighlight.Choices(C(texts));return picked;}
        public static int SelectionGrid(int selected,GUIContent[] texts,int columns,GUIStyle style,params GUILayoutOption[] options){int picked=F?UiFlow.SelectionGrid(selected,C(texts),columns,style):NativeLayout.SelectionGrid(selected,C(texts),columns,style,options);if(OptionHighlight.On)OptionHighlight.Choices(C(texts));return picked;}
        public static void BeginArea(Rect rect){NativeLayout.BeginArea(rect);}
        public static void BeginArea(Rect rect,GUIStyle style){NativeLayout.BeginArea(rect,style);}
        public static void EndArea(){NativeLayout.EndArea();}
        public static void BeginHorizontal(params GUILayoutOption[] options){if(!F)NativeLayout.BeginHorizontal(options);}
        public static void BeginHorizontal(GUIStyle style,params GUILayoutOption[] options){if(!F)NativeLayout.BeginHorizontal(style,options);}
        public static void EndHorizontal(){if(!F)NativeLayout.EndHorizontal();}
        public static void BeginVertical(params GUILayoutOption[] options){if(!F)NativeLayout.BeginVertical(options);}
        public static void BeginVertical(GUIStyle style,params GUILayoutOption[] options){if(!F)NativeLayout.BeginVertical(style,options);}
        public static void EndVertical(){if(!F)NativeLayout.EndVertical();}
        public static Vector2 BeginScrollView(Vector2 scroll,params GUILayoutOption[] options){return F?scroll:NativeLayout.BeginScrollView(scroll,options);}
        public static Vector2 BeginScrollView(Vector2 scroll,bool horizontal,bool vertical,params GUILayoutOption[] options){return F?scroll:NativeLayout.BeginScrollView(scroll,horizontal,vertical,options);}
        public static void EndScrollView(){if(!F)NativeLayout.EndScrollView();}
        public static void Space(float pixels){if(!F)NativeLayout.Space(pixels);}
        public static void FlexibleSpace(){if(!F)NativeLayout.FlexibleSpace();}
        // Pieces that reserve their own drawing space use these instead of GUILayoutUtility.
        public static Rect GetRect(float width,float height,params GUILayoutOption[] options){return F?UiFlow.GetRect(width,height):GUILayoutUtility.GetRect(width,height,options);}
        public static Rect GetLastRect(){return F?UiFlow.LastRect:GUILayoutUtility.GetLastRect();}
        public static GUILayoutOption Width(float value){return NativeLayout.Width(value);}
        public static GUILayoutOption Height(float value){return NativeLayout.Height(value);}
        public static GUILayoutOption MinWidth(float value){return NativeLayout.MinWidth(value);}
        public static GUILayoutOption MinHeight(float value){return NativeLayout.MinHeight(value);}
        public static GUILayoutOption MaxWidth(float value){return NativeLayout.MaxWidth(value);}
        public static GUILayoutOption MaxHeight(float value){return NativeLayout.MaxHeight(value);}
        public static GUILayoutOption ExpandWidth(bool value){return NativeLayout.ExpandWidth(value);}
        public static GUILayoutOption ExpandHeight(bool value){return NativeLayout.ExpandHeight(value);}
    }
}
