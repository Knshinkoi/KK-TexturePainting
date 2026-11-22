using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // One reusable inline picker. Its host owns window/scroll input shielding.
    // Colors are display-space values: generated UI textures bypass sRGB sampling.
    internal sealed class ColorWheelPicker : IDisposable
    {
        private string openId;
        private static readonly List<ColorWheelPicker> openPickers = new List<ColorWheelPicker>();
        // Inline pickers remember the scroll host they were drawn in. Layout
        // for another window must not change the hit area of an open picker.
        internal sealed class HostClip
        {
            internal Rect Screen;
            internal bool HasBounds;
        }
        private static HostClip currentHost = new HostClip();
        private HostClip inlineHost;
        internal struct HostScope : IDisposable
        {
            private readonly HostClip previous;
            internal HostScope(HostClip host)
            {
                previous = currentHost;
                currentHost = host;
            }
            public void Dispose() { currentHost = previous; }
        }
        internal static void SetHostClip(Rect local)
        {
            if(Event.current.type!=EventType.Repaint)return;
            Vector2 top=GUIUtility.GUIToScreenPoint(new Vector2(local.xMin,local.yMin));
            Vector2 bottom=GUIUtility.GUIToScreenPoint(new Vector2(local.xMax,local.yMax));
            currentHost.Screen=Rect.MinMaxRect(top.x,top.y,bottom.x,bottom.y);currentHost.HasBounds=true;
        }
        private Rect swatchScreenBounds;
        private Rect panelScreenBounds;
        private bool hasScreenBounds;
        private bool ContainsScreenPoint(Vector2 screen)
        {
            // Keep these separate: the empty label row beside the swatch is
            // outside the picker, even though it lies above the expanded panel.
            if(popup)return swatchScreenBounds.Contains(screen) || panelScreenBounds.Contains(screen);
            return (swatchScreenBounds.Contains(screen) || panelScreenBounds.Contains(screen))
                && (inlineHost == null || !inlineHost.HasBounds || inlineHost.Screen.Contains(screen));
        }
        // Run before window controls consume MouseDown. Dismissal never starts
        // a stroke or activates a control hidden beneath this inline picker.
        internal static void HandleGlobalDismissal()
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.MouseDown || GUIUtility.hotControl != 0) return;
            Vector2 screen = GUIUtility.GUIToScreenPoint(e.mousePosition);
            for (int i = openPickers.Count - 1; i >= 0; i--)
            {
                ColorWheelPicker item = openPickers[i];
                if (item.CursorPopupOpen) continue; // Its full-screen modal owns the dismissal press.
                bool inside=item.ContainsScreenPoint(screen);
                if (item.IsOpen && item.hasScreenBounds && !inside)
                { item.Close(); e.Use(); return; }
            }
        }
        private float hue,saturation=1f,brightness=1f,alpha=1f;
        private Color lastValue;
        private Texture2D wheel;
        private GUIStyle markerStyle,tipStyle;
        private int wheelControl;
        private bool disposed;
        private readonly Dictionary<string,Color> presentedColors=new Dictionary<string,Color>();
        private string lastDrawId;
        internal bool IsOpen {get{return openId!=null;}}
        internal string OpenId {get{return openId;}}

        internal Color Draw(string id,string label,Color current,UiTheme theme,string context)
        {return Draw(id,label,current,theme,context,false);}

        internal Color Draw(string id,string label,Color current,UiTheme theme,string context,bool largeSwatch)
        {
            if(disposed)return current;
            // The first visit restores the preference; later external changes
            // (for example the eyedropper) remain authoritative.
            current=Prepare(id,current);
            EnsureStyles();
            if(UiFlow.Active)return DrawFlow(id,label,current,theme,context);
            GUILayout.BeginHorizontal();
            GUILayout.Label(label,GUILayout.ExpandWidth(true));
            bool toggle=GUILayout.Button(new GUIContent("", "Choose a color. Click the color or arrow to open the picker. " + (id.StartsWith("texture-paint-") ? "While editing, double middle-click the model or the 2D image to open the current brush color at the pointer. " : "") + "Done, a click outside, or a click in the empty space beside this color closes it and keeps your choice. The wheel chooses hue and saturation. Choosing on the wheel from pure black restores brightness so a new color is visible."+
                (largeSwatch && (label=="Paint color" || label=="Mask value")?" This brush color carries across the main color, Line mask, Detail mask, Color mask and unlocked Alpha mask.":"")),GUILayout.Width(largeSwatch?122:78),GUILayout.Height(largeSwatch?38:28));
            Rect button=GUILayoutUtility.GetLastRect();
            if(Event.current.type==EventType.Repaint)
            {
                DrawSwatch(new Rect(button.x+6,button.y+5,button.width-29,button.height-10),context=="Alpha"||context=="Mask alpha"?new Color(current.a,current.a,current.a,1f):current);
                GUI.Label(new Rect(button.xMax-21,button.center.y-11,18,22),openId==id?"▲":"▼");
            }
            GUILayout.EndHorizontal();
            if(toggle)
            {
                bool opening=openId!=id;Close();
                if(opening){openId=id;openPickers.Add(this);hasScreenBounds=false;SetColor(current);GUIUtility.keyboardControl=0;popup=false;}
            }
            if(openId!=id)return current;
            if(!Same(current,lastValue))SetColor(current);
            GUILayout.BeginVertical(theme==null?GUI.skin.box:theme.MeshPanel);
            current=Body(id,context,current,theme);
            if(GUILayout.Button("Done"))Close();
            GUILayout.EndVertical();
            if (IsOpen && Event.current.type == EventType.Repaint)
            {
                Rect panel = GUILayoutUtility.GetLastRect();
                Vector2 top = GUIUtility.GUIToScreenPoint(new Vector2(button.x,button.y));
                Vector2 bottom = GUIUtility.GUIToScreenPoint(new Vector2(button.xMax,button.yMax));
                swatchScreenBounds = new Rect(top.x,top.y,bottom.x-top.x,bottom.y-top.y);
                top = GUIUtility.GUIToScreenPoint(new Vector2(panel.x,panel.y));
                bottom = GUIUtility.GUIToScreenPoint(new Vector2(panel.xMax,panel.yMax));
                panelScreenBounds = new Rect(top.x,top.y,bottom.x-top.x,bottom.y-top.y);hasScreenBounds=true;
                inlineHost = currentHost;
            }
            lastValue=current;
            ColorPreferences.Set(id,current);presentedColors[id]=current;
            return current;
        }

        private Color Prepare(string id,Color current)
        {
            Color presented;
            if(lastDrawId!=id||!presentedColors.TryGetValue(id,out presented)||Same(current,presented))current=ColorPreferences.Get(id,current);
            else ColorPreferences.Set(id,current);
            presentedColors[id]=current;lastDrawId=id;
            return current;
        }

        // The wheel, sliders and presets. Shared by the inline panel and the
        // Paint toolbar's drop-down panel (By Claude, 0.43.30).
        private Color Body(string id,string context,Color current,UiTheme theme, bool compact = false)
        {
            if(context=="Alpha"||context=="Mask alpha")
            {
                bool mask=context=="Mask alpha";
                GUILayout.Label(mask?"Alpha channel value: "+Mathf.RoundToInt(alpha*100f)+"%":"Transparency: "+Mathf.RoundToInt(alpha*100f)+"% opaque");
                alpha=GUILayout.HorizontalSlider(alpha,0f,1f);
                GUILayout.BeginHorizontal();
                if(GUILayout.Button(new GUIContent(mask?"0%":"Transparent", mask?"Alpha channel: zero":"Alpha 0: transparent")))alpha=0f;
                if(GUILayout.Button(new GUIContent(mask?"100%":"Opaque", mask?"Alpha channel: full value":"Alpha 1: opaque")))alpha=1f;
                GUILayout.EndHorizontal();
                GUILayout.Label(mask?"Changes only the alpha data channel; its meaning depends on the material.":"Changes transparency only. The texture's colors are kept.",tipStyle);
                current=new Color(current.r,current.g,current.b,alpha);
            }
            else
            {
                EnsureWheel();
                float radius = compact ? 67f : 105f;
                float markerRadius = radius + 14f;
                Rect area=GUILayoutUtility.GetRect(compact ? 192f : 270f, 2f * radius + 40f, GUILayout.ExpandWidth(true));
                Rect disc=new Rect(area.center.x-radius,area.y+20f,2f*radius,2f*radius);
                Vector2 center=disc.center;
                string hovered=DrawWheel(id,disc,context);
                for(int i=0;i<3;i++)
                {
                    float h=i/3f;Vector2 direction=Direction(h);
                    Rect marker=new Rect(center.x+direction.x*markerRadius-14f,center.y+direction.y*markerRadius-13f,28,26);
                    string primary=i==0?"Red":i==1?"Green":"Blue";
                    string tooltip=Explain(context,primary);
                    Color before=GUI.color;GUI.color=HSV(h,1f,1f,1f);
                    bool picked=GUI.Button(marker,new GUIContent(i==0?"R":i==1?"G":"B",tooltip),markerStyle);
                    GUI.color=before;
                    if(picked){hue=h;saturation=brightness=1f;}
                    if(marker.Contains(Event.current.mousePosition))hovered=tooltip;
                }
                GUILayout.Label("Saturation: "+Mathf.RoundToInt(saturation*100f)+"%");
                saturation=GUILayout.HorizontalSlider(saturation,0f,1f);
                GUILayout.Label("Brightness: "+Mathf.RoundToInt(brightness*100f)+"%");
                brightness=GUILayout.HorizontalSlider(brightness,0f,1f);
                GUILayout.BeginHorizontal();
                Color[] presets={Color.red,Color.green,Color.blue,Color.white,Color.black};
                string[] names={"Red","Green","Blue","White","Black"};
                for(int i=0;i<presets.Length;i++)
                {
                    bool picked=GUILayout.Button(new GUIContent("",Explain(context,names[i])),GUILayout.Height(28),GUILayout.MinWidth(28));
                    Rect swatch=GUILayoutUtility.GetLastRect();
                    if(Event.current.type==EventType.Repaint)DrawSwatch(new Rect(swatch.x+4,swatch.y+4,swatch.width-8,swatch.height-8),presets[i]);
                    if(picked){float a=current.a;SetColor(presets[i]);alpha=a;}
                    if(swatch.Contains(Event.current.mousePosition))hovered=Explain(context,names[i]);
                }
                GUILayout.EndHorizontal();
                current=HSV(hue,saturation,brightness,current.a);
                GUILayout.BeginHorizontal();GUILayout.Label("Preview",GUILayout.Width(65));
                Rect preview=GUILayoutUtility.GetRect(90,28,GUILayout.ExpandWidth(true));
                if(Event.current.type==EventType.Repaint)DrawSwatch(preview,current);
                GUILayout.EndHorizontal();
                if(context=="Line mask"||context=="Detail mask"||context=="Clothing color mask"||context=="Clothing color mask 4"||context=="Material ColorMask")
                    GUILayout.Label(string.IsNullOrEmpty(hovered)?"Hover over the main colors or their sections for channel guidance.":hovered,tipStyle,GUILayout.MinHeight(58));
            }
            return current;
        }

        // ---- By Claude (0.43.30): compact form for the Paint toolbar ----
        // The swatch sits in the toolbar; the wheel opens in a panel above it.
        private bool popup;
        private string popupContext,popupLabel;
        private Rect popupAnchor;
        private static readonly GUIContent flowLabel=new GUIContent();
        private const string CompactHint="Choose a color. Click to open the picker above the toolbar. Done or a click outside closes it and keeps your choice.";
        internal bool PopupOpen{get{return openId!=null&&popup;}}
        internal string PopupLabel{get{return popupLabel;}}
        internal Rect PopupAnchor{get{return popupAnchor;}}
        internal string PopupContext{get{return popup?popupContext:null;}} // By Claude (0.43.31)

        private Color DrawFlow(string id,string label,Color current,UiTheme theme,string context)
        {
            UiFlow.Flush();
            flowLabel.text=label;flowLabel.tooltip=null;flowLabel.image=null;
            GUIStyle style=UiFlow.SingleLine(GUI.skin.label);
            float text=style.CalcSize(flowLabel).x+6f;
            Rect unit=UiFlow.Place(text+72f,26f);
            GUI.Label(new Rect(unit.x,unit.y,text,unit.height),label,style);
            return Compact(new Rect(unit.xMax-72f,unit.y,72f,unit.height),id,label,current,context,true);
        }

        // A swatch at an exact place (the toolbar's first row).
        internal Color DrawAt(Rect button,string id,string label,Color current,UiTheme theme,string context)
        {
            if(disposed)return current;
            current=Prepare(id,current);
            EnsureStyles();
            return Compact(button,id,label,current,context,false);
        }

        private Color Compact(Rect button,string id,string label,Color current,string context,bool arrow)
        {
            bool alphaOnly=context=="Alpha"||context=="Mask alpha";
            bool toggle=GUI.Button(button,UiExplanations.Content(new GUIContent("",CompactHint)));
            if(Event.current.type==EventType.Repaint)
            {
                Rect fill=arrow?new Rect(button.x+5,button.y+5,button.width-28,button.height-10):new Rect(button.x+4,button.y+4,button.width-8,button.height-8);
                DrawSwatch(fill,alphaOnly?new Color(current.a,current.a,current.a,1f):current);
                if(arrow)GUI.Label(new Rect(button.xMax-21,button.center.y-11,18,22),openId==id?"▲":"▼");
            }
            if(toggle)
            {
                bool opening=openId!=id;Close();
                if(opening){openId=id;openPickers.Add(this);hasScreenBounds=false;SetColor(current);GUIUtility.keyboardControl=0;popup=true;}
            }
            if(openId!=id)return current;
            popup=true;popupContext=context;popupLabel=label;
            if(!Same(current,lastValue))SetColor(current);
            // The panel above the toolbar edits hue, saturation, brightness and alpha.
            current=alphaOnly?new Color(current.r,current.g,current.b,alpha):HSV(hue,saturation,brightness,current.a);
            if(Event.current.type==EventType.Repaint)
            {
                Vector2 corner=GUIUtility.GUIToScreenPoint(new Vector2(button.x,button.y));
                popupAnchor=swatchScreenBounds=new Rect(corner.x,corner.y,button.width,button.height);
            }
            lastValue=current;
            ColorPreferences.Set(id,current);presentedColors[id]=current;
            return current;
        }

        // Drawn by the toolbar inside its drop-down panel, with normal layout.
        internal bool CursorPopupOpen { get { return openId == "cursor-popup"; } }

        internal void OpenCursorPopup(Color value, Rect bounds)
        {
            Close();
            EnsureStyles();
            openId = "cursor-popup";
            popup = false;
            inlineHost = null;
            swatchScreenBounds = new Rect();
            panelScreenBounds = bounds;
            hasScreenBounds = true;
            SetColor(value);
            openPickers.Add(this);
            GUIUtility.keyboardControl = 0;
        }

        internal Color DrawCursorPopup(Rect bounds, string context, UiTheme theme)
        {
            panelScreenBounds = bounds;
            lastValue = Body(openId, context, lastValue, theme, true);
            if (GUILayout.Button("Done")) Close();
            return lastValue;
        }

        internal void DrawPopupBody(UiTheme theme)
        {
            if(disposed||popupContext==null)return;
            string id=openId??string.Empty;
            Body(id,popupContext,lastValue,theme);
            if(GUILayout.Button("Done"))Close();
        }
        internal void SetPopupBounds(Rect screen)
        {
            if(openId==null||!popup)return;
            panelScreenBounds=screen;hasScreenBounds=true;
        }

        private string DrawWheel(string id,Rect disc,string context)
        {
            Event e=Event.current;Vector2 center=disc.center;float radius=disc.width*.5f;
            int control=GUIUtility.GetControlID(id.GetHashCode()^0x436F6C,FocusType.Passive,disc);
            Vector2 delta=e.mousePosition-center;float distance=delta.magnitude;
            if(GUI.enabled&&e.type==EventType.MouseDown&&e.button==0&&distance<=radius)
            {wheelControl=control;GUIUtility.hotControl=control;SetPoint(delta,radius);e.Use();}
            else if(GUIUtility.hotControl==control&&wheelControl==control&&e.type==EventType.MouseDrag)
            {SetPoint(delta,radius);e.Use();}
            else if(GUIUtility.hotControl==control&&wheelControl==control&&e.type==EventType.MouseUp)
            {GUIUtility.hotControl=0;wheelControl=0;e.Use();}
            if(e.type==EventType.Repaint)
            {
                Color old=GUI.color;GUI.color=GUI.enabled?Color.white:new Color(.4f,.4f,.4f,1f);
                GUI.DrawTexture(disc,wheel);
                // Boundaries are visual guides, not color snapping regions.
                for(int i=0;i<3;i++)DrawLine(center,center+Direction((i+.5f)/3f)*(radius-1),new Color(1f,1f,1f,.4f),1f);
                Vector2 point=center+Direction(hue)*(saturation*radius);
                DrawSwatch(new Rect(point.x-5,point.y-5,10,10),HSV(hue,saturation,brightness,1f));
                GUI.color=old;
            }
            if(distance>radius+10f)return null;
            float angle=HueFromPoint(delta);
            int dominant=(int)Math.Floor(angle*3f+.5f)%3;
            return Explain(context,dominant==0?"Red":dominant==1?"Green":"Blue");
        }
        private void SetPoint(Vector2 delta,float radius)
        {
            hue=HueFromPoint(delta);saturation=Mathf.Clamp01(delta.magnitude/radius);
            // The wheel displays full-brightness hues. A deliberate wheel choice
            // must escape true black, while preserving nonzero brightness choices.
            if(brightness<=.000001f)brightness=1f;
        }
        private static float HueFromPoint(Vector2 point)
        {float value=(float)(Math.Atan2(point.x,-point.y)/(Math.PI*2));return value<0?value+1f:value;}
        private static Vector2 Direction(float h)
        {double angle=h*Math.PI*2;return new Vector2((float)Math.Sin(angle),-(float)Math.Cos(angle));}

        private void EnsureWheel()
        {
            if(wheel)return;
            const int size=224;wheel=new Texture2D(size,size,TextureFormat.RGBA32,false,true);
            wheel.name="Clothing Fit color wheel";wheel.hideFlags=HideFlags.HideAndDontSave;wheel.filterMode=FilterMode.Bilinear;wheel.wrapMode=TextureWrapMode.Clamp;
            var pixels=new Color32[size*size];float radius=(size-2)*.5f;
            for(int y=0;y<size;y++)for(int x=0;x<size;x++)
            {
                // Texture rows are bottom-up; GUI geometry is top-down.
                Vector2 point=new Vector2(x-(size-1)*.5f,(size-1)*.5f-y);float distance=point.magnitude;
                float edge=Mathf.Clamp01(radius+.5f-distance);
                pixels[y*size+x]=HSV(HueFromPoint(point),Mathf.Clamp01(distance/radius),1f,edge);
            }
            wheel.SetPixels32(pixels);wheel.Apply(false,true);
        }
        private void EnsureStyles()
        {
            if(markerStyle!=null)return;
            markerStyle=new GUIStyle(GUI.skin.button);markerStyle.alignment=TextAnchor.MiddleCenter;
            markerStyle.fontStyle=FontStyle.Bold;markerStyle.padding=new RectOffset();markerStyle.margin=new RectOffset();
            tipStyle=new GUIStyle(GUI.skin.label);tipStyle.wordWrap=true;tipStyle.fontSize=Math.Max(14,GUI.skin.label.fontSize+1);
            tipStyle.normal.textColor=new Color(.94f,.96f,1f,1f);tipStyle.padding=new RectOffset(4,4,9,10);
        }
        private void SetColor(Color color)
        {
            ToHSV(color,out hue,out saturation,out brightness);alpha=color.a;lastValue=color;
        }
        internal static Color HSV(float h,float s,float v,float a)
        {
            h=h-(float)Math.Floor(h);s=Mathf.Clamp01(s);v=Mathf.Clamp01(v);
            float sector=h*6f;int i=(int)Math.Floor(sector);float f=sector-i;
            float p=v*(1f-s),q=v*(1f-s*f),t=v*(1f-s*(1f-f));
            switch(i%6){case 0:return new Color(v,t,p,a);case 1:return new Color(q,v,p,a);case 2:return new Color(p,v,t,a);case 3:return new Color(p,q,v,a);case 4:return new Color(t,p,v,a);default:return new Color(v,p,q,a);}
        }
        internal static void ToHSV(Color value,out float h,out float s,out float v)
        {
            float lo=Math.Min(value.r,Math.Min(value.g,value.b));v=Math.Max(value.r,Math.Max(value.g,value.b));float delta=v-lo;
            s=v<=0?0:delta/v;h=0;
            if(delta<=.000001f)return;
            if(v==value.r)h=(value.g-value.b)/delta;
            else if(v==value.g)h=2f+(value.b-value.r)/delta;
            else h=4f+(value.r-value.g)/delta;
            h/=6f;if(h<0)h+=1f;
        }
        internal static string Explain(string context,string color)
        {
            if(context=="Material ColorMask")
            {
                if(color=="Black")return "Black clears all three RGB channels.";
                if(color=="White")return "White fills all three RGB channels.";
                return color + " marks the matching region in this material's ColorMask.";
            }
            if(context=="Clothing color mask" || context=="Clothing color mask 4")
            {
                if(color=="Black")return "Black keeps the original fabric color in this area.";
                if(color=="Red")return context=="Clothing color mask 4" ? "Red assigns this area to Maker's Color 4 on this clothing piece." : "Red assigns this area to Maker's Color 1.";
                if(color=="Green")return "Green assigns this area to Maker's Color 2.";
                if(color=="Blue")return "Blue assigns this area to Maker's Color 3.";
                if(color=="White")return "White fills all three channels. On standard clothing, Color 3 takes priority.";
            }
            if(context=="Detail mask")
            {
                if(color=="Red")return "Red: highlight / shine pattern. Its response depends on the shader's specular settings.";
                if(color=="Green")return "Green: painted shading; can also reduce rim lighting.";
                if(color=="Blue")return "Blue: reduces silhouette outlines and rim lighting. Some clothing settings also use it for surface lines.";
            }
            if(context=="Line mask")
            {
                if(color=="Red")return "Red: body detail lines; clothing shaders may use it for alternate or metallic shading.";
                if(color=="Green")return "Green: drawn surface lines. Some clothing settings use Detail mask blue instead.";
                if(color=="Blue")return "Blue: painted shadow accents, combined with the material's shading settings.";
            }
            if(context=="Line mask"||context=="Detail mask")
            {if(color=="White")return "White: all three color channels at full value. Alpha is kept.";if(color=="Black")return "Black: all three color channels at zero. Alpha is kept.";}
            return color;
        }
        private static bool Same(Color a,Color b)
        {return Math.Abs(a.r-b.r)<.000001f&&Math.Abs(a.g-b.g)<.000001f&&Math.Abs(a.b-b.b)<.000001f&&Math.Abs(a.a-b.a)<.000001f;}
        internal static void DrawSwatch(Rect rect,Color fill)
        {
            Color before=GUI.color;
            if(!GUI.enabled){float gray=fill.grayscale*.55f+.15f;fill=new Color(gray,gray,gray,1f);}
            GUI.color=Color.white;GUI.DrawTexture(rect,Texture2D.whiteTexture);
            Rect inside=new Rect(rect.x+1,rect.y+1,Math.Max(0,rect.width-2),Math.Max(0,rect.height-2));
            GUI.color=Color.black;GUI.DrawTexture(inside,Texture2D.whiteTexture);
            inside=new Rect(rect.x+2,rect.y+2,Math.Max(0,rect.width-4),Math.Max(0,rect.height-4));
            GUI.color=fill;GUI.DrawTexture(inside,Texture2D.whiteTexture);GUI.color=before;
        }
        private static void DrawLine(Vector2 from,Vector2 to,Color color,float width)
        {
            Matrix4x4 matrix=GUI.matrix;Color before=GUI.color;
            Vector2 delta=to-from;PreviewGuiGeometry.Rotate((float)(Math.Atan2(delta.y,delta.x)*180/Math.PI),from);
            GUI.color=color;GUI.DrawTexture(new Rect(from.x,from.y-width*.5f,delta.magnitude,width),Texture2D.whiteTexture);
            GUI.matrix=matrix;GUI.color=before;
        }
        internal bool HandleOutsideInput(Rect ownedWindow)
        {
            if(!IsOpen)return false;
            if(CursorPopupOpen)return true;
            Event e=Event.current;
            if(CancelKey.Pressed(e)){Close();e.Use();return true;} // By Claude (0.43.68): Backspace, not Escape
            if(e.type==EventType.MouseDown&&!ownedWindow.Contains(e.mousePosition)&&!ContainsScreenPoint(GUIUtility.GUIToScreenPoint(e.mousePosition))){Close();e.Use();return true;}
            return true;
        }
        internal void Close()
        {
            openId=null;openPickers.Remove(this);hasScreenBounds=false;
            if(wheelControl!=0&&GUIUtility.hotControl==wheelControl)GUIUtility.hotControl=0;
            wheelControl=0;
        }
        public void Dispose()
        {
            Close();if(wheel)UnityEngine.Object.Destroy(wheel);wheel=null;disposed=true;
        }
    }
}
