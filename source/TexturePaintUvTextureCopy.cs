using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.21). Two parts of a mesh can share one spot on the
    // texture (for example both arms). After one island is moved to free
    // space in the UV editor, "Copy texture to moved UVs" copies what every
    // texture of the material showed at the island's old spot to its new spot,
    // as a "Moved UVs" layer on top. The parts then look as before but can be
    // painted separately.
    internal static class UvTextureCopy
    {
        // Pixels added around each copied island, so texture filtering at its
        // border does not pick up the old content of the free space.
        internal const int Padding = 3;
        private const int TileSize = TexturePaintDocument.TileSize;

        // Start indices of the triangles with at least one moved corner.
        internal static List<int> MovedFaces(Vector2[] before, Vector2[] after, int[] triangles)
        {
            var list = new List<int>();
            if (before == null || after == null || triangles == null || before.Length > after.Length) return list;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (a < 0 || b < 0 || c < 0 || a >= before.Length || b >= before.Length || c >= before.Length) continue;
                if (!before[a].Equals(after[a]) || !before[b].Equals(after[b]) || !before[c].Equals(after[c])) list.Add(t);
            }
            return list;
        }

        internal static Vector2 Pixel(Vector2 uv, Vector2 scale, Vector2 offset, int width, int height)
        {
            Vector2 t = Vector2.Scale(uv, scale) + offset;
            if (float.IsNaN(t.x) || float.IsNaN(t.y) || float.IsInfinity(t.x) || float.IsInfinity(t.y) || Mathf.Abs(t.x) > 10000 || Mathf.Abs(t.y) > 10000)
                throw new InvalidOperationException("this texture uses unsupported coordinates or extreme tiling");
            return new Vector2(t.x * width, t.y * height);
        }

        private static float Cross(Vector2 a, Vector2 b) { return a.x * b.y - a.y * b.x; }
        private static int Mod(int value, int size) { int mod = value % size; return mod < 0 ? mod + size : mod; }

        private static float SegmentPosition(Vector2 point, Vector2 a, Vector2 b, out float distanceSquared)
        {
            Vector2 ab = b - a;
            float length = ab.sqrMagnitude;
            float t = length < 1e-12f ? 0 : Mathf.Clamp01(Vector2.Dot(point - a, ab) / length);
            distanceSquared = (a + ab * t - point).sqrMagnitude;
            return t;
        }

        private static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
        {
            float squared;
            SegmentPosition(point, a, b, out squared);
            return Mathf.Sqrt(squared);
        }

        // Builds the tiles of the copied layer. source is the texture as shown
        // (all visible layers), RGBA, rows from the bottom.
        internal static Dictionary<int, byte[]> Build(byte[] source, int width, int height, Vector2 scale, Vector2 offset, bool repeat,
            Vector2[] before, Vector2[] after, int[] triangles, List<int> moved, Func<long, bool> allow, out int written)
        {
            return BuildAtlas(source, width, height, width, height, scale, offset, repeat,
                before, after, triangles, moved, allow, out written);
        }

        internal static Dictionary<int, byte[]> BuildAtlas(byte[] source, int sourceWidth, int sourceHeight,
            int width, int height, Vector2 scale, Vector2 offset, bool repeat, Vector2[] before, Vector2[] after,
            int[] triangles, List<int> moved, Func<long, bool> allow, out int written)
        {
            written = 0;
            var tiles = new Dictionary<int, byte[]>();
            if (source == null || width < 1 || height < 1 || sourceWidth < 1 || sourceHeight < 1 || source.LongLength != (long)sourceWidth * sourceHeight * 4)
                throw new InvalidOperationException("this texture's pixels are not ready");
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (int t in moved)
                for (int k = 0; k < 3; k++)
                {
                    Vector2 p = Pixel(after[triangles[t + k]], scale, offset, width, height);
                    minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y); maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y);
                }
            if (minX > maxX) return tiles;
            int x0 = Mathf.FloorToInt(minX) - Padding - 1, y0 = Mathf.FloorToInt(minY) - Padding - 1;
            int x1 = Mathf.CeilToInt(maxX) + Padding + 1, y1 = Mathf.CeilToInt(maxY) + Padding + 1;
            if (!repeat) { x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(width - 1, x1); y1 = Math.Min(height - 1, y1); }
            if (x1 < x0 || y1 < y0) return tiles;
            int boxWidth = x1 - x0 + 1, boxHeight = y1 - y0 + 1;
            long area = (long)boxWidth * boxHeight;
            if (area > 16000000) throw new InvalidOperationException("the moved UVs cover too large an area");
            if (allow != null && !allow(area * 17 + before.LongLength * 40 + triangles.LongLength * 32 + moved.Count * 160L))
                throw new InvalidOperationException("the painting memory limit is reached; save and close another texture edit first");

            var footprints = UvCopyFootprint.Build(before, triangles, moved, scale, offset, sourceWidth, sourceHeight);
            var best = new float[area];
            var owner = new int[area];
            var blocked = new bool[area];
            for (int i = 0; i < area; i++) { best[i] = float.MaxValue; owner[i] = -1; }

            // Other islands already at the destination keep their pixels: the
            // padding never covers them.
            var movedSet = new HashSet<int>(moved);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                if (movedSet.Contains(t)) continue;
                int ia = triangles[t], ib = triangles[t + 1], ic = triangles[t + 2];
                if (ia < 0 || ib < 0 || ic < 0 || ia >= after.Length || ib >= after.Length || ic >= after.Length) continue;
                Vector2 a = Pixel(after[ia], scale, offset, width, height), b = Pixel(after[ib], scale, offset, width, height), c = Pixel(after[ic], scale, offset, width, height);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-9f) continue;
                int tx0 = Math.Max(x0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)))), tx1 = Math.Min(x1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int ty0 = Math.Max(y0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)))), ty1 = Math.Min(y1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                for (int y = ty0; y <= ty1; y++)
                    for (int x = tx0; x <= tx1; x++)
                    {
                        Vector2 q = new Vector2(x + .5f, y + .5f);
                        float v = Cross(q - a, c - a) / det, w = Cross(b - a, q - a) / det;
                        if (v < 0 || w < 0 || v + w > 1) continue;
                        blocked[(y - y0) * boxWidth + (x - x0)] = true;
                    }
            }

            // Each destination pixel takes the nearest moved triangle: inside
            // pixels first, then a narrow border around the island.
            foreach (int t in moved)
            {
                Vector2 a = Pixel(after[triangles[t]], scale, offset, width, height), b = Pixel(after[triangles[t + 1]], scale, offset, width, height), c = Pixel(after[triangles[t + 2]], scale, offset, width, height);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-9f) continue;
                int tx0 = Math.Max(x0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - Padding)), tx1 = Math.Min(x1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + Padding));
                int ty0 = Math.Max(y0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - Padding)), ty1 = Math.Min(y1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) + Padding));
                for (int y = ty0; y <= ty1; y++)
                    for (int x = tx0; x <= tx1; x++)
                    {
                        Vector2 q = new Vector2(x + .5f, y + .5f);
                        float v = Cross(q - a, c - a) / det, w = Cross(b - a, q - a) / det;
                        float distance = v >= 0 && w >= 0 && v + w <= 1 ? 0 :
                            Mathf.Min(SegmentDistance(q, a, b), Mathf.Min(SegmentDistance(q, b, c), SegmentDistance(q, c, a)));
                        if (distance > Padding) continue;
                        int index = (y - y0) * boxWidth + (x - x0);
                        if (distance > 0 && blocked[index]) continue;
                        if (distance < best[index]) { best[index] = distance; owner[index] = t; }
                    }
            }

            int columns = (width + TileSize - 1) / TileSize;
            var pixel = new byte[4];
            int cachedFace = -1; bool nearest = false;
            var sourceFace = new UvCopyFootprint.Triangle();
            bool sourceHasArea = false;
            Vector2 da = Vector2.zero, db = Vector2.zero, dc = Vector2.zero, sa = Vector2.zero, sb = Vector2.zero, sc = Vector2.zero; float faceDet = 1;
            for (int index = 0; index < area; index++)
            {
                int t = owner[index]; if (t < 0) continue;
                if (t != cachedFace)
                {
                    cachedFace = t;
                    da = Pixel(after[triangles[t]], scale, offset, width, height); db = Pixel(after[triangles[t + 1]], scale, offset, width, height); dc = Pixel(after[triangles[t + 2]], scale, offset, width, height);
                    sa = Pixel(before[triangles[t]], scale, offset, sourceWidth, sourceHeight); sb = Pixel(before[triangles[t + 1]], scale, offset, sourceWidth, sourceHeight); sc = Pixel(before[triangles[t + 2]], scale, offset, sourceWidth, sourceHeight);
                    sourceFace = new UvCopyFootprint.Triangle(sa, sb, sc);
                    sourceHasArea = sourceFace.HasArea;
                    faceDet = Cross(db - da, dc - da);
                    // A plain move copies whole pixels, keeping the image sharp.
                    nearest = ((sb - sa) - (db - da)).sqrMagnitude < 1e-6f && ((sc - sa) - (dc - da)).sqrMagnitude < 1e-6f;
                }
                int x = x0 + index % boxWidth, y = y0 + index / boxWidth;
                if (!repeat && (x < 0 || y < 0 || x >= width || y >= height)) continue;
                Vector2 q = new Vector2(x + .5f, y + .5f);
                float v = Cross(q - da, dc - da) / faceDet, w = Cross(db - da, q - da) / faceDet;
                bool border = !(v >= 0 && w >= 0 && v + w <= 1);
                if (border && !nearest) ProjectToEdge(q, da, db, dc, ref v, ref w);
                Vector2 s = nearest ? sa + (q - da) : sa + (sb - sa) * v + (sc - sa) * w;
                if (!sourceHasArea || !SampleCovered(source, sourceWidth, sourceHeight, repeat, s, nearest, footprints[t / 3], sourceFace, pixel))
                {
                    // A subpixel or collapsed piece may cover no texel centres here.
                    // Preserve the colour the original triangle itself sampled.
                    if (border && nearest) ProjectToEdge(q, da, db, dc, ref v, ref w);
                    Sample(source, sourceWidth, sourceHeight, repeat, sa + (sb - sa) * v + (sc - sa) * w, nearest, pixel);
                }
                int px = Mod(x, width), py = Mod(y, height);
                int key = (py / TileSize) * columns + px / TileSize;
                byte[] tile;
                if (!tiles.TryGetValue(key, out tile)) { tile = new byte[TexturePaintDocument.TileBytes]; tiles.Add(key, tile); }
                int local = ((py % TileSize) * TileSize + px % TileSize) * 8;
                tile[local] = pixel[0]; tile[local + 1] = pixel[1]; tile[local + 2] = pixel[2]; tile[local + 3] = pixel[3];
                tile[local + 4] = tile[local + 5] = tile[local + 6] = tile[local + 7] = 255;
                written++;
            }
            return tiles;
        }

        private static void ProjectToEdge(Vector2 point, Vector2 a, Vector2 b, Vector2 c, ref float v, ref float w)
        {
            float distanceAB, distanceBC, distanceCA;
            float ab = SegmentPosition(point, a, b, out distanceAB);
            float bc = SegmentPosition(point, b, c, out distanceBC);
            float ca = SegmentPosition(point, c, a, out distanceCA);
            if (distanceAB <= distanceBC && distanceAB <= distanceCA)
            {
                v = ab; w = 0f;
            }
            else if (distanceBC <= distanceCA)
            {
                v = 1f - bc; w = bc;
            }
            else
            {
                v = 0f; w = 1f - ca;
            }
        }

        private static int Wrap(int value, int size, bool repeat) { return repeat ? Mod(value, size) : Math.Max(0, Math.Min(size - 1, value)); }

        private static bool SampleCovered(byte[] source, int width, int height, bool repeat, Vector2 s, bool nearest, UvCopyFootprint island, UvCopyFootprint.Triangle face, byte[] result)
        {
            // Take all four channels from the same geometric footprint. Mask
            // values and RGB stored under zero alpha are valid artwork as well.
            int x = Mathf.FloorToInt(s.x), y = Mathf.FloorToInt(s.y);
            if (!nearest)
            {
                float fx = s.x - .5f, fy = s.y - .5f;
                int left = Mathf.FloorToInt(fx), bottom = Mathf.FloorToInt(fy);
                float tx = fx - left, ty = fy - bottom;
                float r = 0, g = 0, b = 0, a = 0, total = 0;
                for (int j = 0; j < 2; j++)
                    for (int i = 0; i < 2; i++)
                    {
                        float weight = (i == 0 ? 1f - tx : tx) * (j == 0 ? 1f - ty : ty);
                        if (weight <= 0 || !island.Covers(face, left + i, bottom + j))
                            continue;
                        int at = 4 * (Wrap(bottom + j, height, repeat) * width + Wrap(left + i, width, repeat));
                        r += weight * source[at];
                        g += weight * source[at + 1];
                        b += weight * source[at + 2];
                        a += weight * source[at + 3];
                        total += weight;
                    }
        
                if (total > 0)
                {
                    result[0] = (byte)Mathf.RoundToInt(r / total);
                    result[1] = (byte)Mathf.RoundToInt(g / total);
                    result[2] = (byte)Mathf.RoundToInt(b / total);
                    result[3] = (byte)Mathf.RoundToInt(a / total);
                    return true;
                }
            }
        
            if ((!nearest || !island.Covers(face, x, y)) && !island.Nearest(s, out x, out y))
                return false;
            Buffer.BlockCopy(source, 4 * (Wrap(y, height, repeat) * width + Wrap(x, width, repeat)), result, 0, 4);
            return true;
        }

        internal static void Sample(byte[] source, int width, int height, bool repeat, Vector2 s, bool nearest, byte[] result)
        {
            if (nearest)
            {
                int at = (Wrap(Mathf.FloorToInt(s.y), height, repeat) * width + Wrap(Mathf.FloorToInt(s.x), width, repeat)) * 4;
                result[0] = source[at]; result[1] = source[at + 1]; result[2] = source[at + 2]; result[3] = source[at + 3];
                return;
            }
            float fx = s.x - .5f, fy = s.y - .5f;
            int ix = Mathf.FloorToInt(fx), iy = Mathf.FloorToInt(fy);
            float tx = fx - ix, ty = fy - iy;
            int xa = Wrap(ix, width, repeat), xb = Wrap(ix + 1, width, repeat), ya = Wrap(iy, height, repeat), yb = Wrap(iy + 1, height, repeat);
            int p00 = (ya * width + xa) * 4, p10 = (ya * width + xb) * 4, p01 = (yb * width + xa) * 4, p11 = (yb * width + xb) * 4;
            for (int channel = 0; channel < 4; channel++)
            {
                float bottom = source[p00 + channel] + (source[p10 + channel] - source[p00 + channel]) * tx;
                float top = source[p01 + channel] + (source[p11 + channel] - source[p01 + channel]) * tx;
                result[channel] = (byte)Mathf.Clamp(Mathf.RoundToInt(bottom + (top - bottom) * ty), 0, 255);
            }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private const string MovedUvLayerName = "Moved UVs";
        private sealed class UvCopyKeep { internal Renderer Renderer; internal int Slot, Channel; internal Vector2[] From; internal HashSet<TexturePaintDocument> Done; }
        // UVs of the selected mesh where the copy reads from: the layout when
        // the UV editor opened, or after the last complete copy.
        private Vector2[] uvCopyFrom;
        private HashSet<TexturePaintDocument> uvCopyDone = new HashSet<TexturePaintDocument>();
        private UvCopyKeep uvCopyKeep;
        private bool uvCopyRequested, uvCopyThenClose, uvCopyReopen, uvCopyReopenColors;
        private Vector2[] uvCopyCountedFor;
        private int uvCopyCount;

        private Vector2[] MainUvSlice()
        {
            var slice = new Vector2[uvMainCount];
            Array.Copy(uvPositions, slice, uvMainCount);
            return slice;
        }

        // End of BeginUvEditing. A restart or an unfinished copy keeps the old start.
        private void StartUvCopyTracking()
        {
            var keep = uvCopyKeep; uvCopyKeep = null; uvCopyCountedFor = null;
            if (keep != null && keep.Renderer == target && keep.Slot == slot && keep.Channel == uvEditChannel &&
                keep.From != null && keep.From.Length == uvMainCount)
            { uvCopyFrom = keep.From; uvCopyDone = keep.Done ?? new HashSet<TexturePaintDocument>(); }
            else { uvCopyFrom = MainUvSlice(); uvCopyDone = new HashSet<TexturePaintDocument>(); }
        }

        private void KeepUvCopyTracking()
        {
            if (uvEditActive && uvCopyFrom != null && MovedUvFaceCount() > 0)
                uvCopyKeep = new UvCopyKeep { Renderer = uvEditRenderer, Slot = uvEditSlot, Channel = uvEditChannel, From = uvCopyFrom, Done = uvCopyDone };
        }

        private void ClearUvCopyTracking() { uvCopyFrom = null; uvCopyCountedFor = null; uvCopyCount = 0; }

        private int MovedUvFaceCount()
        {
            if (!uvEditActive || uvCopyFrom == null || uvPositions == null || uvMainTriangles == null) return 0;
            if (uvCopyCountedFor != uvPositions)
            {
                uvCopyCountedFor = uvPositions;
                uvCopyCount = UvTextureCopy.MovedFaces(uvCopyFrom, uvPositions, uvMainTriangles).Count;
            }
            return uvCopyCount;
        }

        private void DrawUvTextureCopy(UiTheme theme)
        {
            int faces = MovedUvFaceCount();
            bool previous = GUI.enabled;
            GUI.enabled = previous && faces > 0 && !UvSpreadActive && uvMouseId == 0 && !Busy && !gesture && !uvCopyRequested;
            if (GUILayout.Button(new GUIContent(faces > 0 ? "Copy texture to moved UVs (" + faces + (faces == 1 ? " face)" : " faces)") : "Copy texture to moved UVs",
                theme.CardPictureIcon, // By Claude (0.50.141)
                "Use this after moving an island to an empty part of the texture, for example one of two arms that share the same spot. " +
                "It copies what the texture showed at the island's old spot to its new spot, on every texture of this material (main texture, masks and normal maps), " +
                "as a new \"Moved UVs\" layer on top. Both parts then look the same as before, but painting one no longer changes the other. " +
                "Only the selected mesh is copied. Ctrl+Z removes the copy from every texture at once; the island stays moved. " +
                "To keep the result, use Send all textures to Material Editor, then save the card."),
                faces > 0 && GUI.enabled ? theme.CardLit : theme.CardImageButton)) // By Claude (0.50.141): lit while moves wait for a copy
                RequestUvTextureCopy(false);
            GUI.enabled = previous;
            if (faces > 0) GUILayout.Label("Moved but not copied yet: the moved part still shows what was in its new spot.", theme.MeshDetail);
        }

        private void RequestUvTextureCopy(bool close) { uvCopyRequested = true; uvCopyThenClose = close; }

        // "Close UV editor" with moves that were not copied asks first.
        private void CloseUvEditorAsked()
        {
            if (MovedUvFaceCount() == 0) { EndUvEditing(); return; }
            AskProject("Copy the texture first?",
                "You moved UV islands but did not copy the texture to their new spot. Without copying, the moved parts show whatever is in that part of the texture.",
                "Copy texture, then close", delegate { RequestUvTextureCopy(true); }, "Close without copying", EndUvEditing);
        }

        // Reopens the editor at a Layout event after a copy changed the painting target.
        private void ReopenUvEditorAfterCopy()
        {
            if (!uvCopyReopen || Event.current == null || Event.current.type != EventType.Layout) return;
            uvCopyReopen = false;
            if (uvEditActive || !CanEditTarget || MultiMeshPainting || Busy || gesture) { uvCopyKeep = null; DropUvHistoryStash(); return; }
            try { OpenUvEditorWithGuide(showUvsBeforeReopen); uvColorsOpen = uvCopyReopenColors; RestoreUvHistoryAfterCopy(); }
            catch (Exception ex) { DropUvHistoryStash(); EndUvEditing(); uvCopyKeep = null; Message("UV editing: " + ex.Message); }
        }

        private void TickUvTextureCopy()
        {
            TickUvIslandRoom();
            if (!uvCopyRequested || Busy || gesture || HasPendingConfirmation) return;
            uvCopyRequested = false;
            bool close = uvCopyThenClose; uvCopyThenClose = false;
            if (!active || !uvEditActive || !UvTargetCurrent())
            { Message("Copy texture: the UV editor closed or the mesh changed. Nothing was copied."); return; }
            try { CopyTextureToMovedUvs(close); }
            catch (Exception ex) { Message("Copy texture: " + ex.Message); }
        }

        // Texture kinds of this material that the copy covers, in the same UV set.
        private List<int> UvCopyModes(Material material, int channel, Renderer piece, int at)
        {
            var list = new List<int>();
            int[] candidates = { 0, 1, 2, 3, ClothingMaskMode, 6, 7, HairGlossMode };
            foreach (int m in candidates)
            {
                if (PaintUvChannel(material, Properties[m], uvChannel) != channel) continue;
                if (m == ClothingMaskMode)
                {
                    if (!IsClothingPaintTarget) continue;
                    var binding = ResolveClothingMask();
                    if (binding == null || !binding.CanEdit) continue;
                    if (!binding.HasSource && !documents.ContainsKey(MaskDocumentKey(binding))) continue;
                    list.Add(m); continue;
                }
                string property = Properties[m];
                if (!SupportsPaintMode(material, piece, at, m)) continue;
                // A texture slot with no image is left alone unless it already has edits.
                if (AssignedPaintTexture(material, property) == null && !documents.ContainsKey(piece.GetInstanceID() + ":" + at + ":" + property)) continue;
                list.Add(m);
            }
            return list;
        }

        private void CopyTextureToMovedUvs(bool close)
        {
            var moved = UvTextureCopy.MovedFaces(uvCopyFrom, uvPositions, uvMainTriangles);
            if (moved.Count == 0) { if (close) EndUvEditing(); return; }
            Renderer piece = target; int at = slot, channel = uvEditChannel, startMode = mode;
            bool colors = uvColorsOpen;
            Vector2[] before = uvCopyFrom, after = MainUvSlice();
            int[] faces = (int[])uvMainTriangles.Clone();
            var done = uvCopyDone ?? new HashSet<TexturePaintDocument>();
            var doneBefore = new HashSet<TexturePaintDocument>(done); // By Claude (0.50.123)
            var groupDocs = new List<TexturePaintDocument>(); var groupBefore = new List<object>(); var groupAfter = new List<object>();
            StashUvHistory();
            var modes = UvCopyModes(SourceMaterial(), channel, piece, at);
            var copied = new List<string>(); var skipped = new List<string>(); int already = 0;
            try
            {
                foreach (int m in modes)
                {
                    try
                    {
                        // Opening each texture the usual way adds it to the project, so it is saved and sent like any edit.
                        ChooseTarget(piece, at, m, true);
                        if (document == null || target != piece || slot != at) { skipped.Add(Modes[m] + " (could not be opened)"); continue; }
                        if (done.Contains(document)) { already++; continue; }
                        object undoBefore = document.UndoToken;
                        CopyMovedTexture(document, before, after, faces, moved);
                        groupDocs.Add(document); groupBefore.Add(undoBefore); groupAfter.Add(document.UndoToken);
                        done.Add(document); copied.Add(Modes[m]);
                    }
                    catch (Exception ex) { skipped.Add(Modes[m] + " (" + ex.Message + ")"); }
                }
            }
            finally
            {
                try
                {
                    if (piece)
                    {
                        ChooseTarget(piece, at, startMode, true);
                        if (document != null) { SyncWorkBrowserTo2D(piece, at); ResumeSelectedMaterial(); }
                    }
                }
                catch (Exception ex) { skipped.Add("returning to " + Modes[startMode] + " (" + ex.Message + ")"); }
            }
            // By Claude (0.50.123): one Undo step over every texture the copy went to.
            if (groupDocs.Count > 0) multiHistory.RecordFinishedGroup(groupDocs, groupBefore, groupAfter, document);
            if (close) DropUvHistoryStash();
            else if (groupDocs.Count > 0) uvCopyStepPending = new UvCopyStep { FromBefore = before, DoneBefore = doneBefore }; // nothing copied: the history alone comes back
            // An unfinished copy keeps the old spot, so pressing again retries only what is missing.
            uvCopyKeep = skipped.Count == 0 || close ? null : new UvCopyKeep { Renderer = piece, Slot = at, Channel = channel, From = before, Done = done };
            if (close) EndUvEditing();
            else { uvCopyReopen = true; uvCopyReopenColors = colors; }
            string text = copied.Count == 0 && already == 0 ? "Copy texture: nothing was copied." :
                "Copied the texture to the moved UVs (" + moved.Count + (moved.Count == 1 ? " face" : " faces") + ") as a \"" + MovedUvLayerName + "\" layer" +
                (copied.Count == 0 ? "." : " in: " + string.Join(", ", copied.ToArray()) + ".");
            if (already > 0) text += " " + already + (already == 1 ? " texture was" : " textures were") + " already copied.";
            if (skipped.Count > 0) text += " Not copied: " + string.Join("; ", skipped.ToArray()) + "." + (close ? "" : " Press Copy texture to moved UVs again to retry them.");
            if (copied.Count > 0) text += " To keep it: Send all textures to Material Editor, then save the card.";
            Message(text);
        }

        private void CopyMovedTexture(TexturePaintDocument doc, Vector2[] before, Vector2[] after, int[] faces, List<int> moved)
        {
            if (surface == null) throw new InvalidOperationException("the mesh surface is not ready");
            if (doc.Layers.Count >= TexturePaintDocument.MaxLayers) throw new InvalidOperationException("it already has 16 layers");
            doc.EndStroke(); doc.RecomposeDirty();
            int written;
            var tiles = UvTextureCopy.Build(doc.Composite, doc.Width, doc.Height, surface.Scale, surface.Offset, surface.Repeat,
                before, after, faces, moved, doc.MemoryAllowance, out written);
            if (written == 0) throw new InvalidOperationException("the moved UVs are outside this texture");
            Dictionary<int, byte[]> linked = null;
            var companion = doc.Companion;
            if (companion != null)
            {
                Vector2 scale, offset; Texture image;
                PaintTextureMapping(SourceMaterial(), companion.Property, out scale, out offset, out image);
                companion.RecomposeDirty();
                int linkedWritten;
                linked = UvTextureCopy.Build(companion.Composite, companion.Width, companion.Height, scale, offset,
                    !image || image.wrapMode == TextureWrapMode.Repeat, before, after, faces, moved, doc.MemoryAllowance, out linkedWritten);
            }
            doc.AddPreparedLayer(MovedUvLayerName, tiles, linked);
            doc.DirtyAll();
        }
    }
}
