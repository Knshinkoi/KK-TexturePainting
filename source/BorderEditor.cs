using System;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class BorderEditor : IDisposable
    {
        internal readonly BorderCanvas Canvas;
        internal string Name, Error;
        internal int Placement;
        private TextureBrushShape equipped;
        private readonly ColorWheelPicker picker = new ColorWheelPicker();
        private readonly ColorWheelPicker.HostClip host = new ColorWheelPicker.HostClip();
        private Rect window;
        private Vector2 scroll;
        private bool explanations, ready, resizing, custom, presets, compact;
        private Vector2 resizeStart, initialSize;
        private float desiredW=890, desiredH=850;
        private int exit,tab,tool,tip,warpMode,viewMode=1,guideMode=1,background;
        private bool grid, seam, mirrorX, mirrorY, filled, duplicate;
        private Color ink=new Color32(255,141,175,255),guide=new Color32(126,227,255,255),customColor=new Color32(35,48,78,255);
        private float diameter=16, strength=1, softness=.1f,guideOpacity=.65f;
        private string sizeW,sizeH;
        private Action queued;
        private static readonly ToolbarGlyph[] Icons={ToolbarGlyph.Paint,ToolbarGlyph.Eraser,ToolbarGlyph.Straight,
            ToolbarGlyph.PaintCurve,ToolbarGlyph.PaintRectangle,ToolbarGlyph.PaintEllipse,ToolbarGlyph.PaintBrushShape,ToolbarGlyph.Fill,ToolbarGlyph.Select};
        private static readonly int[] Widths={256,512,1024,1024,2048,2048}, Heights={64,128,256,512,512,1024};
        private static readonly Color Pink=new Color32(245,150,194,255),Blue=new Color32(131,217,249,255),Mint=new Color32(114,219,187,255);
        private GUIStyle iconName,caption,smallLabel;
        internal BorderEditor(PatternTile tile,string name,int placement,TextureBrushShape shape)
        {
            Canvas=new BorderCanvas(tile);Name=name;Placement=Mathf.Clamp(placement,0,2);equipped=shape;
            window=new Rect(Mathf.Max(6,(Screen.width-desiredW)*.5f),Mathf.Max(6,(Screen.height-desiredH)*.5f),desiredW,desiredH);
        }
        public void Dispose()
        {
            if(mouse!=0 && GUIUtility.hotControl==mouse)GUIUtility.hotControl=0;
            picker.Dispose();
            if(canvasTexture)UnityEngine.Object.Destroy(canvasTexture);
            if(strip)UnityEngine.Object.Destroy(strip);
            if(checks)UnityEngine.Object.Destroy(checks);
            if(cursorTexture)UnityEngine.Object.Destroy(cursorTexture);
        }
        private void Later(Action action){queued=action;}
        private void Run(Action action)
        {
            Error=null;
            try {action();}
            catch(Exception e){Error=e.Message;}
        }
        internal int Draw(UiTheme theme,bool explain)
        {
            if(Event.current.type==EventType.Layout)
            {
                // Unity can deliver a modal click after ModalWindow has returned.
                // Keep it until the next layout, then consume it once, even if saving fails.
                if(exit!=0){int result=exit;exit=0;return result;}
                if(queued!=null){var action=queued;queued=null;Run(action);}
                window.width=Mathf.Min(desiredW,Screen.width-12);window.height=Mathf.Min(desiredH,Screen.height-12);
                window.x=Mathf.Clamp(window.x,6,Mathf.Max(6,Screen.width-window.width-6));
                window.y=Mathf.Clamp(window.y,6,Mathf.Max(6,Screen.height-window.height-6));
                compact=window.width<800;ready=true;
            }
            if(!ready)return 0;
            explanations=explain;
            theme.PrepareBakeStyles();
            window=GUI.ModalWindow(0x43464244,window,delegate(int id)
            {
                UiExplanations.BeginFrame(explanations,false,5,new Rect(0,0,window.width,window.height),1);
                // Keep hints for disabled and selected controls through the scroll view.
                UiExplanations.BakeControls=true;
                try { using(new ColorWheelPicker.HostScope(host))Window(theme); }
                finally { UiExplanations.BakeControls=false; }
            },"Draw pattern border",theme.SolidWindow);
            return 0;
        }
        private void Window(UiTheme theme)
        {
            Event e=Event.current;
            if(iconName==null)
            {
                iconName=new GUIStyle(theme.Skin.label){alignment=TextAnchor.MiddleCenter,padding=new RectOffset(),fontSize=12,wordWrap=false};
                caption=new GUIStyle(iconName);caption.normal.textColor=Blue;
                smallLabel=new GUIStyle(theme.MeshDetail){alignment=TextAnchor.MiddleLeft,wordWrap=false,clipping=TextClipping.Clip};
            }
            if(mouse==0 && GUIUtility.keyboardControl==0 && !picker.IsOpen)
            {
                if(PaintUndoShortcut.Take(e))Later(delegate{History(false);});
                else if(e.type==EventType.KeyDown && e.control && !e.shift && !e.alt && !e.command && e.keyCode==KeyCode.Y)
                { Later(delegate{History(true);});e.Use(); }
            }
            if(e.shift)BrushWheel(e);
            scroll=GUILayout.BeginScrollView(scroll);
            // Changing the toolbar height during a drag changes the pointer's
            // canvas coordinates. Show transformation controls after release.
            bool transforming=Canvas.Placing && !selectionDrag;
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Pattern name","Name this pattern. If a file already has that name, saving adds a number to keep both."),GUILayout.Width(90));
            Name=GUILayout.TextField(Name,70);
            if(compact){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
            using(new EditingUi.ToolScope(!Canvas.Placing))
                if(GUILayout.Button(new GUIContent("Canvas  "+Canvas.Width+" × "+Canvas.Height+"  ▼","Choose the saved width and height of one repeat. This resizes the artwork. To change only the view, drag the window corner."),GUILayout.Width(167)))
                    Later(delegate{presets=!presets;custom=false;});
            if(Canvas.CanAdjust && GUILayout.Button(new GUIContent("Adjust image","Reopen the image you just placed to move, resize or turn it. You can do this until your next edit."),GUILayout.Width(108)))
                Later(delegate{ForgetShape();Canvas.Adjust();});
            using(new EditingUi.ToolScope(!Canvas.Placing))
                if(GUILayout.Button(new GUIContent("Load image…","Place a transparent PNG or a JPEG on this pattern. Drag to move it and use the handles to resize."),GUILayout.Width(111)))
                    Later(LoadImage);
            using(new EditingUi.ToolScope(Canvas.CanUndo))
                if(GUILayout.Button(new GUIContent("Undo",transforming?"Undo the last change to the image you are placing.":"Undo the last change to this pattern."),GUILayout.Width(64),GUILayout.Height(27)))Later(delegate{History(false);});
            using(new EditingUi.ToolScope(Canvas.CanRedo))
                if(GUILayout.Button(new GUIContent("Redo","Bring back the change you just undid."),GUILayout.Width(64),GUILayout.Height(27)))Later(delegate{History(true);});
            GUILayout.EndHorizontal();
            if(presets && !transforming)DrawPresets();
            if(transforming)TransformControls(theme);
            else
            {
                int choice=GUILayout.Toolbar(tab,Tabs,GUILayout.Height(28));
                if(choice!=tab)Later(delegate{tab=choice;ForgetShape();picker.Close();});
                GUILayout.BeginVertical(theme.MeshPanel);
                if(tab==2)TextControls(theme);
                else
                {
                    if(tab==0)ToolRow(theme);
                    else warpMode=GUILayout.Toolbar(warpMode,WarpNames);
                    DrawingControls(theme);
                }
                GUILayout.EndVertical();
            }
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.BeginHorizontal();
            bool wrap=GUILayout.Toggle(Canvas.Wrap,new GUIContent("Wrap horizontally","Continue a mark past the left or right edge and it appears on the other side. This helps the pattern join smoothly."));
            if(wrap!=Canvas.Wrap){Canvas.Wrap=wrap;if(!wrap){seam=false;ForgetShape();}}
            if(!transforming && tab!=2 && !(tab==0 && tool==8))
            {
                mirrorX=GUILayout.Toggle(mirrorX,new GUIContent("Mirror ↔","Repeat each new mark on the opposite side, reflected left to right."));
                mirrorY=GUILayout.Toggle(mirrorY,new GUIContent("Mirror ↕","Repeat each new mark on the opposite side, reflected top to bottom."));
            }
            grid=GUILayout.Toggle(grid,new GUIContent("Grid","Show lines to help space your marks evenly. These lines stay out of the saved pattern."));
            if(transforming && !compact)GUILayout.Label("Drag to move · Pull handles to resize",theme.MeshDetail);
            GUILayout.FlexibleSpace();
            if(GUILayout.Button(new GUIContent("Centre seam","Show where the two ends meet in the middle so you can paint across the join. This turns on wrapping. Click again to return to the normal view."),seam?theme.BakeSettingOn:theme.BakeSetting,GUILayout.Width(120)))
            {seam=!seam;if(seam)Canvas.Wrap=true;}
            if(!transforming && GUILayout.Button(new GUIContent("Clear","Erase everything on this canvas. Undo brings it back. Saved files stay unchanged."),theme.DangerWrappedButton,GUILayout.Width(70)))Later(delegate{ForgetShape();Canvas.Clear();});
            GUILayout.EndHorizontal();
            DrawCanvas(theme);
            HandleHints();
            GuideControls(theme);
            GUILayout.EndVertical();
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Live border preview",theme.PaintModeHeading(Mint),GUILayout.Width(140));
            viewMode=BorderChoices(viewMode,Views,theme);
            if(compact){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
            int bg=BorderChoices(background,Backgrounds,theme);
            if(bg!=background)Later(delegate{background=bg;picker.Close();});
            GUILayout.EndHorizontal();
            if(background==3)customColor=picker.Draw("border-back","Preview background",customColor,theme,"Pattern background",false,"Click the color to choose a background for the canvas and preview. It stays out of the saved pattern.");
            GUILayout.Space(4);
            Rect preview=GUILayoutUtility.GetRect(1,previewHeight,GUILayout.ExpandWidth(true));
            if(e.type==EventType.Repaint)DrawStrip(preview);
            GUILayout.EndVertical();
            float contentEnd=GUILayoutUtility.GetLastRect().yMax;
            GUILayout.EndScrollView();
            ColorWheelPicker.SetHostClip(GUILayoutUtility.GetLastRect());
            if(e.type==EventType.Repaint && mouse==0)
                MeasureCanvasSpace(contentEnd,preview.height,GUILayoutUtility.GetLastRect().height);
            if(!string.IsNullOrEmpty(Error))GUILayout.Label(Error,theme.MeshDetail);
            GUILayout.BeginHorizontal();
            if(transforming)
            {
                if(GUILayout.Button(new GUIContent("Place image","Apply this image to the pattern at the size and position shown."),theme.PendingWrappedButton,GUILayout.Height(32)))Later(delegate{Canvas.EndImage(true);});
                if(GUILayout.Button(new GUIContent("Cancel placement","Discard this placement and return to the pattern as it was before."),theme.DangerWrappedButton,GUILayout.Height(32)))Later(delegate{Canvas.EndImage(false);});
            }
            else
            {
                if(GUILayout.Button(new GUIContent("Save pattern and use","Save a new PNG to the border patterns folder and select it. Existing files are kept."),theme.PendingWrappedButton,GUILayout.Height(32)))exit=1;
                if(GUILayout.Button(new GUIContent("Use without saving","Keep this repeat in the pattern library for this session only."),GUILayout.Height(32)))exit=2;
                if(GUILayout.Button(new GUIContent("Cancel","Close the pattern editor and discard your unsaved changes."),theme.DangerWrappedButton,GUILayout.Height(32)))exit=3;
            }
            GUILayout.Space(19);GUILayout.EndHorizontal();
            ResizeGrip();
            UiExplanations.HintRect(new Rect(0,0,window.width,21),"Drag the title bar to move this window.",true);
            UiExplanations.DrawPopup(new Rect(0,0,window.width,window.height),theme,1);
            GUI.DragWindow(new Rect(0,0,window.width,21));
        }
        private void ResizeGrip()
        {
            Rect area=new Rect(window.width-24,window.height-25,22,22);
            GUI.Label(area,"◢",caption);
            UiExplanations.HintRect(area,"Drag this corner to make the window and drawing area larger or smaller. The saved pattern keeps its size.",true);
            int id=GUIUtility.GetControlID(0x424744,FocusType.Passive);
            Event e=Event.current;
            if(e.type==EventType.MouseDown && e.button==0 && area.Contains(e.mousePosition))
            {GUIUtility.hotControl=id;resizing=true;resizeStart=GUIUtility.GUIToScreenPoint(e.mousePosition);initialSize=new Vector2(window.width,window.height);e.Use();}
            if(!resizing)return;
            if(e.type==EventType.MouseDrag)
            {
                Vector2 v=initialSize+GUIUtility.GUIToScreenPoint(e.mousePosition)-resizeStart;
                desiredW=Mathf.Clamp(v.x,650,Mathf.Max(650,Screen.width-window.x-6));
                desiredH=Mathf.Clamp(v.y,460,Mathf.Max(460,Screen.height-window.y-6));e.Use();
            }
            if(e.rawType==EventType.MouseUp){resizing=false;GUIUtility.hotControl=0;e.Use();}
        }
        private void LoadImage()
        {
            string path=TexturePaintFileDialog.Choose(false,PluginOutputPaths.Get(PluginOutputPaths.Folder.BorderPatterns),"","Image files\0*.png;*.jpg;*.jpeg\0\0","png");
            if(string.IsNullOrEmpty(path))return;
            Canvas.Load(path);ForgetShape();presets=false;picker.Close();
        }
        private void History(bool forward){ForgetShape();Canvas.History(forward);}
        private void DrawPresets()
        {
            GUILayout.BeginHorizontal();
            for(int i=0;i<Widths.Length;i++)
            {
                int index=i;
                if(compact && i==3){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
                if(GUILayout.Button(new GUIContent(Widths[i]+" × "+Heights[i],"Resize one repeat to this width and height in pixels. The artwork stretches to fit.")))Later(delegate{Resize(Widths[index],Heights[index]);});
            }
            if(GUILayout.Button(new GUIContent("Custom…","Enter your own width and height for one repeat.")))Later(delegate{custom=true;sizeW=Canvas.Width.ToString();sizeH=Canvas.Height.ToString();});
            GUILayout.EndHorizontal();
            if(!custom)return;
            GUILayout.BeginHorizontal();GUILayout.Label(new GUIContent("Width","Enter the width of one repeat in pixels, from 4 to 2048."),GUILayout.Width(54));sizeW=GUILayout.TextField(sizeW,4);
            GUILayout.Label(new GUIContent("Height","Enter the height of the border in pixels, from 2 to 1024."),GUILayout.Width(54));sizeH=GUILayout.TextField(sizeH,4);
            if(GUILayout.Button(new GUIContent("Resize","Apply the new size and stretch the existing pattern to fit. Undo restores the previous size.")))Later(delegate{Resize(int.Parse(sizeW),int.Parse(sizeH));});
            GUILayout.EndHorizontal();
        }
        private void Resize(int w,int h)
        {
            if(w<4||h<2)throw new ArgumentException("Minimum pattern size is 4 × 2 pixels.");
            Canvas.Resize(w,h);presets=false;ForgetShape();
        }
    }
}
