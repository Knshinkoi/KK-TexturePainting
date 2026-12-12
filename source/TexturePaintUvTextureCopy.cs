using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // Both UV move commands use the same source footprint and gutter for every
    // component of a document, including the base, hidden layers and layer masks.
    internal static partial class UvTextureCopy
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
            if (source == null || source.LongLength != (long)sourceWidth * sourceHeight * 4)
                throw new InvalidOperationException("this texture's pixels are not ready");
            var map = BuildMap(sourceWidth, sourceHeight, width, height, scale, offset, repeat, before, after, triangles, moved, allow);
            written = map.Count;
            return map.BaseTiles(source);
        }

        internal static PixelMap BuildMap(int sourceWidth, int sourceHeight, int width, int height,
            Vector2 scale, Vector2 offset, bool repeat, Vector2[] before, Vector2[] after,
            int[] triangles, List<int> moved, Func<long, bool> allow)
        {
            if (width < 1 || height < 1 || sourceWidth < 1 || sourceHeight < 1)
                throw new InvalidOperationException("this texture's pixels are not ready");
            var map = new PixelMap(sourceWidth, width);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (int t in moved)
                for (int k = 0; k < 3; k++)
                {
                    Vector2 p = Pixel(after[triangles[t + k]], scale, offset, width, height);
                    minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y); maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y);
                }
            if (minX > maxX) return map;
            int x0 = Mathf.FloorToInt(minX) - Padding - 1, y0 = Mathf.FloorToInt(minY) - Padding - 1;
            int x1 = Mathf.CeilToInt(maxX) + Padding + 1, y1 = Mathf.CeilToInt(maxY) + Padding + 1;
            if (!repeat) { x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(width - 1, x1); y1 = Math.Min(height - 1, y1); }
            if (x1 < x0 || y1 < y0) return map;
            int boxWidth = x1 - x0 + 1, boxHeight = y1 - y0 + 1;
            long area = (long)boxWidth * boxHeight;
            if (area > 16000000) throw new InvalidOperationException("the moved UVs cover too large an area");
            long workBytes = area * 17 + before.LongLength * 40 + triangles.LongLength * 32 + moved.Count * 160L;
            if (allow != null && !allow(workBytes))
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

            int covered = 0;
            foreach (int face in owner) if (face >= 0) covered++;
            map.Allocate(covered);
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
                var sample = default(PixelSample);
                if (!sourceHasArea || !FindSample(sourceWidth, sourceHeight, repeat, s, nearest, footprints[t / 3], sourceFace, out sample))
                {
                    // A subpixel or collapsed piece may cover no texel centres here.
                    // Preserve the colour the original triangle itself sampled.
                    if (border && nearest) ProjectToEdge(q, da, db, dc, ref v, ref w);
                    FindSample(sourceWidth, sourceHeight, repeat, sa + (sb - sa) * v + (sc - sa) * w, nearest, null, sourceFace, out sample);
                }
                int px = Mod(x, width), py = Mod(y, height);
                map.Add(py * width + px, sample, allow, workBytes);
            }
            return map;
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

        private static bool FindSample(int width, int height, bool repeat, Vector2 s, bool nearest, UvCopyFootprint island, UvCopyFootprint.Triangle face, out PixelSample sample)
        {
            // Take all four channels from the same geometric footprint. Mask
            // values and RGB stored under zero alpha are valid artwork as well.
            sample = default(PixelSample);
            int x = Mathf.FloorToInt(s.x), y = Mathf.FloorToInt(s.y);
            if (!nearest)
            {
                float fx = s.x - .5f, fy = s.y - .5f;
                int left = Mathf.FloorToInt(fx), bottom = Mathf.FloorToInt(fy);
                float tx = fx - left, ty = fy - bottom;
                for (int j = 0; j < 2; j++)
                    for (int i = 0; i < 2; i++)
                    {
                        float weight = (i == 0 ? 1f - tx : tx) * (j == 0 ? 1f - ty : ty);
                        if (weight <= 0 || (island != null && !island.Covers(face, left + i, bottom + j)))
                            continue;
                        int at = Wrap(bottom + j, height, repeat) * width + Wrap(left + i, width, repeat);
                        sample.Add(at, weight);
                    }
        
                if (sample.Count != 0) return true;
            }
        
            if (island != null && (!nearest || !island.Covers(face, x, y)) && !island.Nearest(s, out x, out y))
                return false;
            sample.Add(Wrap(y, height, repeat) * width + Wrap(x, width, repeat), 1f);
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
        private sealed class UvCopyKeep { internal Renderer Renderer; internal int Slot, Channel; internal Vector2[] From; }
        // UVs of the selected mesh where the copy reads from: the layout when
        // the UV editor opened, or after the last complete copy.
        private Vector2[] uvCopyFrom;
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
                uvCopyFrom = keep.From;
            else uvCopyFrom = MainUvSlice();
        }

        private void KeepUvCopyTracking()
        {
            if (uvEditActive && uvCopyFrom != null && MovedUvFaceCount() > 0)
                uvCopyKeep = new UvCopyKeep { Renderer = uvEditRenderer, Slot = uvEditSlot, Channel = uvEditChannel, From = uvCopyFrom };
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
                "After moving an island, copy its artwork to the new spot on each affected texture of this material. " +
                "Layers and masks stay editable. The old spot keeps its pixels for any island that still uses them. " +
                "" + PaintUndoShortcut.Label + " undoes the copy across the textures and leaves the island where you moved it." +
                UvCopyTargetsText()), // By Claude (0.50.234)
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
            foreach (int m in UvMapModes(material, piece, at))
            {
                if (UvMapChannel(material, m, uvChannel) != channel) continue;
                if (m >= FirstCustomTextureMode) CheckUvCustomMap(material, piece, at, m);
                if (m == ClothingMaskMode)
                {
                    if (!IsClothingPaintTarget) continue;
                    var binding = ResolveClothingMask();
                    if (binding == null || !binding.CanEdit) continue;
                    if (!binding.HasSource && BlankUvCopySlot(MaskDocumentKey(binding))) continue; // By Claude (0.50.234)
                    list.Add(m); continue;
                }
                string property = Properties[m];
                if (!SupportsPaintMode(material, piece, at, m)) continue;
                // A texture slot with no image is left alone unless it already has edits.
                // By Claude (0.50.234): real edits. A blank working texture made by opening an empty
                // slot's tab (no image, untouched layers) has nothing to move, so it is left out too.
                if (AssignedPaintTexture(material, property) == null && BlankUvCopySlot(piece.GetInstanceID() + ":" + at + ":" + property)) continue;
                list.Add(m);
            }
            return list;
        }

        private void CopyTextureToMovedUvs(bool close)
        {
            var moved = UvTextureCopy.MovedFaces(uvCopyFrom, uvPositions, uvMainTriangles);
            if (moved.Count == 0) { if (close) EndUvEditing(); return; }
            Renderer piece = target; int at = slot, channel = uvEditChannel, startMode = mode;
            bool colors = uvColorsOpen, resume = enabled;
            Vector2[] before = uvCopyFrom, after = MainUvSlice();
            int[] faces = (int[])uvMainTriangles.Clone();
            int[] movedTriangles = new int[moved.Count * 3];
            for (int i = 0; i < moved.Count; ++i)
                Array.Copy(faces, moved[i], movedTriangles, i * 3, 3);
            var modes = UvCopyModes(SourceMaterial(), channel, piece, at);
            if (modes.Count == 0) throw new InvalidOperationException("This material has no texture edits or assigned images on this UV set.");
            if (multiHistory.IsOpen) throw new InvalidOperationException("Finish the current edit first.");

            var viewed = document;
            var groupDocs = new List<TexturePaintDocument>();
            var leftOut = new List<string>(); // By Claude (0.50.234): textures the new spot misses
            var tokens = new List<object>();
            var installs = new List<Action>();
            var restoreRegistrations = CaptureUvTextureRegistrations();
            var previousRedo = new List<object>(uvRedo);
            var reset=new TexturePaintDocument.UvResetBatch();
            reset.Layouts.Add(ResetLayoutKey(piece,channel));
            long reserved = 0;
            bool committed = false;
            StashUvHistory();
            try
            {
                foreach (int m in modes)
                {
                    // Visit the normal project entry for each slot, including existing shared edits.
                    try
                    {
                        if (m == ClothingMaskMode)
                        {
                            var binding = ResolveClothingMask();
                            if (binding == null) throw new InvalidOperationException("The garment's Color mask has changed.");
                            binding.CheckUvMove(SourceMaterial(), before, after, movedTriangles);
                        }
                        OpenRoomTexture(piece, at, m, true);
                        if (HasPendingConfirmation)
                        {
                            ClearConfirmation();
                            throw new InvalidOperationException("Open the saved texture and resolve its target before copying.");
                        }
                        if (document == null || target != piece || slot != at || mode != m || document.Property != Properties[m])
                            throw new InvalidOperationException("The selected texture could not be opened.");
                        if (groupDocs.Contains(document)) continue;
                        // By Claude (0.50.234): a texture whose own tiling and offset put the moved island
                        // completely outside its image (and that does not repeat) cannot show anything there.
                        // Leave it out and copy the rest; the texture being edited still stops with an error.
                        string miss = document != viewed ? MovedIslandMissesTexture(after, faces, moved) : null;
                        if (miss != null) { leftOut.Add(Modes[m] + " (" + miss + ")"); continue; }
                        long extra;
                        installs.Add(PrepareMovedTexture(document, channel, before, after, faces, moved, reserved, out extra,reset));
                        groupDocs.Add(document);
                        tokens.Add(document.UndoToken);
                        reserved += extra;
                        EnsureWorkspaceGrowth(reserved);
                    }
                    catch (Exception ex) { throw new InvalidOperationException(Modes[m] + ": " + ex.Message, ex); }
                }
                RestoreUvCopyFocus(piece, at, startMode, viewed, resume);
                if (groupDocs.Count == 0) // By Claude (0.50.234)
                    throw new InvalidOperationException("The moved UVs are outside every texture of this material. Left out: " + string.Join(", ", leftOut.ToArray()) + ".");
                reset.Finish();
                for (int i = 0; i < groupDocs.Count; i++)
                    if (groupDocs[i].InStroke || groupDocs[i].UndoToken != tokens[i])
                        throw new InvalidOperationException("A texture changed while preparing the copy. Try again.");
                var finished = new List<object>(groupDocs.Count);
                try
                {
                    for (int i = 0; i < installs.Count; i++)
                    {
                        installs[i]();
                        finished.Add(groupDocs[i].UndoToken);
                    }
                    multiHistory.RecordFinishedGroup(groupDocs, tokens, finished, viewed);
                    committed = true;
                }
                catch
                {
                    for (int i = groupDocs.Count - 1; i >= 0; i--)
                        if (groupDocs[i].UndoToken != tokens[i]) groupDocs[i].Undo();
                    throw;
                }
            }
            finally
            {
                try
                {
                    if (piece && (target != piece || slot != at || mode != startMode || document != viewed))
                        RestoreUvCopyFocus(piece, at, startMode, viewed, resume);
                }
                finally
                {
                    if (!committed) restoreRegistrations();
                    if (committed && close) { DropUvHistoryStash(); EndUvEditing(); }
                    else
                    {
                        uvCopyKeep = committed ? null : new UvCopyKeep { Renderer = piece, Slot = at, Channel = channel, From = before };
                        if (committed) uvCopyStepPending = new UvCopyStep { FromBefore = before, Token = groupDocs[0].UndoToken, TokenOwner = groupDocs[0] };
                        else uvRoomRestoreRedo = previousRedo;
                        uvCopyReopen = true;
                        uvCopyReopenColors = colors;
                    }
                }
            }
            RefreshResizedPreviews();
            Message("Copied the island's artwork on " + groupDocs.Count + (groupDocs.Count == 1 ? " texture." : " textures.") +
                (leftOut.Count == 0 ? "" : " Left out: " + string.Join(", ", leftOut.ToArray()) + ".") + // By Claude (0.50.234)
                " Layers and masks are still editable. Save the project to keep your work.");
        }

        private Action CaptureUvTextureRegistrations()
        {
            var open = new Dictionary<string, DocumentEntry>(documents);
            var named = new Dictionary<string, NamedTexture>(namedTextures);
            var aliases = new Dictionary<string, MultiPaintAlias>(multiAliases);
            var closed = new HashSet<string>(closedProjectKeys);
            var skipped = new HashSet<string>(skippedProjectKeys);
            return delegate
            {
                documents.Clear(); foreach (var pair in open) documents.Add(pair.Key, pair.Value);
                namedTextures.Clear(); foreach (var pair in named) namedTextures.Add(pair.Key, pair.Value);
                multiAliases.Clear(); foreach (var pair in aliases) multiAliases.Add(pair.Key, pair.Value);
                closedProjectKeys.Clear(); closedProjectKeys.UnionWith(closed);
                skippedProjectKeys.Clear(); skippedProjectKeys.UnionWith(skipped);
                InvalidateWorkGarments();
            };
        }

        private void RestoreUvCopyFocus(Renderer piece, int index, int paintMode, TexturePaintDocument viewed, bool resume)
        {
            OpenRoomTexture(piece, index, paintMode);
            if (document != viewed || target != piece || slot != index || mode != paintMode)
                throw new InvalidOperationException("The original painting target could not be reopened.");
            SyncWorkBrowserTo2D(piece, index);
            if (resume) ResumeSelectedMaterial();
        }

        private Action PrepareMovedTexture(TexturePaintDocument doc, int channel, Vector2[] before, Vector2[] after,
            int[] faces, List<int> moved, long reserved, out long extra, TexturePaintDocument.UvResetBatch reset)
        {
            if (surface == null) throw new InvalidOperationException("The mesh surface is not ready.");
            Func<long, bool> allow = bytes => AllowWorkspaceGrowth(reserved + bytes);
            return doc.PrepareLayeredIslandAtlasSize(doc.Width, doc.Height, delegate(TexturePaintDocument input, int w, int h)
            {
                if (input != doc) return MapMovedSkinOverlay(input, before, after, faces, moved, allow);
                Vector2[] from = before, to = after;
                if (UsesHairGlossShaderMapping(SourceMaterial(), doc.Property))
                {
                    if (surface.MissingHairGlossUvs || surface.UV == null || surface.UV.Length != after.Length)
                        throw new InvalidOperationException(MissingHairGlossUvsMessage);
                    from = new Vector2[before.Length];
                    to = surface.UV;
                    for (int i = 0; i < from.Length; ++i) from[i] = before[i] + (to[i] - after[i]);
                }
                var map = UvTextureCopy.BuildMap(input.Width, input.Height, w, h, surface.Scale, surface.Offset,
                    surface.Repeat, from, to, faces, moved, allow);
                if (map.Count == 0) throw new InvalidOperationException("The moved UVs are outside this texture.");
                if(channel==0 && (mode==0 || mode==ClothingMaskMode) && IsClothingPaintTarget)
                {
                    var binding=ResolveClothingMask();
                    if(binding!=null) binding.CheckStationaryUvPixels(SourceMaterial(),mode==ClothingMaskMode,after,faces,moved,w,h,map);
                }
                return map;
            }, out extra, null, channel != 1, "Copy texture to moved UVs", bytes => EnsureWorkspaceGrowth(reserved + bytes),reset);
        }

        private UvTextureCopy.PixelMap MapMovedSkinOverlay(TexturePaintDocument overlay, Vector2[] before, Vector2[] after,
            int[] faces, List<int> moved, Func<long, bool> allow)
        {
            Material material = SourceMaterial();
            if (!material.HasProperty(overlay.Property) || !material.GetTexture(overlay.Property) ||
                !material.HasProperty("_nip") || !material.HasProperty("_nipsize"))
                throw new InvalidOperationException("The linked skin overlay or its mapping is unavailable.");
            var mesh = CurrentUvMesh();
            if (!mesh || mesh.vertexCount != before.Length)
                throw new InvalidOperationException("The skin mesh changed before copying its linked overlay.");
            var colors = mesh.colors;
            Vector2 scale = material.GetTextureScale(overlay.Property), offset = material.GetTextureOffset(overlay.Property);
            bool repeat = material.GetTexture(overlay.Property).wrapMode == TextureWrapMode.Repeat;
            float nip = material.GetFloat("_nip"), size = material.GetFloat("_nipsize");
            if (nip == 0f && (colors.Length == 0 || Array.TrueForAll(colors, c => c.r == 1f)))
                return UvTextureCopy.BuildMap(overlay.Width, overlay.Height, overlay.Width, overlay.Height,
                    scale, offset, repeat, before, after, faces, moved, allow);

            // Both layouts can cross the shader's nonlinear region. Subdivide the source first,
            // then refine those triangles for the destination, keeping corresponding corners.
            Vector2 pixelScale = new Vector2(Mathf.Abs(scale.x) * overlay.Width, Mathf.Abs(scale.y) * overlay.Height);
            var red = new Vector3[before.Length];
            for (int i = 0; i < red.Length; i++) red[i].x = colors.Length == 0 ? 1f : colors[i].r;
            var source = TexturePaintMaterialMapping.MappingRecipe.Build(red, before, colors, faces, nip, size, pixelScale);
            var refinedColors = new Color[source.Positions.Length];
            for (int i = 0; i < refinedColors.Length; i++) refinedColors[i].r = source.Positions[i].x;
            var destination = TexturePaintMaterialMapping.MappingRecipe.Build(source.Positions, source.InterpolateCutoutUvs(after),
                refinedColors, source.Triangles, nip, size, pixelScale);
            var originalFaces = new HashSet<int>(moved);
            var refinedFaces = new List<int>();
            for (int f = 0; f < destination.SourceFaces.Length; f++)
                if (originalFaces.Contains(3 * source.SourceFaces[destination.SourceFaces[f]])) refinedFaces.Add(3 * f);
            long geometryBytes = source.RetainedArrayBytes + destination.RetainedArrayBytes +
                destination.UV.LongLength * 8 + refinedColors.LongLength * 16;
            return UvTextureCopy.BuildMap(overlay.Width, overlay.Height, overlay.Width, overlay.Height,
                scale, offset, repeat, destination.InterpolateCutoutUvs(source.UV), destination.UV,
                destination.Triangles, refinedFaces, bytes => allow(geometryBytes + bytes));
        }
    }
}
