using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class BorderEditor
    {
        private string words="Sakura",font="Arial",fontSearch="";
        private bool bold,italic,chooseFont;
        private string[] fonts;
        private Vector2 fontScroll;
        private float bend,letterSpacing;
        private readonly string[] numericText=new string[4];
        private bool editingPose;
        private BorderPlacement beforePose;
        // The stamp belongs to this editor. Never modify the equipped painting brush.
        private float stampAngle;
        private bool stampFlipX,stampFlipY;
        private float StampRotation { get { return Placement==2?-stampAngle:stampAngle; } }
        private static float Slider(string label,float value,float min,float max,string unit,string hint)
        {
            GUILayout.BeginVertical();
            GUILayout.Label(new GUIContent(label+"  "+Mathf.RoundToInt(value)+unit,hint));
            float result=GUILayout.HorizontalSlider(value,min,max);
            GUILayout.EndVertical();
            return result;
        }
        private void ToolRow(UiTheme theme)
        {
            theme.PrepareToolStyles();
            Rect row=GUILayoutUtility.GetRect(1,compact?106:57,GUILayout.ExpandWidth(true));
            for(int i=0;i<Tools.Length;i++)
            {
                bool second=compact && i>=4;
                float step=(row.width+4)/(compact?(second?5:4):9);
                Rect tile=new Rect(Mathf.Round(row.x+(second?i-4:i)*step),row.y+(second?54:0),Mathf.Round(step)-4,compact?50:55);
                Color accent=i<4?Blue:i<7?(Color)new Color32(198,187,250,255):Mint;
                int index=i;
                if(GUI.Button(tile,GUIContent.none,tool==i?theme.ToolTile(Pink,true):theme.PaintModeTile(accent)) && tool!=i)
                    Later(delegate{tool=index;ForgetShape();picker.Close();});
                if(Event.current.type!=EventType.Repaint)continue;
                Texture2D icon=ToolCursorBadge.ToolbarIcon(Icons[i]);
                if(icon)GUI.DrawTexture(new Rect(tile.center.x-12,tile.y+4,24,24),icon,ScaleMode.ScaleToFit);
                GUI.Label(new Rect(tile.x,tile.yMax-23,tile.width,20),Tools[i],iconName);
                UiExplanations.HintRect(tile,Tools[i].tooltip,true);
            }
        }
        private void DrawingControls(UiTheme theme)
        {
            if(tab==0 && tool==8)
            {
                GUILayout.BeginHorizontal();
                duplicate=GUILayout.Toggle(duplicate,new GUIContent("Duplicate on drag","Keep the original in place when you move or transform the selected area."));
                using(new EditingUi.ToolScope(selection.width>0))
                {
                    if(GUILayout.Button(new GUIContent("Transform selection","Draw a box first, then use this to move, resize or turn the artwork inside it.")))Later(SelectImage);
                    if(GUILayout.Button(new GUIContent("Flip ↔","Reverse the selected artwork from left to right.")))Later(delegate{SelectionChange(0);});
                    if(GUILayout.Button(new GUIContent("Flip ↕","Turn the selected artwork upside down.")))Later(delegate{SelectionChange(1);});
                    if(GUILayout.Button(new GUIContent("Rotate 90°","Turn the selected artwork a quarter turn clockwise.")))Later(delegate{SelectionChange(2);});
                    if(GUILayout.Button(new GUIContent("Deselect","Remove the selection box and keep the artwork.")))ForgetShape();
                }
                GUILayout.EndHorizontal();return;
            }
            if(tab==0 && tool==6)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Brush shape",GUILayout.Width(100));
                tip=BorderChoices(tip,stampChoices??Tips,theme);
                DrawBrushChooser(theme);
                GUILayout.EndHorizontal();
                DrawBrushLibrary(theme);
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Rotation  "+Mathf.RoundToInt(stampAngle)+"°","Turn the next stamp to any angle. Hover over the canvas to check the result."),GUILayout.Width(100));
                stampAngle=Mathf.Round(GUILayout.HorizontalSlider(stampAngle,-180f,180f));
                if(GUILayout.Button(new GUIContent("-90°","Turn the next stamp a quarter turn counterclockwise."),theme.BakeSetting,GUILayout.Width(60)))stampAngle=Mathf.Repeat(stampAngle+90f,360f)-180f;
                if(GUILayout.Button(new GUIContent("+90°","Turn the next stamp a quarter turn clockwise."),theme.BakeSetting,GUILayout.Width(60)))stampAngle=Mathf.Repeat(stampAngle+270f,360f)-180f;
                if(GUILayout.Button(new GUIContent("Flip ↔","Reverse the brush from left to right before turning it. Marks already on the canvas stay as they are."),stampFlipX?theme.BakeSettingOn:theme.BakeSetting,GUILayout.Width(72)))stampFlipX=!stampFlipX;
                if(GUILayout.Button(new GUIContent("Flip ↕","Flip the brush from top to bottom before turning it. Marks already on the canvas stay as they are."),stampFlipY?theme.BakeSettingOn:theme.BakeSetting,GUILayout.Width(72)))stampFlipY=!stampFlipY;
                if(GUILayout.Button(new GUIContent("Reset","Clear the rotation and both flips for your next stamp."),theme.BakeSetting,GUILayout.Width(64))){stampAngle=0f;stampFlipX=stampFlipY=false;}
                GUILayout.EndHorizontal();
            }
            if(tab==0 && tool!=1)
            {
                GUILayout.BeginHorizontal();
                if(tool==4 || tool==5)filled=GUILayout.Toggle(filled,new GUIContent("Filled","Paint the inside of the shape. Turn this off to draw just the outline."),GUILayout.Width(88));
                GUILayout.BeginVertical();
                ink=picker.Draw("border-ink","Color",ink,theme,"Pattern artwork",false,
                    tool==6 && tip==3 && equipped!=null && equipped.HasColors
                        ? "This brush keeps its own colors. Choose a single-color brush to paint with the color picked here."
                        : "Click the color to choose the paint for your next mark.");
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if(tab==1 || tool!=7)diameter=Slider("Size",diameter,1,512," px",SizeHint());
            strength=Slider("Strength",strength*100,1,100,"%",tab==1?"Set how strongly the brush changes the artwork.":
                tool==1?"Set how much paint the eraser removes in one stroke.":"Lower this to let more of the pattern show through the new paint.")/100;
            if(tab==0 && tool<6)softness=Slider("Softness",softness*100,0,100,"%","Keep the edges sharp at zero. Raise this to make them fade out gently.")/100;
            GUILayout.EndHorizontal();
        }
        private void TextControls(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            words=UnityEngine.GUILayout.TextArea(words,512,GUILayout.Height(46));
            UiExplanations.HintRect(GUILayout.GetLastRect(),"Type the words you want to repeat along the border. You can enter up to 512 characters.",true);
            if(GUILayout.Button(new GUIContent(font+"  ▼","Choose a font installed on this computer."),GUILayout.Width(165)))Later(delegate{if(fonts==null)fonts=GdiTextBrush.Fonts();chooseFont=!chooseFont;});
            bold=GUILayout.Toggle(bold,new GUIContent("Bold","Make the letters thicker."),GUILayout.Width(64));
            italic=GUILayout.Toggle(italic,new GUIContent("Italic","Slant the letters."),GUILayout.Width(64));
            if(GUILayout.Button(new GUIContent("Place text","Put the lettering on the canvas. Move or resize it, then click Place image to keep it."),theme.PendingWrappedButton,GUILayout.Width(104)))Later(PlaceText);
            GUILayout.EndHorizontal();
            if(chooseFont)
            {
                GUILayout.BeginHorizontal();GUILayout.Label(new GUIContent("Find font","Type part of a font name to narrow the list."),GUILayout.Width(85));fontSearch=GUILayout.TextField(fontSearch);GUILayout.EndHorizontal();
                fontScroll=GUILayout.BeginScrollView(fontScroll,GUILayout.Height(94));
                foreach(string entry in fonts)
                {
                    if(entry.IndexOf(fontSearch,StringComparison.OrdinalIgnoreCase)<0)continue;
                    if(GUILayout.Button(entry)){font=entry;Later(delegate{chooseFont=false;});}
                    UiExplanations.HintRect(GUILayout.GetLastRect(),"Use this font for the next text you place.",true);
                }
                GUILayout.EndScrollView();
            }
            ink=picker.Draw("border-ink","Color",ink,theme,"Pattern lettering",false,"Click the color to choose the color of your lettering.");
            GUILayout.BeginHorizontal();
            bend=Slider("Text curve",bend,-180,180,"°","Bend the line of text in either direction. Return to zero for a straight line.");
            letterSpacing=Slider("Letter spacing",letterSpacing,-8,32," px","Move the letters closer together or farther apart.");
            strength=Slider("Strength",strength*100,1,100,"%","Lower this to let the pattern show through your lettering.")/100;
            GUILayout.EndHorizontal();
        }
        private void PlaceText()
        {
            if(words.Trim().Length==0)throw new InvalidOperationException("Enter some text first.");
            int size=Mathf.Clamp(Canvas.Width,512,2048);
            byte[] image=GdiTextBrush.Render(size,words,font,bold,italic,letterSpacing,1.2f,1);
            if(Mathf.Abs(bend)>.1f)image=TextBrushCurve.Apply(image,size,bend);
            int l,b,r,t;
            if(!TextBrushCurve.Bounds(image,size,out l,out b,out r,out t))throw new InvalidOperationException("Try another font for this text.");
            int w=r-l+1,h=t-b+1;
            image=BorderPlacement.Cut(image,size,size,l,b,w,h,false,false);
            Color32 c=ink;
            for(int k=0;k<image.Length;k+=4)
            {
                image[k]=c.r;image[k+1]=c.g;image[k+2]=c.b;
                image[k+3]=(byte)Mathf.RoundToInt(image[k+3]*strength*c.a/255);
            }
            picker.Close();Canvas.Import(image,w,h,"Text");
        }
        private void GuideControls(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();GUILayout.Label("Placement",theme.MeshDetail);
            Placement=BorderChoices(Placement,Placements,theme);
            GUILayout.EndVertical();
            GUILayout.BeginVertical();GUILayout.Label("Template guide",theme.MeshDetail);
            guideMode=BorderChoices(guideMode,Guides,theme);
            GUILayout.EndVertical();
            using(new EditingUi.ToolScope(guideMode!=2))
                guideOpacity=Slider("Guide opacity",guideOpacity*100,0,100,"%","Make the edge guide fainter or clearer. Choose Above or Below to show the guide.")/100;
            GUILayout.EndHorizontal();
            guide=picker.Draw("border-guide","Guide color",guide,theme,"Pattern guide",false,"Choose a guide color that stands out against your drawing. The guide stays out of the saved pattern.");
        }
        private int Number(int index,string label,int current)
        {
            GUILayout.Label(new GUIContent(label,ImageFields[index]),GUILayout.ExpandWidth(false));
            string id="BorderNumber"+index;
            if(GUI.GetNameOfFocusedControl()!=id || numericText[index]==null)numericText[index]=current.ToString();
            GUI.SetNextControlName(id);
            string entered=GUILayout.TextField(numericText[index],5,GUILayout.Width(compact?60:92));
            if(entered==numericText[index])return current;
            numericText[index]=entered;int n;
            return int.TryParse(entered,out n)?n:current;
        }
        private void TransformControls(UiTheme theme)
        {
            BorderPlacement p=Canvas.Pose,original=p;
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Transform image",theme.PaintModeHeading(Pink),GUILayout.Width(126));
            GUILayout.Label(new GUIContent(Canvas.ImageName,Canvas.ImageName),smallLabel,GUILayout.Width(Mathf.Max(82,window.width-507)));
            GUILayout.FlexibleSpace();
            if(GUILayout.Button(new GUIContent("Centre","Move the image to the middle of the canvas and keep its current size."),GUILayout.Width(78))){p.X=Canvas.Width*.5f;p.Y=Canvas.Height*.5f;}
            if(GUILayout.Button(new GUIContent("Fit to canvas","Centre the original image and make it as large as possible while keeping it all visible. This resets its angle, flips and opacity."),GUILayout.Width(122)))Later(delegate{Canvas.ResetPose(true);});
            if(GUILayout.Button(new GUIContent("Reset","Return the image to its original position, size, angle and opacity."),GUILayout.Width(75)))Later(delegate{Canvas.ResetPose(false);});
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            int currentY=Mathf.RoundToInt(Placement==2?p.Y:Canvas.Height-p.Y);
            int x=Number(0,"X",Mathf.RoundToInt(p.X)),y=Number(1,"Y",currentY);
            if(x!=Mathf.RoundToInt(p.X))p.X=x;
            if(y!=currentY)p.Y=Placement==2?y:Canvas.Height-y;
            int w=Number(2,"Width",Mathf.RoundToInt(p.W)),h=Number(3,"Height",Mathf.RoundToInt(p.H));
            if(w!=Mathf.RoundToInt(p.W))p.SetSize(w,p.H,false);
            if(h!=Mathf.RoundToInt(original.H))p.SetSize(p.W,h,true);
            p.Locked=GUILayout.Toggle(p.Locked,new GUIContent("Keep proportions","Change width and height together. Turn this off to stretch the image in just one direction."));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            float direction=Placement==2?-1f:1f;
            p.Angle=direction*Slider("Rotation",direction*p.Angle,-180,180,"°","Turn the image around its centre. Drag right to turn clockwise.");
            p.Opacity=Slider("Opacity",p.Opacity*100,0,100,"%","Lower this to let the drawing underneath show through the image.")/100;
            if(GUILayout.Button(new GUIContent("Flip ↔","Reverse the image from left to right before turning it."),p.FlipX?theme.BakeSettingOn:theme.BakeSetting,GUILayout.Width(78)))p.FlipX=!p.FlipX;
            if(GUILayout.Button(new GUIContent("Flip ↕","Flip the image from top to bottom before turning it."),p.FlipY?theme.BakeSettingOn:theme.BakeSetting,GUILayout.Width(78)))p.FlipY=!p.FlipY;
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            if(!p.Equals(original))
            {
                if(!editingPose)beforePose=original;
                editingPose=true;Canvas.Pose=p;
            }
            if(editingPose && GUIUtility.hotControl==0){Canvas.RememberPose(beforePose);editingPose=false;}
        }
    }
}
