using System;
using System.Collections.Generic;
using System.Threading;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    // By Claude (0.43.79): more effects baked from the garment's shape, next to the
    // shading (ambient occlusion). Pure math here (runs on a worker thread).
    internal static class BakeEffects
    {
        // How much each point sticks out: 0 flat or hollow, up to 1 on a sharp outward
        // edge. Looks at the surface within width around the point: on a ridge or crest
        // the surface around falls away below the point. The garment's inner layer
        // (facing the other way) is ignored, so lined clothes do not light up everywhere.
        internal static float[] VertexConvexity(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces,
            float width, Func<bool> cancel, Action<float> progress)
        {
            return VertexConvexity(positions, normals, triangles, faces, null, width, cancel, progress);
        }

        // By Claude (0.43.85): points on see-through parts (cutout) neither get a highlight
        // nor count as surface around the others.
        internal static float[] VertexConvexity(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces, PaintCutout cutout,
            float width, Func<bool> cancel, Action<float> progress, bool hollow = false)
        {
            int n = positions.Length;
            int[] group; bool[] used; Vector3[] normal;
            BakeSurfaceSides.WeldNormals(positions, normals, triangles, faces, out group, out used, out normal);
            if (cutout != null && cutout.UV != null && cutout.UV.Length == n)
            {
                // A welded point is visible when any of its copies is.
                var seen = new bool[n];
                for (int i = 0; i < n; i++) if (used[i] && cutout.VisibleAt(cutout.UV[i].x, cutout.UV[i].y)) seen[group[i]] = true;
                for (int i = 0; i < n; i++) if (used[i] && !seen[group[i]]) used[i] = false;
            }
            var leaders = new List<int>();
            for (int i = 0; i < n; i++)
                if (used[i] && group[i] == i && normal[i].sqrMagnitude > 0) leaders.Add(i);
            // Grid of cells one width wide.
            var cells = new Dictionary<long, List<int>>();
            Func<int, int, int, long> key = delegate(int x, int y, int z) { return ((long)x * 73856093L) ^ ((long)y * 19349663L) ^ ((long)z * 83492791L); };
            foreach (int i in leaders)
            {
                Vector3 p = positions[i];
                long k = key(Mathf.FloorToInt(p.x / width), Mathf.FloorToInt(p.y / width), Mathf.FloorToInt(p.z / width));
                List<int> list;
                if (!cells.TryGetValue(k, out list)) cells[k] = list = new List<int>();
                list.Add(i);
            }
            // Coarse meshes: always reach at least the next ring of points around each one.
            var reachOf = new float[n];
            for (int f = 0; f < triangles.Length / 3; f++)
            {
                if (faces != null && !faces.Contains(f)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int a = group[triangles[f * 3 + k]], b = group[triangles[f * 3 + (k + 1) % 3]];
                    float length = (positions[a] - positions[b]).magnitude * 1.2f;
                    if (length > reachOf[a]) reachOf[a] = length;
                    if (length > reachOf[b]) reachOf[b] = length;
                }
            }
            var result = new float[n];
            for (int index = 0; index < leaders.Count; index++)
            {
                if ((index & 255) == 0)
                {
                    if (cancel != null && cancel()) throw new OperationCanceledException();
                    if (progress != null) progress((float)index / leaders.Count);
                }
                int i = leaders[index];
                Vector3 p = positions[i], ni = normal[i];
                int cx = Mathf.FloorToInt(p.x / width), cy = Mathf.FloorToInt(p.y / width), cz = Mathf.FloorToInt(p.z / width);
                float r = Mathf.Max(width, Mathf.Min(reachOf[i], width * 8)), w2 = r * r;
                int span = Mathf.CeilToInt(r / width);
                float sum = 0, weight = 0;
                for (int dz = -span; dz <= span; dz++)
                    for (int dy = -span; dy <= span; dy++)
                        for (int dx = -span; dx <= span; dx++)
                        {
                            List<int> list;
                            if (!cells.TryGetValue(key(cx + dx, cy + dy, cz + dz), out list)) continue;
                            foreach (int j in list)
                            {
                                if (j == i) continue;
                                Vector3 d = p - positions[j];
                                float d2 = d.sqrMagnitude;
                                if (d2 >= w2 || d2 < 1e-14f || Vector3.Dot(ni, normal[j]) < -.5f) continue;
                                float distance = Mathf.Sqrt(d2), wj = 1 - distance / r;
                                sum += Vector3.Dot(ni, d) / distance * wj; // how far below the point it lies (sine)
                                weight += wj;
                            }
                        }
                result[i] = weight > 0 ? Mathf.Max(0, (hollow ? -sum : sum) / weight) : 0; // By Claude (0.43.92): hollow = Dirt lines
            }
            for (int i = 0; i < n; i++) result[i] = used[i] ? result[group[i]] : 0;
            return result;
        }

        // Dashed stitching a little inside the edges of every UV piece (where the real
        // seams usually are) and, if wanted, along the garment's open edges (hems, sleeve
        // ends). Distances are on the garment in meters; thickness in texture pixels.
        // Returns coverage 0..1 per texture pixel.
        internal static float[] Stitches(Vector3[] positions, Vector2[] uv, int[] triangles, HashSet<int> faces, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, bool openEdges, float inset, float length, float gap, float thickness)
        {
            int faceCount = triangles.Length / 3;
            int[] group;
            BakeSurfaceSides.WeldTopology(positions, triangles, faces, out group);
            // Edges by their two vertices (UV pieces) and by their welded positions (the mesh).
            var uvEdges = new Dictionary<long, int>(); // edge -> face, or -1 when shared
            var meshEdges = new Dictionary<long, int>();
            Func<int, int, long> edgeKey = delegate(int a, int b) { return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; };
            for (int f = 0; f < faceCount; f++)
            {
                if (faces != null && !faces.Contains(f)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[f * 3 + k], b = triangles[f * 3 + (k + 1) % 3];
                    long e = edgeKey(a, b); int seen;
                    uvEdges[e] = uvEdges.TryGetValue(e, out seen) ? -1 : f;
                    long m = edgeKey(group[a], group[b]);
                    meshEdges[m] = meshEdges.TryGetValue(m, out seen) ? seen + 1 : 1;
                }
            }
            // The border edges: a -> b with the inside toward the face's third vertex.
            var border = new List<int[]>();
            var atVertex = new Dictionary<int, List<int>>();
            foreach (var pair in uvEdges)
            {
                if (pair.Value < 0) continue;
                int f = pair.Value, a = (int)(pair.Key >> 32), b = (int)(pair.Key & 0xffffffffL), c = triangles[f * 3] + triangles[f * 3 + 1] + triangles[f * 3 + 2] - a - b;
                if (!openEdges && meshEdges[edgeKey(group[a], group[b])] < 2) continue;
                int index = border.Count; border.Add(new[] { a, b, c });
                List<int> list;
                if (!atVertex.TryGetValue(a, out list)) atVertex[a] = list = new List<int>(); list.Add(index);
                if (!atVertex.TryGetValue(b, out list)) atVertex[b] = list = new List<int>(); list.Add(index);
            }
            var image = new float[w * h];
            var done = new bool[border.Count];
            float period = length + gap, radius = Mathf.Max(.5f, thickness * .5f);
            for (int first = 0; first < border.Count; first++)
            {
                if (done[first]) continue;
                // Walk along the connected border, measuring the distance on the garment.
                float along = 0;
                int edge = first, from = border[first][0];
                while (edge >= 0 && !done[edge])
                {
                    done[edge] = true;
                    int[] e = border[edge];
                    int a = from, b = e[0] == from ? e[1] : e[0], c = e[2];
                    Vector2 pa = AmbientOcclusionBake.Pixel(uv[a], scale, offset, w, h), pb = AmbientOcclusionBake.Pixel(uv[b], scale, offset, w, h), pc = AmbientOcclusionBake.Pixel(uv[c], scale, offset, w, h);
                    Vector3 xa = positions[a], xb = positions[b], xc = positions[c];
                    float edge3 = (xb - xa).magnitude, edgePx = (pb - pa).magnitude;
                    if (edge3 > 1e-7f && edgePx > 1e-5f)
                    {
                        // Inward direction in the texture and texture pixels per meter across the edge.
                        Vector2 dir = (pb - pa) / edgePx, inward = new Vector2(-dir.y, dir.x);
                        if (Vector2.Dot(inward, pc - pa) < 0) inward = -inward;
                        float heightPx = Mathf.Abs((pb.x - pa.x) * (pc.y - pa.y) - (pb.y - pa.y) * (pc.x - pa.x)) / edgePx;
                        float height3 = Vector3.Cross(xb - xa, xc - xa).magnitude / edge3;
                        float across = height3 > 1e-7f ? heightPx / height3 : edgePx / edge3;
                        Vector2 shift = inward * Mathf.Min(inset * across, heightPx * .95f);
                        // Dashes overlapping this stretch [along, along + edge3].
                        float s0 = along, s1 = along + edge3;
                        for (float dash = Mathf.Floor(s0 / period) * period; dash < s1; dash += period)
                        {
                            float t0 = Mathf.Max(dash, s0), t1 = Mathf.Min(dash + length, s1);
                            if (t1 <= t0) continue;
                            Vector2 q0 = Vector2.Lerp(pa, pb, (t0 - s0) / edge3) + shift, q1 = Vector2.Lerp(pa, pb, (t1 - s0) / edge3) + shift;
                            Capsule(image, w, h, repeat, q0, q1, radius);
                        }
                        along = s1;
                    }
                    // Continue with an unused border edge at the far end.
                    from = b; edge = -1;
                    List<int> next;
                    if (atVertex.TryGetValue(b, out next)) foreach (int candidate in next) if (!done[candidate]) { edge = candidate; break; }
                }
            }
            return image;
        }

        // A rounded line from q0 to q1 with soft (one pixel) edges; the strongest value wins.
        internal static void Capsule(float[] image, int w, int h, bool repeat, Vector2 q0, Vector2 q1, float radius)
        {
            int x0 = Mathf.FloorToInt(Mathf.Min(q0.x, q1.x) - radius - 1), x1 = Mathf.CeilToInt(Mathf.Max(q0.x, q1.x) + radius + 1);
            int y0 = Mathf.FloorToInt(Mathf.Min(q0.y, q1.y) - radius - 1), y1 = Mathf.CeilToInt(Mathf.Max(q0.y, q1.y) + radius + 1);
            if ((long)(x1 - x0) * (y1 - y0) > (long)w * h) return;
            Vector2 d = q1 - q0; float dd = Vector2.Dot(d, d);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (!repeat && (x < 0 || y < 0 || x >= w || y >= h)) continue;
                    Vector2 p = new Vector2(x + .5f, y + .5f);
                    float t = dd > 0 ? Mathf.Clamp01(Vector2.Dot(p - q0, d) / dd) : 0;
                    float cover = Mathf.Clamp01(radius + .5f - (p - (q0 + d * t)).magnitude);
                    if (cover <= 0) continue;
                    int at = AmbientOcclusionBake.Mod(y, h) * w + AmbientOcclusionBake.Mod(x, w);
                    if (cover > image[at]) image[at] = cover;
                }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // By Claude (0.43.85): one mesh piece taking part in a bake (copied on the main thread).
        private sealed class BakePiece
        {
            internal TexturePaintDocument Document;
            internal Renderer Renderer;
            internal int Slot;
            internal Vector3[] Positions, Normals;
            internal int[] Triangles, OcclusionTriangles;
            internal Vector2[] UV;
            internal Vector2 Scale, Offset;
            internal bool Repeat, IsBody, HasFaceSelection;
            internal HashSet<int> Faces, TopologyFaces;
            internal Dictionary<int, int> SharedTopologyFaces;
            internal PaintCutout Cutout;
            internal BakeVisibleEdges.Surface VisibleEdges;
            internal bool IncludeFormMesh = true;
            internal FormNormalSources FormMaps;
            internal int FaceCount { get { return Faces == null ? Triangles.Length / 3 : Faces.Count; } }
        }

        // One texture that gets a new layer (several pieces can share it).
        private sealed class BakeTexture
        {
            internal TexturePaintDocument Document;
            internal int Width, Height;
            internal byte[] Alpha, Selection;
            internal float[] Image;
            internal bool TwoPointOmbre;
            internal byte[] Rgba; // By Claude (0.50.5): Pattern border As painted (straight colors per pixel)
            // By Claude (0.50.120): 1 where the pieces' faces cover the pixel (before the 4 px edge spread).
            // The layer keeps only these, so edge padding can fill the pixels past the UV edges.
            internal byte[] Inside;
            internal byte[] WetCling, WetSkin; // By Claude (0.50.246): Wet: how much the cloth clings (0-255) and the skin color there
            internal bool WetBlendsAlpha; // By Claude (0.50.247): the garment's shader shows partial transparency
            internal readonly List<BakePiece> Pieces = new List<BakePiece>();
        }

        private sealed class BakeJob
        {
            internal Thread Worker;
            internal volatile bool Done, Cancel;
            internal bool GlossMoved;
            internal volatile float Progress;
            internal Exception Error;
            internal Color32 Color;
            internal float Strength;
            internal string Name;
            internal bool IgnoreSelectionLimit; // By Claude (0.43.83): stitches outside a selection edge
            internal bool Multi, FormShading, VisibleEdges;
            internal bool Signed, AsSelection; // By Claude (0.43.92): Top light (two colors); bake as a selection
            internal Color32 ShadeColor;
            internal int Effect; internal string Key; // By Claude (0.43.93): for the preview
            internal BakePreview Replaces;
            internal WetContactJob Wet; // By Claude (0.50.246)
            internal TexturePaintDocument ViewedDocument;
            internal long WorkspaceBytes, ImageBytes;
            internal readonly List<BakeTexture> Textures = new List<BakeTexture>();
            internal int Meshes, Faces;
        }

        private const int BakeShading = 0, BakeEdges = 1, BakeStitches = 2;
        private BakeJob bakeJob;
        private bool bakeOpen, aoOthers = true, stitchOpenEdges = true;
        private int bakeEffect, aoQuality = 1;
        private float aoReachCm = 6f, aoStrength = 100f, aoSoften = 2f;
        private float edgeWidthCm = 1f, edgeStrength = 100f, edgeSoften = 1f;
        private float stitchInsetCm = .4f, stitchLengthCm = .4f, stitchGapCm = .25f, stitchThickness = 2f;
        // By Claude (0.43.83): what the stitches follow (0 visible edge, 1 selection edge, 2 UV pieces),
        // which side of a selection edge, and where transparency counts as the edge.
        private int stitchFollow, stitchSide;
        private float stitchCutoff = 50f;
        private static readonly GUIContent[] StitchFollowContent = {
            new GUIContent("Visible edge", "Follow the edge of the cloth you can see: where the texture turns transparent, and the edges of the texture's pieces. Best for lace, frills and see-through hems."),
            new GUIContent("Selection edge", "Follow the outline of selected faces or pixels. Adjacent selected faces share one outline. Choose Inside or Outside to place the stitches."),
            new GUIContent("UV pieces", "Follow the edges of the texture's pieces exactly (the earlier behavior), where real seams usually are.")
        };
        private static readonly GUIContent[] StitchSideContent = {
            new GUIContent("Inside", "Stitch just inside the selected area."),
            new GUIContent("Outside", "Stitch just outside the selected area, around it.")
        };
        private readonly Color[] bakeColors = { new Color(.12f, .09f, .14f, 1f), new Color(1f, .97f, .92f, 1f), new Color(.2f, .2f, .22f, 1f),
            new Color(.1f, .07f, .06f, 1f), new Color(1f, .97f, .9f, 1f), new Color(1f, .93f, .8f, 1f), new Color(.15f, .12f, .15f, 1f),
            new Color(.25f, .4f, .85f, 1f), new Color(.82f, .78f, .7f, 1f), new Color(.08f, .08f, .1f, 1f), new Color(1f, .97f, .93f, 1f), new Color(.91f, .76f, .35f, 1f) }; // By Claude (0.50.5): + Pattern border
        private static readonly string[] BakeColorIds = { "texture-paint-ambient-occlusion", "texture-paint-bake-edges", "texture-paint-bake-stitches",
            "texture-paint-bake-dirt", "texture-paint-bake-toplight", "texture-paint-bake-glow", "texture-paint-bake-hem", "texture-paint-bake-ombre", "texture-paint-bake-dust", "texture-paint-bake-wet", "texture-paint-bake-gloss", "texture-paint-bake-pattern" };
        private static readonly string[] BakeColorLabels = { "Shade color", "Highlight color", "Thread color",
            "Dirt color", "Light color", "Glow color", "Band color", "Ombre color", "Dust color", "Wet color", "Highlight color", "Pattern color" };
        private static readonly string[] BakeLayerNames = { "Shading (ambient occlusion)", "Edge highlights", "Stitches",
            "Dirt lines", "Top light", "Thickness glow", "Hem fade", "Ombre", "Dust", "Wet", "Gloss accents", "Pattern border" };
        private static readonly GUIContent[] BakeEffectContent = {
            new GUIContent("Shading", "Soft shadows from the garment's own shape: folds, creases, pleats and places pressed against the body or other clothes get darker."),
            new GUIContent("Edge highlights", "Light along the parts that stick out: hems, collar edges, pleat ridges and the tops of folds. Pairs well with Shading."),
            new GUIContent("Stitches", "Dashed stitching a little inside the seams (the edges of the texture's pieces) and, if wanted, along hems and sleeve ends."),
            new GUIContent("Dirt lines", "Thin dark lines in the tightest creases and seams, like grime in the cracks. Good for an outlined, drawn look or a worn look."),
            new GUIContent("Top light", "A pretend light from the direction you choose: surfaces facing it get lighter, surfaces facing away get darker."),
            new GUIContent("Thickness glow", "A light, tinted glow where nothing is behind the cloth (frills, loose sleeves, skirt edges), as if light shines through it."),
            new GUIContent("Hem fade", "A soft band along the garment's open edges (hems, sleeve ends, the neck) that fades out away from them."),
            new GUIContent("Ombre", "Fade along the garment, or choose two points and colors on the model. The gradient runs across checked pieces."),
            new GUIContent("Dust", "A soft dusty layer on surfaces that face up, like shoulders and the tops of folds."),
            new GUIContent("Wet", "A darker band from the bottom of the garment upward with a soft edge, like fabric that soaked up water."),
            new GUIContent("Gloss accents", "Place a painted shine on a curved surface like leather, vinyl or metal. Choose the center on the model, then preview the highlight."),
            new GUIContent("Pattern border", "A repeating ornament band (scrollwork, Greek key, rope, your own pictures) along an edge, a selection outline, the UV seams or a drawn path. It follows the cloth across seams and around corners."),
            new GUIContent("Bake relief", "Make the edge of a painted or selected shape catch the light. Save the raised or sunken edge on a normal map."),
            new GUIContent("Noise", "Add a layer of grain to the open texture. You can cover the mesh, a selection, or just the paint on a layer."),
            new GUIContent("Project body normals", "Transfer surface detail from the body beneath the selected garment to a new normal-map layer."),
            new GUIContent("Grid", "Lay an even square, hexagon, triangle or brick grid over the garment: lines, filled cells or a checker. On normal maps, raised or recessed lines."), // By Claude (0.50.213)
            new GUIContent("Water runs", "Runs of water and drops that flow down the mesh with gravity, baked into the Normal map or Detail normal map, and if you like in red on the Detail mask for gloss. Good for rain, wet clothes or sweat."), // By Claude (0.50.248)
        };
        private static readonly int[] AoRays = { 32, 64, 128 };
        private static readonly GUIContent[] AoQualityContent = {
            new GUIContent("Fast", "32 rays per point: quick, a little grainy."),
            new GUIContent("Good", "64 rays per point: the usual choice."),
            new GUIContent("Best", "128 rays per point: smoothest, takes about twice as long as Good.")
        };

        // The Eyedropper also sets the color of the chosen bake effect.
        private void UseBakeColor(Color selected)
        {
            if (bakeEffect == BakeGridTile) { selected.a = 1; GridColor = selected; return; } // By Claude (0.50.213)
            if (bakeEffect >= BakeReliefTile) return;
            selected.a = 1;
            int effect = Mathf.Clamp(bakeEffect, 0, bakeColors.Length - 1);
            bakeColors[effect] = selected;
            ColorPreferences.Set(BakeColorIds[effect], selected);
        }

        // By Claude (0.43.80): panel false draws the button (in the "Effects from the mesh"
        // card), true draws the open panel (full width under the cards).
        private void DrawLayerBakeEffects(UiTheme theme, bool panel)
        {
            if (document == null) return;
            bool before = GUI.enabled;
            if (!panel)
            {
                bool open = GUILayout.Toggle(bakeOpen, new GUIContent(" Bake effects…", theme.IconBake,
                    "Preview shading, highlights, stitching, relief or noise. Keep the result on a separate layer."), theme.LayerGroupButtonEffects);
                if (open != bakeOpen) OpenLayerPanel(open ? 2 : 0);
                return;
            }
            if (!bakeOpen && bakeJob == null) return;
            theme.PrepareBakeStyles(); // By Claude (0.50.64): tiles and setting styles
            GUILayout.Label(new GUIContent(" Bake effects", theme.LayerGroupIcons[2]), theme.LayerGroupTitles[2]);
            GUILayout.BeginVertical(theme.MeshPanel);
            if (bakeJob != null)
            {
                if (HasBakeLightGuide && bakeOpen) MarkFormLightGuideVisible();
                GUILayout.Label("Baking " + bakeJob.Name + "… " + Mathf.RoundToInt(bakeJob.Progress * 100) + "%", theme.MeshDetail);
                GUI.enabled = before;
                theme.PrepareBakeStyles();
                if (GUILayout.Button(new GUIContent("Stop", "Cancel this bake before it is applied. Your layers and selections stay as they are."), theme.BakeSettingAction)) bakeJob.Cancel = true;
                GUILayout.EndVertical();
                return;
            }
            DrawBakeEffectChoice(theme);
            if (bakeEffect >= BakeReliefTile)
            {
                UiExplanations.BakeControls=true;
                try
                {
                    if (bakeEffect == BakeBodyNormalsTile) DrawBodyNormalsBake(theme);
                    else if (bakeEffect == BakeReliefTile) DrawLayerRelief(theme);
                    else if (bakeEffect == BakeGridTile) DrawGridBake(theme); // By Claude (0.50.213)
                    else if (bakeEffect == BakeWaterTile) DrawWaterRunsBake(theme); // By Claude (0.50.248)
                    else DrawNoiseBake(theme);
                }
                finally { UiExplanations.BakeControls=false; GUI.enabled=before; }
                if (bakeStatusTile == bakeEffect && !String.IsNullOrEmpty(bakeStatusText))
                    GUILayout.Label(bakeStatusText,theme.MeshDetail);
                GUILayout.EndVertical();
                return;
            }
            if (bakeEffect == BakeShading)
            {
                DrawShadingMode(theme);
                if (!formShading)
                    aoReachCm = Mathf.Round(PaintSlider("Reach", aoReachCm, 1, 30, " cm",
                        "How far around each point the bake looks for folds and nearby surfaces. Small: only tight creases darken. Large: broad, soft shading in big folds and under overlapping parts.", theme, false));
                aoStrength = Mathf.Round(PaintSlider("Strength", aoStrength, 10, 300, "%",
                    "How dark the shading is. You can also lower the new layer's opacity afterwards.", theme, false));
                aoSoften = Mathf.Round(PaintSlider("Soften", aoSoften, 0, 16, " px",
                    "Blur the shading a little in the texture to hide graininess and the mesh's triangles. 0 keeps it sharp.", theme, false));
                if (!formShading)
                {
                    aoQuality = GUILayout.Toolbar(aoQuality, AoQualityContent, theme.BakeSetting);
                    aoOthers = GUILayout.Toggle(aoOthers, new GUIContent("Shade from the body and other clothes",
                        "Also darken where the body, hair or other clothes are close by, such as a collar against the neck or a skirt under a jacket. Off: only the garment's own folds."));
                }
            }
            else if (bakeEffect == BakeEdges)
            {
                edgeWidthCm = Mathf.Round(PaintSlider("Width", edgeWidthCm * 10, 2, 50, " mm",
                    "How wide an area around each point is looked at. Small: only sharp edges and thin ridges light up, in a narrow line. Large: broad, gentle highlights on rounded folds too.", theme, false)) / 10f;
                edgeStrength = Mathf.Round(PaintSlider("Strength", edgeStrength, 10, 300, "%",
                    "How bright the highlights are. You can also lower the new layer's opacity afterwards.", theme, false));
                edgeSoften = Mathf.Round(PaintSlider("Soften", edgeSoften, 0, 16, " px",
                    "Blur the highlights a little in the texture to hide the mesh's triangles. 0 keeps them sharp.", theme, false));
            }
            else if (bakeEffect == BakeStitches)
            {
                stitchFollow = GUILayout.Toolbar(Mathf.Clamp(stitchFollow, 0, 2), StitchFollowContent, theme.BakeSetting);
                if (stitchFollow == 0)
                {
                    stitchCutoff = Mathf.Round(PaintSlider("Transparency cutoff", stitchCutoff, 1, 99, "%",
                        "How see-through a part may be and still count as cloth. Raise it if stitches land on faint, fading areas; lower it if they keep away from soft edges.", theme, false));
                    if (!StitchTextureHasAlpha)
                        GUILayout.Label("This texture has no transparency of its own, so the visible edge is the edge of the texture's pieces.", theme.MeshDetail);
                }
                else if (stitchFollow == 1)
                    stitchSide = GUILayout.Toolbar(Mathf.Clamp(stitchSide, 0, 1), StitchSideContent, theme.BakeSetting);
                stitchInsetCm = Mathf.Round(PaintSlider(stitchFollow == 2 ? "Distance from seam" : "Distance from edge", stitchInsetCm * 10, 1, 20, " mm",
                    "How far from the edge the stitching runs, measured on the garment.", theme, false)) / 10f;
                stitchLengthCm = Mathf.Round(PaintSlider("Stitch length", stitchLengthCm * 10, 1, 20, " mm",
                    "How long each stitch is, measured on the garment.", theme, false)) / 10f;
                stitchGapCm = Mathf.Round(PaintSlider("Gap", stitchGapCm * 10, 0, 20, " mm",
                    "The space between stitches. 0 makes one solid line.", theme, false)) / 10f;
                stitchThickness = Mathf.Round(PaintSlider("Thread thickness", stitchThickness, 1, 8, " px",
                    "How thick the thread is, in texture pixels.", theme, false));
                if (stitchFollow == 2)
                    stitchOpenEdges = GUILayout.Toggle(stitchOpenEdges, new GUIContent("Also along hems and sleeve ends",
                        "Stitch the garment's open edges too, not only the seams where two pieces meet."));
            }
            else DrawMoreBakeSettings(theme); // By Claude (0.43.92)
            int effect = bakeEffect;
            bool twoPoint = effect == BakeOmbre && ombreTwoPoints;
            Vector3 gradientAxis; float gradientMin, gradientMax;
            if (!twoPoint && !(effect == BakeCavity && CreaseShadows)) DrawVisibleBakeEdges(effect);
            DrawBakeColorOptions(theme, effect); // By Claude (0.43.94): one color, or from the texture
            string why = document.IsNormalMap ? "Effects are baked into color textures. Choose the Main texture (or another color texture) first." :
                surface == null || surface.Positions == null ? "Click the garment once so its shape is read, then bake." :
                effect == BakeShading && formShading && !FormSourceSelected ? "Choose at least one shading source." :
                effect == BakeCavity && CreaseShadows && !HasCreaseSource ? "Choose at least one crease source." :
                twoPoint && !TryOmbreAxis(out gradientAxis, out gradientMin, out gradientMax) ? "Pick two different points on the model before previewing." :
                effect == BakeGloss && !GlossPlaced ? "Use Place highlight and click the model before previewing." :
                effect == BakePattern && patternNone && patternPiping == 0 ? "With No pattern, choose On the line or Both sides under Lines: the lines are all that is baked." : // By Claude (0.50.8)
                FollowsSelectionEdge(effect) && !HasBakeEdgeSelection() ? "Select faces or a pixel area first." :
                effect == BakePattern && patternFollow == 3 && paintPath.Flat ? "The border follows a path drawn on the model. The current path is in the 2D view." : // By Claude (0.50.238)
                effect == BakePattern && patternFollow == 3 && paintPath.Points.Count < 2 ? "Draw a path on the model with the Path tool (Z) first; the border follows it." : null;
            string area;
            if (effect == BakeStitches && stitchFollow == 1)
                area = "Stitches follow the outline of the selected faces. If the texture also has selected pixels, their outline takes priority.";
            else if (effect == BakePattern && patternFollow == 1)
                area = "The border follows your selection. With both faces and pixels selected, it follows the pixel outline within those faces.";
            else if (twoPoint)
                area = "The gradient spans both points across the selected areas, or across the painting targets when no area is selected.";
            else if (effect == BakeShading && formShading)
                area = PaintAcrossCheckedMeshes ? "Uses selected areas on checked meshes, or all checked meshes if nothing is selected." :
                    "Uses the selected faces and any enabled pixel selection. With no selection, the whole surface can be shaded.";
            else
            {
                bool selected = surface != null && surface.SelectedFaces.Count > 0;
                int sharing = PaintAcrossCheckedMeshes ? 0 : SharedMeshCount(document, target, slot);
                string reach = PaintAcrossCheckedMeshes ? (HasMultiFormSelection()
                        ? "Only the checked meshes with a selection get it, inside their selections (one layer per texture, one Undo). Checked meshes with nothing selected are left out."
                        : "All " + multiTargets.Count + " checked meshes get it (one layer per texture, one Undo).") :
                    sharing > 0 ? "This texture is shared with " + sharing + (sharing == 1 ? " other mesh" : " other meshes") + ": all of them get it in one layer." :
                    "The whole garment piece gets it.";
                area = reach + (selected ? " Only the selected faces of this mesh get it." : "") +
                    (document.ColorSelectionMask != null ? " The pixel selection limits it too." : "");
            }
            GUILayout.Label(new GUIContent("Uses the current pose. See-through parts are left out. " + (twoPoint ? "" : "The Eyedropper also sets this color. ") + area,
                "Effects that follow surfaces or edges use the outside of matching front and back copies that share texture pixels. You can still select one side or work on a lining with its own texture area."), theme.MeshDetail);
            if (why != null) GUILayout.Label(why, theme.MeshDetail);
            if (!twoPoint)
            {
                bool canChangeOutput = !BakeDecisionPending;
                GUI.enabled = before && canChangeOutput;
                bool selectionOutput = GUILayout.Toggle(canChangeOutput && BakeOutputsSelection, new GUIContent("Make a selection instead of a layer",
                    canChangeOutput ? "Turn the effect into a selected area (where it is at least half strong) instead of paint, so you can paint, tint, blur or fill it with any tool. It replaces the current selected area, keeping only the part inside it. Undo restores it." :
                    "Keep or discard the current layer preview before switching to a selection."));
                if (canChangeOutput) BakeOutputsSelection = selectionOutput;
                GUI.enabled = before;
            }
            // By Claude (0.43.93): layers are previewed first (Preview / Update preview / Keep as layer / Discard).
            if (bakePreview != null || twoPoint || !BakeOutputsSelection)
            {
                bool checkLayersOnEachTarget = FollowsSelectionEdge(effect) && PaintAcrossCheckedMeshes;
                DrawBakePreviewButtons(theme, effect, why == null && !Busy && !gesture && (bakePreview != null || checkLayersOnEachTarget || document.Layers.Count < TexturePaintDocument.MaxLayers), before);
                GUILayout.EndVertical();
                return;
            }
            GUI.enabled = before && why == null && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Bake " + BakeDisplayName(effect).ToLowerInvariant() + (BakeOutputsSelection ? " as a selection" : " as a new layer"),
                BakeOutputsSelection ? "Work it out and select where the effect is at least half strong. One Undo restores the earlier selection." :
                "Work it out (a few seconds; you can keep using the game) and add it as a new layer named \"" + BakeLayerNames[effect] + "\" on top. Undo removes it."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                Attempt(delegate { StartBakeEffect(effect); });
            GUI.enabled = before;
            GUILayout.EndVertical();
        }

        // By Claude (0.43.92): effects in two rows, ordered by use.
        private const int BakeCavity = 3, BakeTopLight = 4, BakeGlow = 5, BakeHem = 6, BakeOmbre = 7, BakeDust = 8, BakeWet = 9, BakeGloss = 10;
        private const int BakeReliefTile = 12, BakeNoiseTile = 13, BakeBodyNormalsTile = 14;
        private const int BakeGridTile = 15; // By Claude (0.50.213)
        // A deferred request belongs to the effect that queued it.
        private bool CanStartBakeTile(int tile)
        {
            int pending = BakeDecisionTile;
            return bakeEffect == tile && (pending < 0 || pending == tile);
        }

        private int bakeStatusTile;
        private string bakeStatusText;

        private void ReportBakeStatus(int tile,string text)
        {
            bakeStatusTile=tile;
            bakeStatusText=text;
            Message(text);
        }
        private static readonly int[][] BakeRows = { new[] { BakeShading, BakeEdges, BakeCavity, BakeTopLight, BakeGlow, BakeGloss, BakeReliefTile }, new[] { BakeStitches, BakeHem, BakeOmbre, BakeDust, BakeWet, BakePattern, BakeNoiseTile }, new[] { BakeBodyNormalsTile, BakeGridTile, BakeWaterTile } }; // By Claude (0.50.213): + Grid; 0.50.248: + Water runs
        private bool bakeAsSelection;
        // Resetting Wet must leave the other effects' shared output choice alone.
        private bool BakeOutputsSelection
        {
            get { return bakeEffect == BakeWet ? wetAsSelection : bakeAsSelection; }
            set { if (bakeEffect == BakeWet) wetAsSelection = value; else bakeAsSelection = value; }
        }
        private float dirtWidthMm = 4f, dirtStrength = 100f, dirtSoften = 1f;
        private float lightAround = 0f, lightHeight = 50f, lightStrength = 60f, lightSoften = 2f;
        private float glowDepthCm = 6f, glowStrength = 60f, glowSoften = 2f;
        private float hemWidthCm = 3f, hemStrength = 80f, hemSoften = 1f;
        private int ombreAxis; private bool ombreFlip;
        private float ombreStart = 30f, ombreEnd = 100f, ombreStrength = 100f;
        private float dustSpread = 40f, dustStrength = 70f, dustSoften = 2f;
        private float wetHeightPct, wetEdgePct, wetHemPct, wetStrength;
        private const string BakeShadeColorId = "texture-paint-bake-toplight-shade";
        private Color BakeShadeColor
        {
            get { return ColorPreferences.Get(BakeShadeColorId, new Color(.1f, .1f, .2f, 1f)); }
            set { ColorPreferences.Set(BakeShadeColorId, value); }
        }
        private static readonly GUIContent[] OmbreAxisContent = {
            new GUIContent("Top to bottom", "The color fades in from the top of the garment toward the bottom."),
            new GUIContent("Front to back", "The color fades in from the front toward the back."),
            new GUIContent("Left to right", "The color fades in from one side to the other.")
        };

        // By Claude (0.50.64): the effects as coloured tiles with an icon (one colour per column, repeating
        // in both rows). Each row is split into equal tiles, as the old toolbar was. Choosing works as before.
        private void DrawBakeEffectChoice(UiTheme theme)
        {
            theme.PrepareBakeStyles();
            bool pending = BakeDecisionPending;
            for (int r = 0; r < BakeRows.Length; r++)
            {
                var row = BakeRows[r];
                Rect area = GUILayoutUtility.GetRect(1f, 60f, GUILayout.ExpandWidth(true));
                float w = area.width / BakeRows[0].Length;
                for (int i = 0; i < row.Length; i++)
                {
                    int id = row[i];
                    int k = id >= BakeReliefTile ? id : r * 6 + i;
                    bool on = id == bakeEffect;
                    // By Claude (0.50.164): every tile is the same width.
                    var tile = new Rect(area.x + i * w, area.y, w, area.height);
                    bool enabledBefore = GUI.enabled;
                    bool switchingTextureBake = id >= BakeReliefTile || bakeEffect >= BakeReliefTile;
                    bool ready = on || (!pending && (!switchingTextureBake || !Busy));
                    var content = new GUIContent(BakeEffectContent[id].text, on ? theme.BakeEffectIconsOn[k] : theme.BakeEffectIcons[k],
                        ready ? BakeEffectContent[id].tooltip : "Finish the current bake and keep or discard its preview first.");
                    GUI.enabled = enabledBefore && ready;
                    var tileStyle = on ? theme.BakeEffectTilesOn[i] : theme.BakeEffectTiles[i];
                    // By Claude (0.50.165): the long name keeps the tile's width and gets a smaller font instead.
                    if (id == BakeBodyNormalsTile) tileStyle = FittedBakeTileStyle(tileStyle, content.text, tile.width);
                    if (GUI.Button(tile, UiExplanations.Content(content), tileStyle) && !on)
                    {
                        if (bakeEffect == BakeReliefTile) EndReliefEffect();
                        bakeStatusText=null;
                        CancelOmbrePick();
                        bakeEffect = id;
                        if (bakeEffect == BakeReliefTile) BeginReliefEffect();
                        if (bakeEffect != BakeGloss) glossPickTarget = null;
                    }
                    GUI.enabled = enabledBefore;
                    if (OptionHighlight.On) OptionHighlight.Seen(content.text, tile); // By Claude (0.50.283)
                    if (!ready || id >= BakeReliefTile) UiExplanations.HintRect(tile,content.tooltip,true);
                }
            }
        }

        // By Claude (0.50.165): a copy of a tile style whose font is just small enough for the
        // whole name to fit on one line of the tile (not below FittedBakeTileMinFont; a very
        // narrow window wraps it instead of cutting it). Measured again when the width,
        // the theme font size or the name changes.
        internal const int FittedBakeTileMinFont = 8;
        private sealed class FittedBakeTile { internal GUIStyle Style; internal int SourceSize; internal float Width; internal string Text; }
        private readonly Dictionary<GUIStyle, FittedBakeTile> fittedBakeTiles = new Dictionary<GUIStyle, FittedBakeTile>();

        private GUIStyle FittedBakeTileStyle(GUIStyle source, string text, float width)
        {
            FittedBakeTile fit;
            if (fittedBakeTiles.TryGetValue(source, out fit) && fit.SourceSize == source.fontSize &&
                Mathf.Abs(fit.Width - width) < .5f && fit.Text == text) return fit.Style;
            if (fit == null)
            {
                if (fittedBakeTiles.Count > 8) fittedBakeTiles.Clear(); // old theme styles after a UI rescale
                fit = new FittedBakeTile(); fittedBakeTiles[source] = fit;
            }
            var style = new GUIStyle(source) { wordWrap = false };
            var measure = new GUIContent(text);
            int size = source.fontSize;
            while (size > FittedBakeTileMinFont && style.CalcSize(measure).x > width) style.fontSize = --size;
            style.wordWrap = style.CalcSize(measure).x > width;
            fit.Style = style; fit.SourceSize = source.fontSize; fit.Width = width; fit.Text = text;
            return style;
        }

        private string BakeDisplayName(int effect)
        {
            if (effect == BakeShading && formShading) return "Form shading";
            if (effect == BakeCavity && CreaseShadows) return "Crease shadows";
            return effect == BakeCavity && taperedInk ? "Tapered ink" : BakeEffectContent[effect].text;
        }

        private readonly bool[] bakeNormalMap = new bool[BakeEffectContent.Length];
        private readonly bool[] bakeDetailNormalMap = new bool[BakeEffectContent.Length];

        private static bool UsesSurfaceNormalMaps(int effect)
        {
            return effect == BakeTopLight || effect == BakeDust || effect == BakeGloss;
        }

        private FormNormalCapture BakeNormalCapture(int effect, bool form)
        {
            bool useMaps = UsesSurfaceNormalMaps(effect) || (effect == BakeCavity && CreaseShadows);
            bool main = form ? formNormalMap : useMaps && bakeNormalMap[effect];
            bool detail = form ? formDetailNormalMap : useMaps && bakeDetailNormalMap[effect];
            return main || detail ? new FormNormalCapture { Main = main, Detail = detail } : null;
        }

        private void DrawMoreBakeSettings(UiTheme theme)
        {
            if (UsesSurfaceNormalMaps(bakeEffect))
            {
                GUILayout.BeginHorizontal();
                bakeNormalMap[bakeEffect] = GUILayout.Toggle(bakeNormalMap[bakeEffect], new GUIContent("Normal map", "Include the surface direction from each material's normal map in this effect."));
                bakeDetailNormalMap[bakeEffect] = GUILayout.Toggle(bakeDetailNormalMap[bakeEffect], new GUIContent("Detail normal map", "Include the fine surface direction from each material's detail normal map."));
                GUILayout.EndHorizontal();
            }
            if (bakeEffect == BakeCavity)
            {
                DrawInkSettings(theme);
                if (!CreaseShadows) dirtWidthMm = Mathf.Round(PaintSlider("Width", dirtWidthMm, 1, 20, " mm",
                    taperedInk ? "Full width of the ink line along a crease before it tapers." :
                    "How wide an area around each point is looked at. Small: only the tightest creases and seams get a thin dark line. Large: broader grooves too.", theme, false));
                dirtStrength = Mathf.Round(PaintSlider("Strength", dirtStrength, 10, 300, "%", CreaseShadows ? "How dark the crease shadows are." : "How dark the dirt lines are.", theme, false));
                if (!CreaseShadows) dirtSoften = Mathf.Round(PaintSlider("Soften", dirtSoften, 0, 16, " px", "Blur the lines a little in the texture. 0 keeps them sharp.", theme, false));
            }
            else if (bakeEffect == BakeGloss) DrawGlossSettings(theme);
            else if (bakeEffect == BakePattern) DrawPatternBorderSettings(theme); // By Claude (0.50.5)
            else if (bakeEffect == BakeTopLight)
            {
                lightAround = Mathf.Round(PaintSlider("Light from", lightAround, -180, 180, "°", "Where the light comes from, around the character: 0 is the front, 90 the character's left side, -90 the right side, 180 behind.", theme, false));
                lightHeight = Mathf.Round(PaintSlider("Light height", lightHeight, -90, 90, "°", "How high the light is: 90 straight above, 0 level with the garment, negative from below.", theme, false));
                DrawFormLightGuideToggle(theme);
                lightStrength = Mathf.Round(PaintSlider("Strength", lightStrength, 10, 200, "%", "How strong the light and shade are.", theme, false));
                lightSoften = Mathf.Round(PaintSlider("Soften", lightSoften, 0, 16, " px", "Blur the result a little in the texture.", theme, false));
                if (!bakeFromTexture[BakeTopLight]) BakeShadeColor = picker.Draw(BakeShadeColorId, "Shade color", BakeShadeColor, theme, "Display color");
            }
            else if (bakeEffect == BakeGlow)
            {
                glowDepthCm = Mathf.Round(PaintSlider("Depth", glowDepthCm, 1, 20, " cm", "How far behind the cloth the bake looks for the body or more cloth. Parts with nothing behind them within this distance glow.", theme, false));
                glowStrength = Mathf.Round(PaintSlider("Strength", glowStrength, 10, 200, "%", "How strong the glow is.", theme, false));
                glowSoften = Mathf.Round(PaintSlider("Soften", glowSoften, 0, 16, " px", "Blur the glow a little in the texture.", theme, false));
                aoQuality = GUILayout.Toolbar(aoQuality, AoQualityContent, theme.BakeSetting);
            }
            else if (bakeEffect == BakeHem)
            {
                hemWidthCm = Mathf.Round(PaintSlider("Width", hemWidthCm * 10, 5, 200, " mm", "How far from the open edges (hems, sleeve ends, the neck) the band reaches before it fades out.", theme, false)) / 10f;
                hemStrength = Mathf.Round(PaintSlider("Strength", hemStrength, 10, 200, "%", "How strong the band is at the edge.", theme, false));
                hemSoften = Mathf.Round(PaintSlider("Soften", hemSoften, 0, 16, " px", "Blur the band a little in the texture.", theme, false));
            }
            else if (bakeEffect == BakeOmbre) DrawOmbreSettings(theme);
            else if (bakeEffect == BakeDust)
            {
                dustSpread = Mathf.Round(PaintSlider("Spread", dustSpread, 0, 100, "%", "How far from facing straight up a surface may turn and still gather dust. Low: only flat tops. High: slopes too.", theme, false));
                dustStrength = Mathf.Round(PaintSlider("Strength", dustStrength, 10, 200, "%", "How thick the dust looks.", theme, false));
                dustSoften = Mathf.Round(PaintSlider("Soften", dustSoften, 0, 16, " px", "Blur the dust a little in the texture.", theme, false));
            }
            else if (bakeEffect == BakeWet)
            {
                if (GUILayout.Button(new GUIContent("Reset values", "Restore the original Wet settings. Use Update preview to see them on an existing preview."), theme.BakeSettingAction))
                    ResetWetValues();
                wetHeightPct = Mathf.Round(PaintSlider("Height", wetHeightPct, 0, 100, "%", "How far up the garment the wet part reaches, as a part of the garment's own height. 100% soaks the whole garment.", theme, false));
                wetEdgePct = Mathf.Round(PaintSlider("Edge softness", wetEdgePct, 1, 50, "%", "How gradually the wet part fades into the dry part, as a part of the garment's height.", theme, false));
                wetHemPct = Mathf.Round(PaintSlider("Darker hem", wetHemPct, 0, 100, "%", "A darker band right at the hem, where the water collects. 0% leaves it out.", theme, false));
                wetStrength = Mathf.Round(PaintSlider("Strength", wetStrength, 10, 200, "%", "How dark the wet part is.", theme, false));
                DrawWetClingSettings(theme); // By Claude (0.50.246)
            }
        }

        private static bool BakeNeedsNormals(int effect)
        {
            return effect == BakeShading || effect == BakeEdges || effect == BakeCavity || effect == BakeTopLight || effect == BakeGlow || effect == BakeDust || effect == BakeGloss;
        }

        private float BakeStrengthFor(int effect)
        {
            switch (effect)
            {
                case BakeShading: return aoStrength / 100f;
                case BakeEdges: return edgeStrength / 100f * 2f;
                case BakeCavity: return dirtStrength / 100f * (taperedInk || CreaseShadows ? 1f : 3f);
                case BakeTopLight: return lightStrength / 100f;
                case BakeGlow: return glowStrength / 100f;
                case BakeHem: return hemStrength / 100f;
                case BakeOmbre: return ombreStrength / 100f;
                case BakeDust: return dustStrength / 100f;
                case BakeWet: return wetStrength / 100f;
                case BakeGloss: return glossStrength / 100f;
                case BakePattern: return patternStrength / 100f;
                default: return 1f;
            }
        }

        private int BakeSoftenFor(int effect)
        {
            switch (effect)
            {
                case BakeShading: return Mathf.RoundToInt(aoSoften);
                case BakeEdges: return Mathf.RoundToInt(edgeSoften);
                case BakeCavity: return CreaseShadows ? 0 : Mathf.RoundToInt(dirtSoften);
                case BakeTopLight: return Mathf.RoundToInt(lightSoften);
                case BakeGlow: return Mathf.RoundToInt(glowSoften);
                case BakeHem: return Mathf.RoundToInt(hemSoften);
                case BakeDust: return Mathf.RoundToInt(dustSoften);
                case BakeGloss: return Mathf.RoundToInt(glossSoften);
                case BakePattern: return 0;
                default: return 1;
            }
        }

        // Everything the worker needs for the newer effects, taken on the game thread.
        private sealed class BakeFrame
        {
            internal Vector3 Up, Forward, Right, Light, Axis;
            internal Vector3 GlossView, GlossLight;
            internal float GlossAngle, InkThreshold, InkTaper;
            internal bool TaperedInk;
            internal bool Creases, CreaseMesh;
            internal float CreaseRadius, CreaseCutoff, CreaseFilterRadius;
            internal float AxisMin, AxisMax, Lowest, Highest, WetHem, WetHemExtra; // By Claude (0.50.247): Highest, wet hem band
            internal float DirtWidth, GlowDepth, HemWidth, OmbreStart, OmbreEnd, DustSpread, WetHeight, WetEdge;
            internal bool OmbreFlip, TwoPointOmbre;
            internal int Rays;
        }

        private BakeFrame MakeBakeFrame(List<BakePiece> pieces, int effect)
        {
            Transform frame = PaintRoot;
            var f = new BakeFrame
            {
                Up = frame ? frame.up : Vector3.up, Forward = frame ? frame.forward : Vector3.forward, Right = frame ? frame.right : Vector3.right,
                DirtWidth = dirtWidthMm / 1000f, GlowDepth = glowDepthCm / 100f, HemWidth = hemWidthCm / 100f,
                OmbreStart = ombreStart / 100f, OmbreEnd = ombreEnd / 100f, OmbreFlip = ombreFlip,
                DustSpread = dustSpread / 100f,
                Rays = AoRays[Mathf.Clamp(aoQuality, 0, 2)]
            };
            f.GlossView = frame ? frame.TransformDirection(glossViewLocal) : glossViewLocal;
            f.GlossLight = BakeWorldLight(BakeGloss);
            f.GlossAngle = glossWidth * Mathf.Deg2Rad;
            f.TaperedInk = taperedInk;
            f.Creases = effect == BakeCavity && CreaseShadows;
            f.CreaseMesh = creaseMesh;
            f.CreaseRadius = creaseRadiusMm / 1000f;
            f.CreaseFilterRadius = f.Creases && CreaseUsesMaps ? creaseIgnoreDetailMm / 1000f : 0f;
            f.CreaseCutoff = creaseThreshold * Mathf.Deg2Rad;
            f.InkThreshold = Mathf.Cos(inkCreaseAngle * Mathf.Deg2Rad);
            f.InkTaper = inkTaperMm / 1000f;
            bool form = effect == BakeShading && formShading;
            f.Light = BakeWorldLight(form ? BakeShading : BakeTopLight);
            if (form || f.Creases) return f;
            if (effect == BakeOmbre && ombreTwoPoints)
            {
                if (!TryOmbreAxis(out f.Axis, out f.AxisMin, out f.AxisMax))
                    throw new InvalidOperationException("Choose two different points on the current painting targets.");
                f.TwoPointOmbre = true;
                f.OmbreStart = 0; f.OmbreEnd = 1; f.OmbreFlip = false;
                return f;
            }
            f.Axis = ombreAxis == 0 ? -f.Up : ombreAxis == 1 ? -f.Forward : f.Right;
            f.AxisMin = float.MaxValue; f.AxisMax = float.MinValue; f.Lowest = float.MaxValue; f.Highest = float.MinValue;
            foreach (var piece in pieces)
                foreach (var p in piece.Positions)
                {
                    float t = Vector3.Dot(p, f.Axis), y = Vector3.Dot(p, f.Up);
                    if (t < f.AxisMin) f.AxisMin = t; if (t > f.AxisMax) f.AxisMax = t;
                    if (y < f.Lowest) f.Lowest = y;
                    if (y > f.Highest) f.Highest = y;
                }
            // By Claude (0.50.247): Wet's Height and Edge softness are % of the garment's own height, so 100% wets the
            // whole garment (user video: 100 cm ended at the belly of a long dress). 0% is dry; 100% is fully wet at the top.
            float span = Mathf.Max(1e-4f, f.Highest - f.Lowest);
            f.WetEdge = Mathf.Max(1e-4f, wetEdgePct / 100f * span);
            f.WetHeight = -f.WetEdge * .5f + wetHeightPct / 100f * (span + f.WetEdge);
            f.WetHem = span * .04f; f.WetHemExtra = wetHemPct / 100f;
            return f;
        }

        // The point values of the newer effects (0..1; Top light stores (facing + 1) / 2).
        private static float[] MoreBakeValues(int effect, BakePiece piece, BakeFrame f, List<AmbientOcclusionBake.Occluder> others, Func<bool> cancel, Action<float> progress)
        {
            if (effect == BakeCavity)
                return BakeEffects.VertexConvexity(piece.Positions, piece.Normals, piece.Triangles, piece.Faces, piece.Cutout, f.DirtWidth, cancel, progress, true);
            if (effect == BakeHem) return BakeMore.HemFade(BakeMore.EdgeDistance(piece.Positions, piece.Triangles, cancel, piece.TopologyFaces), f.HemWidth);
            if (effect == BakeOmbre) return BakeMore.Ombre(piece.Positions, f.Axis, f.AxisMin, f.AxisMax, f.OmbreStart, f.OmbreEnd, f.OmbreFlip);
            if (effect == BakeWet) return BakeMore.Wet(piece.Positions, f.Up, f.Lowest, f.WetHeight, f.WetEdge, f.WetHem, f.WetHemExtra);
            Vector3[] normals = BakeMore.PointNormals(piece.Positions, piece.Normals, piece.Triangles, piece.Faces);
            if (effect == BakeTopLight) return BakeMore.TopLight(normals, f.Light);
            if (effect == BakeDust) return BakeMore.Dust(normals, f.Up, f.DustSpread);
            // Thickness glow: how enclosed the back of the cloth is (rays toward the inside).
            var back = new Vector3[normals.Length];
            for (int i = 0; i < back.Length; i++) back[i] = -normals[i];
            float[] behind = AmbientOcclusionBake.VertexOcclusion(piece.Positions, back, piece.Triangles, piece.Faces, piece.Cutout, others, f.GlowDepth, f.Rays, cancel, progress, piece.OcclusionTriangles);
            return BakeMore.Glow(behind);
        }

        // Layer tiles for Top light: lit parts in the light color, shaded parts in the shade color.
        private static Dictionary<int, byte[]> TopLightTiles(float[] image, int w, int h, Color32 light, Color32 shade, float strength, Func<int, int, bool> allows)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            var tiles = new Dictionary<int, byte[]>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float o = image[y * w + x];
                    if (o < 0) continue; // not on the mesh
                    float s = o * 2 - 1;
                    int cover = Mathf.Clamp(Mathf.RoundToInt(Mathf.Abs(s) * strength * 255), 0, 255);
                    if (cover == 0 || (allows != null && !allows(x, y))) continue;
                    Color32 c = s > 0 ? light : shade;
                    int key = y / size * columns + x / size;
                    byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) tiles[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    tile[at] = c.r; tile[at + 1] = c.g; tile[at + 2] = c.b; tile[at + 3] = 255;
                    tile[at + 4] = tile[at + 5] = tile[at + 6] = (byte)cover;
                }
            return tiles;
        }

        // Bake as a selection: the pixels where the effect is at least half strong (for Top
        // light, the lit side). Null when nothing qualifies.
        private static byte[] BakeSelectionMask(float[] image, float strength, bool signed)
        {
            var mask = new byte[image.Length]; int count = 0;
            for (int i = 0; i < image.Length; i++)
            {
                float o = image[i];
                if (o < 0) continue;
                float v = signed ? (o * 2 - 1) * strength : o * strength;
                if (v >= .5f) { mask[i] = 255; count++; }
            }
            return count == 0 ? null : mask;
        }

        private bool FollowsSelectionEdge(int effect)
        {
            return (effect == BakeStitches && stitchFollow == 1) || (effect == BakePattern && patternFollow == 1);
        }

        private static bool HasBakeEdgeSource(TexturePaintSurface mesh, TexturePaintDocument doc)
        {
            return doc != null && (doc.ColorSelectionCount > 0 || (mesh != null && mesh.SelectedFaces.Count > 0));
        }

        private bool HasBakeEdgeSelection()
        {
            if (!PaintAcrossCheckedMeshes) return HasBakeEdgeSource(surface, document);
            foreach (var item in multiTargets)
                if (BakeableMultiTarget(item) && HasBakeEdgeSource(item.Surface, item.Document)) return true;
            return false;
        }

        // By Claude (0.43.85): the pieces a bake covers. Normal painting: the mesh being painted
        // plus every other visible mesh that shares its texture (one layer). Paint across
        // multiple meshes: every checked visible mesh (one layer per texture).
        private List<BakePiece> CollectBakePieces(bool withNormals, bool selectedAreasOnly, FormNormalCapture formCapture, bool selectionEdge, bool normalMaps = false,
            bool selectedElsewhere = false) // By Claude (0.50.297): a selection on a checked mesh outside this list (Water runs)
        {
            var list = new List<BakePiece>();
            var seen = new HashSet<long>();
            Func<Renderer, int, bool> first = delegate(Renderer r, int s) { return seen.Add(((long)r.GetInstanceID() << 8) ^ s); };
            // A single compatible checked normal map must still obey the checklist.
            if (normalMaps ? MultiMeshPainting : PaintAcrossCheckedMeshes)
            {
                CaptureSurface();
                CaptureMultiSurfaces();
                // By Claude (0.50.113): every effect, like Form shading, leaves out the checked meshes with
                // nothing selected while any checked mesh has a selection.
                bool onlySelected = !selectionEdge && (selectedElsewhere || (normalMaps ? HasCheckedPaintSelection() : HasMultiFormSelection()));
                foreach (var item in multiTargets)
                {
                    if (!BakeableMultiTarget(item, normalMaps)) continue;
                    if (selectionEdge && !HasBakeEdgeSource(item.Surface, item.Document)) continue;
                    if (onlySelected && !(normalMaps ? CheckedTargetAcceptsPaint(item, true) : HasFormSelection(item.Surface, item.Document))) continue;
                    if (!first(item.Renderer, item.Slot)) continue;
                    list.Add(MakeBakePiece(item.Document, item.Renderer, item.Slot, item.Surface, item.Original, withNormals, formCapture, selectionEdge));
                }
            }
            else
            {
                CaptureSurface(); // the current pose
                if (surface == null || surface.Positions == null) throw new InvalidOperationException("the garment's shape could not be read");
                if (surface.MissingHairGlossUvs) throw new InvalidOperationException(MissingHairGlossUvsMessage);
                first(target, slot);
                list.Add(MakeBakePiece(document, target, slot, surface, SourceMaterial(), withNormals, formCapture, selectionEdge));
                // An unselected UV-sharing renderer must not expand a face-limited bake.
                if ((selectedAreasOnly || selectionEdge) && surface.SelectedFaces.Count > 0) return list;
                foreach (var entry in documents.Values)
                {
                    if (entry.Document != document || !RendererVisibleWithoutEditingFocus(entry.Renderer)) continue;
                    if (!OwnsPaintTransform(entry.Renderer.transform) || !first(entry.Renderer, entry.Slot)) continue;
                    var shared = new TexturePaintSurface();
                    Material material;
                    try
                    {
                        material = LookupOriginalMaskMaterial(entry.Renderer, entry.Slot);
                        if (!material)
                        {
                            var materials = entry.Renderer.sharedMaterials;
                            material = entry.Slot < materials.Length ? materials[entry.Slot] : null;
                        }
                        if (!material) continue;
                        CaptureMappedPaintSurface(shared, entry.Renderer, entry.Slot, material, document.Property, uvChannel);
                        if (shared.MissingHairGlossUvs) continue;
                        Vector2 scale, offset; Texture image;
                        PaintTextureMapping(material, document.Property, out scale, out offset, out image);
                        shared.Scale = scale; shared.Offset = offset; shared.Repeat = !image || image.wrapMode == TextureWrapMode.Repeat;
                    }
                    catch (InvalidOperationException) { continue; } // a shared mesh that cannot be read is left out
                    list.Add(MakeBakePiece(document, entry.Renderer, entry.Slot, shared, material, withNormals, formCapture));
                }
            }
            if (list.Count == 0 && !selectedElsewhere) throw new InvalidOperationException(selectionEdge ? "select faces or a pixel area on a visible checked mesh first" : "no visible mesh can take the effect");
            return list;
        }

        private BakePiece MakeBakePiece(TexturePaintDocument doc, Renderer renderer, int pieceSlot, TexturePaintSurface from, Material material, bool withNormals, FormNormalCapture formCapture = null, bool selectionEdge = false)
        {
            var piece = new BakePiece
            {
                Document = doc, Renderer = renderer, Slot = pieceSlot,
                Positions = (Vector3[])from.Positions.Clone(), Triangles = (int[])from.Triangles.Clone(), UV = (Vector2[])from.UV.Clone(),
                Scale = from.Scale, Offset = from.Offset, Repeat = from.Repeat,
                IsBody = character && renderer == character.rendBody,
                HasFaceSelection = from.SelectedFaces.Count > 0,
                Faces = from.SelectedFaces.Count > 0 ? new HashSet<int>(from.SelectedFaces) : null
            };
            if ((selectionEdge || doc.IsNormalMap) && piece.HasFaceSelection && from.SourceFaces != null)
            {
                // A custom UV mapping can split one selected source face into several baking triangles.
                piece.Faces.Clear();
                for (int face = 0; face < from.SourceFaces.Length; face++)
                    if (from.SelectedFaces.Contains(from.SourceFaces[face])) piece.Faces.Add(face);
            }
            MeshData data = null;
            if (withNormals)
                try
                {
                    data = RuntimeCapture.CaptureMesh(renderer, pieceSlot);
                    if (data != null && data.Normals != null && data.Normals.Length == piece.Positions.Length)
                    {
                        piece.Normals = new Vector3[piece.Positions.Length];
                        for (int i = 0; i < piece.Normals.Length; i++) piece.Normals[i] = new Vector3(data.Normals[i].X, data.Normals[i].Y, data.Normals[i].Z);
                    }
                }
                catch (Exception) { piece.Normals = null; } // falls back to the triangles' own facing
            if (formCapture != null)
                piece.FormMaps = CaptureFormNormalSources(piece, data, material, formCapture.Main, formCapture.Detail, formCapture);
            try { piece.Cutout = ResolvePaintCutout(renderer, pieceSlot, ClothingUvController.MeshForRenderer(renderer), material, from.UvChannel == 0 ? from.UV : null, true); }
            catch (Exception) { piece.Cutout = null; } // no transparency information: everything counts as visible
            return piece;
        }

        // Other visible meshes near the pieces (body, hair, other clothes), with their transparency.
        private List<AmbientOcclusionBake.Occluder> CollectBakeOccluders(List<BakePiece> pieces, float reach)
        {
            var result = new List<AmbientOcclusionBake.Occluder>();
            var skip = new HashSet<long>();
            Bounds near = new Bounds(); bool any = false;
            foreach (var piece in pieces)
            {
                Mesh pieceMesh = ClothingUvController.MeshForRenderer(piece.Renderer);
                skip.Add(GarmentGuideKey(piece.Renderer, PaintingMeshIdentity.SubmeshForMaterial(pieceMesh, piece.Slot)));
                foreach (var p in piece.Positions) { if (!any) { near = new Bounds(p, Vector3.zero); any = true; } else near.Encapsulate(p); }
            }
            if (!any) return result;
            near.Expand(reach * 4 + .02f);
            Camera camera = Camera.main;
            foreach (var entry in targets)
            {
                var renderer = entry.Renderer;
                if (!RendererVisibleWithoutEditingFocus(renderer)) continue;
                if (camera && (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
                if (!near.Intersects(renderer.bounds)) continue;
                var skin = renderer as SkinnedMeshRenderer;
                var filter = skin ? null : renderer.GetComponent<MeshFilter>();
                var mesh = skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
                if (!mesh) continue;
                Vector3[] points = null;
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, i);
                    if (submesh < 0 || skip.Contains(GarmentGuideKey(renderer, submesh))) continue;
                    if (!PaintSurfaceVisibility.DrawsPaintSurface(renderer, materials[i]) || mesh.GetTopology(submesh) != MeshTopology.Triangles) continue;
                    try
                    {
                        if (points == null) points = CaptureBakeVertices(renderer, mesh);
                        int[] tris = mesh.GetTriangles(submesh);
                        if (points.Length == 0 || tris.Length < 3) continue;
                        PaintCutout cut = null;
                        try { cut = ResolvePaintCutout(renderer, i, mesh, materials[i], null, true); } catch (Exception) { cut = null; }
                        result.Add(new AmbientOcclusionBake.Occluder { Points = points, Triangles = tris, Cutout = cut, Body = character && renderer == character.rendBody });
                    }
                    catch (UnityException) { }
                    catch (ArgumentException) { }
                }
            }
            return result;
        }

        private static Vector3[] CaptureBakeVertices(Renderer renderer, Mesh mesh)
        {
            var skin = renderer as SkinnedMeshRenderer;
            if (skin) return PaintingMeshIdentity.BakeWorld(skin);
            var points = mesh.vertices;
            var matrix = renderer.localToWorldMatrix;
            for (int i = 0; i < points.Length; i++) points[i] = matrix.MultiplyPoint3x4(points[i]);
            return points;
        }

        private static bool BakeNeedsSurfaceSides(int effect, int follow)
        {
            return BakeNeedsNormals(effect) || effect == BakeHem ||
                (effect == BakeStitches && follow == 2) ||
                (effect == BakePattern && (follow == 0 || follow == 2));
        }

        private AmbientOcclusionBake.Occluder CaptureBakeOrientationBody(List<BakePiece> pieces, List<AmbientOcclusionBake.Occluder> occluders)
        {
            var body = character ? character.rendBody : null;
            if (!body || !pieces.Exists(piece => !piece.IsBody)) return null;
            try
            {
                var mesh = ClothingUvController.MeshForRenderer(body);
                if (!mesh) return null;
                var captured = occluders.Find(occluder => occluder.Body);
                var positions = captured != null ? captured.Points : CaptureBakeVertices(body, mesh);
                var triangles = mesh.triangles;
                return positions.Length > 0 && triangles.Length >= 3 ?
                    new AmbientOcclusionBake.Occluder { Points = positions, Triangles = triangles } : null;
            }
            catch (UnityException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static void PrepareBakeSurfaceSides(BakeJob job, AmbientOcclusionBake.Occluder orientation, bool cavityTopology, Func<bool> cancel)
        {
            BrushSurface body = null;
            Func<BrushSurface> getBody = orientation == null ? null : (Func<BrushSurface>)delegate
            {
                if (body == null) body = new BrushSurface(orientation.Points, orientation.Triangles);
                return body;
            };
            bool tracesRays = (job.Effect == BakeShading && !job.FormShading) || job.Effect == BakeGlow;
            bool needsWholeTopology = job.FormShading || job.Effect == BakeHem || (job.Effect == BakeCavity && cavityTopology);
            job.Faces = 0;
            foreach (var texture in job.Textures)
                foreach (var piece in texture.Pieces)
                {
                    var selection = piece.Faces;
                    Func<BrushSurface> orientationBody = piece.IsBody ? null : getBody;
                    piece.Faces = BakeSurfaceSides.ExteriorFaces(piece.Positions, piece.UV, piece.Triangles,
                        selection, piece.Scale, piece.Offset, piece.Repeat, piece.Cutout, orientationBody, cancel);
                    job.Faces += piece.FaceCount;
                    if (!needsWholeTopology && !tracesRays) continue;
                    var exterior = selection == null ? piece.Faces : BakeSurfaceSides.ExteriorFaces(
                        piece.Positions, piece.UV, piece.Triangles, null, piece.Scale, piece.Offset,
                        piece.Repeat, piece.Cutout, orientationBody, cancel);
                    // Form shading ordinarily reads from the exterior around the selection.
                    // If the user explicitly chose the reverse side, keep its topology too.
                    if (needsWholeTopology)
                    {
                        bool formOnExterior = job.FormShading && (exterior == null ||
                            (piece.Faces != null && piece.Faces.IsSubsetOf(exterior)));
                        piece.TopologyFaces = selection == null || formOnExterior ? exterior : BakeSurfaceSides.TopologyForSelection(
                            piece.Triangles, exterior, cancel, out piece.SharedTopologyFaces);
                    }
                    // Unselected cloth still blocks rays. Remove only confirmed reverse
                    // copies of the whole surface, including small posing offsets.
                    if (!tracesRays || exterior == null) continue;
                    var triangles = new int[exterior.Count * 3];
                    int at = 0;
                    for (int face = 0; face < piece.Triangles.Length / 3; face++)
                    {
                        if ((face & 1023) == 0 && cancel()) throw new OperationCanceledException();
                        if (!exterior.Contains(face)) continue;
                        Array.Copy(piece.Triangles, face * 3, triangles, at, 3);
                        at += 3;
                    }
                    piece.OcclusionTriangles = triangles;
                }
        }

        private void StartBakeEffect(int effect)
        {
            if (bakeJob != null || document == null || !target) return;
            if (!CanStartBakeTile(effect)) return;
            bool twoPoint = effect == BakeOmbre && ombreTwoPoints;
            bool asSelection = bakePreview == null && BakeOutputsSelection && !twoPoint;
            var replaces = asSelection ? null : bakePreview;
            if (replaces != null && !BakePreviewReplaceable())
                throw new InvalidOperationException("the preview changed. Review the layers before baking again.");
            if (effect != BakeGloss) glossPickTarget = null;
            bool form = effect == BakeShading && formShading;
            if (form && !FormSourceSelected) throw new InvalidOperationException("choose at least one shading source");
            bool creases = effect == BakeCavity && CreaseShadows;
            if (creases && !HasCreaseSource) throw new InvalidOperationException("choose at least one crease source");
            float formWidth = formWidthMm / 1000f, formTaper = formTaperMm / 1000f;
            var formCapture = BakeNormalCapture(effect, form);
            bool selectionEdge = FollowsSelectionEdge(effect);
            if (selectionEdge && !HasBakeEdgeSelection())
                throw new InvalidOperationException("select faces or a pixel area first");
            List<BakePiece> pieces = CollectBakePieces(BakeNeedsNormals(effect), form || twoPoint || creases, formCapture, selectionEdge);
            if ((form && !formMeshShape) || (creases && !creaseMesh))
            {
                pieces.RemoveAll(piece => piece.FormMaps == null);
                if (pieces.Count == 0) throw new InvalidOperationException("none of the surfaces being baked has a selected normal map");
                foreach (var piece in pieces) piece.IncludeFormMesh = false;
            }
            var visibilityCapture = twoPoint || creases || FollowVisibleBakeEdges(effect) ? new BakeVisibilityCapture() : null;
            if (visibilityCapture != null)
                foreach (var piece in pieces) piece.VisibleEdges = CaptureBakeVisibility(piece, visibilityCapture);
            bool visibleEdges = visibilityCapture != null && pieces.Exists(piece => piece.VisibleEdges != null);
            BakeFrame frame = MakeBakeFrame(pieces, effect); // By Claude (0.43.92)
            // One texture entry per document, with what the worker needs copied now.
            int follow = effect == BakeStitches ? Mathf.Clamp(stitchFollow, 0, 2) : effect == BakePattern ? (patternFollow == 0 || patternFollow == 1 ? patternFollow : 2) : 2;
            PatternJob patternJob = effect == BakePattern ? MakePatternJob(pieces) : null; // By Claude (0.50.5)
            float strength = BakeStrengthFor(effect);
            var job = new BakeJob { Color = bakeColors[effect], Strength = strength, Name = BakeLayerNames[effect], Multi = PaintAcrossCheckedMeshes, IgnoreSelectionLimit = form || follow == 1,
                Signed = effect == BakeTopLight, AsSelection = asSelection, ShadeColor = BakeShadeColor, Effect = effect, Key = BakeGeometryKey(effect),
                Replaces = replaces, ViewedDocument = document, VisibleEdges = visibleEdges };
            job.FormShading = form;
            if (effect == BakeWet) job.Wet = PrepareWetContact(asSelection); // By Claude (0.50.246): the body, on the main thread
            if (form) job.Name = "Form shading";
            if (effect == BakeCavity && frame.TaperedInk) job.Name = "Tapered ink lines";
            if (creases) job.Name = "Crease shadows";
            if (effect == BakePattern && patternNone) job.Name = "Edge outline"; // By Claude (0.50.8): No pattern
            long bytes = (formCapture == null ? 0 : formCapture.Bytes) + (visibilityCapture == null ? 0 : visibilityCapture.Bytes);
            long creaseFilterBytes = 0;
            if (visibleEdges && !creases && effect != BakeOmbre && effect != BakeWet) bytes += BakeVisibleEdges.BandScratchBytes;
            foreach (var piece in pieces)
            {
                BakeTexture texture = null;
                foreach (var t in job.Textures) if (t.Document == piece.Document) texture = t;
                if (texture == null)
                {
                    var doc = piece.Document;
                    if (!job.AsSelection && !BakeLayerAvailable(replaces, doc)) continue;
                    texture = new BakeTexture { Document = doc, Width = doc.Width, Height = doc.Height, TwoPointOmbre = twoPoint };
                    bool limitFormPixels = form && HasPartialPixelSelection(doc);
                    job.Textures.Add(texture);
                    if (effect == BakeWet) texture.WetBlendsAlpha = doc.Property == "_MainTex" && WetShaderBlendsAlpha(MultiOriginalMaterial(piece.Renderer, piece.Slot)); // By Claude (0.50.247)
                    int workspacePerPixel = effect == BakePattern ? 20 : effect == BakeWet && wetCling ? 22 : 13; // By Claude (0.50.246): Wet keeps distance, skin and cling per pixel // By Claude (0.50.120): +1 for Inside
                    if (visibleEdges) workspacePerPixel++;
                    if (limitFormPixels) workspacePerPixel += formTaper > 0f ? 3 : 1;
                    bytes += (long)doc.Width * doc.Height * workspacePerPixel;
                }
                if (piece.FormMaps != null) bytes += (long)(piece.Triangles.Length / 3) * 40;
                if (frame.CreaseFilterRadius > 0f && piece.FormMaps != null)
                    creaseFilterBytes = Math.Max(creaseFilterBytes, piece.FormMaps.CreaseFilterBytes);
                if (creases) bytes += (long)piece.Positions.Length * 128 + (long)(piece.Triangles.Length / 3) * 64;
                if (selectionEdge && piece.Document.ColorSelectionCount == 0)
                {
                    // The worker welds vertices and indexes triangle edges even for a small texture.
                    bytes += (long)piece.Positions.Length * 128 + (long)(piece.Triangles.Length / 3) * 192;
                }
                texture.Pieces.Add(piece);
                job.Meshes++; job.Faces += piece.FaceCount;
            }
            if (job.Textures.Count == 0)
                throw new InvalidOperationException("every texture involved already has 16 layers");
            bytes += creaseFilterBytes; // Filtered map levels are local to the piece currently being rasterized.
            EnsureWorkspaceGrowth(bytes);
            job.WorkspaceBytes = bytes;
            foreach (var texture in job.Textures)
            {
                var doc = texture.Document;
                if (follow == 0 && doc.Property == "_MainTex")
                {
                    texture.Alpha = ReadBelowBakePreview(replaces, doc, pixels =>
                    {
                        var alpha = new byte[doc.Width * doc.Height];
                        for (int i = 0; i < alpha.Length; i++) alpha[i] = pixels[i * 4 + 3];
                        return alpha;
                    });
                }
                if (doc.ColorSelectionMask != null && (follow == 1 || (form && HasPartialPixelSelection(doc))) &&
                    (!selectionEdge || doc.ColorSelectionCount > 0))
                    texture.Selection = (byte[])doc.ColorSelectionMask.Clone();
            }
            var occluders = effect == BakeShading && !form && aoOthers ? CollectBakeOccluders(pieces, aoReachCm / 100f) :
                effect == BakeGlow ? CollectBakeOccluders(pieces, glowDepthCm / 100f) : new List<AmbientOcclusionBake.Occluder>();
            bool prepareSides = BakeNeedsSurfaceSides(effect, patternJob != null ? patternJob.Follow : follow);
            // The body only locates the outside of a two-sided garment here. The Shading
            // checkbox still decides whether it can cast a shadow.
            var orientation = prepareSides ? CaptureBakeOrientationBody(pieces, occluders) : null;
            float reach = aoReachCm / 100f, width = edgeWidthCm / 100f;
            int rays = AoRays[Mathf.Clamp(aoQuality, 0, 2)], soften = BakeSoftenFor(effect);
            bool openEdges = stitchOpenEdges, outsideEdge = follow == 1 && stitchSide == 1;
            float inset = stitchInsetCm / 100f, length = Mathf.Max(.0005f, stitchLengthCm / 100f), gap = stitchGapCm / 100f, thickness = stitchThickness;
            byte cutoff = (byte)Mathf.Clamp(Mathf.RoundToInt(stitchCutoff / 100f * 255), 1, 254);
            job.Worker = new Thread(delegate()
            {
                try
                {
                    Func<bool> cancel = delegate { return job.Cancel; };
                    if (prepareSides) PrepareBakeSurfaceSides(job, orientation, frame.TaperedInk || frame.Creases, cancel);
                    if (job.VisibleEdges && !frame.TwoPointOmbre && (effect == BakeOmbre || effect == BakeWet)) ApplyVisibleBakeRange(job, frame, cancel);
                    if (effect == BakePattern) { BakePatternTextures(job, patternJob, cancel); job.Progress = 1; return; } // By Claude (0.50.5)
                    if (effect == BakeStitches && follow == 1)
                        BakeFaceStitches(job, outsideEdge, inset, length, gap, thickness, cancel);
                    int total = 0, done = 0;
                    foreach (var texture in job.Textures) total += texture.Pieces.Count;
                    foreach (var texture in job.Textures)
                    {
                        int w = texture.Width, h = texture.Height;
                        if (effect == BakeStitches && follow != 2)
                        {
                            if (follow == 0 || texture.Selection != null)
                                texture.Image = EdgeStitches(texture.Pieces, w, h, texture.Alpha, cutoff, texture.Selection, outsideEdge, inset, length, gap, thickness, cancel);
                            done += texture.Pieces.Count; job.Progress = (float)done / total * .95f;
                            continue;
                        }
                        float[] image = null;
                        byte[] visibility = job.VisibleEdges ? new byte[w * h] : null;
                        FormShadeSelection.PixelTaper pixelTaper = null;
                        bool pad = true;
                        if (form)
                        {
                            pixelTaper = MakeFormPixelTaper(texture, formTaper, cancel);
                            pad = texture.Selection == null;
                        }
                        foreach (var piece in texture.Pieces)
                        {
                            int index = done;
                            Action<float> progress = delegate(float p) { job.Progress = (index + p) / total * .9f; };
                            float[] part;
                            if (effect == BakeStitches)
                                part = BakeEffects.Stitches(piece.Positions, piece.UV, piece.Triangles, piece.Faces, w, h, piece.Scale, piece.Offset, piece.Repeat, openEdges, inset, length, gap, thickness);
                            else if (form)
                            {
                                pad &= !piece.HasFaceSelection && piece.Cutout == null;
                                part = RasterizeFormShading(piece, texture, frame.Light, formWidth, formTaper, pixelTaper, cancel, progress);
                            }
                            else if (frame.Creases)
                                part = RasterizeCreaseShadows(piece, frame, w, h, visibility, cancel);
                            else if (job.VisibleEdges || frame.TwoPointOmbre)
                                part = RasterizeVisibleBakePiece(piece, frame, effect, width, w, h, visibility, cancel, progress);
                            else if (effect == BakeGloss || piece.FormMaps != null && UsesSurfaceNormalMaps(effect))
                                part = RasterizeSurfaceLight(piece, frame, effect, w, h, cancel);
                            else if (effect == BakeCavity && frame.TaperedInk) part = RasterizeInk(piece, frame, w, h, cancel);
                            else
                            {
                                float[] vertex;
                                if (effect == BakeShading || effect == BakeGlow)
                                {
                                    // The other pieces shade this one too (they are not in occluders).
                                    var others = new List<AmbientOcclusionBake.Occluder>(occluders);
                                    foreach (var t in job.Textures)
                                        foreach (var other in t.Pieces)
                                            if (other != piece) others.Add(new AmbientOcclusionBake.Occluder { Points = other.Positions, Triangles = other.OcclusionTriangles ?? other.Triangles, Cutout = other.Cutout });
                                    vertex = effect == BakeGlow ? MoreBakeValues(effect, piece, frame, others, cancel, progress) :
                                        AmbientOcclusionBake.VertexOcclusion(piece.Positions, piece.Normals, piece.Triangles, piece.Faces, piece.Cutout, others, reach, rays, cancel, progress, piece.OcclusionTriangles);
                                }
                                else if (effect == BakeEdges) vertex = BakeEffects.VertexConvexity(piece.Positions, piece.Normals, piece.Triangles, piece.Faces, piece.Cutout, width, cancel, progress);
                                else vertex = MoreBakeValues(effect, piece, frame, null, cancel, progress); // By Claude (0.43.92)
                                part = AmbientOcclusionBake.Rasterize(piece.UV, piece.Triangles, piece.Faces, vertex, w, h, piece.Scale, piece.Offset, piece.Repeat);
                            }
                            if (job.Cancel) throw new OperationCanceledException();
                            piece.FormMaps = null;
                            if (image == null) image = part;
                            else for (int i = 0; i < image.Length; i++) if (part[i] > image[i]) image[i] = part[i];
                            done++;
                        }
                        texture.Inside = BakeInsideMask(image); // By Claude (0.50.120): before the edge spread below
                        if (form) AmbientOcclusionBake.FinishCancellable(image, w, h, pad ? 4 : 0, soften, cancel);
                        else if (frame.TwoPointOmbre)
                        {
                            bool restricted = texture.Pieces.Exists(piece => piece.HasFaceSelection);
                            AmbientOcclusionBake.FinishVisible(image, w, h, restricted ? 0 : 4, 0, cancel, visibility);
                        }
                        else if (job.VisibleEdges) AmbientOcclusionBake.FinishVisible(image, w, h, 4, soften, cancel, visibility);
                        else if (effect != BakeStitches) AmbientOcclusionBake.Finish(image, w, h, 4, soften);
                        if (form) texture.Selection = null; // The selection is already reflected in the cached image.
                        if (job.Wet != null) ApplyWetContact(job.Wet, texture, image, w, h, cancel); // By Claude (0.50.246)
                        texture.Image = image;
                    }
                    if (job.Cancel) throw new OperationCanceledException();
                    job.Progress = 1;
                }
                catch (OperationCanceledException) { job.Cancel = true; }
                catch (Exception ex) { job.Error = ex; }
                finally
                {
                    if (job.Cancel || job.Error != null) job.Textures.Clear();
                    foreach (var texture in job.Textures)
                    {
                        texture.Alpha = texture.Selection = null;
                        texture.Pieces.Clear();
                    }
                    job.ImageBytes = BakeImageBytes(job.Textures);
                    job.Done = true;
                }
            });
            job.Worker.IsBackground = true;
            bakeJob = job;
            try { job.Worker.Start(); }
            catch { bakeJob = null; throw; }
        }

        // By Claude (0.43.83): only the Main texture's alpha is its transparency.
        private bool StitchTextureHasAlpha { get { return document != null && document.Property == "_MainTex"; } }

        // Region for edge-following stitches over all the pieces of one texture: the visible cloth
        // (covered by the pieces' faces and at least as opaque as the cutoff) or the pixel selection
        // (inside: also on the pieces' faces).
        private static float[] EdgeStitches(List<BakePiece> pieces, int w, int h, byte[] alpha, byte cutoff, byte[] selection, bool outside,
            float inset, float length, float gap, float thickness, Func<bool> cancel)
        {
            var island = new byte[w * h]; var density = new ushort[w * h];
            double weighted = 0, weight = 0;
            foreach (var piece in pieces)
            {
                byte[] pieceIsland; ushort[] pieceDensity;
                float average = StitchEdges.Islands(piece.Positions, piece.UV, piece.Triangles, piece.Faces, w, h, piece.Scale, piece.Offset, piece.Repeat, out pieceIsland, out pieceDensity);
                int count = 0;
                for (int i = 0; i < island.Length; i++)
                    if (pieceIsland[i] != 0) { island[i] = 1; density[i] = pieceDensity[i]; count++; }
                weighted += average * count; weight += count;
            }
            float averageDensity = weight > 0 ? (float)(weighted / weight) : 0;
            var region = new bool[w * h];
            for (int i = 0; i < region.Length; i++)
                region[i] = selection != null ? selection[i] != 0 && (outside || island[i] != 0) : island[i] != 0 && (alpha == null || alpha[i] >= cutoff);
            return StitchEdges.Stitch(region, density, averageDensity, w, h, outside, inset, length, gap, thickness, cancel);
        }

        private static long BakeImageBytes(List<BakeTexture> textures)
        {
            long bytes = 0;
            foreach (var texture in textures)
            {
                if (texture.Image != null) bytes += texture.Image.LongLength * sizeof(float);
                if (texture.Rgba != null) bytes += texture.Rgba.LongLength;
                if (texture.Inside != null) bytes += texture.Inside.LongLength; // By Claude (0.50.120)
                if (texture.WetCling != null) bytes += texture.WetCling.LongLength; // By Claude (0.50.246)
                if (texture.WetSkin != null) bytes += texture.WetSkin.LongLength;
            }
            return bytes;
        }

        // By Claude (0.50.120): the pixels the faces cover (the bake image marks the rest with -1).
        internal static byte[] BakeInsideMask(float[] image)
        {
            if (image == null) return null;
            var inside = new byte[image.Length];
            for (int i = 0; i < image.Length; i++) if (image[i] >= 0) inside[i] = 1;
            return inside;
        }

        // Finish in the panel update, even when its Layers section is collapsed.
        // Keep the output charged during installation while it coexists with layer tiles.
        private void FinishBakeEffect()
        {
            var job = bakeJob;
            if (job == null || !job.Done) return;
            if (!job.Cancel && job.Error == null && (gesture || Busy)) return;
            try
            {
                if (job.Cancel || job.Textures.Count == 0 && job.Error == null)
                    Message("Baking stopped. Nothing was added.");
                else if (job.Error != null)
                    Message("Bake " + job.Name + ": " + job.Error.Message);
                else if (job.AsSelection)
                    Attempt(delegate { FinishBakeSelection(job); });
                else
                    Attempt(delegate { ShowBakePreview(job, job.Effect, job.Key); });
            }
            finally
            {
                job.Textures.Clear();
                bakeJob = null;
            }
            // Clicks during a bake update the aim on the main thread. Rebuild once
            // from the latest aim, and keep the preview in its original Undo slot.
            if (job.GlossMoved && !job.Cancel && job.Error == null && bakeOpen && bakeEffect == BakeGloss &&
                active && InProjectWork && document == job.ViewedDocument)
                Attempt(delegate { StartBakeEffect(BakeGloss); });
        }

        // By Claude (0.43.92): the effect becomes each texture's selected area (one Undo).
        private void FinishBakeSelection(BakeJob job)
        {
            FlushSelectionRecord();
            var docs = new List<TexturePaintDocument>(); var installs = new List<Action>();
            int total = 0;
            foreach (var texture in job.Textures)
            {
                var doc = texture.Document;
                if (texture.Image == null || doc.Width != texture.Width || doc.Height != texture.Height || !BakeDocumentOpen(doc) || doc.InStroke) continue;
                byte[] mask = BakeSelectionMask(texture.Image, job.Strength, job.Signed);
                // By Claude (0.50.113): the new selection stays inside the selected area that limits painting.
                if (mask != null && doc.HasColorRestriction && !KeepInsidePixelSelection(mask, doc.ColorSelectionMask)) continue;
                if (mask == null && doc.ColorSelectionMask == null) continue;
                foreach (byte b in mask ?? new byte[0]) if (b != 0) total++;
                docs.Add(doc);
                var into = doc;
                installs.Add(delegate
                {
                    var mark = into.MarkSelection(null);
                    into.SetColorSelection(mask);
                    if (mask != null) into.ColorSelectionEnabled = true;
                    into.SelectionByBrush = mask != null; into.SelectionByColor = false;
                    into.RecordSelection(mark, null);
                });
            }
            if (job.Cancel) { Message("Baking stopped. Nothing was added."); return; }
            if (installs.Count == 0) { Message("Bake " + job.Name + ": nothing was strong enough to select. Raise Strength or change the settings."); return; }
            if (job.Multi) multiHistory.ApplyPreparedResizes(docs, installs, HistoryDocument);
            else foreach (var install in installs) install();
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            Message("Selected where \"" + job.Name + "\" is at least half strong: " + total.ToString("N0") + " texture pixels" + (docs.Count > 1 ? " on " + docs.Count + " textures" : "") + ". Undo restores the earlier selection.");
        }

        // By Claude (0.50.113): keeps only the pixels that are also in the current selected area.
        // False when nothing is left (the earlier selection is then kept as it is).
        internal static bool KeepInsidePixelSelection(byte[] mask, byte[] selection)
        {
            if (selection == null || selection.Length != mask.Length) return true;
            bool any = false;
            for (int i = 0; i < mask.Length; i++)
            {
                if (selection[i] == 0) mask[i] = 0;
                else if (mask[i] != 0) any = true;
            }
            return any;
        }

        // The document is still one of the open texture edits.
        private bool BakeDocumentOpen(TexturePaintDocument doc)
        {
            if (doc == document) return true;
            foreach (var entry in documents.Values) if (entry.Document == doc) return true;
            foreach (var item in multiTargets) if (item.Document == doc) return true;
            return false;
        }
    }
}
