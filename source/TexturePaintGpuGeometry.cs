using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintSurface
    {
        private readonly List<TexturePaintGpuNative.Triangle> gpuCandidates = new List<TexturePaintGpuNative.Triangle>();
        private TexturePaintGpuNative.SurfaceTriangle[] gpuSurface;
        private PaintGpuScene gpuScene;
        private Vector3[] gpuPositions;
        private Vector2[] gpuUv;
        private int[] gpuIndices;
        private BrushSurface gpuPickingSurface;
        private int gpuRevision = -1;
        private Vector2 gpuScale, gpuOffset;
        private bool gpuRestricted;
        private int[] gpuSourceFaces;
        private readonly HashSet<int> gpuSelectedFaces = new HashSet<int>();

        internal bool CheckGpuSupport(int width, int height, out string reason)
        {
            reason = null;
            try
            {
                if (Surface == null || width < 1 || height < 1 || width > 4096 || height > 4096)
                    throw new NotSupportedException("This target needs the compatibility painting path.");
                // Test the largest possible footprint, before starting a stroke.
                // A normal 0..1 UV face is supported even with Repeat enabled.
                for (int face = 0; face < Triangles.Length / 3; face++)
                {
                    int at = face * 3;
                    Vector2 a = Transform(UV[Triangles[at]]), b = Transform(UV[Triangles[at + 1]]), c = Transform(UV[Triangles[at + 2]]);
                    if (Mathf.Abs(Cross(b - a, c - a)) < 1e-12f) continue;
                    var triangle = new TexturePaintGpuNative.Triangle { Ua = a, Ub = b, Uc = c };
                    GpuBounds(ref triangle, Mathf.Min(a.x, Mathf.Min(b.x, c.x)), Mathf.Max(a.x, Mathf.Max(b.x, c.x)),
                        Mathf.Min(a.y, Mathf.Min(b.y, c.y)), Mathf.Max(a.y, Mathf.Max(b.y, c.y)), width, height);
                }
                return true;
            }
            catch (NotSupportedException ex) { reason = ex.Message; return false; }
        }

        // Every face remains an occluder. Selection limits painting and smear
        // donors; removing unselected faces here would paint through them.
        internal TexturePaintGpuNative.SurfaceTriangle[] PrepareGpuSurface()
        {
            bool same = gpuSurface != null && gpuPositions == Positions && gpuUv == UV && gpuIndices == Triangles &&
                gpuPickingSurface == Surface && gpuRevision == Surface.Revision && gpuScale.Equals(Scale) && gpuOffset.Equals(Offset) &&
                gpuRestricted == Restrict && (!Restrict || (gpuSelectedFaces.SetEquals(SelectedFaces) && GpuSameSourceFaces()));
            if (same) return gpuSurface;
            var result = new TexturePaintGpuNative.SurfaceTriangle[Triangles.Length / 3];
            for (int face = 0; face < result.Length; face++)
            {
                int at = face * 3, ia = Triangles[at], ib = Triangles[at + 1], ic = Triangles[at + 2];
                result[face] = new TexturePaintGpuNative.SurfaceTriangle {
                    A = Positions[ia], B = Positions[ib], C = Positions[ic],
                    Ua = Transform(UV[ia]), Ub = Transform(UV[ib]), Uc = Transform(UV[ic]),
                    Selected = !Restrict || SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face]) ? 1u : 0u
                };
            }
            var scene = new PaintGpuScene(result, Surface.Cutout == null ? null : new[] { Surface });
            gpuPositions = Positions; gpuUv = UV; gpuIndices = Triangles; gpuPickingSurface = Surface;
            gpuRevision = Surface.Revision; gpuScale = Scale; gpuOffset = Offset; gpuRestricted = Restrict;
            gpuSelectedFaces.Clear(); if (Restrict) gpuSelectedFaces.UnionWith(SelectedFaces);
            gpuSourceFaces = Restrict && SourceFaces != null ? (int[])SourceFaces.Clone() : null;
            gpuScene = scene;
            gpuSurface = result; return result;
        }

        internal PaintGpuScene PrepareGpuScene()
        {
            PrepareGpuSurface();
            return gpuScene;
        }

        private bool GpuSameSourceFaces()
        {
            if (SourceFaces == null) return gpuSourceFaces == null;
            if (gpuSourceFaces == null || gpuSourceFaces.Length != SourceFaces.Length) return false;
            for (int i = 0; i < SourceFaces.Length; i++) if (gpuSourceFaces[i] != SourceFaces[i]) return false;
            return true;
        }

        // This mirrors Stamp's face filtering and affine bounds. The GPU makes
        // the final per-pixel coverage, visibility, shape and donor decisions.
        internal TexturePaintGpuNative.Triangle[] PrepareGpuDab(Hit hit, float radius, Vector3 right, Vector3 up,
            int width, int height, TextureBrushShape shape, bool wrap, float wrapMaximumBend = TexturePaintWrapPatch.DefaultMaximumBend, ITexturePaintWrapMap wrapMap = null, bool ignoreFaceSelection = false)
        {
            CollectGpuDab(hit, radius, right, up, width, height, shape, wrap, wrapMaximumBend, wrapMap, ignoreFaceSelection);
            return gpuCandidates.ToArray();
        }

        // By Claude (0.48.2): the same round, unwrapped dab written into a reused buffer (grown when
        // needed) instead of a new array per dab. Returns how many triangles it holds.
        internal int PrepareGpuDab(Hit hit, float radius, Vector3 right, Vector3 up, int width, int height, ref TexturePaintGpuNative.Triangle[] buffer)
        {
            CollectGpuDab(hit, radius, right, up, width, height, null, false, TexturePaintWrapPatch.DefaultMaximumBend, null);
            if (buffer == null || buffer.Length < gpuCandidates.Count) buffer = new TexturePaintGpuNative.Triangle[Math.Max(gpuCandidates.Count, buffer == null ? 256 : buffer.Length * 2)];
            gpuCandidates.CopyTo(buffer);
            return gpuCandidates.Count;
        }

        private void CollectGpuDab(Hit hit, float radius, Vector3 right, Vector3 up,
            int width, int height, TextureBrushShape shape, bool wrap, float wrapMaximumBend, ITexturePaintWrapMap wrapMap, bool ignoreFaceSelection = false)
        {
            if (Surface == null || radius <= 0 || !GpuFinite(radius) || width < 1 || height < 1)
                throw new ArgumentException("The painting surface or brush size is invalid.");
            gpuCandidates.Clear(); EnsureCoefficients();
            float searchRadius = shape == null ? radius : radius * 1.414214f;
            ITexturePaintWrapMap patch = wrapMap ?? (wrap ? TexturePaintWrapPatch.Create(this, hit, radius, right, up, wrapMaximumBend, null, shape == null ? TexturePaintWrapMode.DistanceRound : TexturePaintWrapMode.Legacy) : null);
            if (patch == null) Surface.QuerySphere(hit.Point, searchRadius, candidateFaces);
            IEnumerable<int> faces = patch == null ? (IEnumerable<int>)candidateFaces : patch.Faces;
            foreach (int face in faces)
            {
                if (!ignoreFaceSelection && Restrict && !SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face])) continue;
                int at = face * 3, ia = Triangles[at], ib = Triangles[at + 1], ic = Triangles[at + 2];
                Vector3 a = Positions[ia], b = Positions[ib], c = Positions[ic];
                if (patch == null)
                {
                    Vector3 normal = TexturePaintGeometryNormals.Unit(Vector3.Cross(b - a, c - a));
                    if (Mathf.Abs(Vector3.Dot(normal, hit.Normal)) < .2f ||
                        (Closest(hit.Point, a, b, c) - hit.Point).sqrMagnitude > searchRadius * searchRadius) continue;
                }
                FaceCoefficients cached = GetCoefficients(face, ia, ib, ic, a, b, c);
                float det = cached.Det;
                if (Mathf.Abs(cached.Gram) < 1e-18f || Mathf.Abs(det) < 1e-12f) continue;
                Vector2 ua = cached.A, ub = cached.B, uc = cached.C;
                Vector3 centerBary = Barycentric(hit.Point, a, b, c);
                Vector2 centerUv = ua * centerBary.x + ub * centerBary.y + uc * centerBary.z;
                float gradientU = cached.GradientU, gradientV = cached.GradientV;
                Vector2 pa, pb, pc;
                if (patch != null)
                {
                    if (!patch.TryGetTriangle(face, out pa, out pb, out pc)) continue;
                    if (patch.Mode == TexturePaintWrapMode.Drawing)
                    {
                        if (Math.Min(pa.x,Math.Min(pb.x,pc.x))>searchRadius || Math.Max(pa.x,Math.Max(pb.x,pc.x))< -searchRadius ||
                            Math.Min(pa.y,Math.Min(pb.y,pc.y))>searchRadius || Math.Max(pa.y,Math.Max(pb.y,pc.y))< -searchRadius) continue;
                        // Drawing coverage is evaluated in the chart. The
                        // clicked point can lie far outside this face's plane.
                        centerUv=ua;
                        gradientU=gradientV=float.PositiveInfinity;
                    }
                    if (patch.Mode == TexturePaintWrapMode.Legacy)
                    {
                    float pd = Cross(pb - pa, pc - pa); if (Mathf.Abs(pd) < 1e-18f) continue;
                    float bv = Cross(-pa, pc - pa) / pd, bw = Cross(pb - pa, -pa) / pd;
                    centerUv = ua * (1 - bv - bw) + ub * bv + uc * bw;
                    Vector2 gu = new Vector2((ub.x - ua.x) * (pc.y - pa.y) - (uc.x - ua.x) * (pb.y - pa.y),
                        -(ub.x - ua.x) * (pc.x - pa.x) + (uc.x - ua.x) * (pb.x - pa.x)) / pd;
                    Vector2 gv = new Vector2((ub.y - ua.y) * (pc.y - pa.y) - (uc.y - ua.y) * (pb.y - pa.y),
                        -(ub.y - ua.y) * (pc.x - pa.x) + (uc.y - ua.y) * (pb.x - pa.x)) / pd;
                    gradientU = gu.magnitude; gradientV = gv.magnitude;
                    }
                }
                else
                {
                    pa = new Vector2(Vector3.Dot(a - hit.Point, right), Vector3.Dot(a - hit.Point, up));
                    pb = new Vector2(Vector3.Dot(b - hit.Point, right), Vector3.Dot(b - hit.Point, up));
                    pc = new Vector2(Vector3.Dot(c - hit.Point, right), Vector3.Dot(c - hit.Point, up));
                }
                float umin = Mathf.Max(Mathf.Min(ua.x, Mathf.Min(ub.x, uc.x)), centerUv.x - searchRadius * gradientU);
                float umax = Mathf.Min(Mathf.Max(ua.x, Mathf.Max(ub.x, uc.x)), centerUv.x + searchRadius * gradientU);
                float vmin = Mathf.Max(Mathf.Min(ua.y, Mathf.Min(ub.y, uc.y)), centerUv.y - searchRadius * gradientV);
                float vmax = Mathf.Min(Mathf.Max(ua.y, Mathf.Max(ub.y, uc.y)), centerUv.y + searchRadius * gradientV);
                var triangle = new TexturePaintGpuNative.Triangle { A = a, B = b, C = c, Ua = ua, Ub = ub, Uc = uc, Pa = pa, Pb = pb, Pc = pc, Det = det, Pad0 = face + 1 };
                if(patch!=null && patch.Mode!=TexturePaintWrapMode.Drawing)
                {
                    float da,db,dc;
                    if(!patch.TryGetSurfaceDistances(face,out da,out db,out dc))
                        throw new TexturePaintWrapException("The wrapped surface is missing its distance information. No paint was applied for this impression.");
                    triangle.Pad2=new Vector3(da*da,db*db,dc*dc);
                }
                if (shape != null)
                {
                    Vector2 dx, dy;
                    if (patch == null)
                    {
                        Vector3 worldX = ((b - a) * (uc.y - ua.y) - (c - a) * (ub.y - ua.y)) / (det * width);
                        Vector3 worldY = ((c - a) * (ub.x - ua.x) - (b - a) * (uc.x - ua.x)) / (det * height);
                        dx = new Vector2(Vector3.Dot(worldX, right), Vector3.Dot(worldX, up));
                        dy = new Vector2(Vector3.Dot(worldY, right), Vector3.Dot(worldY, up));
                    }
                    else
                    {
                        dx = ((pb - pa) * (uc.y - ua.y) - (pc - pa) * (ub.y - ua.y)) / (det * width);
                        dy = ((pc - pa) * (ub.x - ua.x) - (pb - pa) * (uc.x - ua.x)) / (det * height);
                    }
                    dx = Vector2.Scale(dx, new Vector2(shape.Side, shape.Side)) / (2 * radius); // By Claude (0.43.74): square footprint
                    dy = Vector2.Scale(dy, new Vector2(shape.Side, shape.Side)) / (2 * radius);
                    var filter = shape.PrepareFilter(Mathf.Max(dx.magnitude, dy.magnitude));
                    triangle.ShapeLod = filter.Lower + (filter.Upper - filter.Lower) * filter.Mix;
                }
                if (GpuBounds(ref triangle, umin, umax, vmin, vmax, width, height)) gpuCandidates.Add(triangle);
            }
        }

        internal TexturePaintGpuNative.Triangle[] PrepareGpuFill(int width, int height)
        {
            gpuCandidates.Clear();
            for (int face = 0; face < Triangles.Length / 3; face++)
            {
                if (Restrict && !SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face])) continue;
                int at = face * 3, ia = Triangles[at], ib = Triangles[at + 1], ic = Triangles[at + 2];
                Vector2 a = Transform(UV[ia]), b = Transform(UV[ib]), c = Transform(UV[ic]);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                var triangle = new TexturePaintGpuNative.Triangle { A = Positions[ia], B = Positions[ib], C = Positions[ic], Ua = a, Ub = b, Uc = c, Det = det, Pad0 = face + 1 };
                if (GpuBounds(ref triangle, Mathf.Min(a.x, Mathf.Min(b.x, c.x)), Mathf.Max(a.x, Mathf.Max(b.x, c.x)),
                    Mathf.Min(a.y, Mathf.Min(b.y, c.y)), Mathf.Max(a.y, Mathf.Max(b.y, c.y)), width, height)) gpuCandidates.Add(triangle);
            }
            return gpuCandidates.ToArray();
        }

        private bool GpuBounds(ref TexturePaintGpuNative.Triangle triangle, float umin, float umax, float vmin, float vmax, int width, int height)
        {
            if (!GpuFinite(umin) || !GpuFinite(umax) || !GpuFinite(vmin) || !GpuFinite(vmax) ||
                (double)umin * width <= int.MinValue || (double)umax * width >= int.MaxValue ||
                (double)vmin * height <= int.MinValue || (double)vmax * height >= int.MaxValue)
                throw new NotSupportedException("This texture mapping needs the compatibility painting path.");
            triangle.X0 = Mathf.FloorToInt(umin * width); triangle.X1 = Mathf.CeilToInt(umax * width);
            triangle.Y0 = Mathf.FloorToInt(vmin * height); triangle.Y1 = Mathf.CeilToInt(vmax * height);
            if (!Repeat)
            {
                triangle.X0 = Math.Max(0, triangle.X0); triangle.X1 = Math.Min(width - 1, triangle.X1);
                triangle.Y0 = Math.Max(0, triangle.Y0); triangle.Y1 = Math.Min(height - 1, triangle.Y1);
            }
            else
            {
                // The CPU's floor/ceil box includes centers outside the face.
                // Trim only centers beyond a conservatively expanded UV triangle
                // box. The halo covers its barycentric tolerance and float error;
                // this admits ordinary full-image UV faces without wrapped races.
                float minU = Mathf.Min(triangle.Ua.x, Mathf.Min(triangle.Ub.x, triangle.Uc.x));
                float maxU = Mathf.Max(triangle.Ua.x, Mathf.Max(triangle.Ub.x, triangle.Uc.x));
                float minV = Mathf.Min(triangle.Ua.y, Mathf.Min(triangle.Ub.y, triangle.Uc.y));
                float maxV = Mathf.Max(triangle.Ua.y, Mathf.Max(triangle.Ub.y, triangle.Uc.y));
                double haloU = (maxU - minU) * .00003 + (Math.Max(Math.Abs(minU), Math.Abs(maxU)) + 1) * .000001;
                double haloV = (maxV - minV) * .00003 + (Math.Max(Math.Abs(minV), Math.Abs(maxV)) + 1) * .000001;
                triangle.X0 = Math.Max(triangle.X0, (int)Math.Ceiling((minU - haloU) * width - .5));
                triangle.X1 = Math.Min(triangle.X1, (int)Math.Floor((maxU + haloU) * width - .5));
                triangle.Y0 = Math.Max(triangle.Y0, (int)Math.Ceiling((minV - haloV) * height - .5));
                triangle.Y1 = Math.Min(triangle.Y1, (int)Math.Floor((maxV + haloV) * height - .5));
            }
            if (triangle.X0 > triangle.X1 || triangle.Y0 > triangle.Y1) return false;
            // A face repeated over itself requires ordered writes to one texel;
            // let the unchanged CPU rasterizer handle that exceptional mapping.
            if ((long)triangle.X1 - triangle.X0 + 1 > width || (long)triangle.Y1 - triangle.Y0 + 1 > height)
                throw new NotSupportedException("This heavily repeated texture uses the compatibility painting path.");
            return true;
        }
        private static bool GpuFinite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
    }
}
