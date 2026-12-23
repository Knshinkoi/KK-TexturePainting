using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.283): marks the option chosen in "Find an option". Nearly every control is drawn through
    // ExplainedGUILayout, which reports its text here while something is being looked for; the few controls that
    // draw themselves call Seen. It only draws on top: no layout entry, no control ID, nothing is clicked.
    internal static class OptionHighlight
    {
        internal const float Lasts = 5f, GiveUp = 1f;
        private static OptionEntry target;
        private static OptionPlace place;
        private static float asked, found = -1f;
        private static int foundFrame = -1;
        private static bool waiting; // the option's name was drawn; its slider or row of buttons may come next
        private static Rect label;
        private static bool inScroll;
        private static Vector2 scrollOrigin;
        private static float scrollUnit, contentY = -1f, contentHeight;

        internal static bool On { get { return target != null; } }

        internal static void Start(OptionEntry entry)
        {
            target = entry; asked = Time.realtimeSinceStartup; found = -1f; foundFrame = -1;
            waiting = false; contentY = -1f;
        }
        internal static void Stop() { target = null; waiting = false; contentY = -1f; }

        // Once per frame. Returns the option when it has not been drawn anywhere.
        internal static OptionEntry Tick()
        {
            if (target == null) return null;
            float now = Time.realtimeSinceStartup;
            if (found < 0f && now - asked > GiveUp) { OptionEntry missing = target; Stop(); return missing; }
            if (found >= 0f && now - found > Lasts) Stop();
            return null;
        }

        // The part of the window being drawn. The same words mean different options in different parts.
        internal static void At(OptionPlace next) { if (waiting) Flush(); place = next; }

        private static bool Looking
        { get { return target != null && foundFrame != Time.frameCount && Event.current.type == EventType.Repaint; } }
        private static Rect LastRect { get { return UiFlow.Active ? UiFlow.LastRect : GUILayoutUtility.GetLastRect(); } }

        internal static void Control(string text)
        {
            if (!Looking) return;
            if (waiting) { Flush(); return; }
            if (place == target.Place && OptionIndex.Shows(target, text)) Mark(LastRect);
        }

        internal static void Label(string text)
        {
            if (!Looking) return;
            if (waiting) { Flush(); return; }
            if (place != target.Place || !OptionIndex.Shows(target, text)) return;
            waiting = true;
            label = UiFlow.Active ? new Rect() : GUILayoutUtility.GetLastRect();
        }

        // A slider belongs to the name above it.
        internal static void Track() { if (waiting && Looking) Join(LastRect); }

        internal static void Choices(GUIContent[] choices)
        {
            if (!Looking) return;
            Rect row = LastRect;
            if (waiting) { Join(row); return; }
            if (place != target.Place) return;
            for (int i = 0; i < choices.Length; i++)
            {
                if (choices[i] == null || !OptionIndex.Shows(target, choices[i].text)) continue;
                Mark(UiFlow.Active ? row : new Rect(row.x + row.width * i / choices.Length, row.y, row.width / choices.Length, row.height));
                return;
            }
        }

        // For controls that place themselves. These names are unique, so the part of the window does not matter.
        internal static void Seen(string text, Rect rect)
        { if (Looking && OptionIndex.Shows(target, text)) Mark(rect); }

        private static void Join(Rect rect)
        {
            if (label.width > 0f)
                rect = Rect.MinMaxRect(Mathf.Min(label.xMin, rect.xMin), Mathf.Min(label.yMin, rect.yMin), Mathf.Max(label.xMax, rect.xMax), Mathf.Max(label.yMax, rect.yMax));
            Mark(rect);
        }

        private static void Flush()
        {
            if (Looking && label.width > 0f) Mark(label);
            waiting = false;
        }

        private static void Mark(Rect rect)
        {
            waiting = false;
            float now = Time.realtimeSinceStartup;
            if (found < 0f) found = now;
            foundFrame = Time.frameCount;
            if (inScroll && scrollUnit > 0f)
            {
                contentY = (GUIUtility.GUIToScreenPoint(new Vector2(rect.x, rect.y)).y - scrollOrigin.y) / scrollUnit;
                contentHeight = rect.height;
            }
            float strength = .62f + .38f * Mathf.Cos((now - found) * 5f);
            bool enabled = GUI.enabled; Color before = GUI.color;
            GUI.enabled = true;
            GUI.color = new Color(1f, .82f, .2f, .16f * strength);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = new Color(1f, .82f, .2f, strength);
            Rect edge = new Rect(rect.x - 2f, rect.y - 2f, rect.width + 4f, rect.height + 4f);
            GUI.DrawTexture(new Rect(edge.x, edge.y, edge.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(edge.x, edge.yMax - 2f, edge.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(edge.x, edge.y + 2f, 2f, edge.height - 4f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(edge.xMax - 2f, edge.y + 2f, 2f, edge.height - 4f), Texture2D.whiteTexture);
            GUI.color = before; GUI.enabled = enabled;
        }

        // ---- Scrolling to the option. Called right after a scroll view begins, and after it ends.
        internal static void BeginScroll()
        {
            inScroll = false; contentY = -1f;
            if (target == null || Event.current.type != EventType.Repaint) return;
            scrollOrigin = GUIUtility.GUIToScreenPoint(Vector2.zero);
            scrollUnit = (GUIUtility.GUIToScreenPoint(new Vector2(0f, 100f)).y - scrollOrigin.y) / 100f;
            inScroll = true;
        }

        internal static void EndScroll(ref Vector2 scroll, float viewHeight)
        {
            if (!inScroll) return;
            if (waiting) Flush();
            inScroll = false;
            // Only at first: after that the wheel belongs to the user again.
            if (target != null && found >= 0f && contentY >= 0f && Time.realtimeSinceStartup - found < .5f)
                scroll.y = Reveal(scroll.y, viewHeight, contentY, contentHeight);
            contentY = -1f;
        }

        // Keeps the scroll position when the option is already in view.
        internal static float Reveal(float scroll, float view, float y, float height)
        {
            const float margin = 8f;
            if (y - margin >= scroll && y + height + margin <= scroll + view) return scroll;
            return Mathf.Max(0f, y - Mathf.Max(margin, (view - height) * .3f));
        }
    }
}
