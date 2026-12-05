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
        // By Claude (0.50.154): the Rainbow brush button. The owner decides where it is offered (id, context)
        // and keeps the on/off state; pickers without an owner never show it.
        internal Func<string,string,bool> RainbowOffered;
        internal Func<bool> RainbowOn;
        internal Action RainbowToggle;
        internal const string RainbowHint="Rainbow brush. While on, the brush color glides around the color wheel at a steady speed and changes direction now and then, so your strokes come out in rainbow colors. Saturation and Brightness stay as you set them. It keeps going after Done; click it again to stop.";
        private static Texture2D rainbowIcon;
        private bool RainbowShown(string id,string context){return RainbowOffered!=null&&RainbowOffered(id,context);}
        private bool RainbowActive(string id,string context){return RainbowShown(id,context)&&RainbowOn!=null&&RainbowOn();}
        internal static Texture2D RainbowIcon{get{if(!rainbowIcon)rainbowIcon=MakeRainbowIcon();return rainbowIcon;}}
        // Four arcs (red, yellow, green, blue) on a 48 px square, drawn at about 18 px.
        internal static Texture2D MakeRainbowIcon()
        {
            const int size=48;
            var texture=new Texture2D(size,size,TextureFormat.RGBA32,false,PaintGameTarget.LinearUiTextures);
            texture.name="Texture Painting rainbow icon";texture.hideFlags=HideFlags.HideAndDontSave;
            texture.filterMode=FilterMode.Bilinear;texture.wrapMode=TextureWrapMode.Clamp;
            Color[] bands={new Color(1f,.37f,.37f,1f),new Color(1f,.81f,.25f,1f),new Color(.31f,.85f,.54f,1f),new Color(.35f,.65f,1f,1f)};
            float[] radii={18f,13.4f,8.8f,4.2f};
            var pixels=new Color32[size*size];
            // Texture rows are bottom-up: the arcs open downward on screen around (24, 36) in GUI terms.
            Vector2 center=new Vector2(24f,12f);
            for(int y=0;y<size;y++)for(int x=0;x<size;x++)
            {
                Vector2 point=new Vector2(x+.5f,y+.5f)-center;
                float above=Mathf.Clamp01(point.y+.5f),best=0f;Color color=Color.clear;
                for(int i=0;i<radii.Length;i++)
                {
                    float cover=Mathf.Clamp01(2.2f-Mathf.Abs(point.magnitude-radii[i]))*above;
                    if(cover>best){best=cover;color=bands[i];}
                }
                pixels[y*size+x]=new Color(color.r,color.g,color.b,best);
            }
            texture.SetPixels32(pixels);texture.Apply(false,true);
            return texture;
        }
        private void DrawRainbowButton()
        {
            bool on=RainbowOn!=null&&RainbowOn();
            bool clicked=GUILayout.Button(new GUIContent("",RainbowHint),GUILayout.Width(30f),GUILayout.Height(24f));
            Rect button=GUILayoutUtility.GetLastRect();
            if(Event.current.type==EventType.Repaint)
            {
                Color before=GUI.color;
                GUI.color=new Color(1f,1f,1f,on?1f:.5f);
                GUI.DrawTexture(new Rect(button.center.x-9f,button.center.y-9f,18f,18f),RainbowIcon);
                if(on)
                {
                    GUI.color=Color.white;
                    GUI.DrawTexture(new Rect(button.x,button.y,button.width,2f),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(button.x,button.yMax-2f,button.width,2f),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(button.x,button.y,2f,button.height),Texture2D.whiteTexture);
                    GUI.DrawTexture(new Rect(button.xMax-2f,button.y,2f,button.height),Texture2D.whiteTexture);
                }
                GUI.color=before;
            }
            if(clicked&&RainbowToggle!=null)RainbowToggle();
        }
        // By Claude (0.50.155): the Rainbow speed slider, under the rainbow button at the right of the wheel,
        // shown only while the rainbow runs. Drawn by hand: the theme styles horizontal sliders only.
        internal const string RainbowSpeedHint="Rainbow speed: how fast the brush color moves around the color wheel. Top is fast (around the wheel in 2 seconds), bottom is slow (32 seconds); the middle, 1×, takes 8 seconds. The speed stays steady; only the direction changes now and then.";
        private GUIStyle rainbowSmall;
        private void DrawRainbowSpeed(Rect area)
        {
            if(rainbowSmall==null)
            {
                rainbowSmall=new GUIStyle(GUI.skin.label){alignment=TextAnchor.MiddleCenter,fontSize=Math.Max(10,GUI.skin.label.fontSize-3),
                    wordWrap=false,clipping=TextClipping.Overflow,padding=new RectOffset(),margin=new RectOffset()};
                rainbowSmall.normal.textColor=new Color(.55f,.61f,.71f,1f);
            }
            float x=area.xMax-15f;
            Rect fast=new Rect(x-20f,area.y+2f,40f,14f);
            Rect track=new Rect(x-3f,area.y+22f,6f,Mathf.Max(40f,area.height-74f));
            Rect slow=new Rect(x-20f,track.yMax+6f,40f,14f);
            Rect shown=new Rect(x-24f,slow.yMax+2f,48f,14f);
            Rect hit=new Rect(track.x-9f,track.y-8f,track.width+18f,track.height+16f);
            float speed=RainbowPreferences.Speed;
            int control=GUIUtility.GetControlID(0x52425350,FocusType.Passive,hit);
            Event e=Event.current;
            if(GUI.enabled&&e.type==EventType.MouseDown&&e.button==0&&hit.Contains(e.mousePosition))
            {
                GUIUtility.hotControl=control;
                speed=RainbowPreferences.FromFraction((e.mousePosition.y-track.y)/track.height);RainbowPreferences.Speed=speed;e.Use();
            }
            else if(GUIUtility.hotControl==control&&e.type==EventType.MouseDrag)
            {speed=RainbowPreferences.FromFraction((e.mousePosition.y-track.y)/track.height);RainbowPreferences.Speed=speed;e.Use();}
            else if(GUIUtility.hotControl==control&&e.type==EventType.MouseUp){GUIUtility.hotControl=0;e.Use();}
            if(e.type!=EventType.Repaint)return;
            Color before=GUI.color;
            GUI.color=new Color(53f/255f,75f/255f,101f/255f,1f);GUI.DrawTexture(track,Texture2D.whiteTexture);
            GUI.color=before;
            float y=track.y+RainbowPreferences.ToFraction(speed)*track.height;
            bool held=GUIUtility.hotControl==control;
            GUI.skin.horizontalSliderThumb.Draw(new Rect(x-8f,y-7f,16f,14f),GUIContent.none,held||hit.Contains(e.mousePosition),held,false,false);
            GUI.Label(fast,"Fast",rainbowSmall);GUI.Label(slow,"Slow",rainbowSmall);
            GUI.Label(shown,RainbowPreferences.Label(speed),rainbowSmall);
            UiExplanations.HintRect(hit,RainbowSpeedHint,true);
        }
        // A small rainbow on the brush swatch while the rainbow runs, so a changing color is explained.
        private void DrawRainbowMark(Rect fill,string id,string context)
        {
            if(!RainbowActive(id,context)||fill.width<16f||fill.height<12f)return;
            float side=Mathf.Min(14f,fill.height);
            Rect mark=new Rect(fill.xMax-side-1f,fill.y+1f,side,side);
            Color before=GUI.color;GUI.color=new Color(0f,0f,0f,.55f);GUI.DrawTexture(mark,Texture2D.whiteTexture);
            GUI.color=Color.white;GUI.DrawTexture(mark,RainbowIcon);GUI.color=before;
        }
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
        {return Draw(id,label,current,theme,context,largeSwatch,null);}

        internal Color Draw(string id,string label,Color current,UiTheme theme,string context,bool largeSwatch,string swatchHint)
        {
            if(disposed)return current;
            // The first visit restores the preference; later external changes
            // (for example the eyedropper) remain authoritative.
            current=Prepare(id,current);
            EnsureStyles();
            if(UiFlow.Active)return DrawFlow(id,label,current,theme,context,swatchHint);
            GUILayout.BeginHorizontal();
            if(swatchHint==null)GUILayout.Label(label,GUILayout.ExpandWidth(true));
            else GUILayout.Label(new GUIContent(label,swatchHint),GUILayout.ExpandWidth(true));
            string hint=swatchHint ?? ("Choose a color. Click the color or arrow to open the picker. " + (id.StartsWith("texture-paint-") ? "While editing, double middle-click the model or the 2D image to open the current brush color at the pointer. " : "") + "Done, a click outside, or a click in the empty space beside this color closes it and keeps your choice. The wheel chooses hue and saturation. Choosing on the wheel from pure black restores brightness so a new color is visible."+
                (largeSwatch && (label=="Paint color" || label=="Mask value")?" This brush color carries across the main color, Line mask, Detail mask, Color mask and unlocked Alpha mask.":""));
            bool toggle=GUILayout.Button(new GUIContent("",hint),GUILayout.Width(largeSwatch?122:78),GUILayout.Height(largeSwatch?38:28));
            Rect button=GUILayoutUtility.GetLastRect();
            if(Event.current.type==EventType.Repaint)
            {
                Rect swatchFill=new Rect(button.x+6,button.y+5,button.width-29,button.height-10);
                DrawSwatch(swatchFill,context=="Alpha"||context=="Mask alpha"?new Color(current.a,current.a,current.a,1f):current);
                DrawRainbowMark(swatchFill,id,context); // By Claude (0.50.154)
                GUI.Label(new Rect(button.xMax-21,button.center.y-11,18,22),openId==id?"▲":"▼");
                if(swatchHint!=null)UiExplanations.HintRect(button,swatchHint,true);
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
        private bool useHex, colorTextFocused;
        private string colorText;
        private Color32 displayedRgb;

        internal static bool TryReadRgb(string text, bool hex, out Color32 value)
        {
            value = new Color32(0, 0, 0, 255);
            text = text.Trim();
            if (hex)
            {
                if (text.StartsWith("#")) text = text.Substring(1);
                uint packed;
                if (text.Length != 6 || !uint.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture, out packed)) return false;
                value = new Color32((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed, 255);
                return true;
            }
            string[] channels = text.Split(',');
            byte r, g, b;
            if (channels.Length != 3 || !byte.TryParse(channels[0], out r) ||
                !byte.TryParse(channels[1], out g) || !byte.TryParse(channels[2], out b)) return false;
            value = new Color32(r, g, b, 255);
            return true;
        }

        private static string FormatRgb(Color32 value, bool hex)
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                hex ? "#{0:X2}{1:X2}{2:X2}" : "{0}, {1}, {2}", value.r, value.g, value.b);
        }

        private static string FormatChannels(Color32 value, bool hex, bool alphaOnly)
        {
            if (!alphaOnly) return FormatRgb(value, hex);
            return hex ? "#" + value.a.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) :
                value.a.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static bool TryReadAlpha(string text, bool hex, out byte value)
        {
            text = text.Trim();
            if (hex && text.StartsWith("#")) text = text.Substring(1);
            value = 0;
            if (hex && text.Length != 2) return false;
            return byte.TryParse(text, hex ? System.Globalization.NumberStyles.AllowHexSpecifier :
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        private void DrawChannelEntry(string id, Color current, bool alphaOnly, string context = null)
        {
            Color shown = HSV(hue, saturation, brightness, current.a);
            var rgb = new Color32((byte)Mathf.RoundToInt(shown.r * 255f), (byte)Mathf.RoundToInt(shown.g * 255f),
                (byte)Mathf.RoundToInt(shown.b * 255f), (byte)Mathf.RoundToInt(alpha * 255f));
            string control = "rgb-entry-" + id;
            bool focused = GUI.GetNameOfFocusedControl() == control;
            if (colorText == null || (colorTextFocused && !focused) || rgb.r != displayedRgb.r ||
                rgb.g != displayedRgb.g || rgb.b != displayedRgb.b || alphaOnly && rgb.a != displayedRgb.a) colorText = FormatChannels(rgb, useHex, alphaOnly);
            displayedRgb = rgb;
            colorTextFocused = focused;
            GUILayout.BeginHorizontal();
            GUILayout.Label(alphaOnly ? "Alpha" : useHex ? "HEX" : "RGB", GUILayout.Width(38f));
            GUI.SetNextControlName(control);
            string typed = UnityEngine.GUILayout.TextField(colorText, 32, GUILayout.Width(118f));
            if (typed != colorText)
            {
                colorText = typed;
                Color32 parsed;
                byte opacity;
                if (alphaOnly && TryReadAlpha(typed, useHex, out opacity))
                {
                    displayedRgb.a = opacity;
                    alpha = opacity / 255f;
                }
                else if (!alphaOnly && TryReadRgb(typed, useHex, out parsed))
                {
                    displayedRgb = parsed;
                    // The toolbar applies HSV on its next draw. Keep its last presented color until then.
                    ToHSV(new Color(parsed.r / 255f, parsed.g / 255f, parsed.b / 255f, current.a),
                        out hue, out saturation, out brightness);
                }
            }
            bool hex = GUILayout.Toggle(useHex, new GUIContent("HEX", alphaOnly ? "Enter the alpha channel as 0–255 or two hexadecimal digits." : "Switch between decimal RGB and six hexadecimal digits."));
            if (hex != useHex) { useHex = hex; colorText = FormatChannels(displayedRgb, hex, alphaOnly); }
            if (!alphaOnly && RainbowShown(id, context)) { GUILayout.FlexibleSpace(); DrawRainbowButton(); } // By Claude (0.50.154): top right
            GUILayout.EndHorizontal();
        }

        private Color Body(string id,string context,Color current,UiTheme theme, bool compact = false)
        {
            DrawChannelEntry(id, current, context == "Alpha" || context == "Mask alpha", context);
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
                if(RainbowActive(id,context))DrawRainbowSpeed(area); // By Claude (0.50.155)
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
                GUILayout.Label("Saturation: "+Mathf.RoundToInt(saturation*100f)+"%"+(saturation<.05f&&RainbowActive(id,context)?"   ·   raise it to see the rainbow":"")); // By Claude (0.50.154)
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

        private Color DrawFlow(string id,string label,Color current,UiTheme theme,string context,string swatchHint)
        {
            UiFlow.Flush();
            flowLabel.text=label;flowLabel.tooltip=swatchHint;flowLabel.image=null;
            GUIStyle style=UiFlow.SingleLine(GUI.skin.label);
            float text=style.CalcSize(flowLabel).x+6f;
            Rect unit=UiFlow.Place(text+72f,26f);
            GUI.Label(new Rect(unit.x,unit.y,text,unit.height),flowLabel,style);
            return Compact(new Rect(unit.xMax-72f,unit.y,72f,unit.height),id,label,current,context,true,swatchHint);
        }

        // A swatch at an exact place (the toolbar's first row).
        internal Color DrawAt(Rect button,string id,string label,Color current,UiTheme theme,string context)
        {
            if(disposed)return current;
            current=Prepare(id,current);
            EnsureStyles();
            return Compact(button,id,label,current,context,false);
        }

        private Color Compact(Rect button,string id,string label,Color current,string context,bool arrow,string swatchHint=null)
        {
            bool alphaOnly=context=="Alpha"||context=="Mask alpha";
            bool toggle=GUI.Button(button,UiExplanations.Content(new GUIContent("",swatchHint ?? CompactHint)));
            if(Event.current.type==EventType.Repaint)
            {
                Rect fill=arrow?new Rect(button.x+5,button.y+5,button.width-28,button.height-10):new Rect(button.x+4,button.y+4,button.width-8,button.height-8);
                DrawSwatch(fill,alphaOnly?new Color(current.a,current.a,current.a,1f):current);
                DrawRainbowMark(fill,id,context); // By Claude (0.50.154)
                if(arrow)GUI.Label(new Rect(button.xMax-21,button.center.y-11,18,22),openId==id?"▲":"▼");
                if(swatchHint!=null)UiExplanations.HintRect(button,swatchHint,true);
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
        { return DrawCursorPopup(bounds, context, theme, lastValue); }

        // By Claude (0.50.154): follow is the brush color; while the rainbow runs it changes between frames.
        internal Color DrawCursorPopup(Rect bounds, string context, UiTheme theme, Color follow)
        {
            if (RainbowActive(openId, context) && !Same(follow, lastValue)) SetColor(follow);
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
            const int size=224;wheel=new Texture2D(size,size,TextureFormat.RGBA32,false,PaintGameTarget.LinearUiTextures);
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
            if (colorTextFocused && Event.current != null && GUI.GetNameOfFocusedControl() == "rgb-entry-" + openId)
                GUIUtility.keyboardControl = 0;
            colorText = null;
            colorTextFocused = false;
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
