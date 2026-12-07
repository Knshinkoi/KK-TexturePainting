using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.220): the GPU mask buffer is full. Its own type so the panel can name the meshes
    // whose see-through maps take the space (user request).
    internal sealed class GpuMaskLimitException : NotSupportedException
    {
        internal static int Limit { get { return PaintMemoryPreferences.MaskLimitMiB * 1024 * 1024; } }
        internal static void Check(long bytes, IList<BrushSurface> surfaces = null)
        {
            int limit = Limit;
            if (bytes <= limit) return;

            // During packing, bytes is only the subtotal at the first overflow.
            // Count the remaining distinct maps before recommending a preset.
            if (surfaces != null)
            {
                var seen = new HashSet<byte[]>();
                bytes = 0;
                foreach (var surface in surfaces)
                {
                    var mask = surface.Cutout;
                    if (mask != null && seen.Add(mask.Coverage))
                        bytes += GpuMaskSpace.Rounded(mask.Coverage.LongLength);
                }
            }
            throw new GpuMaskLimitException(bytes, limit);
        }
        private GpuMaskLimitException(long bytes, long limit) : base(GpuMaskSpace.LimitMessage(bytes, limit)) { }
    }

    // Mask UVs are independent of the UVs of the texture being painted.
    // Face indices must follow the original scene order, including opaque slots.
    internal struct PaintGpuScene
    {
        internal readonly TexturePaintGpuNative.SurfaceTriangle[] Triangles;
        private readonly TexturePaintGpuNative.AlphaFace[] alphaFaces;
        private readonly TexturePaintGpuNative.AlphaMap[] alphaMaps;
        private readonly byte[] coverage;
        internal long ExtraBytes { get { return coverage == null ? 0 : coverage.LongLength + alphaFaces.LongLength * 28 + alphaMaps.LongLength * 20; } }

        // By Claude (0.43.41): the same faces in the same order with new positions keep
        // their alpha faces/maps/coverage (mask UVs and solid-face marks do not move).
        internal PaintGpuScene WithTriangles(TexturePaintGpuNative.SurfaceTriangle[] triangles)
        {
            if (triangles == null || triangles.Length != Triangles.Length) throw new ArgumentException("The scene layout changed.");
            return new PaintGpuScene(triangles, alphaFaces, alphaMaps, coverage, AlphaStamp);
        }
        private PaintGpuScene(TexturePaintGpuNative.SurfaceTriangle[] triangles, TexturePaintGpuNative.AlphaFace[] faces, TexturePaintGpuNative.AlphaMap[] maps, byte[] bytes, int stamp)
        {
            Triangles = triangles; alphaFaces = faces; alphaMaps = maps; coverage = bytes; AlphaStamp = stamp;
        }

        // By Claude (0.43.45): identifies the alpha data (faces, maps, coverage) of this
        // scene; 0 = none. A GPU target holding the same stamp needs positions only.
        internal readonly int AlphaStamp;
        private static int lastAlphaStamp;
        private static int NextAlphaStamp() { unchecked { lastAlphaStamp++; if (lastAlphaStamp == 0) lastAlphaStamp = 1; } return lastAlphaStamp; }
        internal bool HasAlpha { get { return coverage != null; } }
        internal byte[] Coverage { get { return coverage; } }
        internal static bool AnyCutout(IList<BrushSurface> surfaces)
        {
            if (surfaces != null) foreach (BrushSurface surface in surfaces) if (surface.Cutout != null) return true;
            return false;
        }
        // Same faces, new positions and new alpha faces/maps. keptCoverage: the coverage
        // the target already holds; when it is this scene's, it is not sent again.
        internal int RefitAlpha(int id, byte[] keptCoverage)
        {
            return TexturePaintGpuNative.RefitAlphaGeometry(id, Triangles, alphaFaces, alphaMaps, ReferenceEquals(coverage, keptCoverage) ? null : coverage);
        }

        // By Claude (0.43.45): the same faces as previous, but some surfaces have a new
        // alpha mask object (for example a texture offset that moves, which gives new
        // mask UVs). Only those surfaces' alpha faces and solid-face marks
        // are recomputed, in previous's face array (reused, so no multi-megabyte
        // allocation); the coverage bytes are reused when the same images are used.
        // previousCutouts[i] is the mask surfaces[i] had when previous was built.
        internal PaintGpuScene(TexturePaintGpuNative.SurfaceTriangle[] triangles, IList<BrushSurface> surfaces, PaintGpuScene previous, IList<PaintCutout> previousCutouts)
        {
            if (triangles == null || surfaces == null || previousCutouts == null || previous.alphaFaces == null || previous.coverage == null ||
                previous.alphaFaces.Length != triangles.Length || previousCutouts.Count != surfaces.Count || !AnyCutout(surfaces))
                throw new ArgumentException("The alpha data cannot be refreshed in place.");
            Triangles = triangles; alphaFaces = previous.alphaFaces; alphaMaps = null; coverage = null; AlphaStamp = NextAlphaStamp();
            var newCutouts = new PaintCutout[surfaces.Count];
            for (int i = 0; i < newCutouts.Length; i++) newCutouts[i] = surfaces[i].Cutout;
            int[] oldIndex, newIndex; List<byte[]> oldImages, newImages;
            Number(previousCutouts, out oldIndex, out oldImages);
            Number(newCutouts, out newIndex, out newImages);
            bool sameImages = oldImages.Count == newImages.Count;
            for (int i = 0; sameImages && i < oldImages.Count; i++) sameImages = ReferenceEquals(oldImages[i], newImages[i]);
            var offsets = new Dictionary<byte[],int>(); int bytes = 0;
            foreach (var image in newImages)
            {
                offsets.Add(image, bytes);
                bytes = checked(bytes + ((image.Length + 3) & ~3));
                GpuMaskLimitException.Check(bytes, surfaces);
            }
            var maps = new List<TexturePaintGpuNative.AlphaMap>();
            var seen = new HashSet<PaintCutout>();
            foreach (var mask in newCutouts)
                if (mask != null && seen.Add(mask))
                    maps.Add(new TexturePaintGpuNative.AlphaMap {
                        Offset=offsets[mask.Coverage], Width=mask.Width, Height=mask.Height,
                        Flags=(mask.Repeat ? 3 : 0) | (mask.PointFilter ? 4 : 0), Cutoff=mask.Threshold });
            alphaMaps = maps.ToArray();
            if (sameImages && previous.coverage.Length == bytes) coverage = previous.coverage;
            else
            {
                coverage = new byte[bytes];
                foreach (var pair in offsets) Buffer.BlockCopy(pair.Key,0,coverage,pair.Value,pair.Key.Length);
            }
            int total = 0;
            foreach (BrushSurface surface in surfaces) total += surface.FaceCount;
            if (total > triangles.Length) throw new ArgumentException("The scene layout changed.");
            int faceOffset = 0;
            for (int s = 0; s < surfaces.Count; s++)
            {
                BrushSurface surface = surfaces[s]; PaintCutout mask = newCutouts[s];
                if (ReferenceEquals(mask, previousCutouts[s]))
                {
                    if (mask != null && oldIndex[s] != newIndex[s])
                        for (int i = 0; i < surface.FaceCount; i++)
                        { int map = alphaFaces[faceOffset+i].Map; alphaFaces[faceOffset+i].Map = map < 0 ? -newIndex[s] : newIndex[s]; }
                }
                else if (mask == null)
                    for (int i = 0; i < surface.FaceCount; i++) alphaFaces[faceOffset+i] = new TexturePaintGpuNative.AlphaFace();
                else
                {
                    for (int i = 0; i < surface.FaceCount; i++)
                    {
                        int a,b,c;
                        surface.GetFaceIndices(i,out a,out b,out c);
                        alphaFaces[faceOffset+i] = new TexturePaintGpuNative.AlphaFace { A=mask.UV[a], B=mask.UV[b], C=mask.UV[c], Map=newIndex[s] };
                    }
                    if (TexturePaintGpuNative.SupportsSolidAlphaFaces) MarkSolidFaces(surface, mask, faceOffset, newIndex[s]);
                }
                faceOffset += surface.FaceCount;
            }
        }
        // Map numbers (1-based, by first appearance) and distinct coverage images in
        // first-appearance order, exactly as the full constructor assigns them.
        private static void Number(IList<PaintCutout> cutouts, out int[] index, out List<byte[]> images)
        {
            index = new int[cutouts.Count]; images = new List<byte[]>();
            var maps = new Dictionary<PaintCutout,int>(); var known = new HashSet<byte[]>();
            for (int i = 0; i < cutouts.Count; i++)
            {
                PaintCutout mask = cutouts[i];
                if (mask == null) continue;
                int number;
                if (!maps.TryGetValue(mask, out number)) { number = maps.Count + 1; maps.Add(mask, number); if (known.Add(mask.Coverage)) images.Add(mask.Coverage); }
                index[i] = number;
            }
        }

        internal PaintGpuScene(TexturePaintGpuNative.SurfaceTriangle[] triangles, IList<BrushSurface> surfaces)
        {
            Triangles = triangles;
            alphaFaces = null;
            alphaMaps = null;
            coverage = null;
            AlphaStamp = 0;
            if (surfaces == null) return;
            bool masked = false;
            foreach (BrushSurface surface in surfaces)
                if (surface.Cutout != null) { masked = true; break; }
            if (!masked) return;
            AlphaStamp = NextAlphaStamp();

            var maps = new List<TexturePaintGpuNative.AlphaMap>();
            var mapIndices = new Dictionary<PaintCutout,int>();
            var offsets = new Dictionary<byte[],int>();
            int bytes = 0, faceOffset = 0;
            alphaFaces = new TexturePaintGpuNative.AlphaFace[triangles.Length];
            foreach (BrushSurface surface in surfaces)
            {
                PaintCutout mask = surface.Cutout;
                if (mask != null)
                {
                    int mapIndex;
                    if (!mapIndices.TryGetValue(mask,out mapIndex))
                    {
                        int pixelOffset;
                        if (!offsets.TryGetValue(mask.Coverage,out pixelOffset))
                        {
                            pixelOffset = bytes;
                            // Keep the last partial uint readable for byte-addressed GPU samples.
                            bytes = checked(bytes + ((mask.Coverage.Length + 3) & ~3));
                            GpuMaskLimitException.Check(bytes, surfaces);
                            offsets.Add(mask.Coverage,pixelOffset);
                        }
                        maps.Add(new TexturePaintGpuNative.AlphaMap {
                            Offset=pixelOffset, Width=mask.Width, Height=mask.Height,
                            Flags=(mask.Repeat ? 3 : 0) | (mask.PointFilter ? 4 : 0), Cutoff=mask.Threshold
                        });
                        mapIndex = maps.Count;
                        mapIndices.Add(mask,mapIndex);
                    }
                    for (int i = 0; i < surface.FaceCount; i++)
                    {
                        int a,b,c;
                        surface.GetFaceIndices(i,out a,out b,out c);
                        alphaFaces[faceOffset+i] = new TexturePaintGpuNative.AlphaFace { A=mask.UV[a], B=mask.UV[b], C=mask.UV[c], Map=mapIndex };
                    }
                    if (TexturePaintGpuNative.SupportsSolidAlphaFaces) MarkSolidFaces(surface, mask, faceOffset, mapIndex);
                }
                faceOffset += surface.FaceCount;
            }
            alphaMaps = maps.ToArray();
            coverage = new byte[bytes];
            foreach (var pair in offsets) Buffer.BlockCopy(pair.Key,0,coverage,pair.Value,pair.Key.Length);
        }

        // By Claude (0.41.9): a garment with an alpha mask (or the pass-through
        // option) made every one of its faces "see-through" for the GPU, so each
        // pixel hidden behind it ran the expensive alpha-edge search, even behind
        // solid fabric. Faces whose mask is fully visible over their whole UV
        // triangle, together with every face touching them, can never supply an
        // alpha edge; they are sent with a negative map index and the GPU treats
        // them as opaque at once. Faces near a real see-through edge are unchanged.
        private void MarkSolidFaces(BrushSurface surface, PaintCutout mask, int faceOffset, int mapIndex)
        {
            int count = surface.FaceCount;
            var solid = new bool[count];
            for (int i = 0; i < count; i++)
            {
                int a,b,c;
                surface.GetFaceIndices(i,out a,out b,out c);
                solid[i] = a < mask.UV.Length && b < mask.UV.Length && c < mask.UV.Length && SolidOver(mask,mask.UV[a],mask.UV[b],mask.UV[c]);
            }
            var corners = new Dictionary<Vector3,bool>();
            for (int i = 0; i < count; i++)
            {
                Vector3 a,b,c;
                surface.GetWorldTriangle(i,out a,out b,out c);
                MarkCorner(corners,a,solid[i]); MarkCorner(corners,b,solid[i]); MarkCorner(corners,c,solid[i]);
            }
            for (int i = 0; i < count; i++)
            {
                if (!solid[i]) continue;
                Vector3 a,b,c;
                surface.GetWorldTriangle(i,out a,out b,out c);
                if (corners[Weld(a)] && corners[Weld(b)] && corners[Weld(c)]) alphaFaces[faceOffset+i].Map = -mapIndex;
            }
        }

        // Welds positions on a 0.05 mm grid so faces split by UV seams still count as neighbours.
        private static Vector3 Weld(Vector3 p)
        {
            return new Vector3(Mathf.Round(p.x*20000f),Mathf.Round(p.y*20000f),Mathf.Round(p.z*20000f));
        }

        private static void MarkCorner(Dictionary<Vector3,bool> corners, Vector3 p, bool solid)
        {
            Vector3 key = Weld(p);
            bool before;
            corners[key] = corners.TryGetValue(key,out before) ? before && solid : solid;
        }

        // True when every mask texel the GPU can sample inside this UV triangle
        // (bounding box plus one texel for bilinear taps) is at or above the cutoff.
        private static bool SolidOver(PaintCutout mask, Vector2 a, Vector2 b, Vector2 c)
        {
            int w = mask.Width, h = mask.Height;
            byte[] pixels = mask.Coverage;
            if (pixels == null || w < 1 || h < 1 || (long)w*h > pixels.LongLength) return false;
            float minU = Math.Min(a.x,Math.Min(b.x,c.x)), maxU = Math.Max(a.x,Math.Max(b.x,c.x));
            float minV = Math.Min(a.y,Math.Min(b.y,c.y)), maxV = Math.Max(a.y,Math.Max(b.y,c.y));
            if (float.IsNaN(minU) || float.IsNaN(maxU) || float.IsNaN(minV) || float.IsNaN(maxV) ||
                float.IsInfinity(minU) || float.IsInfinity(maxU) || float.IsInfinity(minV) || float.IsInfinity(maxV)) return false;
            if (!mask.Repeat) { minU = Mathf.Clamp01(minU); maxU = Mathf.Clamp01(maxU); minV = Mathf.Clamp01(minV); maxV = Mathf.Clamp01(maxV); }
            double x0 = Math.Floor(minU*w-.5)-1, x1 = Math.Floor(maxU*w+.5)+1;
            double y0 = Math.Floor(minV*h-.5)-1, y1 = Math.Floor(maxV*h+.5)+1;
            if ((x1-x0+1)*(y1-y0+1) > 65536) return false;
            int limit = Mathf.Clamp(Mathf.CeilToInt(mask.Threshold*255f),0,255);
            for (int y = (int)y0; y <= (int)y1; y++)
            {
                int py = mask.Repeat ? Wrap(y,h) : Math.Min(Math.Max(y,0),h-1);
                for (int x = (int)x0; x <= (int)x1; x++)
                {
                    int px = mask.Repeat ? Wrap(x,w) : Math.Min(Math.Max(x,0),w-1);
                    if (pixels[py*w+px] < limit) return false;
                }
            }
            return true;
        }

        private static int Wrap(int value, int size) { int r = value % size; return r < 0 ? r + size : r; }

        internal int Upload(int id)
        {
            if (coverage == null) return TexturePaintGpuNative.SetGeometry(id,Triangles);
            if (!TexturePaintGpuNative.SupportsAlphaGeometry)
                throw new NotSupportedException("This GPU helper cannot paint through clothing alpha masks.");
            return TexturePaintGpuNative.SetAlphaGeometry(id,Triangles,alphaFaces,alphaMaps,coverage);
        }
    }
}
