using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Keep Unity's layout, event handling, control IDs and tooltip registration.
    // Only the visible Repaint pass changes for eligible text in a reduced window.
    internal static class ScaledWindowControls
    {
        private static readonly GUIContent plain = new GUIContent();
        private static int checkedFocus;
        private static bool focusIsTextField;

        private static GUIContent Text(string text)
        {
            plain.text = text;
            return plain;
        }

        internal static void Label(Rect rect, string text, GUIStyle style = null)
        {
            if (ScaledWindowText.Scale >= 1f) { GUI.Label(rect, text, style ?? GUI.skin.label); return; }
            Label(rect, Text(text), style);
        }

        internal static void Label(Rect rect, GUIContent content, GUIStyle style = null)
        {
            style = style ?? GUI.skin.label;
            if (!DrawScaled(rect, content, style, false, false))
            {
                GUI.Label(rect, content, style);
                return;
            }
            if (!string.IsNullOrEmpty(content.tooltip))
            {
                Color color = GUI.color;
                try { GUI.color = Color.clear; GUI.Label(rect, content, style); }
                finally { GUI.color = color; }
            }
        }

        internal static bool Button(Rect rect, string text, GUIStyle style = null)
        {
            if (ScaledWindowText.Scale >= 1f) return GUI.Button(rect, text, style ?? GUI.skin.button);
            return Button(rect, Text(text), style);
        }

        internal static bool Button(Rect rect, GUIContent content, GUIStyle style = null)
        {
            style = style ?? GUI.skin.button;
            if (!DrawScaled(rect, content, style, false, true)) return GUI.Button(rect, content, style);
            Color color = GUI.color;
            try { GUI.color = Color.clear; return GUI.Button(rect, content, style); }
            finally { GUI.color = color; }
        }

        internal static bool Toggle(Rect rect, bool value, GUIContent content, GUIStyle style = null)
        {
            style = style ?? GUI.skin.toggle;
            if (!DrawScaled(rect, content, style, value, true)) return GUI.Toggle(rect, value, content, style);
            Color color = GUI.color;
            try { GUI.color = Color.clear; return GUI.Toggle(rect, value, content, style); }
            finally { GUI.color = color; }
        }

        private static bool DrawScaled(Rect rect, GUIContent content, GUIStyle style, bool on, bool interactive)
        {
            if (ScaledWindowText.Scale >= 1f || Event.current.type != EventType.Repaint) return false;
            if (interactive && (GUIUtility.hotControl != 0 || NativeFocusNeeded())) return false;
            bool hover = GUI.enabled && rect.Contains(Event.current.mousePosition);
            return ScaledWindowText.TryDraw(rect, content, style, hover, false, on, false);
        }

        private static bool NativeFocusNeeded()
        {
            int focus = GUIUtility.keyboardControl;
            if (focus != checkedFocus)
            {
                checkedFocus = focus;
                focusIsTextField = false;
                if (focus != 0)
                {
                    // Unity 5's read-only query uses a dictionary indexer. Some
                    // native controls have no managed state object for their ID.
                    try { focusIsTextField = GUIUtility.QueryStateObject(typeof(TextEditor), focus) is TextEditor; }
                    catch (KeyNotFoundException) { }
                }
            }
            // A text editor owns the keyboard exclusively. All surrounding
            // buttons can use their unfocused style for as long as it is open.
            return focus != 0 && !focusIsTextField;
        }

        // These reserve exactly the rect used by Unity's matching GUILayout method.
        internal static void LayoutLabel(GUIContent content, GUIStyle style, GUILayoutOption[] options)
        {
            style = style ?? GUI.skin.label;
            Label(GUILayoutUtility.GetRect(content, style, options), content, style);
        }

        internal static bool LayoutButton(GUIContent content, GUIStyle style, GUILayoutOption[] options)
        {
            style = style ?? GUI.skin.button;
            return Button(GUILayoutUtility.GetRect(content, style, options), content, style);
        }

        internal static bool LayoutToggle(bool value, GUIContent content, GUIStyle style, GUILayoutOption[] options)
        {
            style = style ?? GUI.skin.toggle;
            return Toggle(GUILayoutUtility.GetRect(content, style, options), value, content, style);
        }
    }
}
