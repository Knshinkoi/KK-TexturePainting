using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using KKAPI.Maker;
using KKAPI.Studio;
using Studio;
using UnityEngine;

namespace ClothingFitPreview
{
    [BepInPlugin("codex.koikatsu.texturepainting","Texture Painting","0.50.297")]
    [BepInIncompatibility("codex.koikatsu.clothingfitpreview")]
    [BepInDependency("marco.kkapi",BepInDependency.DependencyFlags.HardDependency)]
    [BepInProcess(PaintGameTarget.Maker)]
    [BepInProcess("CharaStudio")]
    public sealed partial class Plugin:BaseUnityPlugin
    {
        internal const string DisplayTitle="Texture Painting 0.50.297";
        private const string InitialMessage="Choose a character or Studio item, then create or open a texture painting project.";
        // Existing hover descriptions use section 5 for Texture Painting.
        private const int PaintingExplanations = 5;
        private ConfigEntry<KeyboardShortcut> shortcut;
        private ConfigEntry<bool> solidUI, blockOtherShortcuts;
        private bool enableExplanations=true,showLatestEvent;
        private bool PaintConfirmationPending {get{return visible && texturePainting!=null && texturePainting.HasPendingConfirmation;}}
        private UiTheme theme;
        private bool visible,windowDrag,resizing;
        private UiInputShield inputShield;
        private Rect customSlotsWindow, attachedChecklist, paintToolbar, paintToolbarPopup, floatingPaintTools, floatingLayers, referenceWindow;
        private Rect window;
        private bool windowInitialized;
        private bool minimized,toggleMinimizeRequested,closeRequested;
        private Rect expandedWindow;
        private Vector2 resizeMouse,resizeSize;
        private int resizeControl;
        private SelectionHighlight highlight;
        private readonly List<Renderer> highlightWanted=new List<Renderer>();
        private readonly Dictionary<Renderer,List<int>> highlightSlots=new Dictionary<Renderer,List<int>>(); // By Claude (0.50.116)
        private Vector2 scroll,eventScroll;
        private string status=InitialMessage;
        private EditorContext editorContext;
        private void OnEnable()
        {
            if(editorContext==null)editorContext=new EditorContext(ExitEditor);
        }
        // BepInEx log for diagnostics from shared painting services.
        internal static BepInEx.Logging.ManualLogSource Log;
        private void Awake()
        {
            Log=Logger;
            PaintingSettingsMigration.Initialize(Config, Logger);
            KKAPI.Chara.CharacterApi.RegisterExtraBehaviour<ClothingUvController>(ClothingUvController.DataId);
            ColorPreferences.Initialize(Config);
            CustomSlotNames.Initialize(Config); // By Claude (0.50.183)
            PluginOutputPaths.Initialize(Config);
            PaintMemoryPreferences.Initialize(Config);
            PaintEdgePreferences.Initialize(Config); // By Claude (0.43.34)
            PathListPreferences.Initialize(Config); // By Claude (0.50.285)
            StartingTemplates.Initialize(Config); // By Claude (0.50.290)
            RainbowPreferences.Initialize(Config); // By Claude (0.50.155)
            LiningPreferences.Initialize(Config);
            PenPressure.Initialize(Config); // By Claude (0.43.22)
            BrushFalloff.Initialize(Config); // By Claude (0.50.277)
            PaintBlockPreferences.Initialize(Config); // By Claude (0.50.278)
            PaintToolbar.Initialize(Config); // By Claude (0.43.27)
            ReferenceOverlay.Initialize(Config); // By Claude (0.50.24)
            PaintUndoShortcut.Preference=Config.Bind("General","AlternativeUndoShortcut",false,"Use Ctrl + Left Shift for painter Undo.");
            shortcut=Config.Bind("General","ToggleWindow",new KeyboardShortcut(KeyCode.F10,KeyCode.LeftControl,KeyCode.LeftShift),"Open or close the texture painting window.");
            solidUI=Config.Bind("Appearance","SolidUI",false,"Use an opaque panel background. Text and controls remain readable in either mode.");
            InitializeWindowScale();

            blockOtherShortcuts=Config.Bind("General","HoldBackOtherPluginShortcuts",true,
                "While the Texture Painting window is open, reserve the painting shortcuts for this window.");
            OtherPluginShortcutGuard.Install();
            if(OtherPluginShortcutGuard.Problem!=null)Logger.LogWarning("Texture Painting could not reserve its shortcuts: "+OtherPluginShortcutGuard.Problem);
            Logger.LogInfo(DisplayTitle+" ready: "+shortcut.Value+".");
        }

        private void Update()
        {
            Try(ColorPreferences.Tick);
            if(editorContext==null||!editorContext.Refresh())return;
            PaintUndoShortcut.Tick(visible && !minimized && texturePainting != null && texturePainting.InProjectWork && !PaintConfirmationPending && Application.isFocused);
            Try(TickTexturePainting);
            if(!PaintConfirmationPending && shortcut.Value.IsDown())
            {
                if(visible)ClosePanel();
                else visible=true;
            }
            OtherPluginShortcutGuard.Enabled=blockOtherShortcuts.Value;
            OtherPluginShortcutGuard.WindowOpen=visible;
            ReferenceOverlay.Tick();
            if(!visible){CameraInputGuard.Release(this);return;}
            var mouse=new Vector2(Input.mousePosition.x,Screen.height-Input.mousePosition.y);
            bool down=Input.GetMouseButton(0)||Input.GetMouseButton(1)||Input.GetMouseButton(2);
            bool overPanel=WindowOnScreen.Contains(mouse)||customSlotsWindow.Contains(mouse)||OptionFinderRect.Contains(mouse)||attachedChecklist.Contains(mouse)||paintToolbar.Contains(mouse)||paintToolbarPopup.Contains(mouse)||floatingPaintTools.Contains(mouse)||floatingLayers.Contains(mouse)||referenceWindow.Contains(mouse)||
                (texturePainting != null && texturePainting.QuickColorBounds.Contains(mouse));
            bool floatingDrag=texturePainting!=null && (texturePainting.FloatingPointerActive || texturePainting.FloatingLayersPointerActive) || ReferenceOverlay.Dragging;
            if(overPanel&&down)windowDrag=true;
            if(!down&&!resizing)windowDrag=false;
            CameraInputGuard.Set(this,PaintConfirmationPending||overPanel||windowDrag||resizing||floatingDrag);CameraInputGuard.Refresh();
            SyncInputShield();
            if(PaintConfirmationPending)return;
            SyncHighlight();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) PaintUndoShortcut.Reset();
            if (!focused && texturePainting != null) texturePainting.CancelBrushBoxPress();
        }

        private void ClosePanel()
        {
            if (PaintConfirmationPending) { closeRequested = false; return; }
            visible=false; PaintUndoShortcut.Reset();
            if(texturePainting!=null)texturePainting.SetWindowActive(false);
            CameraInputGuard.Release(this);
            if(texturePainting!=null){texturePainting.FinishFloatingPointer();texturePainting.FinishFloatingLayersPointer();}
            ReferenceOverlay.FinishPointer();
            Try(StopTexturePainting);
            OtherPluginShortcutGuard.WindowOpen=false;
            closeRequested=toggleMinimizeRequested=false;
            FinishMainResize();FinishScaledTitleDrag();windowDrag=false;
            DisposeHighlight();DisposeInputShield();
        }

        private void OnDisable()
        {
            CleanupEditorResource(ColorPreferences.Flush);
            if(editorContext!=null){editorContext.Dispose();editorContext=null;}
            ExitEditor();
        }
        private void ExitEditor()
        {
            visible=false; PaintUndoShortcut.Reset();
            OtherPluginShortcutGuard.WindowOpen=false;
            closeRequested=toggleMinimizeRequested=false;
            CleanupEditorResource(ReferenceOverlay.FinishPointer);
            // Disposing the panel schedules GPU releases. Its render coroutine
            // must finish the queued releases even when leaving Maker or Studio.
            CleanupEditorResource(DisposeTexturePainting);
            CleanupEditorResource(DisposeHighlight);
            CleanupEditorResource(DisposeTheme);
            CleanupEditorResource(DisposeInputShield);
            CleanupEditorResource(()=>CameraInputGuard.Release(this));
            FinishMainResize();FinishScaledTitleDrag();windowDrag=false;
            status=InitialMessage;
        }
        private void CleanupEditorResource(Action action)
        {
            try{action();}catch(Exception ex){Logger.LogError(ex);}
        }
        private void OnDestroy(){CleanupEditorResource(ColorPreferences.Flush);CleanupEditorResource(ReferenceOverlay.Dispose);OnDisable();CleanupEditorResource(ToolCursorBadge.ReleaseAll);}
        private static ChaControl Character(out OCIItem item)
        {
            item = null;
            if (StudioAPI.InsideStudio)
            {
                if (!StudioAPI.StudioLoaded) return null;
                ObjectCtrlInfo only = null;
                OCIChar actor = null;
                int count = 0, actors = 0;
                foreach (var entry in StudioAPI.GetSelectedObjects())
                {
                    only = entry;
                    count++;
                    if (entry is OCIChar) { actor = (OCIChar)entry; actors++; }
                }
                // Preserve the existing character selection rule. An item must be selected on its own.
                if (actors == 1) return actor.charInfo;
                if (count == 1) item = only as OCIItem;
                return null;
            }
            return MakerAPI.InsideAndLoaded?MakerAPI.GetCharacterControl():null;
        }
        private void OnGUI()
        {
            if(texturePainting!=null)
                texturePainting.ReleaseInactiveGarmentPan(visible && !minimized && texturePainting.InProjectWork && !PaintConfirmationPending);
            if(editorContext==null||!editorContext.Refresh())return;
            if(!visible)return;
            InitializeWindow();ClampWindow();
            // By Claude (0.43.27): decide the Paint toolbar's rows once per frame, before any window.
            if(texturePainting!=null && Event.current.type==EventType.Layout)
            {
                // By Claude (0.50.283): Find an option. Sections and windows open here, before anything is drawn.
                texturePainting.UpdateOptionFinder(theme,!minimized);
                if(texturePainting.OptionNeedsMainWindow){texturePainting.OptionNeedsMainWindow=false;if(minimized)SetMinimized(false);}
                texturePainting.UpdatePaintToolbarFrame(true,Screen.width,Screen.height);
                Rect main = WindowOnScreen;
                texturePainting.UpdateFloatingToolsFrame(true,main.x,main.y,main.width); // By Claude (0.45.0)
                texturePainting.UpdateFloatingLayersFrame(true,main.x,main.y,main.width); // By Claude (0.50.20)
            }
            if(texturePainting!=null)texturePainting.HandleToolbarPopupClick(); // By Claude (0.43.30)
            if(texturePainting!=null)texturePainting.HandleOptionFinderClick(); // By Claude (0.50.283)
            ColorWheelPicker.HandleGlobalDismissal();
            if (!PaintConfirmationPending)
            {
                HandleResize();
                HandleScaledTitleDrag();
            }
            else { FinishMainResize(); FinishScaledTitleDrag(); }
            if(theme==null) theme=new UiTheme(GUI.skin,3);
            SyncInputShield();
            GUISkin previousSkin=GUI.skin;bool previousEnabled=GUI.enabled;
            Color previousColor=GUI.color,previousBackground=GUI.backgroundColor,previousContent=GUI.contentColor;
            bool hadConfirmation=PaintConfirmationPending;
            try
            {
                // By Claude (0.43.27, 0.43.30): the Paint toolbar and its drop-down panel show explanations too.
                bool overPopup=paintToolbarPopup.Contains(Event.current.mousePosition);
                bool overFloating=floatingPaintTools.Contains(Event.current.mousePosition); // By Claude (0.45.0)
                bool overLayers=floatingLayers.Contains(Event.current.mousePosition); // By Claude (0.50.20)
                bool overReference=referenceWindow.Contains(Event.current.mousePosition)&&!WindowOnScreen.Contains(Event.current.mousePosition); // By Claude (0.50.24)
                bool overToolbar=overPopup||overFloating||overLayers||overReference||paintToolbar.Contains(Event.current.mousePosition);
                UiExplanations.BeginFrame(enableExplanations,(minimized&&!overToolbar)||hadConfirmation||windowDrag||resizing,PaintingExplanations,
                    overPopup?paintToolbarPopup:overFloating?floatingPaintTools:overLayers?floatingLayers:overReference?referenceWindow:overToolbar?paintToolbar:customSlotsWindow.Contains(Event.current.mousePosition)?customSlotsWindow:attachedChecklist.Contains(Event.current.mousePosition)?attachedChecklist:WindowOnScreen);
                // ModalWindow owns mouse/keyboard routing. Never rewrite a
                // press/release to Ignore: Unity can cancel the modal button's
                // active control while processing another window that way.
                GUI.enabled=previousEnabled&&!hadConfirmation;
                GUI.color=GUI.backgroundColor=GUI.contentColor=Color.white;
                GUI.skin=theme.Skin;
                EditingUi.SetVisibilitySelectionStyle(theme.PendingButton);
                bool referenceActive=texturePainting!=null && texturePainting.InProjectWork && !closeRequested; // By Claude (0.50.24)
                ReferenceOverlay.DrawBehind(referenceActive);
                ReferenceOverlay.DrawWindow(theme,referenceActive,!PaintConfirmationPending);
                DrawMainWindow();
                SyncInputShield();
                if(attachedChecklist.width>0 && !closeRequested && !toggleMinimizeRequested)
                    texturePainting.DrawChecklistWindow(theme,!PaintConfirmationPending);
                if(paintToolbar.width>0 && !closeRequested && !toggleMinimizeRequested && texturePainting!=null)
                {
                    texturePainting.DrawPaintToolbar(theme,paintToolbar,!PaintConfirmationPending);
                    texturePainting.DrawPaintToolbarExplanation(theme);
                }
                if(floatingPaintTools.width>0 && !closeRequested && !toggleMinimizeRequested && texturePainting!=null)
                    texturePainting.DrawFloatingTools(theme,floatingPaintTools,!PaintConfirmationPending); // By Claude (0.45.0)
                if(floatingLayers.width>0 && !closeRequested && !toggleMinimizeRequested && texturePainting!=null)
                    texturePainting.DrawFloatingLayers(theme,floatingLayers,!PaintConfirmationPending); // By Claude (0.50.20)
                if(customSlotsWindow.width>0 && !closeRequested && !toggleMinimizeRequested)
                    texturePainting.DrawCustomSlotWindow(theme,!PaintConfirmationPending);
                GUI.enabled=previousEnabled;
                if(texturePainting!=null && !closeRequested && !toggleMinimizeRequested && !hadConfirmation)texturePainting.DrawOptionFinder(theme); // By Claude (0.50.283)
                if (texturePainting != null) texturePainting.DrawQuickColor(theme, !hadConfirmation && !closeRequested);
                if (texturePainting != null && !minimized) texturePainting.DrawLayerSwitchToast(theme); // By Claude (0.50.109): F / V layer name
                if(texturePainting!=null && texturePainting.BorderEditorOpen)
                    texturePainting.DrawBorderEditor(theme,enableExplanations);
                else if(texturePainting!=null && texturePainting.BrushEditorOpen)
                {
                    texturePainting.DrawBrushEditor(theme,enableExplanations);
                }
                else if(PaintConfirmationPending)texturePainting.DrawConfirmation(theme,enableExplanations);
            }
            finally
            {
                GUI.skin=previousSkin;GUI.enabled=previousEnabled;
                GUI.color=previousColor;GUI.backgroundColor=previousBackground;GUI.contentColor=previousContent;
            }
            if(hadConfirmation||PaintConfirmationPending)
            {
                SyncInputShield();
                UiInputShield.ConsumeWindowPointerEvent(new Rect(0,0,Screen.width,Screen.height),true);
                return;
            }
            // Defer closing until GUI.Window has finished its layout. Return
            // before any model input can process the click that closed it.
            if(closeRequested){ClosePanel();return;}
            if(toggleMinimizeRequested){toggleMinimizeRequested=false;SetMinimized(!minimized);return;}
            if(resetWindowScaleRequested){ResetMainWindowScale();return;}
            Rect screenWindow = WindowOnScreen;
            if(texturePainting!=null&&texturePainting.InProjectWork)
            {
                try{texturePainting.HandleInput(screenWindow,windowDrag||resizing||texturePainting.FloatingPointerActive||texturePainting.FloatingLayersPointerActive||ReferenceOverlay.Dragging);texturePainting.DrawOverlay(screenWindow);}
                catch(Exception ex){StopTexturePainting();status="Texture painting paused: "+ex.Message;}
            }
            SyncInputShield();
            UiInputShield.ConsumeWindowPointerEvent(screenWindow,windowDrag||resizing);
            if(customSlotsWindow.width>0)UiInputShield.ConsumeWindowPointerEvent(customSlotsWindow,false);
            if(OptionFinderRect.width>0)UiInputShield.ConsumeWindowPointerEvent(OptionFinderRect,false); // By Claude (0.50.283)
            if(attachedChecklist.width>0)UiInputShield.ConsumeWindowPointerEvent(attachedChecklist,false);
            if(paintToolbar.width>0)UiInputShield.ConsumeWindowPointerEvent(paintToolbar,false);
            if(paintToolbarPopup.width>0)UiInputShield.ConsumeWindowPointerEvent(paintToolbarPopup,false);
            if(floatingPaintTools.width>0)UiInputShield.ConsumeWindowPointerEvent(floatingPaintTools,texturePainting!=null&&texturePainting.FloatingPointerActive);
            if(floatingLayers.width>0)UiInputShield.ConsumeWindowPointerEvent(floatingLayers,texturePainting!=null&&texturePainting.FloatingLayersPointerActive); // By Claude (0.50.20)
            if(texturePainting!=null && texturePainting.QuickColorBounds.width>0)
                UiInputShield.ConsumeWindowPointerEvent(texturePainting.QuickColorBounds,false);
            if(referenceWindow.width>0)UiInputShield.ConsumeWindowPointerEvent(referenceWindow,ReferenceOverlay.Dragging); // By Claude (0.50.24)
        }
        private Rect OptionFinderRect{get{return texturePainting!=null?texturePainting.OptionFinderBounds:new Rect();}} // By Claude (0.50.283)
        private void Draw(int id)
        {
            OptionHighlight.At(OptionPlace.Window); // By Claude (0.50.283)
            if(GUI.Button(new Rect(window.width-70,2,30,20),UiExplanations.Content(new GUIContent("—","Minimize the window. If editing is on, you can keep working on the model. Hold Left Alt to move the camera."))))toggleMinimizeRequested=true;
            if(GUI.Button(new Rect(window.width-36,2,30,20),UiExplanations.Content(new GUIContent("X","Close the painting window and stop mouse editing. Save your project before changing characters."))))closeRequested=true;
            GUILayout.BeginArea(new Rect(12,26,window.width-24,window.height-50));
            EnsureTexturePaintingPanel();
            if (texturePainting.DrawProjectNavigation(theme)) scroll = Vector2.zero;
            GUILayout.BeginHorizontal();
            bool opaque=GUILayout.Toggle(solidUI.Value,"Solid background",GUILayout.ExpandWidth(false));
            if(opaque!=solidUI.Value)solidUI.Value=opaque;
            if(window.width<650){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
            enableExplanations=GUILayout.Toggle(enableExplanations,new GUIContent("Enable explanations","Show a short explanation when you rest the pointer over a control."),GUILayout.ExpandWidth(false));
            showLatestEvent=GUILayout.Toggle(showLatestEvent,new GUIContent("Show latest event","Show the latest message and its copy button below. Turn off to give the tools more room."),GUILayout.ExpandWidth(false));
            if (texturePainting != null && texturePainting.InProjectWork)
                texturePainting.ShowUndoHistory = GUILayout.Toggle(texturePainting.ShowUndoHistory,
                    new GUIContent("Show undo history", "Show recent texture edits and redo steps below the painting Undo and Redo controls."), GUILayout.ExpandWidth(false));
            if(window.width<970){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
            // By Claude (0.50.283): the search box fills the rest of the camera line, above the part that scrolls.
            Rect searchBox=texturePainting.DrawOptionSearchBox(theme);
            texturePainting.PlaceOptionSearchBox(WindowScaleMath.LocalToScreenRect(window,new Rect(searchBox.x+12,searchBox.y+26,searchBox.width,searchBox.height),windowScale));
            GUILayout.Space(8);DrawCameraStatus();GUILayout.EndHorizontal();
            if(texturePainting!=null)texturePainting.CancelInspectionAnchorForScroll();
            scroll=GUILayout.BeginScrollView(scroll,false,true); // UI fix: always show the vertical bar so the panel width never changes
            OptionHighlight.BeginScroll(); // By Claude (0.50.283)
            DrawTexturePainting();
            if(texturePainting!=null)texturePainting.DrawInspectionScrollEnd();
            GUILayout.EndScrollView();
            if(texturePainting!=null && Event.current.type==EventType.Repaint)
                texturePainting.SetInspectionScrollBounds(GUILayoutUtility.GetLastRect(),ref scroll);
            ColorWheelPicker.SetHostClip(GUILayoutUtility.GetLastRect());
            OptionHighlight.EndScroll(ref scroll,Event.current.type==EventType.Repaint?GUILayoutUtility.GetLastRect().height:0f);OptionHighlight.At(OptionPlace.Window); // By Claude (0.50.283)
            if(texturePainting!=null)texturePainting.DrawPaintProgress(theme,!PaintConfirmationPending);
            if(showLatestEvent)DrawEvents();
            GUILayout.EndArea();
            if(texturePainting!=null)texturePainting.DrawProjectDragGhost(theme,new Rect(0,0,window.width,window.height)); // By Claude (0.50.96): drag card on top
            if(texturePainting!=null)texturePainting.DrawInventoryHoverPreview(theme,new Rect(0,0,window.width,window.height)); // By Claude (0.50.152)
            DrawScaleControls();
            if(windowScale==1f&&!resizing)GUI.DragWindow(new Rect(0,0,window.width-74,22));
            var pointer=new Vector2(Input.mousePosition.x,Screen.height-Input.mousePosition.y);
            if(!attachedChecklist.Contains(pointer) && !customSlotsWindow.Contains(pointer) && !OptionFinderRect.Contains(pointer))
                UiExplanations.DrawPopup(new Rect(0,0,window.width,window.height),theme);
        }
        private GUIStyle cameraStatusStyle;
        private void DrawCameraStatus()
        {
            bool blocked=CameraStatus.IsLocked(CameraInputGuard.OwnerCount,CameraInputGuard.HasOwner(this),PaintConfirmationPending);
            string text=CameraStatus.Text(blocked);
            if(cameraStatusStyle==null)cameraStatusStyle=new GUIStyle(GUI.skin.label){fontStyle=FontStyle.Bold};
            cameraStatusStyle.fontSize=GUI.skin.label.fontSize;
            Color previous=GUI.contentColor;bool allowed=GUI.enabled;
            GUI.enabled=true;
            GUI.contentColor=blocked?new Color(.91f,.70f,.36f):new Color(.42f,.88f,.62f);
            GUILayout.Label(new GUIContent(text,"Shows whether the painting tools allow camera movement. While editing, hold Left Alt and use the game's usual camera controls; release it to edit again. A small camera symbol beside the pointer appears while Alt is held in the game view during editing. Use the camera outside this window. This indicator ignores ordinary window hover; open dialogs still need to be closed first. Other game menus or plugins can also block the camera."),cameraStatusStyle,GUILayout.ExpandWidth(false));
            GUI.contentColor=previous;GUI.enabled=allowed;
        }
        private GUIStyle minimizedEditingStyle;
        private void DrawMinimized(int id)
        {
            GUI.enabled=true;
            GUI.Label(new Rect(8,2,window.width-132,22),"Texture Painting",theme.Heading);
            // By Claude (0.43.20): texture editing keeps working while minimized; say so.
            if(texturePainting!=null && texturePainting.IsEditing)
            {
                if(minimizedEditingStyle==null||minimizedEditingStyle.font!=theme.Heading.font)
                {
                    minimizedEditingStyle=new GUIStyle(theme.Heading){alignment=TextAnchor.MiddleRight};
                    minimizedEditingStyle.normal.textColor=minimizedEditingStyle.hover.textColor=new Color(.38f,.9f,.47f,1f);
                }
                GUI.Label(new Rect(8,2,window.width-132,22),new GUIContent("Editing on","Texture editing is still on. Painting on the model keeps working while this window is minimized."),minimizedEditingStyle);
            }
            if(GUI.Button(new Rect(window.width-118,2,76,22),UiExplanations.Content("Restore")))toggleMinimizeRequested=true;
            if(GUI.Button(new Rect(window.width-36,2,30,22),UiExplanations.Content(new GUIContent("X","Close the painting window and stop mouse editing. Save your project before changing characters."))))closeRequested=true;
            if(windowScale==1f)GUI.DragWindow(new Rect(0,0,window.width-124,24));
        }
        private void SetMinimized(bool value)
        {
            if(minimized==value)return;
            if(value && texturePainting!=null)texturePainting.MinimizeWorkWindow();
            if(value){expandedWindow=window;window=new Rect(window.x,window.y,360,28);}
            else{expandedWindow.x=window.x;expandedWindow.y=window.y;window=expandedWindow;}
            minimized=value;FinishMainResize();FinishScaledTitleDrag();windowDrag=false;
            ClampWindow();CameraInputGuard.Release(this);SyncInputShield();
        }
        private void DrawEvents()
        {
            GUILayout.Space(6);GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.BeginHorizontal();GUILayout.Label("Latest event",theme.Heading);
            if(GUILayout.Button(new GUIContent("Copy message","Copy the latest message and this painting edition's version so you can share an issue report."),GUILayout.Width(145)))GUIUtility.systemCopyBuffer=DisplayTitle+"\n"+status;
            GUILayout.EndHorizontal();
            eventScroll=GUILayout.BeginScrollView(eventScroll,GUILayout.Height(140));GUILayout.Label(status);GUILayout.EndScrollView();
            GUILayout.EndVertical();
        }
        private int layoutScreenWidth, layoutScreenHeight;
        private void InitializeWindow()
        {
            int w=Screen.width,h=Screen.height;
            if(w<=0 || h<=0)return;
            if(windowInitialized && layoutScreenWidth>0 && layoutScreenHeight>0)
            {
                if(w==layoutScreenWidth && h==layoutScreenHeight)return;
                float sx=(float)w/layoutScreenWidth, sy=(float)h/layoutScreenHeight;
                window.x*=sx; window.y*=sy;
                if (windowScale == 1f && !proportionalResize.Value)
                {
                    if(minimized){expandedWindow.width*=sx;expandedWindow.height*=sy;}
                    else{window.width*=sx;window.height*=sy;}
                }
                layoutScreenWidth=w;layoutScreenHeight=h;
                FinishMainResize();FinishScaledTitleDrag();
                return;
            }
            layoutScreenWidth=w;layoutScreenHeight=h;
            // Match the roomy floating layout; keep later user sizing on reopen.
            window=new Rect(Screen.width*.016f,Screen.height*.05f,Screen.width*.36f,Screen.height*.92f);
            windowInitialized=true;
        }
        private void ClampWindow()
        {
            if(minimized)window.height=28;
            window=WindowScaleMath.Clamp(window,MainScreenSize,windowScale,minimized);
        }
        private void SyncHighlight()
        {
            if(!visible){DisposeHighlight();return;}
            if(minimized){SyncMinimizedHighlight();return;} // By Claude (0.50.117)
            highlightWanted.Clear();
            highlightSlots.Clear();
            float highlightStrength=1f;
            int highlightSlot=-1;
            var highlightTint=HighlightTint.Point; // By Claude (0.50.150)
            if(texturePainting!=null && !PaintConfirmationPending)
            {
                Renderer helperMesh;
                var helperPointer=new Vector2(Input.mousePosition.x,Screen.height-Input.mousePosition.y);
                if(!windowDrag && !resizing && texturePainting.TryGetChecklistHover(helperPointer,out helperMesh,out highlightSlot))
                {
                    highlightWanted.Add(helperMesh);
                    highlightTint=highlightSlot>=0?HighlightTint.Material:HighlightTint.Mesh; // By Claude (0.50.150)
                }
                else if(texturePainting.InProjectWork)
                {
                    var mouse=new Vector2(Input.mousePosition.x,Screen.height-Input.mousePosition.y);
                    if(!windowDrag && !resizing && WindowOnScreen.Contains(mouse))
                    {
                        texturePainting.CollectWorkHover(mouse,highlightWanted,out highlightSlot);
                        // By Claude (0.50.150): blue for a mesh row, lavender for a material row, green for whole items.
                        if(highlightWanted.Count>0 && !texturePainting.WorkHoverWholeItem)
                            highlightTint=highlightSlot>=0?HighlightTint.Material:HighlightTint.Mesh;
                    }
                    // By Claude (0.50.116): the layer stack header's 1-second light, when no list row is pointed at.
                    if(highlightWanted.Count==0)texturePainting.CollectStackFlash(highlightWanted,highlightSlots,out highlightStrength);
                    if(highlightSlots.Count==0)highlightStrength=1f;
                }
                else
                {
                    Renderer accessory=texturePainting.HoveredProjectAccessory;
                    if(accessory && accessory.enabled && accessory.gameObject.activeInHierarchy)highlightWanted.Add(accessory);
                }
            }
            else{DisposeHighlight();return;}
            if(highlightWanted.Count==0){DisposeHighlight();return;}
            // By Claude (0.50.149): only the stack flash fills highlightSlots; it is drawn orange.
            if(highlightSlots.Count>0)highlightTint=HighlightTint.StackFlash;
            try{if(highlight==null)highlight=new SelectionHighlight();highlight.Set(highlightWanted,highlightSlot,highlightSlots.Count>0?highlightSlots:null,highlightStrength,highlightTint);}
            catch(Exception ex){DisposeHighlight();status="Selection highlighting unavailable: "+ex.Message;if(texturePainting!=null)texturePainting.StopProjectHighlight();}
        }
        // By Claude (0.50.117): a detached Layers window stays open while this window is minimized,
        // so its layer stack header keeps lighting the model.
        private void SyncMinimizedHighlight()
        {
            highlightWanted.Clear();
            highlightSlots.Clear();
            float strength=1f;
            if(texturePainting!=null && !PaintConfirmationPending && texturePainting.InProjectWork && floatingLayers.width>0)
                texturePainting.CollectStackFlash(highlightWanted,highlightSlots,out strength);
            if(highlightWanted.Count==0){DisposeHighlight();return;}
            try{if(highlight==null)highlight=new SelectionHighlight();highlight.Set(highlightWanted,-1,highlightSlots,strength,HighlightTint.StackFlash);} // By Claude (0.50.149): orange
            catch(Exception ex){DisposeHighlight();status="Selection highlighting unavailable: "+ex.Message;texturePainting.StopProjectHighlight();}
        }
        private void DisposeHighlight(){highlightWanted.Clear();var old=highlight;highlight=null;if(old!=null)old.Dispose();}
        private void SyncInputShield()
        {
            if(!visible)
            {
                customSlotsWindow=attachedChecklist=paintToolbar=paintToolbarPopup=floatingPaintTools=floatingLayers=referenceWindow=new Rect();if(texturePainting!=null)texturePainting.customSlotBounds=texturePainting.checklistBounds=texturePainting.toolbarBounds=texturePainting.toolbarPopupBounds=texturePainting.floatingToolsBounds=texturePainting.floatingLayersBounds=paintToolbar;
                DisposeInputShield();return;
            }
            if(inputShield==null)inputShield=new UiInputShield();
            attachedChecklist=!minimized && texturePainting!=null && texturePainting.WantsChecklist
                ?texturePainting.ChecklistDockBounds(WindowOnScreen,Screen.width,Screen.height):new Rect();
            if(texturePainting!=null)texturePainting.checklistBounds=attachedChecklist;
            // By Claude (0.43.27): the detached Paint toolbar, when shown.
            paintToolbar=texturePainting!=null && texturePainting.PaintToolbarVisible
                ?texturePainting.PaintToolbarRect(Screen.width,Screen.height):new Rect();
            if(texturePainting!=null)texturePainting.toolbarBounds=paintToolbar;
            // By Claude (0.43.30): the toolbar's drop-down panel (color, brushes, layers).
            paintToolbarPopup=paintToolbar.width>0 && texturePainting!=null?texturePainting.toolbarPopupBounds:new Rect();
            // By Claude (0.45.0): the floating Paint tools window.
            floatingPaintTools=texturePainting!=null && texturePainting.FloatingToolsVisible
                ?texturePainting.FloatingToolsRect(Screen.width,Screen.height):new Rect();
            if(texturePainting!=null)texturePainting.floatingToolsBounds=floatingPaintTools;
            // By Claude (0.50.20): the floating Layers window.
            floatingLayers=texturePainting!=null && texturePainting.FloatingLayersVisible
                ?texturePainting.FloatingLayersRect(Screen.width,Screen.height):new Rect();
            if(texturePainting!=null)texturePainting.floatingLayersBounds=floatingLayers;
            // By Claude (0.50.24): the reference picture window, only while unlocked (locked, the pointer passes through it).
            referenceWindow=texturePainting!=null?ReferenceOverlay.InteractiveBounds:new Rect();
            customSlotsWindow=texturePainting!=null && (!minimized || texturePainting.HasDetachedActionSlotList) ? texturePainting.CustomSlotDockBounds(WindowOnScreen) : new Rect();
            if(texturePainting!=null)texturePainting.customSlotBounds=customSlotsWindow;
            inputShield.Sync(PaintConfirmationPending?new Rect(0,0,Screen.width,Screen.height):WindowOnScreen,true,attachedChecklist,paintToolbar,paintToolbarPopup,floatingPaintTools,floatingLayers,referenceWindow,
                texturePainting != null ? texturePainting.QuickColorBounds : new Rect(),customSlotsWindow,OptionFinderRect);
        }
        private void DisposeInputShield(){var old=inputShield;inputShield=null;if(old!=null)old.Dispose();}

        private void DisposeTheme()
        {
            EditingUi.SetVisibilitySelectionStyle(null);
            if(theme!=null){theme.Dispose();theme=null;}
            minimizedEditingStyle=null;
            cameraStatusStyle=null;
        }
        private void Try(Action action){try{action();}catch(Exception ex){status=ex.Message;Logger.LogError(ex);}}
    }
}
