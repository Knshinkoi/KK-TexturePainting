using System;
using System.Collections.Generic;
using UnityEngine;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    // By Claude (0.50.246): Wet, stage 1 (user plan "make Wet actually look wet"). Wet cloth clings to
    // the body, and where it clings the skin shows through. For every garment pixel a ray goes inward
    // to the character's body (the same ray test as Body normals projection); close cloth counts as
    // clinging. Clinging cloth is wet (darker and richer through the bake's own color settings), and
    // the body's skin color found at that spot is blended in by Show skin through. Things other bakes
    // do better (body shape, shine, droplets) stay in those bakes.
    internal sealed partial class TexturePaintingPanel
    {
        private bool wetCling, wetSkinPicked, wetAsSelection;
        // By Claude (0.50.247): stage 2: lower the garment's own transparency instead, when its shader can show partial transparency.
        private bool wetRealTransparency;
        private static readonly GUIContent[] WetSeeThroughKinds = {
            new GUIContent("Show skin color", "Paint the skin color into the cloth where it clings. Works on every garment."),
            new GUIContent("Real transparency", "Make the cloth itself partly see-through where it clings, so whatever is behind shows. Only for garments whose shader shows partial transparency.") };

        // Same rule the brush uses: an alpha shader, or one marked Transparent, blends the main texture's alpha
        // smoothly. Cutout shaders only cut holes; opaque ones ignore alpha.
        private static bool WetShaderBlendsAlpha(Material material)
        {
            if (!material || !material.HasProperty("_MainTex")) return false;
            string name = material.shader ? material.shader.name : "";
            return (name != null && name.IndexOf("alpha", StringComparison.OrdinalIgnoreCase) >= 0) ||
                string.Equals(material.GetTag("RenderType", false, ""), "Transparent", StringComparison.OrdinalIgnoreCase);
        }
        private float wetClingMm, wetFadeMm, wetSeeThrough;
        private const string WetSkinColorId = "texture-paint-wet-skin";
        private Color wetSkinColor;
        private static readonly GUIContent[] WetSkinSources = {
            new GUIContent("From the body", "Use the body's own skin color at each spot (skin tone, tattoos and other body paint)."),
            new GUIContent("Pick a color", "Use one skin color you choose instead.") };

        private void ResetWetValues()
        {
            wetHeightPct = 100f;
            wetEdgePct = 8f;
            wetHemPct = 100f;
            wetStrength = 33f;
            wetCling = true;
            wetClingMm = 1f;
            wetFadeMm = 35f;
            wetSeeThrough = 10f;
            wetRealTransparency = true;
            wetSkinPicked = false;
            wetSkinColor = new Color(.96f, .80f, .70f, 1f);
            ignoreVisibleBakeEdges &= ~(1 << BakeWet);
            bakeBlend[BakeWet] = 0;
            bakeFromTexture[BakeWet] = true;
            bakeLighter[BakeWet] = false;
            bakeSaturation[BakeWet] = 120f;
            bakeTint[BakeWet] = 0f;
            bakeColors[BakeWet] = new Color(.08f, .08f, .1f, 1f);
            wetAsSelection = false;
        }

        private sealed class WetContactJob
        {
            internal readonly List<WetBodySource> Body = new List<WetBodySource>();
            internal float Full, End;
            internal bool Picked;
        }

        private void DrawWetClingSettings(UiTheme theme)
        {
            wetCling = GUILayout.Toggle(wetCling, new GUIContent("Wet where it clings to the body",
                "Cloth lying close to the body is wet too, and the skin shows through it, as with real wet clothes. Uses the character's body; turn off for props."));
            if (!wetCling) return;
            wetClingMm = Mathf.Round(PaintSlider("Clings within", wetClingMm, 1, 30, " mm", "Cloth this close to the body clings fully: fully wet and as see-through as Show skin through allows.", theme, false));
            if (wetFadeMm < wetClingMm + 1) wetFadeMm = wetClingMm + 1;
            wetFadeMm = Mathf.Round(PaintSlider("Fades out by", wetFadeMm, wetClingMm + 1, 80, " mm", "Further from the body the clinging fades out, and is gone at this distance.", theme, false));
            wetSeeThrough = Mathf.Round(PaintSlider("Show skin through", wetSeeThrough, 0, 100, "%", "How much of the skin shows through where the cloth clings. 0% only darkens it.", theme, false));
            if (wetSeeThrough > 0)
            {
                bool mainTexture = document != null && document.Property == "_MainTex";
                bool blends = mainTexture && target && WetShaderBlendsAlpha(MultiOriginalMaterial(target, slot));
                if (blends) wetRealTransparency = GUILayout.Toolbar(wetRealTransparency ? 1 : 0, WetSeeThroughKinds, theme.BakeSetting) == 1;
                else if (mainTexture) GUILayout.Label("This garment's shader can't be partly see-through, so the skin color is painted in.", theme.MeshDetail);
                if (!blends || !wetRealTransparency)
                {
                    wetSkinPicked = GUILayout.Toolbar(wetSkinPicked ? 1 : 0, WetSkinSources, theme.BakeSetting) == 1;
                    if (wetSkinPicked) wetSkinColor = picker.Draw(WetSkinColorId, "Skin color", wetSkinColor, theme, "Display color");
                }
            }
        }

        // Main thread: the body in its current pose, and its skin texture.
        private WetContactJob PrepareWetContact(bool asSelection)
        {
            if (!wetCling) return null;
            Renderer body = character ? character.rendBody : null;
            if (!body) throw new InvalidOperationException("Wet where it clings needs the character's body; turn that option off for this item");
            Mesh mesh = ClothingUvController.MeshForRenderer(body);
            if (!mesh) throw new InvalidOperationException("the character's body mesh is unavailable");
            var job = new WetContactJob { Full = wetClingMm * .001f, End = Mathf.Max(wetClingMm + 1, wetFadeMm) * .001f, Picked = asSelection || wetSkinPicked || wetSeeThrough <= 0 };
            var materials = body.sharedMaterials;
            var images = new Dictionary<Texture, ImageData>();
            long bytes = 0;
            for (int i = 0; i < Math.Min(mesh.subMeshCount, materials.Length); i++)
            {
                if (mesh.GetTopology(i) != MeshTopology.Triangles || mesh.GetIndexCount(i) == 0) continue;
                bytes += (long)mesh.vertexCount * 64 + (long)mesh.GetIndexCount(i) * 48;
                EnsureWorkspaceGrowth(bytes);
                var source = new WetBodySource { Mesh = RuntimeCapture.CaptureMesh(body, i), Scale = new V2(1, 1), Offset = new V2(0, 0), Repeat = true };
                Material material = MultiOriginalMaterial(body, i);
                if (!job.Picked && material && material.HasProperty("_MainTex"))
                {
                    Texture image = material.GetTexture("_MainTex");
                    if (image)
                    {
                        ImageData read;
                        if (!images.TryGetValue(image, out read))
                        {
                            bytes += (long)image.width * image.height * 4;
                            EnsureWorkspaceGrowth(bytes);
                            read = RuntimeCapture.ReadMap(material, "_MainTex", NormalEncoding.Rgb, 0, 1f, false).Image;
                            images.Add(image, read);
                        }
                        Vector2 scale = material.GetTextureScale("_MainTex"), offset = material.GetTextureOffset("_MainTex");
                        source.Color = read; source.Scale = new V2(scale.x, scale.y); source.Offset = new V2(offset.x, offset.y);
                        source.Repeat = image.wrapMode == TextureWrapMode.Repeat;
                    }
                }
                job.Body.Add(source);
            }
            if (job.Body.Count == 0) throw new InvalidOperationException("the character's body has no surface to cling to");
            return job;
        }

        // Worker: distance from each garment pixel to the body, and the skin color there. Clinging cloth
        // is wet: the bake's image becomes at least the cling amount.
        private static void ApplyWetContact(WetContactJob wet, BakeTexture texture, float[] image, int w, int h, Func<bool> cancel)
        {
            lock (wet)
                foreach (var source in wet.Body)
                    if (source.Index == null) source.Index = new BodyNormalProjection.BodyIndex(source.Mesh, cancel);
            var distance = WetContactMath.NewDistances(w, h);
            byte[] skin = wet.Picked ? null : new byte[w * h * 4];
            foreach (var piece in texture.Pieces)
            {
                if (piece.IsBody || piece.Positions == null || piece.Triangles == null || piece.UV == null) continue;
                WetContactMath.Measure(wet.Body, wet.End, piece.Positions, piece.Triangles, piece.UV, piece.Scale, piece.Offset, piece.Repeat,
                    piece.Faces, piece.Cutout, w, h, distance, skin, cancel);
            }
            texture.WetCling = WetContactMath.Cling(distance, wet.Full, wet.End, image);
            texture.WetSkin = skin;
        }

        // Assemble color and transparency together. Each worker fills complete tiles
        // while the composited source is available. Only the caller touches the layer.
        private Dictionary<int, byte[]> WetLayerTiles(BakeTexture texture, byte[] below, float strength, Func<int,int,bool> allows)
        {
            const int size = TexturePaintDocument.TileSize;
            int w = texture.Width, h = texture.Height;
            int columns = (w + size - 1) / size, rows = (h + size - 1) / size;
            var data = new byte[columns * rows][];
            float amount = wetSeeThrough / 100f;
            bool real = wetRealTransparency && texture.WetBlendsAlpha;
            Color32 picked = wetSkinColor;
            Color tint = bakeColors[BakeWet];
            Color32 solid = tint;
            bool fromTexture = bakeFromTexture[BakeWet], lighter = bakeLighter[BakeWet];
            float saturation = bakeSaturation[BakeWet] / 100f, tintAmount = bakeTint[BakeWet] / 100f;
            var image = texture.Image;
            var contact = texture.WetCling;
            var skin = texture.WetSkin;
            BakeParallel.For(rows, (long)w * h < 65536 ? rows : 1, delegate(int row)
            {
                int endY = Math.Min(h, (row + 1) * size);
                for (int col = 0; col < columns; col++)
                {
                    int endX = Math.Min(w, (col + 1) * size);
                    byte[] tile = null;
                    for (int y = row * size; y < endY; y++)
                    for (int x = col * size; x < endX; x++)
                    {
                        int p = y * w + x, k = p * 4;
                        float wetness = image[p];
                        if (wetness <= 0 || (allows != null && !allows(x,y))) continue;
                        int cover = Mathf.Clamp(Mathf.RoundToInt(wetness * strength * 255), 0, 255);
                        float s = contact == null ? 0f : amount * contact[p] / 255f * Mathf.Clamp01(wetness);
                        if (!real && skin != null && skin[k+3] == 0) s = 0;
                        if (cover == 0 && s <= 0) continue;
                        if (tile == null) tile = new byte[TexturePaintDocument.TileBytes];
                        int at = (y % size * size + x % size) * 8;
                        if (cover != 0)
                        {
                            Color32 c = fromTexture ? BakeTextureColor.Shift(below[k], below[k+1], below[k+2],
                                lighter, saturation, tint, tintAmount) : solid;
                            tile[at] = c.r; tile[at+1] = c.g; tile[at+2] = c.b; tile[at+3] = 255;
                            tile[at+4] = tile[at+5] = tile[at+6] = (byte)cover;
                        }
                        if (s <= 0) continue;
                        if (real)
                        {
                            tile[at+3] = (byte)Mathf.Clamp(Mathf.RoundToInt(below[k+3] * (1 - s)), 0, 255);
                            tile[at+7] = 255;
                            continue;
                        }
                        for (int ch = 0; ch < 3; ch++)
                        {
                            float under = below[k+ch];
                            float mixed = under + (tile[at+ch] - under) * cover / 255f;
                            float skinValue = skin != null ? skin[k+ch] : ch == 0 ? picked.r : ch == 1 ? picked.g : picked.b;
                            tile[at+ch] = (byte)Mathf.Clamp(Mathf.RoundToInt(mixed + (skinValue - mixed) * s), 0, 255);
                            tile[at+4+ch] = 255;
                        }
                    }
                    data[row * columns + col] = tile;
                }
            }, null);
            var tiles = new Dictionary<int,byte[]>();
            for (int i = 0; i < data.Length; i++)
                if (data[i] != null) tiles.Add(i, data[i]);
            return tiles;
        }
    }

    // By Claude (0.50.246): a body surface Wet casts its rays against, with the skin texture on it.
    internal sealed class WetBodySource
    {
        internal MeshData Mesh;
        internal BodyNormalProjection.BodyIndex Index;
        internal ImageData Color;
        internal V2 Scale, Offset;
        internal bool Repeat;
    }

    // By Claude (0.50.246): Wet's ray maths, free of panel state so it can be checked outside the game.
    internal static class WetContactMath
    {
        internal static float[] NewDistances(int w, int h)
        {
            var distance = new float[w * h];
            for (int i = 0; i < distance.Length; i++) distance[i] = float.PositiveInfinity;
            return distance;
        }

        // Every garment pixel: a ray inward (against the cloth's outside) to the nearest body surface within
        // 'end'; the nearest distance wins where pieces share pixels. With 'skin', the body's color there.
        internal static void Measure(List<WetBodySource> body, float end, Vector3[] positions, int[] triangles, Vector2[] uv,
            Vector2 scale, Vector2 offset, bool repeat, HashSet<int> faces, PaintCutout cutout, int w, int h,
            float[] distance, byte[] skin, Func<bool> cancel)
        {
            if (w <= 0 || h <= 0 || triangles.Length < 3) return;
            Vector3[] normals = WetVertexNormals(positions, triangles);
            // Workers own complete rows. All overlapping faces and repeated
            // copies visit each pixel in order, even when distances tie.
            int strip = (long)w * h < 16384 ? h : BakeParallel.Strip(h);
            BakeParallel.For((h + strip - 1) / strip, 1, delegate(int part)
            {
                int first = part * strip, last = Math.Min(h, first + strip);
                var stack = new int[64];
                for (int f = 0; f + 2 < triangles.Length; f += 3)
                {
                    if ((f & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    if (faces != null && !faces.Contains(f / 3)) continue;
                    WetRasterFace(body, end, positions, triangles, uv, scale, offset, repeat, cutout, normals, f, w, h, distance, skin, stack, first, last, cancel);
                }
            }, cancel);
        }

        // 0-255 cling per pixel (full within 'full', gone by 'end'); the wet image rises to at least the cling.
        internal static byte[] Cling(float[] distance, float full, float end, float[] image)
        {
            var cling = new byte[distance.Length];
            float span = Mathf.Max(1e-6f, end - full);
            for (int p = 0; p < cling.Length; p++)
            {
                float d = distance[p];
                if (float.IsInfinity(d)) continue;
                float t = Mathf.Clamp01((d - full) / span);
                float c = 1f - t * t * (3f - 2f * t);
                cling[p] = (byte)Mathf.RoundToInt(c * 255f);
                if (image != null && image[p] >= 0 && image[p] < c) image[p] = c;
            }
            return cling;
        }

        internal static Vector3[] WetVertexNormals(Vector3[] positions, int[] triangles)
        {
            var normals = new Vector3[positions.Length];
            for (int f = 0; f + 2 < triangles.Length; f += 3)
            {
                int a = triangles[f], b = triangles[f + 1], c = triangles[f + 2];
                Vector3 n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                normals[a] += n; normals[b] += n; normals[c] += n;
            }
            for (int i = 0; i < normals.Length; i++) normals[i] = normals[i].normalized;
            return normals;
        }

        private static void WetRasterFace(List<WetBodySource> body, float end, Vector3[] positions, int[] triangles, Vector2[] uv, Vector2 scale, Vector2 offset, bool repeat,
            PaintCutout cutout, Vector3[] normals, int f, int w, int h, float[] distance, byte[] skin, int[] stack,
            int first, int last, Func<bool> cancel)
        {
            int a = triangles[f], b = triangles[f + 1], c = triangles[f + 2];
            Vector2 p = Vector2.Scale(uv[a], scale) + offset, q = Vector2.Scale(uv[b], scale) + offset, r = Vector2.Scale(uv[c], scale) + offset;
            float area = (q.x - p.x) * (r.y - p.y) - (q.y - p.y) * (r.x - p.x);
            if (!(Math.Abs(area) >= 1e-14f)) return;
            float left = Mathf.Min(p.x, Mathf.Min(q.x, r.x)), right = Mathf.Max(p.x, Mathf.Max(q.x, r.x));
            float low = Mathf.Min(p.y, Mathf.Min(q.y, r.y)), high = Mathf.Max(p.y, Mathf.Max(q.y, r.y));
            if (float.IsNaN(left) || float.IsNaN(right) || float.IsNaN(low) || float.IsNaN(high) || float.IsInfinity(right - left) || float.IsInfinity(high - low)) return;
            // A repeating texture: every copy of the image the face reaches (as Body normals projection does).
            int tx0 = repeat ? Mathf.FloorToInt(left) : 0, tx1 = repeat ? Mathf.FloorToInt(right) : 0;
            int ty0 = repeat ? Mathf.FloorToInt(low) : 0, ty1 = repeat ? Mathf.FloorToInt(high) : 0;
            if ((long)(tx1 - tx0 + 1) * (ty1 - ty0 + 1) > 64) return;
            for (int ty = ty0; ty <= ty1; ty++)
            for (int tx = tx0; tx <= tx1; tx++)
            {
                int x0 = Mathf.Max(0, Mathf.FloorToInt((left - tx) * w)), x1 = Mathf.Min(w, Mathf.CeilToInt((right - tx) * w));
                int y0 = Mathf.Max(first, Mathf.FloorToInt((low - ty) * h)), y1 = Mathf.Min(last, Mathf.CeilToInt((high - ty) * h));
                for (int y = y0; y < y1; y++)
                {
                    if ((y & 7) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    for (int x = x0; x < x1; x++)
                    {
                        Vector2 point = new Vector2((x + .5f) / w + tx, (y + .5f) / h + ty);
                        float v = ((point.x - p.x) * (r.y - p.y) - (point.y - p.y) * (r.x - p.x)) / area;
                        float u = ((q.x - p.x) * (point.y - p.y) - (q.y - p.y) * (point.x - p.x)) / area;
                        if (v < -1e-6f || u < -1e-6f || v + u > 1 + 1e-6f) continue;
                        if (cutout != null && !cutout.IsVisible(a, b, c, v, u)) continue;
                        int pixel = y * w + x;
                        if (distance[pixel] == 0) continue;
                        float s = 1 - v - u;
                        Vector3 position = positions[a] * s + positions[b] * v + positions[c] * u;
                        Vector3 normal = (normals[a] * s + normals[b] * v + normals[c] * u).normalized;
                        if (normal.sqrMagnitude < .5f) continue;
                        const float tolerance = .0005f;
                        var origin = new V3(position.x + normal.x * tolerance, position.y + normal.y * tolerance, position.z + normal.z * tolerance);
                        var direction = new V3(-normal.x, -normal.y, -normal.z);
                        // A more distant hit cannot improve an earlier surface's contact.
                        float best = Math.Min(end, distance[pixel]) + tolerance; WetBodySource hitSource = null;
                        BodyNormalProjection.RayHit bestHit = default(BodyNormalProjection.RayHit);
                        foreach (var source in body)
                        {
                            BodyNormalProjection.RayHit hit;
                            if (source.Index.TriangleCount != 0 && source.Index.Raycast(origin, direction, best, stack, out hit))
                            { best = hit.Distance; bestHit = hit; hitSource = source; }
                        }
                        if (hitSource == null) continue;
                        float d = Math.Max(0f, best - tolerance);
                        if (d >= distance[pixel]) continue;
                        distance[pixel] = d;
                        if (skin != null && hitSource.Color != null && hitSource.Mesh.UV0 != null)
                        {
                            var mesh = hitSource.Mesh; int at = bestHit.Triangle * 3;
                            V2 hitUv = mesh.UV0[mesh.Triangles[at]] * bestHit.Barycentric.X + mesh.UV0[mesh.Triangles[at + 1]] * bestHit.Barycentric.Y +
                                mesh.UV0[mesh.Triangles[at + 2]] * bestHit.Barycentric.Z;
                            WetSample(hitSource, new V2(hitUv.X * hitSource.Scale.X + hitSource.Offset.X, hitUv.Y * hitSource.Scale.Y + hitSource.Offset.Y), skin, pixel * 4);
                        }
                    }
                }
            }
        }

        // Bilinear sample of the body's skin texture (straight RGBA bytes, bottom row first).
        internal static void WetSample(WetBodySource source, V2 uv, byte[] output, int at)
        {
            var image = source.Color;
            int w = image.Width, h = image.Height;
            if (w <= 0 || h <= 0) return;
            float fx = uv.X * w - .5f, fy = uv.Y * h - .5f;
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            float tx = fx - x0, ty = fy - y0;
            int p00 = WetAddress(x0,y0,w,h,source.Repeat), p10 = WetAddress(x0+1,y0,w,h,source.Repeat);
            int p01 = WetAddress(x0,y0+1,w,h,source.Repeat), p11 = WetAddress(x0+1,y0+1,w,h,source.Repeat);
            for (int ch = 0; ch < 3; ch++)
            {
                float v00 = WetTexel(image,p00,ch), v10 = WetTexel(image,p10,ch);
                float v01 = WetTexel(image,p01,ch), v11 = WetTexel(image,p11,ch);
                float v = (v00 * (1 - tx) + v10 * tx) * (1 - ty) + (v01 * (1 - tx) + v11 * tx) * ty;
                output[at + ch] = (byte)Mathf.Clamp(Mathf.RoundToInt(v), 0, 255);
            }
            output[at + 3] = 255;
        }

        private static int WetAddress(int x, int y, int w, int h, bool repeat)
        {
            if (repeat) { x %= w; if (x < 0) x += w; y %= h; if (y < 0) y += h; }
            else { x = Mathf.Clamp(x, 0, w - 1); y = Mathf.Clamp(y, 0, h - 1); }
            return y * w + x;
        }

        private static float WetTexel(ImageData image, int p, int ch)
        {
            if (image.RgbaBytes != null) return image.RgbaBytes[p * 4 + ch];
            if (image.Pixels == null) return 0;
            var c = image.Pixels[p];
            return 255f * (ch == 0 ? c.R : ch == 1 ? c.G : ch == 2 ? c.B : c.A);
        }

    }
}
