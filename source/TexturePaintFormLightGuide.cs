using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const float FormLightCardWidth = 162f, FormLightCardHeight = 166f;
        private const int FormLightPanelCount = 7;
        private bool showFormLightGuide = true;
        private float formLightGuideSeenAt = -1f;
        private readonly Rect[] formLightGuidePanels = new Rect[FormLightPanelCount];
        private readonly float[] formLightGuideXs = new float[3 + 2 * FormLightPanelCount];
        private readonly float[] formLightGuideYs = new float[3 + 2 * FormLightPanelCount];
        private Rect formLightGuideCard, formLightGuideViewport;
        private static readonly Color FormLightGuideInk = new Color(1f, .82f, .38f);
        private static readonly Color FormLightGuideBehind = new Color(.86f, .66f, .41f);
        private static readonly Color FormLightGuideOutline = new Color(.052f, .065f, .093f);
        private static readonly Color FormLightGuideCardBackground = new Color(.059f, .086f, .127f, .98f);
        private static readonly Color FormLightGuideGrid = new Color(.32f, .41f, .54f);
        private static readonly Color FormLightGuideGridBack = new Color(.19f, .24f, .33f);
        private static readonly Color FormLightGuideBorder = new Color(.29f, .37f, .49f);
        private static readonly Vector2[] FormLightGuideCircle = MakeFormLightGuideCircle();
        private GUIStyle formLightGuideTitle, formLightGuideLabel;

        private struct LightGuideFrame
        {
            internal Vector3 Source, CharacterRight, CharacterUp, CharacterForward;
        }

        private void DrawFormLightGuideToggle(UiTheme theme)
        {
            LightGuideFrame frame = FormLightGuideFrame(Camera.main);
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            showFormLightGuide = GUILayout.Toggle(showFormLightGuide, new GUIContent("Show 3D light guide",
                "Show a fixed compass in the 3D view. Its gold marker shows the light source and the arrow points toward the model. A filled marker is on the camera side. A hollow marker and dashed arrow show the far side."));
            GUILayout.Label(new GUIContent(FormLightCameraSide(frame.Source.z),
                "The label describes which side of the model the light is on from the current camera angle. The Light from slider is measured around the character."), theme.MeshDetail);
            GUILayout.EndVertical();
            Rect preview = GUILayout.GetRect(96f, 64f, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();

            if (Event.current.type == EventType.Repaint)
            {
                GUI.Box(preview, GUIContent.none, theme.MeshPanel);
                DrawFormLightSphere(preview.center, frame, 24f, .68f, true);
            }
            MarkFormLightGuideVisible();
        }

        // Unity may invoke the detached window after drawing the viewport overlay.
        private void MarkFormLightGuideVisible()
        {
            if (Event.current != null && (Event.current.type == EventType.Layout || Event.current.type == EventType.Repaint))
                formLightGuideSeenAt = Time.realtimeSinceStartup;
        }

        private void DrawFormLightGuide()
        {
            if (!showFormLightGuide || !bakeOpen || !formShading || bakeEffect != BakeShading ||
                !(layersFloating ? layersFloatVisible && !layersFloatMinimized : layersSection) || disposed || !character || document == null ||
                UvEditing || HasPendingConfirmation || picker.IsOpen || pickingScreenColor ||
                Time.realtimeSinceStartup - formLightGuideSeenAt > .32f ||
                Event.current == null || Event.current.type != EventType.Repaint) return;

            Camera view = Camera.main;
            Rect pixels = view ? view.pixelRect : new Rect(0f, 0f, Screen.width, Screen.height);
            Rect visible = Rect.MinMaxRect(Mathf.Max(8f, pixels.xMin + 8f),
                Mathf.Max(8f, Screen.height - pixels.yMax + 8f),
                Mathf.Min(Screen.width - 8f, pixels.xMax - 8f),
                Mathf.Min(Screen.height - 8f, Screen.height - pixels.yMin - 8f));
            if (visible.width <= 0 || visible.height <= 0) return;

            SetFormLightGuidePanels();
            if (!formLightGuideViewport.Equals(visible))
            {
                formLightGuideViewport = visible;
                formLightGuideCard = new Rect();
            }
            float scale = Mathf.Clamp(Screen.height / 1080f, .85f, 1.6f);
            if (!FormLightGuideMath.Fits(formLightGuideCard, visible, formLightGuidePanels))
            {
                for (int step = 0; step < 3; step++)
                {
                    float size = scale * (1f - step * .15f);
                    if (FormLightGuideMath.TryPlace(visible, formLightGuidePanels, FormLightCardWidth * size,
                        FormLightCardHeight * size, 8f * size, formLightGuideXs, formLightGuideYs, out formLightGuideCard)) break;
                }
                if (formLightGuideCard.width <= 0) return;
            }

            DrawFormLightCard(formLightGuideCard, FormLightGuideFrame(view));
        }

        private void SetFormLightGuidePanels()
        {
            formLightGuidePanels[0] = inputWindow;
            formLightGuidePanels[1] = checklistBounds;
            formLightGuidePanels[2] = toolbarBounds;
            formLightGuidePanels[3] = toolbarPopupBounds;
            formLightGuidePanels[4] = floatingToolsBounds;
            formLightGuidePanels[5] = floatingLayersBounds;
            formLightGuidePanels[6] = ReferenceOverlay.InteractiveBounds;
        }

        private LightGuideFrame FormLightGuideFrame(Camera view)
        {
            Transform actor = character ? character.transform : null;
            Vector3 actorRight = actor ? actor.right : Vector3.right;
            Vector3 actorUp = actor ? actor.up : Vector3.up;
            Vector3 actorForward = actor ? actor.forward : Vector3.forward;
            Vector3 right = view ? view.transform.right : -actorRight;
            Vector3 up = view ? view.transform.up : actorUp;
            Vector3 forward = view ? view.transform.forward : -actorForward;
            return new LightGuideFrame
            {
                Source = FormLightGuideMath.Project(FormLightDirection(), right, up, forward),
                CharacterRight = FormLightGuideMath.Project(actorRight, right, up, forward),
                CharacterUp = FormLightGuideMath.Project(actorUp, right, up, forward),
                CharacterForward = FormLightGuideMath.Project(actorForward, right, up, forward)
            };
        }

        private static string FormLightCameraSide(float depth)
        {
            if (depth > .075f) return "Source on camera side";
            if (depth < -.075f) return "Source on far side";
            return "Source at side angle";
        }

        private void DrawFormLightCard(Rect box, LightGuideFrame frame)
        {
            float scale = box.width / FormLightCardWidth;
            if (formLightGuideTitle == null)
            {
                formLightGuideTitle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                formLightGuideTitle.normal.textColor = FormLightGuideInk;
                formLightGuideLabel = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
                formLightGuideLabel.normal.textColor = new Color(.80f, .86f, .95f);
            }
            formLightGuideTitle.fontSize = Mathf.Max(10, Mathf.RoundToInt(13f * scale));
            formLightGuideLabel.fontSize = Mathf.Max(9, Mathf.RoundToInt(12f * scale));
            Color before = GUI.color;
            try
            {
                GUI.color = FormLightGuideBorder;
                GUI.DrawTexture(box, Texture2D.whiteTexture);
                GUI.color = FormLightGuideCardBackground;
                GUI.DrawTexture(new Rect(box.x + 1f, box.y + 1f, box.width - 2f, box.height - 2f), Texture2D.whiteTexture);
            }
            finally { GUI.color = before; }
            GUI.Label(new Rect(box.x, box.y + 3f * scale, box.width, 22f * scale), "Form light", formLightGuideTitle);
            Vector2 center = new Vector2(box.center.x, box.y + 80f * scale);
            DrawFormLightSphere(center, frame, 52f * scale, scale, false);
            GUI.Label(new Rect(box.x, box.y + 137f * scale, box.width, 22f * scale),
                FormLightCameraSide(frame.Source.z), formLightGuideLabel);
        }

        private static Vector2[] MakeFormLightGuideCircle()
        {
            var circle = new Vector2[25];
            for (int i = 0; i < circle.Length; i++)
            {
                float angle = 2f * Mathf.PI * i / (circle.Length - 1);
                circle[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
            return circle;
        }

        private static Vector2 FormLightPoint(Vector2 center, Vector3 value, float span)
        {
            return center + new Vector2(value.x, value.y) * span;
        }

        private static void DrawFormLightSphere(Vector2 center, LightGuideFrame frame, float span, float scale, bool compact)
        {
            int step = compact ? 2 : 1;
            DrawFormLightGrid(center, span, frame.CharacterRight, frame.CharacterForward, scale, step);
            DrawFormLightGrid(center, span, frame.CharacterUp, frame.CharacterForward, scale, step);
            DrawFormLightRing(center, span, FormLightGuideBorder, 1.6f * scale, step);

            Vector2 source = FormLightPoint(center, frame.Source, span);
            Vector2 ray = source - center;
            float length = ray.magnitude;
            bool far = frame.Source.z < -.075f;
            Color ink = far ? FormLightGuideBehind : FormLightGuideInk;
            if (length < 11f * scale)
            {
                DrawFormLightRing(center, 7f * scale, ink, 1.6f * scale, 2);
                if (far)
                {
                    Vector2 cross = new Vector2(3f, 3f) * scale;
                    DrawFormLightStroke(center - cross, center + cross, ink, 1.7f * scale);
                    cross.y = -cross.y;
                    DrawFormLightStroke(center - cross, center + cross, ink, 1.7f * scale);
                }
                else DrawFormLightStroke(center - Vector2.right * (2f * scale), center + Vector2.right * (2f * scale), ink, 3.5f * scale);
                return;
            }

            Vector2 direction = ray / length;
            Vector2 shoulder = center + direction * Mathf.Min(11f * scale, length * .50f);
            Vector2 across = new Vector2(-direction.y, direction.x) * Mathf.Min(5.5f * scale, length * .21f);
            Vector2 tail = source - direction * (4f * scale);
            if (far)
            {
                const int segments = 5;
                for (int i = 0; i < segments; i += 2)
                    DrawFormLightStroke(Vector2.Lerp(shoulder, tail, i / (float)segments),
                        Vector2.Lerp(shoulder, tail, (i + 1) / (float)segments), ink, 2.3f * scale);
            }
            else DrawFormLightStroke(shoulder, tail, ink, 2.7f * scale);
            DrawFormLightStroke(center, shoulder + across, ink, 2.6f * scale);
            DrawFormLightStroke(center, shoulder - across, ink, 2.6f * scale);
            DrawFormLightRing(source, 4f * scale, ink, 1.6f * scale, 2);
            if (!far)
                DrawFormLightStroke(source - Vector2.right * (1.6f * scale), source + Vector2.right * (1.6f * scale), ink, 3f * scale);
        }

        private static void DrawFormLightGrid(Vector2 center, float span, Vector3 a, Vector3 b, float scale, int step)
        {
            Vector3 before = a;
            for (int i = step; i < FormLightGuideCircle.Length; i += step)
            {
                Vector2 xy = FormLightGuideCircle[i];
                Vector3 next = a * xy.x + b * xy.y;
                bool near = before.z + next.z >= 0;
                if (near || (i / step & 1) == 0)
                    RawLine(FormLightPoint(center, before, span), FormLightPoint(center, next, span),
                        near ? FormLightGuideGrid : FormLightGuideGridBack, 1.1f * scale);
                before = next;
            }
        }

        private static void DrawFormLightRing(Vector2 center, float radius, Color ink, float width, int step)
        {
            for (int i = step; i < FormLightGuideCircle.Length; i += step)
                RawLine(center + FormLightGuideCircle[i - step] * radius, center + FormLightGuideCircle[i] * radius, ink, width);
        }

        private static void DrawFormLightStroke(Vector2 a, Vector2 b, Color ink, float width)
        {
            RawLine(a, b, FormLightGuideOutline, width + 2f);
            RawLine(a, b, ink, width);
        }
    }
}
