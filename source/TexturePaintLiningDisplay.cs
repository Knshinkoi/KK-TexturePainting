using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class UiTheme
    {
        internal static readonly Color BothSidesColor = Rgb(85,221,239);
        internal static readonly Color LiningOnlyColor = Rgb(255,209,102);
        private GUIStyle bothSidesButton, liningOnlyButton;

        private GUIStyle SideButton(Color ink)
        {
            var style = new GUIStyle(Skin.button);
            Color fill = Rgb(18,28,42);
            var off = Bordered(Color.Lerp(fill,ink,.05f),Color.Lerp(fill,ink,.42f),1);
            var hover = Bordered(Color.Lerp(fill,ink,.14f),ink,1);
            var selected = Bordered(Color.Lerp(fill,ink,.23f),ink,1);
            States(style,off,hover,selected,Color.Lerp(Rgb(183,198,219),ink,.35f));
            style.onNormal.textColor = style.onHover.textColor = style.onActive.textColor = style.onFocused.textColor = ink;
            style.hover.textColor = ink;
            return style;
        }

        internal GUIStyle SideButton(LiningMode mode)
        {
            if (mode == LiningMode.Outer) return Skin.button;
            if (mode == LiningMode.Both) return bothSidesButton ?? (bothSidesButton = SideButton(BothSidesColor));
            return liningOnlyButton ?? (liningOnlyButton = SideButton(LiningOnlyColor));
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private static int LiningToolbar(UiTheme theme, int selected, GUIContent[] choices)
        {
            Rect row = GUILayout.GetRect(300,26,GUILayout.ExpandWidth(true));
            int choice = selected;
            for (int i=0;i<choices.Length;i++)
            {
                float x = Mathf.Round(row.x + i*row.width/choices.Length);
                float end = Mathf.Round(row.x + (i+1)*row.width/choices.Length);
                Rect cell = new Rect(x,row.y,Mathf.Max(1,end-x-2),row.height);
                if (GUI.Toggle(cell,selected==i,UiExplanations.Content(choices[i]),theme.SideButton((LiningMode)i)))
                    if (i != selected) choice = i;
            }
            UiExplanations.HintToolbar(choices);
            if (OptionHighlight.On) OptionHighlight.Choices(choices);
            return choice;
        }

        private static GUIStyle liningLabel;
        private static readonly GUIContent BothLabel = new GUIContent("Both sides");
        private static readonly GUIContent OnlyLabel = new GUIContent("Lining only");

        private static void DrawSideLabel(Vector2 pointer, bool marker, bool percentage)
        {
            LiningMode side = LiningPreferences.Mode;
            if (side == LiningMode.Outer || Event.current.type != EventType.Repaint) return;
            if (liningLabel == null) liningLabel = new GUIStyle {
                fontSize=13, fontStyle=FontStyle.Bold, alignment=TextAnchor.MiddleCenter, clipping=TextClipping.Clip };
            GUIContent label = side == LiningMode.Only ? OnlyLabel : BothLabel;
            Color ink = side == LiningMode.Only ? UiTheme.LiningOnlyColor : UiTheme.BothSidesColor;
            Rect bounds = PointerSpace.ScreenBounds;
            Rect badge = PointerSpace.Block(pointer,bounds,marker,percentage);
            Rect box = PointerSpace.Label(pointer,bounds,badge,Mathf.Ceil(liningLabel.CalcSize(label).x)+16,23);
            Color old = GUI.color, text = GUI.contentColor;
            try
            {
                GUI.color = new Color(.025f,.045f,.075f,.87f);
                GUI.DrawTexture(box,Texture2D.whiteTexture);
                GUI.color = ink;
                GUI.DrawTexture(new Rect(box.x,box.y,2,box.height),Texture2D.whiteTexture);
                GUI.color = GUI.contentColor = Color.white;
                liningLabel.normal.textColor = ink;
                liningLabel.Draw(box,label,false,false,false,false);
            }
            finally { GUI.color = old; GUI.contentColor = text; }
        }

        private bool ShowStrokeSide
        {
            get
            {
                if (placement != null || canvasStroke || BakeDecisionPending) return false;
                if (tool == PathTool) return !paintPath.Flat && pathStrokeTool != 5 && (mode == 0 || mode == 1);
                return LiningTool;
            }
        }
    }
}
