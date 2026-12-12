using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private ArtworkTool editorTool;
        private ArtworkTool? nextArtworkTool;
        // Diameter, opacity and softness. Keep the wide eraser and fine drawing tools independent.
        private readonly Vector3[] artworkSettings = {
            new Vector3(12,1,.25f),new Vector3(32,1,.25f),new Vector3(6,1,.1f),new Vector3(6,1,.1f),
            new Vector3(6,1,.1f),new Vector3(6,1,.1f),new Vector3(1,1,0),new Vector3(1,1,0) };
        private Vector3 warpSettings;
        private bool usingDrawSettings;
        private Vector3 EditorSettings
        {
            get { return new Vector3(editorSize,editorStrength,editorSoftness); }
            set { editorSize=value.x; editorStrength=value.y; editorSoftness=value.z; }
        }
        private void EnterDrawSettings()
        {
            warpSettings=EditorSettings;
            EditorSettings=artworkSettings[(int)editorTool];
            usingDrawSettings=true;
        }
        private void LeaveDrawSettings()
        {
            if (!usingDrawSettings) return;
            artworkSettings[(int)editorTool]=EditorSettings;
            EditorSettings=warpSettings;
            usingDrawSettings=false;
        }
        private bool layoutColorInk,layoutFilled;
        private static readonly string[] ArtworkTools = Enum.GetNames(typeof(ArtworkTool));
        private bool editorMirrorX,editorMirrorY,editorFilled,editorDuplicate;
        private bool editorHasCurve,editorDraggingShape,editorMovingArea;
        private Vector2 editorStart,editorEnd,editorBend,editorPress;
        private Rect editorSelection;
        private int editorHandle;
        private bool draftChanged;
        private float nextDraftTime;
        private bool ShapeTool { get { return !Freehand && editorTool!=ArtworkTool.Select && editorTool!=ArtworkTool.Fill; } }
        private float editorScale=1;
        private bool Freehand { get { return editorTool==ArtworkTool.Pen || editorTool==ArtworkTool.Eraser; } }
        private bool ClosedShape { get { return editorTool==ArtworkTool.Rectangle || editorTool==ArtworkTool.Ellipse; } }
        private int ArtworkMirrors { get { return (editorMirrorX?1:0)|(editorMirrorY?2:0); } }

        private string ArtworkHint()
        {
            switch (editorTool)
            {
                case ArtworkTool.Curve: return editorHasCurve ? "Drag either end or the pink bend handle. Click elsewhere to start another curve." : "Drag between the two ends of the curve.";
                case ArtworkTool.Select: return "Drag a box to select. Drag inside it to move the artwork.";
                case ArtworkTool.Fill: return "Click a connected area of matching color or transparency.";
                case ArtworkTool.Pen: return "Drag to draw. Start a new stroke to build opacity.";
                case ArtworkTool.Eraser: return "Drag to erase.";
                default: return "Drag from the start to the end of the shape.";
            }
        }

        private void EndArtworkEdit()
        {
            brushEditor.EndInk();
            editorHasCurve=editorDraggingShape=draftChanged=false;
            editorSelection=new Rect();
        }
        private void ArtworkUndo(bool forward)
        {
            EndArtworkEdit();
            brushEditor.Undo(forward);
        }

        private void DrawArtworkToolbar(UiTheme theme)
        {
            if (Event.current.type==EventType.Layout)
            {
                if (nextArtworkTool.HasValue)
                {
                    EndArtworkEdit();
                    artworkSettings[(int)editorTool]=EditorSettings;
                    editorTool=nextArtworkTool.Value; nextArtworkTool=null;
                    EditorSettings=artworkSettings[(int)editorTool];
                }
                layoutColorInk=brushEditor.Colors;
                layoutFilled=editorFilled;
            }
            ArtworkTool choice=(ArtworkTool)GUILayout.Toolbar((int)editorTool,ArtworkTools);
            if (choice!=editorTool) nextArtworkTool=choice;
            GUILayout.BeginHorizontal();
            if (editorTool==ArtworkTool.Select)
            {
                editorDuplicate=GUILayout.Toggle(editorDuplicate,"Duplicate on drag");
                bool enabled=GUI.enabled;
                GUI.enabled=enabled && editorSelection.width>0 && editorSelection.height>0;
                if (GUILayout.Button("Flip ↔")) ChangeArea(1,false,true,false);
                if (GUILayout.Button("Flip ↕")) ChangeArea(1,false,false,true);
                if (GUILayout.Button("Rotate 90°")) ChangeArea(1,true,false,false);
                GUI.enabled=enabled;
            }
            else
            {
                editorMirrorX=GUILayout.Toggle(editorMirrorX,"Mirror horizontally");
                editorMirrorY=GUILayout.Toggle(editorMirrorY,"Mirror vertically");
                if (ClosedShape) editorFilled=GUILayout.Toggle(editorFilled,"Filled");
            }
            if (GUILayout.Button("Undo")) ArtworkUndo(false);
            if (GUILayout.Button("Redo")) ArtworkUndo(true);
            if (GUILayout.Button("Clear",theme.DangerWrappedButton))
            {
                EndArtworkEdit();
                brushEditor.Checkpoint();
                brushEditor.ClearArtwork();
            }
            GUILayout.EndHorizontal();
            if (editorTool==ArtworkTool.Select)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Scale " + Mathf.RoundToInt(editorScale*100) + "%",GUILayout.Width(90));
                editorScale=GUILayout.HorizontalSlider(editorScale,.1f,3);
                bool enabled=GUI.enabled;
                GUI.enabled=enabled && editorSelection.width>0 && editorSelection.height>0;
                if (GUILayout.Button("Apply scale",GUILayout.Width(110))) { ChangeArea(editorScale,false,false,false); editorScale=1; }
                GUI.enabled=enabled;
                GUILayout.EndHorizontal();
                return;
            }
            if (layoutColorInk && editorTool!=ArtworkTool.Eraser)
                editorInk=editorPicker.Draw("brush-editor-ink","Drawing color",editorInk,theme,"Brush artwork");
            GUILayout.BeginHorizontal();
            if (editorTool!=ArtworkTool.Fill && !(ClosedShape && layoutFilled))
            {
                GUILayout.BeginVertical();
                editorSize=PaintSlider("Size",editorSize,1,brushEditor.MaximumDiameter," px","Diameter in artwork pixels.",theme,false);
                GUILayout.EndVertical();
            }
            GUILayout.BeginVertical();
            editorStrength=PaintSlider("Strength",editorStrength*100,1,100,"%","Opacity of one stroke or fill.",theme,false)/100;
            GUILayout.EndVertical();
            if (editorTool!=ArtworkTool.Fill && !(ClosedShape && layoutFilled))
            {
                GUILayout.BeginVertical();
                editorSoftness=PaintSlider("Softness",editorSoftness*100,0,100,"%","Fade the edges of the stroke.",theme,false)/100;
                GUILayout.EndVertical();
            }
            GUILayout.EndHorizontal();
        }

        private void ChangeArea(float scale,bool rotate,bool flipX,bool flipY)
        {
            editorSelection=brushEditor.TransformArea(editorSelection,Vector2.zero,scale,rotate,flipX,flipY,false);
        }

        private void DrawArtworkPreview(UiTheme theme)
        {
            float width=Mathf.Clamp(brushEditorWindow.width*.15f,68,124);
            GUILayout.BeginVertical(GUILayout.Width(width));
            GUILayout.Label("Stamp preview",theme.MeshDetail);
            Rect stamp=GUILayoutUtility.GetRect(width,width);
            GUI.Box(stamp,GUIContent.none);
            GUILayout.Label("Repeated stroke",theme.MeshDetail);
            Rect strip=GUILayoutUtility.GetRect(width,width*.46f);
            GUI.Box(strip,GUIContent.none);
            if (Event.current.type==EventType.Repaint && brushEditor.Preview)
            {
                GUI.DrawTexture(stamp,brushEditor.Preview,ScaleMode.ScaleToFit,true);
                float side=(strip.width-4)/(1+2*imageSpacing);
                for (int i=0;i<3;i++)
                    GUI.DrawTexture(new Rect(strip.x+2+i*side*imageSpacing,strip.center.y-side*.5f,side,side),brushEditor.Preview);
            }
            GUILayout.EndVertical();
        }

        private int NearHandle(Rect view,Vector2 mouse)
        {
            if (!editorHasCurve) return -1;
            if ((brushEditor.ToScreen(view,editorBend)-mouse).sqrMagnitude<100) return 1;
            if ((brushEditor.ToScreen(view,editorStart)-mouse).sqrMagnitude<100) return 0;
            if ((brushEditor.ToScreen(view,editorEnd)-mouse).sqrMagnitude<100) return 2;
            return -1;
        }

        private void HandleArtwork(Rect view,int control)
        {
            Event e=Event.current;
            if (e.type==EventType.Repaint) DrawArtworkGuides(view);
            if (editorMouse==control && (GUIUtility.hotControl!=control || e.rawType==EventType.Ignore))
            {
                if (editorDraggingShape && ShapeTool) CommitArtworkShape(true);
                if (GUIUtility.hotControl==control) GUIUtility.hotControl=0;
                editorMouse=0;
                editorDraggingShape=draftChanged=false;
                if (!editorHasCurve) brushEditor.EndInk();
            }
            if (e.type==EventType.MouseDown && e.button==0 && view.Contains(e.mousePosition) && !editorPicker.IsOpen && !e.alt)
            {
                GUI.FocusControl(null);
                editorMouse=GUIUtility.hotControl=control;
                Vector2 p=brushEditor.ArtworkPoint(view,e.mousePosition);
                editorPress=p;
                editorHandle=NearHandle(view,e.mousePosition);
                if (editorHandle<0)
                {
                    editorHasCurve=false;
                    brushEditor.EndInk();
                    editorStart=editorEnd=p;
                    editorBend=p;
                }
                editorDraggingShape=true;
                editorMovingArea=editorTool==ArtworkTool.Select && editorSelection.Contains(p);
                if (ShapeTool && !editorHasCurve) brushEditor.BeginInk(editorInk,editorStrength,false);
                nextDraftTime=0;
                if (Freehand || editorTool==ArtworkTool.Fill)
                {
                    brushEditor.BeginInk(editorInk,editorStrength,editorTool==ArtworkTool.Eraser);
                    editorLast=p;
                    if (Freehand) PenTo(p);
                    else brushEditor.Flood(p,ArtworkMirrors);
                }
                e.Use();
            }
            if (editorMouse!=control || GUIUtility.hotControl!=control) return;
            bool up=e.rawType==EventType.MouseUp && e.button==0;
            if (!up && (e.type!=EventType.MouseDrag || e.button!=0)) return;
            Vector2 point=brushEditor.ArtworkPoint(view,e.mousePosition);
            point.x=Mathf.Clamp(point.x,-2048,brushEditor.Size+2048);
            point.y=Mathf.Clamp(point.y,-2048,brushEditor.Size+2048);
            if (Freehand) PenTo(point);
            else if (editorTool!=ArtworkTool.Fill)
            {
                if (editorHandle==0) editorStart=point;
                else if (editorHandle==1) editorBend=point;
                else editorEnd=point;
                if (editorHandle<0) editorBend=(editorStart+editorEnd)*.5f;
                draftChanged=ShapeTool;
                if (up)
                {
                    if (editorTool==ArtworkTool.Select)
                        editorSelection=editorMovingArea
                            ? brushEditor.TransformArea(editorSelection,point-editorPress,1,false,false,false,editorDuplicate)
                            : brushEditor.SelectArea(editorStart,editorEnd);
                    else CommitArtworkShape(true);
                }
            }
            if (up)
            {
                editorDraggingShape=draftChanged=false;
                editorMouse=GUIUtility.hotControl=0;
                if (!editorHasCurve) brushEditor.EndInk();
            }
            e.Use();
        }

        private void PenTo(Vector2 p)
        {
            Vector2 shift=Vector2.one*brushEditor.RoomFor(Vector2.Min(editorLast,p),Vector2.Max(editorLast,p),editorSize*.5f);
            brushEditor.Segment(editorLast+shift,p+shift,editorSize,editorSoftness,ArtworkMirrors);
            editorLast=p+shift;
        }

        private int OutlineSteps(bool guide)
        {
            if (editorTool==ArtworkTool.Line) return 1;
            if (editorTool==ArtworkTool.Rectangle || editorTool==ArtworkTool.Select) return 4;
            float error = guide ? 1f : Mathf.Max(.25f,editorSize*.006f);
            if (editorTool==ArtworkTool.Curve)
            {
                // For a quadratic the maximum deviation from a chord falls as 1 / steps².
                float bend=(editorStart+editorEnd-2*editorBend).magnitude;
                return Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(bend/(4*error))),1,256);
            }
            Vector2 size=editorEnd-editorStart;
            return Mathf.Clamp(Mathf.CeilToInt(Mathf.PI*Mathf.Sqrt(Mathf.Max(Mathf.Abs(size.x),Mathf.Abs(size.y))/(4*error))),12,256);
        }

        private Vector2 OutlinePoint(float t)
        {
            if (editorTool==ArtworkTool.Curve)
                return Vector2.Lerp(Vector2.Lerp(editorStart,editorBend,t),Vector2.Lerp(editorBend,editorEnd,t),t);
            if (editorTool==ArtworkTool.Ellipse)
            {
                Vector2 half=(editorEnd-editorStart)*.5f;
                float angle=t*Mathf.PI*2;
                return editorStart+half+new Vector2(half.x*Mathf.Cos(angle),half.y*Mathf.Sin(angle));
            }
            if (editorTool==ArtworkTool.Rectangle || editorTool==ArtworkTool.Select)
            {
                if (t==0 || t==1) return editorStart;
                if (t==.25f) return new Vector2(editorEnd.x,editorStart.y);
                if (t==.75f) return new Vector2(editorStart.x,editorEnd.y);
                return editorEnd;
            }
            return Vector2.Lerp(editorStart,editorEnd,t);
        }

        // Mouse events update the guide immediately. Re-rasterize small drafts once per
        // frame at most, and keep very large shapes interactive until release.
        private void PreviewArtworkDraft()
        {
            if (!draftChanged || !editorDraggingShape || Event.current.type!=EventType.Repaint ||
                Time.realtimeSinceStartup<nextDraftTime) return;
            Vector2 extent=Vector2.Max(editorStart,Vector2.Max(editorEnd,editorBend))-
                Vector2.Min(editorStart,Vector2.Min(editorEnd,editorBend));
            float width=ClosedShape && editorFilled ? 1 : editorSize;
            float pixels=(extent.x+width)*(extent.y+width)*(editorMirrorX?2:1)*(editorMirrorY?2:1);
            if (pixels>220000) return;
            CommitArtworkShape(false);
            nextDraftTime=Time.realtimeSinceStartup+.033f;
            draftChanged=false;
        }

        private void CommitArtworkShape(bool finish)
        {
            brushEditor.RestoreInk();
            Vector2 lo=Vector2.Min(editorStart,editorEnd), hi=Vector2.Max(editorStart,editorEnd);
            if (editorTool==ArtworkTool.Curve) { lo=Vector2.Min(lo,editorBend); hi=Vector2.Max(hi,editorBend); }
            Vector2 shift=finish ? Vector2.one*brushEditor.RoomFor(lo,hi,ClosedShape && editorFilled ? 0 : editorSize*.5f) : Vector2.zero;
            editorStart+=shift; editorBend+=shift; editorEnd+=shift;
            if (ClosedShape && editorFilled) brushEditor.Solid(editorStart,editorEnd,editorTool==ArtworkTool.Ellipse,ArtworkMirrors);
            else
            {
                int steps=OutlineSteps(false);
                Vector2 last=OutlinePoint(0);
                for (int i=1;i<=steps;i++)
                {
                    Vector2 next=OutlinePoint(i/(float)steps);
                    brushEditor.Segment(last,next,editorSize,editorSoftness,ArtworkMirrors);
                    last=next;
                }
            }
            if (finish) editorHasCurve=editorTool==ArtworkTool.Curve;
        }

        private void DrawArtworkGuides(Rect view)
        {
            Color guide=new Color(.94f,.65f,.83f);
            if (editorTool==ArtworkTool.Select)
            {
                Rect box=editorSelection;
                if (editorDraggingShape)
                {
                    if (editorMovingArea) box.position+=editorEnd-editorPress;
                    else box=brushEditor.SelectArea(editorStart,editorEnd);
                }
                if (box.width<1 || box.height<1) return;
                Vector2 a=brushEditor.ToScreen(view,box.min), b=brushEditor.ToScreen(view,box.max);
                Vector2 c=new Vector2(b.x,a.y),d=new Vector2(a.x,b.y);
                DrawClippedPreviewLine(view,a,c,guide,1); DrawClippedPreviewLine(view,c,b,guide,1);
                DrawClippedPreviewLine(view,b,d,guide,1); DrawClippedPreviewLine(view,d,a,guide,1);
                return;
            }
            if (editorDraggingShape && !Freehand && editorTool!=ArtworkTool.Fill)
            {
                int steps=OutlineSteps(true);
                for (int flip=0;flip<4;flip++)
                {
                    if ((flip&ArtworkMirrors)!=flip) continue;
                    Vector2 a=brushEditor.ToScreen(view,BrushWarpEditor.Reflect(OutlinePoint(0),brushEditor.Size,flip));
                    for (int i=1;i<=steps;i++)
                    {
                        Vector2 b=brushEditor.ToScreen(view,BrushWarpEditor.Reflect(OutlinePoint(i/(float)steps),brushEditor.Size,flip));
                        DrawClippedPreviewLine(view,a,b,guide,1.5f);
                        a=b;
                    }
                }
            }
            if (editorTool==ArtworkTool.Curve && (editorHasCurve || editorDraggingShape))
            {
                Vector2 a=brushEditor.ToScreen(view,editorStart),b=brushEditor.ToScreen(view,editorBend),c=brushEditor.ToScreen(view,editorEnd);
                DrawClippedPreviewLine(view,a,b,guide,1); DrawClippedPreviewLine(view,b,c,guide,1);
                HandleDot(view,a,Color.white); HandleDot(view,b,guide); HandleDot(view,c,Color.white);
            }
        }
        private static void HandleDot(Rect view,Vector2 p,Color color)
        {
            if (!view.Contains(p)) return;
            Color previous=GUI.color;
            GUI.color=color;
            GUI.DrawTexture(new Rect(p.x-3,p.y-3,6,6),Texture2D.whiteTexture);
            GUI.color=previous;
        }
    }
}
