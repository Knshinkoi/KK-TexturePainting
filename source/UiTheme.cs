using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // A private skin, installed only around this plugin's GUI and restored in finally.
    // Shared game/other-plugin styles and materials are never edited.
    internal sealed partial class UiTheme : IDisposable
    {
        internal readonly GUISkin Skin;
        internal readonly GUIStyle SolidWindow,TransparentWindow,PendingButton,PendingWrappedButton,Heading,WrappedButton;
        internal readonly GUIStyle MeshPanel,MeshRowEven,MeshRowOdd,MeshRowSelected,MeshHeading,MeshCount;
        internal readonly GUIStyle ClothingRow,ClothingRowSelected,AccessoryRow,AccessoryRowSelected;
        internal readonly GUIStyle ClothingFilter,AccessoryFilter,OtherFilter;
        internal readonly GUIStyle CorrectionPanel,CorrectionHeading,CorrectionSlider,CorrectionSliderThumb;
        internal readonly GUIStyle MeshDetail,WarningToggle,MultiMeshToggle,MultiMeshModeToggle;
        internal readonly GUIStyle UvEditorButton, DangerWrappedButton,SubTab,SubTabSelected,SectionHeader,Explanation;
        internal readonly GUIStyle EngineGpuButton; // By Claude (0.43.60): "Painting engine: GPU" in deep marine blue
        internal readonly GUIStyle TargetSelector,TargetLabel,OptionPanel;
        internal readonly GUIStyle[] JewelButtons=new GUIStyle[9],JewelButtonsSelected=new GUIStyle[9];
        internal readonly GUIStyle CustomTextureButton, CustomTextureButtonSelected;
        // By Claude (0.50.183): the silver custom slot arrows and their pop-out.
        internal readonly GUIStyle CustomSlotArrow, CustomSlotArrowLit, CustomSlotCount, CustomSlotWindow, CustomSlotHeader, CustomSlotTitle,
            CustomSlotClose, CustomSlotRow, CustomSlotRowSelected, CustomSlotStatus, CustomSlotNote, CustomSlotError, CustomSlotRule;
        // By Claude (0.50.184): Open / Use button (0.50.183 used the row style, whose right margin hid the word),
        // and arrows that leave room for the count instead of drawing it over the arrow.
        internal readonly GUIStyle CustomSlotButton, CustomSlotArrowCounted, CustomSlotArrowCountedLit;
        private static readonly Color[] jewels={Rgb(87,155,246),Rgb(74,206,184),Rgb(226,181,87),Rgb(199,134,225),Rgb(197,211,229),Rgb(230,115,123),Rgb(102,197,139),Rgb(104,158,242),Rgb(176,155,231)};
        private readonly GUIStyle[,] textureEditCards = new GUIStyle[jewels.Length,2];
        internal readonly GUIStyle[] InspectionButtonsSelected=new GUIStyle[9];
        internal readonly GUIStyle EmptyInspectionMessage;
        internal readonly GUIStyle[] MainTabs=new GUIStyle[4],MainTabsSelected=new GUIStyle[4];
        internal readonly Color Accent;
        internal static readonly Color[] SectionAccents={Rgb(91,156,255),Rgb(180,148,255),Rgb(82,214,231),Rgb(246,143,189)};
        private readonly List<Texture2D> textures=new List<Texture2D>();
        private GUIStyle paintThumb;
        private Texture2D paintThumbNormal,paintThumbHover;
        private Color lastPaintThumbColor;
        internal UiTheme(GUISkin source):this(source,0){}
        internal UiTheme(GUISkin source,int section)
        {
            Accent=SectionAccents[Mathf.Clamp(section,0,SectionAccents.Length-1)];
            Skin=UnityEngine.Object.Instantiate(source);Skin.hideFlags=HideFlags.HideAndDontSave;
            Color text=Rgb(237,242,250),baseFill=Rgb(13,20,33),raised=Rgb(20,30,45),border=Rgb(41,67,101);
            Texture2D button=Bordered(raised,border,1);
            Texture2D hover=Bordered(Rgb(29,43,62),Color.Lerp(border,Accent,.5f),1);
            Texture2D selected=Bordered(Color.Lerp(raised,Accent,.26f),Accent,1);
            Skin.button=new GUIStyle(source.button);States(Skin.button,button,hover,selected,text);
            Skin.button.padding=new RectOffset(8,8,5,5);Skin.button.margin=new RectOffset(2,2,3,3);
            Skin.button.border=new RectOffset(1,1,1,1);
            WrappedButton=new GUIStyle(Skin.button);WrappedButton.wordWrap=true;WrappedButton.fixedHeight=0;
            Skin.label=new GUIStyle(source.label);Skin.label.normal.textColor=text;Skin.label.wordWrap=true;
            Skin.label.padding=new RectOffset(2,2,3,3);
            Skin.box=new GUIStyle(source.box);States(Skin.box,Bordered(baseFill,border,1),button,button,text);Skin.box.border=new RectOffset(1,1,1,1);
            Skin.textField=new GUIStyle(source.textField);
            Texture2D field=Bordered(Rgb(18,28,42),border,1);
            Texture2D fieldFocus=Bordered(Rgb(22,34,50),Accent,1);
            States(Skin.textField,field,fieldFocus,fieldFocus,text);
            Skin.textField.border=new RectOffset(2,2,2,2);Skin.textField.padding=new RectOffset(8,8,6,6);
            Skin.textField.overflow=new RectOffset();Skin.textField.margin=new RectOffset(2,2,4,4);
            Skin.toggle=new GUIStyle(source.toggle);
            Texture2D off=Checkbox(false),on=Checkbox(true);
            States(Skin.toggle,off,off,on,text);
            Skin.toggle.border=new RectOffset(18,0,18,0);Skin.toggle.padding=new RectOffset(25,4,3,3);
            Skin.toggle.margin=new RectOffset(2,2,4,4);Skin.toggle.overflow=new RectOffset();
            Skin.toggle.fixedHeight=0;Skin.toggle.wordWrap=true;
            WarningToggle=new GUIStyle(Skin.toggle);
            MultiMeshToggle=new GUIStyle(Skin.toggle);
            var blue=Rgb(69,151,247);
            var blueOff=Checkbox(false,false,blue);
            var blueOn=Checkbox(true,false,blue);
            States(MultiMeshToggle,blueOff,blueOff,blueOn,text);
            var green=Rgb(64,209,123);
            MultiMeshModeToggle=new GUIStyle(MultiMeshToggle);
            int normalSize=Skin.toggle.fontSize>0?Skin.toggle.fontSize:(Skin.font && Skin.font.fontSize>0?Skin.font.fontSize:13);
            MultiMeshModeToggle.fontSize=2*normalSize;
            States(MultiMeshModeToggle,blueOff,blueOff,Checkbox(true,false,green),text);
            foreach(var state in new[]{MultiMeshModeToggle.onNormal,MultiMeshModeToggle.onHover,
                MultiMeshModeToggle.onActive,MultiMeshModeToggle.onFocused})state.textColor=green;
            Texture2D warningOff=Checkbox(false,true),warningOn=Checkbox(true,true);
            States(WarningToggle,warningOff,warningOff,warningOn,new Color(1f,107f/255f,107f/255f,1f));
            MeshDetail=new GUIStyle(Skin.label);MeshDetail.richText=true;
            Skin.horizontalSlider=new GUIStyle(source.horizontalSlider);
            Texture2D sliderTrack=SliderTrack(Rgb(53,75,101));
            Texture2D sliderHover=SliderTrack(Color.Lerp(Accent,border,.35f));
            States(Skin.horizontalSlider,sliderTrack,sliderHover,sliderHover,text);
            // Layout and hit testing own the entire row. The thin line lives
            // inside it; the thumb never overflows into neighboring labels.
            Skin.horizontalSlider.fixedHeight=30;Skin.horizontalSlider.margin=new RectOffset(7,7,3,5);
            Skin.horizontalSlider.border=new RectOffset();Skin.horizontalSlider.padding=new RectOffset(0,0,3,3);
            Skin.horizontalSlider.overflow=new RectOffset();
            Skin.horizontalSliderThumb=new GUIStyle(source.horizontalSliderThumb);
            States(Skin.horizontalSliderThumb,Bordered(Accent,Color.Lerp(Accent,Color.white,.3f),1),
                Bordered(Color.Lerp(Accent,Color.white,.25f),Color.white,1),Bordered(Color.Lerp(Accent,Color.black,.15f),Color.white,1),text);
            Skin.horizontalSliderThumb.fixedWidth=24;Skin.horizontalSliderThumb.fixedHeight=24;
            Skin.horizontalSliderThumb.margin=new RectOffset();Skin.horizontalSliderThumb.padding=new RectOffset();
            Skin.horizontalSliderThumb.overflow=new RectOffset();Skin.horizontalSliderThumb.border=new RectOffset(1,1,1,1);
            // Do not inherit game-skin slicing/overflow values: those were
            // stretching a tiny border texture into repeated stripes.
            Skin.verticalScrollbar=ScrollbarTrack(true,text);
            Skin.horizontalScrollbar=ScrollbarTrack(false,text);
            Skin.verticalScrollbarThumb=ScrollbarThumb(true,text);
            Skin.horizontalScrollbarThumb=ScrollbarThumb(false,text);
            Skin.verticalScrollbarUpButton=ScrollbarArrow(true,false,text);
            Skin.verticalScrollbarDownButton=ScrollbarArrow(true,true,text);
            Skin.horizontalScrollbarLeftButton=ScrollbarArrow(false,false,text);
            Skin.horizontalScrollbarRightButton=ScrollbarArrow(false,true,text);
            SolidWindow=Window(source.window,1f);TransparentWindow=Window(source.window,.72f);
            PendingButton=new GUIStyle(Skin.button);States(PendingButton,Bordered(Rgb(86,45,10),Rgb(224,135,27),1),Bordered(Rgb(126,65,9),Rgb(255,171,67),1),Bordered(Rgb(157,81,10),Rgb(255,185,92),1),text);
            PendingWrappedButton=new GUIStyle(PendingButton);PendingWrappedButton.wordWrap=true;PendingWrappedButton.fixedHeight=0;
            UvEditorButton=new GUIStyle(WrappedButton);
            States(UvEditorButton,Bordered(Rgb(76,57,22),Rgb(209,166,69),1),
                Bordered(Rgb(76,57,22),Rgb(254,210,111),1),Bordered(Rgb(104,75,24),Rgb(255,219,135),1),Rgb(255,232,177));
            UvEditorButton.fontStyle=FontStyle.Bold;
            EngineGpuButton=new GUIStyle(Skin.button);States(EngineGpuButton,Bordered(Rgb(10,30,62),Rgb(44,92,168),1),Bordered(Rgb(14,42,86),Rgb(72,126,204),1),Bordered(Rgb(18,54,108),Rgb(98,150,222),1),Rgb(204,224,255));
            DangerWrappedButton=new GUIStyle(WrappedButton);States(DangerWrappedButton,Bordered(Rgb(67,25,33),Rgb(216,79,95),1),Bordered(Rgb(110,32,45),Rgb(255,113,128),1),Bordered(Rgb(143,41,56),Rgb(255,151,160),1),text);
            Heading=new GUIStyle(Skin.label);Heading.fontStyle=FontStyle.Bold;Heading.normal.textColor=Accent;
            SectionHeader=new GUIStyle(Skin.button);
            Texture2D header=Bordered(Rgb(15,24,37),Rgb(57,68,86),1);
            States(SectionHeader,header,Bordered(Rgb(15,24,37),Color.Lerp(Accent,text,.2f),1),header,Color.Lerp(Accent,text,.40f));
            SectionHeader.alignment=TextAnchor.MiddleLeft;SectionHeader.fontStyle=FontStyle.Bold;
            SectionHeader.padding=new RectOffset(10,10,7,7);SectionHeader.margin=new RectOffset(0,0,0,6);
            SectionHeader.wordWrap=true;SectionHeader.fixedHeight=0;
            TargetSelector=new GUIStyle(WrappedButton);TargetSelector.alignment=TextAnchor.MiddleLeft;
            TargetSelector.fontStyle=FontStyle.Bold;TargetSelector.padding=new RectOffset(11,32,8,8);
            TargetLabel=new GUIStyle(Skin.label);TargetLabel.normal.textColor=Rgb(167,185,206);
            TargetLabel.padding=new RectOffset(3,3,3,1);
            for(int i=0;i<jewels.Length;i++)
            {
                JewelButtons[i]=JewelStyle(jewels[i],false);
                JewelButtonsSelected[i]=JewelStyle(jewels[i],true);
                InspectionButtonsSelected[i]=JewelStyle(jewels[i],true,true);
            }
            Color silver=Rgb(196,204,217);
            CustomTextureButton=JewelStyle(silver,false);
            CustomTextureButtonSelected=JewelStyle(silver,true);
            // By Claude (0.50.183): one line, so the arrow keeps the height of the buttons beside it.
            CustomSlotArrow=JewelStyle(silver,false);CustomSlotArrowLit=JewelStyle(silver,true);
            foreach(var arrow in new[]{CustomSlotArrow,CustomSlotArrowLit})
            {arrow.wordWrap=false;arrow.alignment=TextAnchor.MiddleCenter;arrow.padding=new RectOffset(0,0,arrow.padding.top,arrow.padding.bottom);arrow.clipping=TextClipping.Overflow;}
            CustomSlotCount=new GUIStyle(Skin.label){alignment=TextAnchor.MiddleCenter,fontStyle=FontStyle.Bold,fontSize=10,wordWrap=false,clipping=TextClipping.Overflow,padding=new RectOffset(),margin=new RectOffset()};
            CustomSlotCount.normal.background=Bordered(silver,silver,1);CustomSlotCount.normal.textColor=Rgb(27,36,50);
            CustomSlotWindow=new GUIStyle(SolidWindow);Texture2D slotWindow=Bordered(Rgb(22,30,42),silver,1);
            States(CustomSlotWindow,slotWindow,slotWindow,slotWindow,Color.white);CustomSlotWindow.padding=new RectOffset(0,0,0,0);
            CustomSlotHeader=new GUIStyle(Skin.box);Texture2D slotHeader=Bordered(Rgb(58,67,82),silver,1);
            States(CustomSlotHeader,slotHeader,slotHeader,slotHeader,Color.white);CustomSlotHeader.margin=new RectOffset();
            CustomSlotTitle=new GUIStyle(Skin.label){alignment=TextAnchor.MiddleLeft,fontStyle=FontStyle.Bold,wordWrap=false,clipping=TextClipping.Clip};CustomSlotTitle.normal.textColor=Color.white;
            CustomSlotClose=new GUIStyle(CustomSlotArrow){padding=new RectOffset()};
            CustomSlotRow=JewelStyle(silver,false);CustomSlotRowSelected=JewelStyle(silver,true);
            foreach(var row in new[]{CustomSlotRow,CustomSlotRowSelected})
            {row.wordWrap=false;row.alignment=TextAnchor.MiddleLeft;row.clipping=TextClipping.Clip;row.padding=new RectOffset(8,88,row.padding.top,row.padding.bottom);}
            int small=Math.Max(11,Skin.label.fontSize-1);
            CustomSlotStatus=new GUIStyle(Skin.label){alignment=TextAnchor.MiddleRight,fontSize=small,wordWrap=false,clipping=TextClipping.Clip,padding=new RectOffset(0,8,0,0)};CustomSlotStatus.normal.textColor=Rgb(176,186,200);
            CustomSlotNote=new GUIStyle(Skin.label){fontSize=small,wordWrap=true,padding=new RectOffset(1,1,1,1)};CustomSlotNote.normal.textColor=Rgb(174,184,198);
            CustomSlotError=new GUIStyle(CustomSlotNote);CustomSlotError.normal.textColor=Rgb(240,138,138);
            CustomSlotButton=JewelStyle(silver,false);CustomSlotButton.wordWrap=false;CustomSlotButton.alignment=TextAnchor.MiddleCenter;CustomSlotButton.padding=new RectOffset(2,2,0,0);CustomSlotButton.clipping=TextClipping.Overflow;
            CustomSlotArrowCounted=new GUIStyle(CustomSlotArrow);CustomSlotArrowCountedLit=new GUIStyle(CustomSlotArrowLit);
            foreach(var arrow in new[]{CustomSlotArrowCounted,CustomSlotArrowCountedLit})arrow.padding=new RectOffset(2,16,arrow.padding.top,arrow.padding.bottom);
            CustomSlotRule=new GUIStyle(GUIStyle.none);CustomSlotRule.normal.background=Bordered(Rgb(51,62,77),Rgb(51,62,77),1);
            EmptyInspectionMessage=new GUIStyle(MeshDetail){alignment=TextAnchor.MiddleCenter,wordWrap=true};
            Explanation=new GUIStyle(Skin.box);Explanation.wordWrap=true;Explanation.richText=false;
            Explanation.fontSize=Math.Max(13,Skin.label.fontSize);Explanation.alignment=TextAnchor.UpperLeft;
            Explanation.padding=new RectOffset(13,13,10,10);Explanation.margin=new RectOffset();
            Texture2D explanation=Bordered(Rgb(20,34,50),Color.Lerp(border,Accent,.7f),1);
            States(Explanation,explanation,explanation,explanation,text);
            CorrectionPanel=PanelStyle(Rgb(26,22,15),Rgb(241,151,35),2);
            CorrectionPanel.padding=new RectOffset(12,12,9,10);CorrectionPanel.margin=new RectOffset(1,1,9,11);
            CorrectionHeading=new GUIStyle(Heading);CorrectionHeading.normal.textColor=Rgb(255,188,77);
            CorrectionHeading.fontSize=Math.Max(14,Heading.fontSize+2);
            CorrectionSlider=new GUIStyle(Skin.horizontalSlider);
            Texture2D correctionTrack=SliderTrack(new Color(1f,.77f,.38f,1f));
            States(CorrectionSlider,correctionTrack,correctionTrack,correctionTrack,text);
            CorrectionSlider.margin=new RectOffset(6,6,5,7);
            CorrectionSliderThumb=new GUIStyle(Skin.horizontalSliderThumb);
            States(CorrectionSliderThumb,Bordered(new Color(1f,.76f,.30f,1f),Color.white,2),
                Bordered(new Color(1f,.90f,.63f,1f),Color.white,2),Bordered(new Color(1f,.60f,.17f,1f),Color.white,2),text);
            CorrectionSliderThumb.border=new RectOffset(2,2,2,2);CorrectionSliderThumb.overflow=new RectOffset();
            MeshHeading=new GUIStyle(Heading);MeshHeading.normal.textColor=Accent;
            MeshCount=new GUIStyle(Skin.label);MeshCount.normal.textColor=Rgb(166,180,201);
            MeshCount.alignment=TextAnchor.MiddleRight;
            MeshPanel=PanelStyle(Rgb(12,22,35),Color.Lerp(border,Accent,.3f),1);
            MeshPanel.padding=new RectOffset(12,12,11,12);MeshPanel.margin=new RectOffset(1,1,9,12);
            // Compact controls within a section use a quiet inset instead of the
            // gray category rows reserved for identifying mesh types.
            OptionPanel=PanelStyle(Rgb(15,24,37),Color.Lerp(border,Accent,.15f),1);
            OptionPanel.padding=new RectOffset(7,7,4,5);OptionPanel.margin=new RectOffset(1,1,2,4);
            // Legacy IMGUI displays GUI colors directly. Bypass sRGB sampling
            // for row textures so their blue/purple fills do not turn near-black
            // in the game's linear rendering mode. Other theme textures retain
            // their established appearance; this correction is list-specific.
            MeshRowEven=PanelStyle(new Color(.19f,.20f,.23f,1f),new Color(.30f,.32f,.36f,1f),1,true);
            MeshRowOdd=PanelStyle(new Color(.21f,.22f,.25f,1f),new Color(.32f,.34f,.38f,1f),1,true);
            MeshRowSelected=PanelStyle(new Color(.31f,.34f,.38f,1f),new Color(.59f,.63f,.68f,1f),1,true);
            ClothingRow=PanelStyle(new Color(45/255f,80/255f,111/255f,1f),new Color(65/255f,110/255f,148/255f,1f),1,true);
            ClothingRowSelected=PanelStyle(new Color(54/255f,110/255f,153/255f,1f),new Color(.40f,.68f,.88f,1f),1,true);
            AccessoryRow=PanelStyle(new Color(80/255f,61/255f,102/255f,1f),new Color(117/255f,87/255f,147/255f,1f),1,true);
            AccessoryRowSelected=PanelStyle(new Color(121/255f,86/255f,154/255f,1f),new Color(.72f,.55f,.91f,1f),1,true);
            foreach(var row in new[]{MeshRowEven,MeshRowOdd,MeshRowSelected,ClothingRow,ClothingRowSelected,AccessoryRow,AccessoryRowSelected})
            {row.padding=new RectOffset(7,7,3,3);row.margin=new RectOffset(0,0,1,1);}
            ClothingFilter=CategoryFilter(new Color(45/255f,80/255f,111/255f,1f),new Color(54/255f,110/255f,153/255f,1f));
            AccessoryFilter=CategoryFilter(new Color(80/255f,61/255f,102/255f,1f),new Color(121/255f,86/255f,154/255f,1f));
            OtherFilter=CategoryFilter(new Color(.19f,.20f,.23f,1f),new Color(.31f,.34f,.38f,1f));
            for(int i=0;i<SectionAccents.Length;i++)
            {
                Color accent=SectionAccents[i];
                MainTabs[i]=NavigationStyle(raised,accent,false);
                MainTabsSelected[i]=NavigationStyle(raised,accent,true);
            }
            SubTab=NavigationStyle(raised,SectionAccents[0],false);
            SubTabSelected=NavigationStyle(raised,SectionAccents[0],true);
        }
        private static Color Rgb(int r,int g,int b){return new Color(r/255f,g/255f,b/255f,1f);}
        internal GUIStyle TextureEditCard(int tint, bool current)
        {
            if(tint<0 || tint>=jewels.Length)tint=0;
            int state=current?1:0;
            var card=textureEditCards[tint,state];
            if(card!=null)return card;
            Color accent=jewels[tint];
            card=PanelStyle(Rgb(34,51,70),current?accent:Rgb(61,82,102),current?2:1);
            card.padding=OptionPanel.padding;
            card.margin=OptionPanel.margin;
            return textureEditCards[tint,state]=card;
        }

        private GUIStyle JewelStyle(Color accent,bool active,bool quiet=false)
        {
            var style=new GUIStyle(WrappedButton);
            Color fill=Color.Lerp(Rgb(18,28,42),accent,active&&!quiet?.30f:.07f);
            Texture2D normal=Bordered(fill,Color.Lerp(Rgb(42,59,78),accent,active?1f:.56f),1);
            Texture2D hover=Bordered(fill,Color.Lerp(accent,Color.white,.26f),1);
            States(style,normal,hover,hover,active?Rgb(246,249,253):Color.Lerp(accent,Color.white,.42f));
            style.fontStyle=active?FontStyle.Bold:FontStyle.Normal;
            return style;
        }
        internal GUIStyle PaintSliderThumb(Color color)
        {
            color.a=1f;
            if(paintThumb==null)
            {
                paintThumb=new GUIStyle(Skin.horizontalSliderThumb);
                paintThumbNormal=Texture(5,5);paintThumbHover=Texture(5,5);
                States(paintThumb,paintThumbNormal,paintThumbHover,paintThumbHover,Color.white);
                lastPaintThumbColor=new Color(-1,-1,-1,-1);
            }
            if(color!=lastPaintThumbColor)
            {
                // Reuse these tiny textures; moving a color slider must not
                // allocate new theme textures on every GUI repaint.
                Color outline=color.grayscale>.72f?Rgb(75,87,105):Rgb(234,240,248);
                for(int y=0;y<5;y++)for(int x=0;x<5;x++)
                {
                    bool edge=x==0||y==0||x==4||y==4;
                    paintThumbNormal.SetPixel(x,y,edge?outline:color);
                    paintThumbHover.SetPixel(x,y,edge?Color.white:Color.Lerp(color,Color.white,.12f));
                }
                paintThumbNormal.Apply();paintThumbHover.Apply();lastPaintThumbColor=color;
            }
            return paintThumb;
        }
        private GUIStyle NavigationStyle(Color fill,Color accent,bool active)
        {
            var style=new GUIStyle(WrappedButton);
            Color background=active?Color.Lerp(fill,accent,.32f):fill;
            Texture2D normal=Bordered(background,active?accent:Color.Lerp(fill,accent,.44f),1);
            // Both textures have identical nine-slice geometry and fill.
            // Hover changes only the one-pixel outline, never the whole tab.
            Texture2D hover=Bordered(background,Color.Lerp(accent,Color.white,.3f),1);
            States(style,normal,hover,hover,Rgb(237,242,250));
            style.border=new RectOffset(1,1,1,1);style.overflow=new RectOffset();
            style.fontStyle=active?FontStyle.Bold:FontStyle.Normal;
            style.padding=new RectOffset(9,9,7,7);
            return style;
        }
        private GUIStyle ScrollbarTrack(bool vertical,Color text)
        {
            var style=new GUIStyle();Texture2D track=Flat(Rgb(11,18,29));
            States(style,track,track,track,text);style.border=new RectOffset();
            style.padding=new RectOffset(2,2,2,2);style.margin=new RectOffset(3,3,3,3);style.overflow=new RectOffset();
            style.fixedWidth=vertical?18:0;style.fixedHeight=vertical?0:18;
            style.stretchWidth=!vertical;style.stretchHeight=vertical;return style;
        }
        private GUIStyle ScrollbarThumb(bool vertical,Color text)
        {
            var style=new GUIStyle();
            Texture2D normal=Bordered(Rgb(53,77,105),Rgb(75,101,133),1);
            Texture2D hover=Bordered(Rgb(53,77,105),Accent,1);
            States(style,normal,hover,Bordered(Color.Lerp(Rgb(53,77,105),Accent,.28f),Accent,1),text);
            style.border=new RectOffset(1,1,1,1);style.padding=new RectOffset();style.margin=new RectOffset();style.overflow=new RectOffset();
            style.fixedWidth=vertical?14:0;style.fixedHeight=vertical?0:14;
            style.stretchWidth=!vertical;style.stretchHeight=vertical;return style;
        }
        private GUIStyle ScrollbarArrow(bool vertical,bool forward,Color text)
        {
            var style=new GUIStyle();Texture2D normal=ArrowTexture(vertical,forward,Rgb(110,134,164));
            Texture2D hover=ArrowTexture(vertical,forward,Accent);States(style,normal,hover,hover,text);
            style.fixedWidth=18;style.fixedHeight=18;style.border=new RectOffset();
            style.margin=new RectOffset();style.padding=new RectOffset();style.overflow=new RectOffset();return style;
        }
        private Texture2D ArrowTexture(bool vertical,bool forward,Color color)
        {
            var texture=Texture(18,18);
            for(int y=0;y<18;y++)for(int x=0;x<18;x++)
            {
                int along=vertical?(forward?y:17-y):(forward?17-x:x);
                int across=vertical?x:y;
                bool arrow=along>=7&&along<=10&&Math.Abs(across-8)<=along-7;
                texture.SetPixel(x,y,arrow?color:Rgb(11,18,29));
            }
            texture.Apply();return texture;
        }
        private GUIStyle CategoryFilter(Color normal,Color selected)
        {
            var style=new GUIStyle(Skin.button);
            States(style,Bordered(normal,normal,2,true),Bordered(normal,new Color(.7f,.8f,.9f,1f),2,true),Bordered(selected,Color.white,2,true),Color.white);
            style.border=new RectOffset(2,2,2,2);style.alignment=TextAnchor.MiddleCenter;
            return style;
        }
        private GUIStyle PanelStyle(Color fill,Color border,int thickness,bool linear=true)
        {
            var texture=Bordered(fill,border,thickness,linear);var style=new GUIStyle();
            States(style,texture,texture,texture,Color.white);style.border=new RectOffset(thickness,thickness,thickness,thickness);
            return style;
        }
        private Texture2D Bordered(Color fill,Color border,int thickness,bool linear=true)
        {
            int size=thickness*2+1;var texture=Texture(size,size,linear);
            for(int y=0;y<size;y++)for(int x=0;x<size;x++)
                texture.SetPixel(x,y,x<thickness||y<thickness||x>=size-thickness||y>=size-thickness?border:fill);
            texture.Apply();return texture;
        }
        private GUIStyle Window(GUIStyle source,float alpha)
        {
            var style=new GUIStyle(source);Color fill=Rgb(8,11,16);fill.a=alpha;Texture2D background=Bordered(fill,Color.Lerp(Rgb(41,67,101),Accent,.4f),1);
            States(style,background,background,background,Color.white);style.border=new RectOffset(1,1,1,1);return style;
        }
        private static void States(GUIStyle style,Texture2D normal,Texture2D hover,Texture2D active,Color text)
        {
            style.normal.background=normal;style.hover.background=hover;style.active.background=active;style.focused.background=hover;
            foreach(var state in new[]{style.onNormal,style.onHover,style.onActive,style.onFocused})state.background=active;
            foreach(var state in new[]{style.normal,style.hover,style.active,style.focused,style.onNormal,style.onHover,style.onActive,style.onFocused})state.textColor=text;
        }
        private Texture2D SliderTrack(Color color)
        {
            var texture=Texture(1,30);
            for(int y=0;y<30;y++)texture.SetPixel(0,y,y>=13&&y<17?color:Color.clear);
            texture.Apply();return texture;
        }
        private Texture2D Flat(Color color)
        {
            var texture=Texture(1,1);texture.SetPixel(0,0,color);texture.Apply();return texture;
        }
        private Texture2D Checkbox(bool on,bool warning=false,Color? tint=null)
        {
            // Preserve the square at top left; transparent edges stretch behind
            // the label when a toggle receives a wide or multiline rectangle.
            var texture=Texture(19,19);
            for(int y=0;y<19;y++)for(int x=0;x<19;x++)
            {
                if(x==18||y==0){texture.SetPixel(x,y,new Color(0,0,0,0));continue;}
                int iy=y-1;
                bool border=x<2||iy<2||x>=16||iy>=16;
                bool tick=on&&((x>=4&&x<=8&&Math.Abs(iy-(12-x))<=1)||(x>=8&&x<=14&&Math.Abs(iy-(x-4))<=1));
                texture.SetPixel(x,y,tick?Color.white:border?(warning?new Color(1f,107f/255f,107f/255f,1f):Color.Lerp(tint??Accent,Color.white,.25f)):on?(warning?new Color(.70f,.12f,.12f,1f):Color.Lerp(tint??Accent,Color.black,.18f)):Rgb(13,20,33));
            }
            texture.Apply();return texture;
        }
        private Texture2D Texture(int width,int height,bool linear=true)
        {
            var texture=new Texture2D(width,height,TextureFormat.RGBA32,false,linear && PaintGameTarget.LinearUiTextures);texture.name="Clothing Fit UI";
            texture.hideFlags=HideFlags.HideAndDontSave;texture.filterMode=FilterMode.Point;textures.Add(texture);return texture;
        }
        public void Dispose()
        {
            if(Skin)UnityEngine.Object.Destroy(Skin);
            foreach(var texture in textures)if(texture)UnityEngine.Object.Destroy(texture);textures.Clear();
        }
    }
}
