using System;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int SelectionTransferMaxTextureSide = 4096;
        private const int SelectionTransferMaxRasterPixels = 64 * 1024 * 1024;

        private sealed class SelectionTransferMapping
        {
            private readonly int vertexCount;
            private readonly int[] triangles;
            private readonly int[] sourceFaces;
            private readonly Vector2[] mappedUv;
            internal readonly bool Repeat;

            internal SelectionTransferMapping(TexturePaintSurface surface)
            {
                vertexCount = surface.Positions.Length;
                triangles = (int[])surface.Triangles.Clone();
                sourceFaces = surface.SourceFaces == null ? null : (int[])surface.SourceFaces.Clone();
                mappedUv = CaptureMappedSelectionUvs(surface);
                Repeat = surface.Repeat;
            }

            private SelectionTransferMapping(int vertices, int[] indices, int[] faces, Vector2[] uv, bool repeat)
            {
                vertexCount = vertices; triangles = indices; sourceFaces = faces; mappedUv = uv; Repeat = repeat;
            }

            internal int FaceCount { get { return triangles.Length / 3; } }

            internal void WriteTo(BinaryWriter writer)
            {
                writer.Write(vertexCount); writer.Write(Repeat);
                WriteSlotInts(writer, triangles); WriteSlotInts(writer, sourceFaces);
                writer.Write(mappedUv != null);
                if (mappedUv != null)
                    foreach (Vector2 uv in mappedUv) { writer.Write(uv.x); writer.Write(uv.y); }
            }

            internal static SelectionTransferMapping ReadFrom(BinaryReader reader)
            {
                int vertices = SlotCount(reader, (int)(MaxSelectionFileBytes / 8));
                bool repeat = reader.ReadBoolean();
                int[] indices = ReadSlotInts(reader, (int)(MaxSelectionFileBytes / 4), false);
                if (vertices == 0 || indices.Length == 0 || indices.Length % 3 != 0) throw new IOException("Invalid saved selection topology.");
                foreach (int index in indices)
                    if (index < 0 || index >= vertices) throw new IOException("Invalid saved selection vertex.");
                int[] faces = ReadSlotInts(reader, indices.Length / 3, true);
                if (faces != null && faces.Length != indices.Length / 3) throw new IOException("Invalid saved selection face mapping.");
                Vector2[] uv = null;
                if (reader.ReadBoolean())
                {
                    RequireSlotBytes(reader, 8L * vertices);
                    uv = new Vector2[vertices];
                    for (int i = 0; i < vertices; i++) uv[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    foreach (int index in indices)
                        if (!(Mathf.Abs(uv[index].x) <= 10000f && Mathf.Abs(uv[index].y) <= 10000f))
                            throw new IOException("Invalid saved selection UV coordinates.");
                }
                return new SelectionTransferMapping(vertices, indices, faces, uv, repeat);
            }

            internal long RetainedBytes
            {
                get
                {
                    return sizeof(int) * ((long)triangles.Length + (sourceFaces == null ? 0 : sourceFaces.Length))
                        + (mappedUv == null ? 0 : 2L * sizeof(float) * mappedUv.Length);
                }
            }

            internal bool HasUvs { get { return mappedUv != null; } }

            internal bool MatchesTopology(TexturePaintSurface destination)
            {
                if (destination == null || destination.Positions == null || destination.Positions.Length != vertexCount ||
                    !SameSelectionIndices(triangles, destination.Triangles))
                    return false;
                return SameSelectionIndices(sourceFaces, destination.SourceFaces);
            }

            internal bool MatchesUvs(Vector2[] destinationUv, bool destinationRepeat)
            {
                if (Repeat != destinationRepeat) return false;
                foreach (int vertex in triangles)
                    if (!mappedUv[vertex].Equals(destinationUv[vertex])) return false;
                return true;
            }

            internal Vector2 UvAt(int vertex) { return mappedUv[vertex]; }

            // By Claude (0.50.235): for the master selection (TexturePaintSelectionMaster.cs). Read only.
            internal Vector2[] Uvs { get { return mappedUv; } }
            internal int[] Triangles { get { return triangles; } }
            internal bool SameTopology(SelectionTransferMapping other)
            {
                return other != null && (other == this || (other.vertexCount == vertexCount &&
                    SameSelectionIndices(triangles, other.triangles) && SameSelectionIndices(sourceFaces, other.sourceFaces)));
            }
            internal bool SameUvs(SelectionTransferMapping other)
            {
                return other != null && other.mappedUv != null && mappedUv != null && SameTopology(other) &&
                    MatchesUvs(other.mappedUv, other.Repeat);
            }
        }

        private static bool SameSelectionIndices(int[] source, int[] destination)
        {
            if (source == destination) return true;
            if (source == null || destination == null || source.Length != destination.Length) return false;
            for (int i = 0; i < source.Length; i++)
                if (source[i] != destination[i]) return false;
            return true;
        }

        private static SelectionTransferMapping CaptureSelectionTransferMapping(TexturePaintSurface surface)
        {
            if (surface == null || surface.Positions == null || surface.Triangles == null ||
                surface.Triangles.Length == 0 || surface.Triangles.Length % 3 != 0)
                return null;
            foreach (int vertex in surface.Triangles)
                if (vertex < 0 || vertex >= surface.Positions.Length) return null;
            return new SelectionTransferMapping(surface);
        }

        private static bool HasSelectionTransferUvs(TexturePaintSurface surface)
        {
            // Hair Gloss uses a shader-specific UV transform. Its UV0 fallback is only for 2D editing.
            return !surface.MissingHairGlossUvs && surface.UV != null && surface.UV.Length == surface.Positions.Length;
        }

        private static Vector2[] CaptureMappedSelectionUvs(TexturePaintSurface surface)
        {
            if (!HasSelectionTransferUvs(surface)) return null;
            var mapped = new Vector2[surface.UV.Length];
            for (int i = 0; i < mapped.Length; i++)
                mapped[i] = Vector2.Scale(surface.UV[i], surface.Scale) + surface.Offset;
            foreach (int vertex in surface.Triangles)
            {
                Vector2 coord = mapped[vertex];
                // This also rejects NaN and infinity and keeps integer raster coordinates in range.
                if (!(Mathf.Abs(coord.x) <= 10000.0f && Mathf.Abs(coord.y) <= 10000.0f)) return null;
            }
            return mapped;
        }

        private static bool CanTransferSelectionPixels(SelectionTransferMapping source, TexturePaintSurface destination)
        {
            return source != null && source.HasUvs && source.MatchesTopology(destination) &&
                HasSelectionTransferUvs(destination);
        }

        // By Claude (0.50.235): saved selections load through the fair conversion of the master
        // selection (a pixel is selected when at least half of what it covers is) instead of
        // taking the one source pixel under its centre.
        private static byte[] TransferSelectionPixels(byte[] sourceMask, int sourceWidth, int sourceHeight,
            SelectionTransferMapping source, TexturePaintSurface destination, int destinationWidth, int destinationHeight)
        {
            if (sourceMask == null || !ValidSelectionTransferSize(sourceWidth, sourceHeight) ||
                sourceMask.Length != sourceWidth * sourceHeight || !ValidSelectionTransferSize(destinationWidth, destinationHeight) ||
                !CanTransferSelectionPixels(source, destination))
                return null;
            var view = CaptureSelectionTransferMapping(destination);
            if (view == null || !view.HasUvs) return null;
            bool any = SelectionResample.Any(sourceMask);
            uint[] covered;
            byte[] result = DeriveSelectionView(sourceMask, sourceWidth, sourceHeight, source, view, destinationWidth, destinationHeight, out covered);
            if (result == null) return null;
            if (!any) return result;
            return SelectionResample.Any(result) ? result : null;
        }

        private static byte[] TransferAreaPixels(byte[] sourceMask, int sourceWidth, int sourceHeight,
            SelectionTransferMapping source, TexturePaintSurface destination, int destinationWidth, int destinationHeight, bool includeAnyFace)
        {
            if (sourceMask == null || !ValidSelectionTransferSize(sourceWidth, sourceHeight) ||
                sourceMask.Length != sourceWidth * sourceHeight || !ValidSelectionTransferSize(destinationWidth, destinationHeight) ||
                !CanTransferSelectionPixels(source, destination))
                return null;

            Vector2[] destinationUv = CaptureMappedSelectionUvs(destination);
            if (destinationUv == null) return null;
            if (source.MatchesUvs(destinationUv, destination.Repeat))
            {
                if (sourceWidth == destinationWidth && sourceHeight == destinationHeight)
                    return (byte[])sourceMask.Clone();
                byte[] resized = ResizeSelectionTransferMask(sourceMask, sourceWidth, sourceHeight, destinationWidth, destinationHeight);
                return Array.Exists(resized, value => value != 0) || !Array.Exists(sourceMask, value => value != 0)
                    ? resized : null;
            }

            var result = new byte[destinationWidth * destinationHeight];
            if (!Array.Exists(sourceMask, value => value != 0)) return result;
            if (!RasterSelectionTransfer(sourceMask, sourceWidth, sourceHeight, source, destinationUv,
                destination.Triangles, destination.Repeat, result, destinationWidth, destinationHeight, includeAnyFace))
                return null;
            return Array.Exists(result, value => value != 0) ? result : null;
        }

        private static bool ValidSelectionTransferSize(int width, int height)
        {
            return width > 0 && height > 0 && width <= SelectionTransferMaxTextureSide && height <= SelectionTransferMaxTextureSide;
        }

        private static byte[] ResizeSelectionTransferMask(byte[] source, int width, int height, int newWidth, int newHeight)
        {
            var result = new byte[newWidth * newHeight];
            var column = new int[newWidth];
            for (int x = 0; x < newWidth; x++)
                column[x] = ((2 * x + 1) * width) / (2 * newWidth);
            for (int y = 0; y < newHeight; y++)
            {
                int sourceRow = (((2 * y + 1) * height) / (2 * newHeight)) * width;
                int targetRow = y * newWidth;
                for (int x = 0; x < newWidth; x++) result[targetRow + x] = source[sourceRow + column[x]];
            }
            return result;
        }

        private static int SelectionTransferAddress(int pixel, int size, bool repeat)
        {
            if (!repeat) return Math.Max(0, Math.Min(size - 1, pixel));
            int wrapped = pixel % size;
            return wrapped < 0 ? wrapped + size : wrapped;
        }

        private static bool RasterSelectionTransfer(byte[] sourceMask, int sourceWidth, int sourceHeight,
            SelectionTransferMapping source, Vector2[] destinationUv, int[] triangles, bool repeat, byte[] result, int width, int height, bool includeAnyFace)
        {
            return RasterMappedArea(sourceMask, sourceWidth, sourceHeight, source.UvAt, source.Repeat, destinationUv, triangles,
                repeat, result, width, height, includeAnyFace, null, false);
        }

        private static bool RasterMappedArea(byte[] sourceMask, int sourceWidth, int sourceHeight,
            Func<int, Vector2> sourceUv, bool sourceRepeat, Vector2[] destinationUv, int[] triangles, bool repeat,
            byte[] result, int width, int height, bool includeAnyFace, Predicate<int> allowFace, bool clipSource)
        {
            var covered = new uint[(result.Length + 31) / 32];
            long examined = 0;
            for (int t = 0; t < triangles.Length; t += 3)
            {
                if (allowFace != null && !allowFace(t / 3)) continue;
                int ia = triangles[t], ib = triangles[t + 1], ic = triangles[t + 2];
                Vector2 a = destinationUv[ia], b = destinationUv[ib], c = destinationUv[ic];
                double ax = (double)a.x * width, ay = (double)a.y * height;
                double bx = (double)b.x * width - ax, by = (double)b.y * height - ay;
                double cx = (double)c.x * width - ax, cy = (double)c.y * height - ay;
                double det = bx * cy - by * cx;
                if (Math.Abs(det) < 1e-12) continue;

                int minX = (int)Math.Ceiling(ax + Math.Min(0, Math.Min(bx, cx)) - 0.5);
                int maxX = (int)Math.Floor(ax + Math.Max(0, Math.Max(bx, cx)) - 0.5);
                int minY = (int)Math.Ceiling(ay + Math.Min(0, Math.Min(by, cy)) - 0.5);
                int maxY = (int)Math.Floor(ay + Math.Max(0, Math.Max(by, cy)) - 0.5);
                // Out-of-range samples still use the texture. Repeat folds them back into the
                // image and Clamp collapses them onto edge texels, which can also conflict.
                if (minX > maxX || minY > maxY) continue;
                examined += (long)(maxX - minX + 1) * (maxY - minY + 1);
                if (examined > SelectionTransferMaxRasterPixels) return false;

                Vector2 sourceA = sourceUv(ia), sourceB = sourceUv(ib), sourceC = sourceUv(ic);
                double sx = (double)sourceA.x * sourceWidth, sy = (double)sourceA.y * sourceHeight;
                double sbx = (double)sourceB.x * sourceWidth - sx, sby = (double)sourceB.y * sourceHeight - sy;
                double scx = (double)sourceC.x * sourceWidth - sx, scy = (double)sourceC.y * sourceHeight - sy;
                double inverse = 1.0 / det;
                for (int y = minY; y <= maxY; y++)
                {
                    double dy = y + 0.5 - ay;
                    int row = SelectionTransferAddress(y, height, repeat) * width;
                    for (int x = minX; x <= maxX; x++)
                    {
                        double dx = x + 0.5 - ax;
                        double v = (dx * cy - dy * cx) * inverse;
                        double w = (bx * dy - by * dx) * inverse;
                        if (v < -1e-9 || w < -1e-9 || v + w > 1 + 1e-9) continue;

                        int at = row + SelectionTransferAddress(x, width, repeat);
                        uint bit = 1u << (at & 31);
                        int word = at >> 5;
                        bool wasCovered = (covered[word] & bit) != 0;
                        if (wasCovered && result[at] == (includeAnyFace ? 255 : 0)) continue;

                        int rawX = (int)Math.Floor(sx + v * sbx + w * scx), rawY = (int)Math.Floor(sy + v * sby + w * scy);
                        if (clipSource && (rawX < 0 || rawX >= sourceWidth || rawY < 0 || rawY >= sourceHeight)) continue;
                        int xFrom = SelectionTransferAddress(rawX, sourceWidth, sourceRepeat);
                        int yFrom = SelectionTransferAddress(rawY, sourceHeight, sourceRepeat);
                        byte value = sourceMask[yFrom * sourceWidth + xFrom];
                        // A limiting selection requires agreement on every face. A painted relief
                        // deposits its strongest coverage wherever the normal texel is shared.
                        if (!wasCovered || (includeAnyFace ? value > result[at] : value < result[at])) result[at] = value;
                        covered[word] |= bit;
                    }
                }
            }
            return true;
        }
    }
}
