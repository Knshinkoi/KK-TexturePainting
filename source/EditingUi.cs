using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // Keep shortcut hints visible without adding another row of help text.
    // Styles follow the current skin and are reused after their first draw.
    internal static class EditingUi
    {
        // Viewport tools follow the editing toggle without re-enabling controls
        // disabled by their owner (busy, comparison, or another character).
        internal struct ToolScope : System.IDisposable
        {
            private readonly bool previous;
            internal ToolScope(bool editing)
            {previous=GUI.enabled;GUI.enabled=previous&&editing;}
            public void Dispose(){GUI.enabled=previous;}
        }

        private static GUISkin skin;
        private static GUIStyle button,toolbar,toggleLabel,visibilitySource,visibilityToolbar;
        private static void Styles()
        {
            if(skin==GUI.skin&&button!=null)return;
            skin=GUI.skin;button=new GUIStyle(skin.button);button.richText=true;
            toolbar=new GUIStyle(button);
            visibilityToolbar=null;
            toggleLabel=new GUIStyle(skin.label);toggleLabel.alignment=TextAnchor.MiddleCenter;
            toggleLabel.fontStyle=FontStyle.Bold;toggleLabel.normal.textColor=Color.white;
        }
        private static GUIContent Hint(string label,string key)
        {return new GUIContent(label+(string.IsNullOrEmpty(key)?"":"  <color=#BAC6D4>"+key+"</color>"));}
        internal static int Toolbar(int selected,string[] labels,string[] keys)
        {
            Styles();var content=new GUIContent[labels.Length];
            for(int i=0;i<labels.Length;i++)content[i]=Hint(labels[i],keys[i]);
            return GUILayout.Toolbar(selected,content,toolbar);
        }
        // Only the visibility row uses the existing important-action orange.
        // Reuse theme textures; other toolbars retain their normal selected color.
        internal static void SetVisibilitySelectionStyle(GUIStyle style)
        {if(visibilitySource==style)return;visibilitySource=style;visibilityToolbar=null;}
        internal static int VisibilityToolbar(int selected,string[] labels,string[] keys)
        {
            Styles();
            if(visibilityToolbar==null)
            {
                visibilityToolbar=new GUIStyle(toolbar);
                if(visibilitySource!=null)
                {
                    visibilityToolbar.onNormal=visibilitySource.normal;
                    visibilityToolbar.onHover=visibilitySource.hover;
                    visibilityToolbar.onActive=visibilitySource.hover;
                    visibilityToolbar.onFocused=visibilitySource.hover;
                }
            }
            var content=new GUIContent[labels.Length];
            for(int i=0;i<labels.Length;i++)content[i]=Hint(labels[i],keys[i]);
            return GUILayout.Toolbar(selected,content,visibilityToolbar);
        }
        internal static bool Button(string label,string key,params GUILayoutOption[] options)
        {Styles();return GUILayout.Button(Hint(label,key),button,options);}
        internal static bool ImportantButton(string label)
        {Styles();return GUILayout.Button(label,GUI.enabled&&visibilitySource!=null?visibilitySource:button);}
        internal static bool ToggleEditing(bool current)
        {return ToggleEditing(current,false);}
        internal static bool ToggleEditing(bool current,bool texturePreviewMode)
        {
            Styles();string explanation=texturePreviewMode?
                "Choosing a material starts editing. If you turn editing off here, it stays off as you browse until you turn it on again. Hold Left Alt to move the camera. Preview while editing shows your paint on the model.":current?
                "Turn editing off to stop brush and selection input. Your edits are kept and dynamic bones resume.":
                "Turn editing on to use the tools on the model. Clothing physics pauses automatically; the body option also pauses bust and bottom physics. Hold Left Alt to move the camera.";
            bool clicked=GUILayout.Button(new GUIContent("",explanation),GUILayout.Height(34));
            Rect r=GUILayoutUtility.GetLastRect();
            if(OptionHighlight.On)OptionHighlight.Seen("Turn editing",r); // By Claude (0.50.283)
            if(Event.current.type==EventType.Repaint)
            {
                Color previous=GUI.color;
                try
                {
                    float dim=GUI.enabled?1f:.45f;
                    GUI.color=new Color(.22f,.8f,.43f,dim);GUI.DrawTexture(r,Texture2D.whiteTexture);
                    Rect inside=new Rect(r.x+2,r.y+2,r.width-4,r.height-4);
                    GUI.color=current?new Color(.08f,.37f,.18f,dim):new Color(.035f,.065f,.055f,dim);
                    GUI.DrawTexture(inside,Texture2D.whiteTexture);GUI.color=Color.white;
                    ScaledWindowControls.Label(r,current?"ON   Turn editing off":texturePreviewMode?"OFF   Turn editing on (preview hidden)":"OFF   Turn editing on",toggleLabel);
                }
                finally{GUI.color=previous;}
            }
            GUILayout.Label(current?"Hold Alt to move the camera. Clothing dynamic bones are paused while editing.":"Hold Alt to move the camera.");
            return clicked?!current:current;
        }
        // By Claude (0.43.30): the same switch at an exact place in the Paint
        // toolbar, without the hint line below it. Compact shows only ON or OFF.
        internal static bool ToggleEditingAt(Rect r,bool current,bool compact)
        {
            Styles();
            string explanation=current?
                "Turn editing off to stop brush and selection input. Your edits are kept and dynamic bones resume. Hold Left Alt to move the camera.":
                "Turn editing on to use the tools on the model. Clothing physics pauses automatically. Hold Left Alt to move the camera.";
            bool clicked=GUI.Button(r,UiExplanations.Content(new GUIContent("",explanation)));
            if(OptionHighlight.On)OptionHighlight.Seen("Turn editing",r); // By Claude (0.50.283)
            if(Event.current.type==EventType.Repaint)
            {
                Color previous=GUI.color;
                try
                {
                    float dim=GUI.enabled?1f:.45f;
                    GUI.color=new Color(.22f,.8f,.43f,dim);GUI.DrawTexture(r,Texture2D.whiteTexture);
                    Rect inside=new Rect(r.x+2,r.y+2,r.width-4,r.height-4);
                    GUI.color=current?new Color(.08f,.37f,.18f,dim):new Color(.035f,.065f,.055f,dim);
                    GUI.DrawTexture(inside,Texture2D.whiteTexture);GUI.color=Color.white;
                    ScaledWindowControls.Label(r,compact?(current?"ON":"OFF"):(current?"ON   Turn editing off":"OFF   Turn editing on"),toggleLabel);
                }
                finally{GUI.color=previous;}
            }
            return clicked?!current:current;
        }
    }
}
