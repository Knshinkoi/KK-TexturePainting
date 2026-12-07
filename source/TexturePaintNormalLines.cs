using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    // By Claude (0.50.18): Normals tool direction lines on the whole mesh, not only under the brush.
    //   Under the brush: as before (short 2D lines inside the brush circle).
    //   Edited points:   a line on every point whose direction differs from the game's own, plus the brush lines.
    //   All points:      a line on every point, edited ones in their own color, plus the brush lines.
    // The lines are a cached line mesh per painted mesh, drawn after the camera renders, so the scene's
    // depth hides covered lines (X-ray shows them dimmed). Crowded areas are thinned: one line per small
    // 3D cell whose size steps with the camera distance (about 10 screen pixels), so zooming in shows more.
    // The mesh is rebuilt only when the directions, the pose, the zoom step or the settings change.
    // By Claude (0.50.19), after the user's recording: each line fades from a darker base (with a dot on
    // the surface) to a bright tip, so lines pointing at the camera still show their direction; a dark
    // outline and a thickness choice (1-3 px); a Line length slider; unedited lines can be fainter; the
    // brush circle uses the same colors and the whole-mesh lines are hidden inside it (no double lines).
    internal sealed partial class TexturePaintingPanel
    {
        private int normalLinesScope; // 0 under the brush, 1 edited points, 2 all points
        private Color normalEditedLineColor = new Color(1f, .62f, .25f, .95f);
        private int normalLineThickness = 2;          // pixels, 1-3
        private bool normalLineOutline = true;
        private float normalLineLength = 2f;          // whole-mesh lines: times the spacing between lines
        private float normalUneditedOpacity = .55f;   // unedited lines' opacity
        private Vector3 normalBrushCenter; private float normalBrushRadius; private int normalBrushFrame = -10;
        private bool normalLinesFailed;
        private sealed class NormalLineMesh
        {
            internal Mesh Mesh;
            internal int Version = -1, Scope = -1, Level = int.MinValue, Lines;
            internal Bounds Bounds;
            internal Color32 Base, Edited;
            internal float Length = -1, Opacity = -1;
            internal float BuiltAt = -10;
            internal NormalMesh Source;
            internal Vector3[] Bases;
            internal Color32[] Full, Shown;
            internal bool HideActive; internal Vector3 HideCenter; internal float HideRadius = -1;
        }
        private readonly Dictionary<Renderer, NormalLineMesh> normalLineMeshes = new Dictionary<Renderer, NormalLineMesh>();
        private readonly List<Renderer> normalLineSeen = new List<Renderer>(), normalLineExpired = new List<Renderer>();
        private const int MostNormalLines = 32000; // two vertices each: within one mesh's 16-bit index range

        private static readonly GUIContent[] NormalLinesScopeContent = {
            new GUIContent("Under the brush", "Show direction lines only inside the brush circle (as before)."),
            new GUIContent("Edited points", "Also show a line on every point whose direction you changed (it differs from the game's own), everywhere on the meshes, in the Edited line color. Crowded areas show fewer lines; zoom in to see more."),
            new GUIContent("All points", "Show a line on every point of the meshes: edited points in the Edited line color, the others in the Direction line color. Crowded areas show fewer lines; zoom in to see more.")
        };
        private static readonly GUIContent[] NormalLineThicknessContent = {
            new GUIContent("1 px", "Thin direction lines."), new GUIContent("2 px", "Medium direction lines."), new GUIContent("3 px", "Thick direction lines.")
        };

        // Whether a point's direction differs from the game's own (about a third of a degree).
        internal static bool NormalEdited(Vector3 working, Vector3 original) { return (working - original).sqrMagnitude > 3e-5f; }

        // The 3D spacing between lines for this camera distance: about 10 screen pixels, in power-of-two steps
        // (so small camera moves don't rebuild the lines). Returns the step number.
        internal static int NormalLineLevel(float distance, float fieldOfView, float screenHeight)
        {
            float pixel = 2f * Mathf.Max(.01f, distance) * Mathf.Tan(Mathf.Clamp(fieldOfView, 1f, 179f) * .5f * Mathf.Deg2Rad) / Mathf.Max(1f, screenHeight);
            return Mathf.Clamp(Mathf.RoundToInt(Mathf.Log(pixel * 10f / .001f, 2f)), -3, 8);
        }
        internal static float NormalLineSpacing(int level) { return .001f * Mathf.Pow(2f, level); }

        // The two ends of a line: the base (on the surface) darker, the tip in the full color; 'opacity' scales both.
        internal static void NormalLineColors(Color32 color, float opacity, out Color32 baseColor, out Color32 tipColor)
        {
            byte alpha = (byte)Mathf.Clamp(Mathf.RoundToInt(color.a * Mathf.Clamp01(opacity)), 0, 255);
            tipColor = new Color32(color.r, color.g, color.b, alpha);
            baseColor = new Color32((byte)(color.r * .45f), (byte)(color.g * .45f), (byte)(color.b * .45f), alpha);
        }

        // The points that get a line: one per cell of 'spacing' (edited points win their cell); with
        // editedOnly, only edited points. 'edited' may be null (nothing edited).
        internal static List<int> ThinNormalPoints(Vector3[] positions, bool[] edited, bool editedOnly, float spacing, int most)
        {
            var cells = new Dictionary<long, int>();
            var order = new List<long>();
            for (int v = 0; v < positions.Length; v++)
            {
                bool isEdited = edited != null && v < edited.Length && edited[v];
                if (editedOnly && !isEdited) continue;
                Vector3 p = positions[v];
                long key = (long)(((ulong)(uint)(Mathf.FloorToInt(p.x / spacing) & 0x1fffff) << 42) | ((ulong)(uint)(Mathf.FloorToInt(p.y / spacing) & 0x1fffff) << 21) | (ulong)(uint)(Mathf.FloorToInt(p.z / spacing) & 0x1fffff));
                int kept;
                if (!cells.TryGetValue(key, out kept)) { cells.Add(key, v); order.Add(key); }
                else if (isEdited && !(edited != null && edited[kept])) cells[key] = v;
            }
            var result = new List<int>(Math.Min(order.Count, most));
            foreach (long key in order) { if (result.Count >= most) break; result.Add(cells[key]); }
            return result;
        }

        // Lines whose base lies inside the brush circle are hidden (the brush shows its own there).
        // Returns true when any line changed.
        internal static bool HideNormalLinesInCircle(Vector3[] bases, Color32[] full, Color32[] shown, bool active, Vector3 center, float radius)
        {
            bool changed = false; float r2 = radius * radius;
            for (int i = 0; i < bases.Length; i++)
            {
                bool hide = active && (bases[i] - center).sqrMagnitude < r2;
                for (int end = 0; end < 2; end++)
                {
                    int at = i * 2 + end; byte alpha = hide ? (byte)0 : full[at].a;
                    if (shown[at].a != alpha || shown[at].r != full[at].r || shown[at].g != full[at].g || shown[at].b != full[at].b)
                    { shown[at] = new Color32(full[at].r, full[at].g, full[at].b, alpha); changed = true; }
                }
            }
            return changed;
        }

        private void RenderNormalLines(Camera camera)
        {
            if (paintIdle) return; // By Claude (0.50.228): the window is closed and nothing needs the plugin
            if (disposed || normalLinesFailed || tool != NormalsTool || !showNormalLines || normalLinesScope == 0 || !enabled || !textureGeometryReady ||
                !CanEditTarget || originalShown || UvEditing || pickingScreenColor || !camera || camera != Camera.main) return;
            try
            {
                normalLineSeen.Clear();
                int stamp = Time.frameCount;
                bool brushActive = Time.frameCount - normalBrushFrame <= 2;
                foreach (var pair in NormalSurfaces())
                {
                    var owner = pair.Value;
                    if (owner.Positions == null || (camera.cullingMask & (1 << pair.Key.gameObject.layer)) == 0) continue;
                    NormalMesh m = null;
                    bool live = normalsStroke && normalStroke.TryGetValue(pair.Key, out m) && m.Problem == null;
                    if (!live)
                    {
                        if (normalDisplay.TryGetValue(pair.Key, out m) && m.Version != normalsVersion) { normalDisplay.Remove(pair.Key); m = null; }
                        if (m == null) m = PrepareNormalMesh(pair.Key, normalDisplay);
                        if (m.Problem != null) continue;
                    }
                    if (owner.Positions.Length != m.Working.Length) continue;
                    NormalLineMesh lines;
                    if (!normalLineMeshes.TryGetValue(pair.Key, out lines)) normalLineMeshes.Add(pair.Key, lines = new NormalLineMesh());
                    normalLineSeen.Add(pair.Key);
                    int level = NormalLineLevel(Vector3.Distance(camera.transform.position, owner.Bounds.center), camera.fieldOfView, Screen.height);
                    Color32 baseColor = normalLineColor, editedColor = normalEditedLineColor;
                    float now = Time.realtimeSinceStartup;
                    bool stale = lines.Mesh == null || lines.Source != m || lines.Version != normalsVersion || lines.Scope != normalLinesScope || lines.Level != level ||
                        lines.Bounds != owner.Bounds || !lines.Base.Equals(baseColor) || !lines.Edited.Equals(editedColor) ||
                        lines.Length != normalLineLength || lines.Opacity != normalUneditedOpacity ||
                        (live && now - lines.BuiltAt > .1f) || now - lines.BuiltAt > 1f;
                    if (stale) BuildNormalLines(lines, m, owner, level, stamp);
                    lines.Source = m; lines.Version = normalsVersion; lines.Scope = normalLinesScope; lines.Level = level; lines.Bounds = owner.Bounds;
                    lines.Base = baseColor; lines.Edited = editedColor; lines.Length = normalLineLength; lines.Opacity = normalUneditedOpacity;
                    // No double lines: inside the brush circle only the brush's own lines show.
                    if (lines.Bases != null && (stale || brushActive != lines.HideActive ||
                        (brushActive && ((normalBrushCenter - lines.HideCenter).sqrMagnitude > normalBrushRadius * normalBrushRadius * .01f || Mathf.Abs(normalBrushRadius - lines.HideRadius) > normalBrushRadius * .05f))))
                    {
                        if (HideNormalLinesInCircle(lines.Bases, lines.Full, lines.Shown, brushActive, normalBrushCenter, normalBrushRadius)) lines.Mesh.colors32 = lines.Shown;
                        lines.HideActive = brushActive; lines.HideCenter = normalBrushCenter; lines.HideRadius = normalBrushRadius;
                    }
                }
                normalLineExpired.Clear();
                foreach (var key in normalLineMeshes.Keys) if (!normalLineSeen.Contains(key)) normalLineExpired.Add(key);
                foreach (var key in normalLineExpired) { var gone = normalLineMeshes[key]; if (gone.Mesh) UnityEngine.Object.Destroy(gone.Mesh); normalLineMeshes.Remove(key); }
                if (normalLineSeen.Count == 0 || !PrepareFaceEdgeMaterial()) return;
                float bias = Mathf.Max(.00005f, BrushSurface.BodyContactDistance * 1.5f);
                GL.PushMatrix();
                try
                {
                    GL.LoadProjectionMatrix(camera.projectionMatrix);
                    GL.modelview = camera.worldToCameraMatrix;
                    if (normalsXray) DrawNormalLinePasses(camera, bias, .4f, CompareFunction.Greater);
                    DrawNormalLinePasses(camera, bias, 1f, CompareFunction.LessEqual);
                }
                finally { GL.PopMatrix(); }
            }
            catch (Exception error)
            {
                normalLinesFailed = true;
                DisposeNormalLines();
                Message("Direction lines on the whole mesh: " + error.Message + " The lines under the brush still work.");
            }
        }

        // Thickness and the outline: the lines are drawn again shifted by whole screen pixels
        // (the outline first, in dark, one pixel wider on every side).
        private void DrawNormalLinePasses(Camera camera, float bias, float opacity, CompareFunction depth)
        {
            int thick = Mathf.Clamp(normalLineThickness, 1, 3);
            Vector3 right = camera.transform.right, up = camera.transform.up, back = -camera.transform.forward * bias;
            foreach (var key in normalLineSeen)
            {
                NormalLineMesh lines;
                if (!normalLineMeshes.TryGetValue(key, out lines) || !lines.Mesh || lines.Lines == 0) continue;
                float distance = Vector3.Dot(lines.Bounds.center - camera.transform.position, camera.transform.forward);
                float pixel = 2f * Mathf.Max(.01f, distance) * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
                int lo = -(thick - 1) / 2, hi = thick / 2;
                if (normalLineOutline)
                {
                    faceEdgeMaterial.SetColor("_Color", new Color(0, 0, 0, .8f * opacity));
                    faceEdgeMaterial.SetFloat("unity_GUIZTestMode", (float)depth);
                    if (faceEdgeMaterial.SetPass(0))
                        for (int y = lo - 1; y <= hi + 1; y++) for (int x = lo - 1; x <= hi + 1; x++)
                        {
                            if (x >= lo && x <= hi && y >= lo && y <= hi) continue; // the colored lines cover these
                            Matrix4x4 shift = Matrix4x4.Translate(back + right * (x * pixel) + up * (y * pixel));
                            Graphics.DrawMeshNow(lines.Mesh, shift, 0); Graphics.DrawMeshNow(lines.Mesh, shift, 1);
                        }
                }
                faceEdgeMaterial.SetColor("_Color", new Color(1, 1, 1, opacity));
                faceEdgeMaterial.SetFloat("unity_GUIZTestMode", (float)depth);
                if (!faceEdgeMaterial.SetPass(0)) continue;
                for (int y = lo; y <= hi; y++) for (int x = lo; x <= hi; x++)
                {
                    Matrix4x4 shift = Matrix4x4.Translate(back + right * (x * pixel) + up * (y * pixel));
                    Graphics.DrawMeshNow(lines.Mesh, shift, 0); Graphics.DrawMeshNow(lines.Mesh, shift, 1);
                }
            }
        }

        private void BuildNormalLines(NormalLineMesh lines, NormalMesh m, TexturePaintSurface owner, int level, int stamp)
        {
            lines.BuiltAt = Time.realtimeSinceStartup;
            Vector3[] positions = owner.Positions;
            var edited = new bool[positions.Length];
            bool anyEdited = false;
            for (int v = 0; v < positions.Length; v++) if (NormalEdited(m.Working[v], m.Original[v])) { edited[v] = true; anyEdited = true; }
            float spacing = NormalLineSpacing(level), length = spacing * Mathf.Clamp(normalLineLength, .5f, 4f);
            List<int> points = normalLinesScope == 1 && !anyEdited ? new List<int>() : ThinNormalPoints(positions, edited, normalLinesScope == 1, spacing, MostNormalLines);
            if (!lines.Mesh) { lines.Mesh = new Mesh { name = "CF normal direction lines", hideFlags = HideFlags.HideAndDontSave }; lines.Mesh.MarkDynamic(); }
            var vertices = new Vector3[points.Count * 2]; var colors = new Color32[points.Count * 2];
            var lineIndices = new int[points.Count * 2]; var dotIndices = new int[points.Count];
            var bases = new Vector3[points.Count];
            Color32 baseEdited, tipEdited, baseOther, tipOther;
            NormalLineColors(normalEditedLineColor, 1f, out baseEdited, out tipEdited);
            NormalLineColors(normalLineColor, normalUneditedOpacity, out baseOther, out tipOther);
            for (int i = 0; i < points.Count; i++)
            {
                int v = points[i];
                Vector3 n = VertexNormalBrushMath.WorldFromRest(NormalRestToWorld(m, v, -stamp - 1), m.Working[v]);
                vertices[i * 2] = bases[i] = positions[v]; vertices[i * 2 + 1] = positions[v] + n * length;
                colors[i * 2] = edited[v] ? baseEdited : baseOther; colors[i * 2 + 1] = edited[v] ? tipEdited : tipOther;
                lineIndices[i * 2] = i * 2; lineIndices[i * 2 + 1] = i * 2 + 1; dotIndices[i] = i * 2;
            }
            lines.Mesh.Clear();
            lines.Mesh.subMeshCount = 2;
            lines.Mesh.vertices = vertices; lines.Mesh.colors32 = colors;
            lines.Mesh.SetIndices(lineIndices, MeshTopology.Lines, 0);
            lines.Mesh.SetIndices(dotIndices, MeshTopology.Points, 1); // the dot on the surface
            lines.Mesh.bounds = new Bounds(owner.Bounds.center, owner.Bounds.size + Vector3.one * length * 2f);
            lines.Lines = points.Count;
            lines.Bases = bases; lines.Full = colors; lines.Shown = (Color32[])colors.Clone();
            lines.HideActive = false; lines.HideRadius = -1;
        }

        // The lines inside the brush circle (2D, drawn by the brush): same colors, outline, thickness,
        // darker half on the surface side and a dot on the surface.
        private void DrawBrushNormalLine(Vector2 a, Vector2 b, bool edited)
        {
            Color color = edited ? normalEditedLineColor : normalLineColor;
            if (!edited) color.a *= normalUneditedOpacity;
            Color dark = new Color(color.r * .45f, color.g * .45f, color.b * .45f, color.a);
            float thick = Mathf.Clamp(normalLineThickness, 1, 3);
            Vector2 mid = (a + b) * .5f, dot = new Vector2(thick * .5f + .5f, 0);
            rawLineKeepsAlpha = true;
            try
            {
                if (normalLineOutline)
                {
                    Color outline = new Color(0, 0, 0, .8f * color.a);
                    Line(a, b, outline, thick + 2f);
                    Line(a - dot - Vector2.right, a + dot + Vector2.right, outline, thick + 3f);
                }
                Line(a, mid, dark, thick);
                Line(mid, b, color, thick);
                Line(a - dot, a + dot, dark, thick + 1f);
            }
            finally { rawLineKeepsAlpha = false; }
        }

        private void DisposeNormalLines()
        {
            foreach (var lines in normalLineMeshes.Values) if (lines.Mesh) UnityEngine.Object.Destroy(lines.Mesh);
            normalLineMeshes.Clear(); normalLineSeen.Clear(); normalLineExpired.Clear();
        }
    }
}
