using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // A clipped vertex retains its barycentric coordinates in the original face.
    // Screen X/Y are stored before division by W, so clipping works through the near plane.
    internal sealed class BrushBoxProjection
    {
        internal struct Vertex
        {
            internal Vector4 Screen;
            internal Vector2 Bary;
            internal Vector2 Gui { get { return new Vector2(Screen.x / Screen.w, Screen.y / Screen.w); } }
        }

        internal readonly Rect Box;
        private readonly Matrix4x4 view, projection;
        private readonly Rect viewport;
        private readonly float screenHeight, near, far;
        internal readonly bool Orthographic;
        internal readonly Vector3 Eye, Forward;
        private Vertex[] work = new Vertex[12], scratch = new Vertex[12];
        internal Vertex[] Polygon { get { return work; } }
        internal int Count { get; private set; }

        internal BrushBoxProjection(Camera camera, Rect box)
        {
            var snapshot = TexturePaintSurface.PathView.Of(camera);
            view = snapshot.WorldToCamera; projection = snapshot.Projection;
            viewport = snapshot.Pixels; screenHeight = snapshot.ScreenHeight;
            near = camera.nearClipPlane; far = camera.farClipPlane;
            Orthographic = snapshot.Orthographic; Eye = snapshot.Eye; Forward = snapshot.Forward;
            Box = Rect.MinMaxRect(Mathf.Max(box.xMin, viewport.xMin), Mathf.Max(box.yMin, screenHeight - viewport.yMax),
                Mathf.Min(box.xMax, viewport.xMax), Mathf.Min(box.yMax, screenHeight - viewport.yMin));
        }

        // By Claude (0.50.167): a view that is not a camera (the image projector): an
        // orthographic box whose pixels cover exactly the given rectangle.
        internal BrushBoxProjection(Matrix4x4 worldToCamera, Matrix4x4 projectionMatrix, Rect pixels, float nearPlane, float farPlane,
            Vector3 eye, Vector3 forward)
        {
            view = worldToCamera; projection = projectionMatrix;
            viewport = pixels; screenHeight = pixels.yMax;
            near = nearPlane; far = farPlane;
            Orthographic = true; Eye = eye; Forward = forward;
            Box = pixels;
        }

        internal Vector4 Project(Vector3 world)
        {
            Vector3 v = view.MultiplyPoint3x4(world);
            Vector4 clip = projection * new Vector4(v.x, v.y, v.z, 1f);
            return new Vector4((viewport.x + .5f * viewport.width) * clip.w + .5f * viewport.width * clip.x,
                (screenHeight - viewport.y - .5f * viewport.height) * clip.w - .5f * viewport.height * clip.y, -v.z, clip.w);
        }

        private float margin;
        internal bool InDepth(float z) { return z >= near && z <= far; }

        private float Distance(Vertex v, int plane)
        {
            Vector4 p = v.Screen;
            switch (plane)
            {
                case 0: return p.z - near;
                case 1: return far - p.z;
                case 2: return p.x - (Box.xMin - margin) * p.w;
                case 3: return (Box.xMax + margin) * p.w - p.x;
                case 4: return p.y - (Box.yMin - margin) * p.w;
                default: return (Box.yMax + margin) * p.w - p.y;
            }
        }

        internal bool Clip(Vector4 a, Vector4 b, Vector4 c, float screenMargin = 0f)
        {
            margin = screenMargin;
            work[0] = new Vertex { Screen = a, Bary = Vector2.zero };
            work[1] = new Vertex { Screen = b, Bary = Vector2.right };
            work[2] = new Vertex { Screen = c, Bary = Vector2.up };
            Count = 3;
            for (int plane = 0; plane < 6; plane++)
            {
                bool anyOutside = false, anyInside = false;
                for (int i = 0; i < Count; i++)
                {
                    if (Distance(work[i], plane) >= 0) anyInside = true;
                    else anyOutside = true;
                }
                if (!anyInside) { Count = 0; return false; }
                if (!anyOutside) continue;
                int output = 0;
                Vertex last = work[Count - 1];
                float dl = Distance(last, plane);
                for (int i = 0; i < Count; i++)
                {
                    Vertex next = work[i];
                    float dn = Distance(next, plane);
                    if ((dl < 0) != (dn < 0))
                    {
                        float f = dl / (dl - dn);
                        scratch[output++] = new Vertex { Screen = last.Screen + (next.Screen - last.Screen) * f,
                            Bary = last.Bary + (next.Bary - last.Bary) * f };
                    }
                    if (dn >= 0) scratch[output++] = next;
                    last = next; dl = dn;
                }
                var old = work; work = scratch; scratch = old; Count = output;
            }
            return Count >= 3;
        }

        internal Ray VisibleRay(Vector3 point, out float distance)
        {
            Vector3 offset = point - Eye;
            float axial = Vector3.Dot(offset, Forward);
            if (Orthographic)
            {
                distance = axial - near;
                return new Ray(point - Forward * distance, Forward);
            }
            float length = offset.magnitude;
            Vector3 direction = offset / Mathf.Max(length, .0000001f);
            distance = length * (1f - near / axial);
            return new Ray(point - direction * distance, direction);
        }
    }

    // Index clipped front surfaces in small screen tiles. Depth is evaluated at the
    // exact projected texel centre, including subpixel triangles and material cutouts.
    internal sealed class BrushBoxDepth
    {
        private const int Tile = 16;
        private struct Face
        {
            internal BrushSurface Tree;
            internal int Index, IA, IB, IC;
            internal Vector2 Origin, GradB, GradC, BaryA, BaryB, BaryC;
            internal float DepthA, DepthB, DepthC, MinDepth, Contact;
        }
        private readonly BrushBoxProjection view;
        private readonly List<Face> faces = new List<Face>();
        private readonly List<int>[] tiles;
        private readonly int columns, rows;
        private long references;
        internal int FaceCount { get { return faces.Count; } }
        internal long EstimatedBytes { get { return (long)faces.Capacity * 128 + references * 8 + tiles.LongLength * 48; } }
        internal BrushBoxDepth(BrushBoxProjection view)
        {
            this.view = view;
            columns = Mathf.Max(1, Mathf.CeilToInt(view.Box.width / Tile));
            rows = Mathf.Max(1, Mathf.CeilToInt(view.Box.height / Tile));
            tiles = new List<int>[checked(columns * rows)];
        }
        private int X(float x) { return Mathf.Clamp((int)((x - view.Box.xMin) / Tile), 0, columns - 1); }
        private int Y(float y) { return Mathf.Clamp((int)((y - view.Box.yMin) / Tile), 0, rows - 1); }
        internal void Add(BrushSurface tree, int face, float contact)
        {
            Vector3 a, b, c; tree.GetWorldTriangle(face, out a, out b, out c);
            if (!view.Clip(view.Project(a), view.Project(b), view.Project(c))) return;
            var poly = view.Polygon;
            int ia, ib, ic; tree.GetFaceIndices(face, out ia, out ib, out ic);
            for (int i = 2; i < view.Count; i++)
            {
                var va = poly[0]; var vb = poly[i - 1]; var vc = poly[i];
                Vector2 p = va.Gui, q = vb.Gui, r = vc.Gui, pq = q - p, pr = r - p;
                float det = pq.x * pr.y - pr.x * pq.y;
                if (Mathf.Abs(det) < 1e-8f) continue;
                int id = faces.Count;
                float za = va.Screen.z, zb = vb.Screen.z, zc = vc.Screen.z;
                faces.Add(new Face { Tree = tree, Index = face, IA = ia, IB = ib, IC = ic, Origin = p,
                    GradB = new Vector2(pr.y / det, -pr.x / det), GradC = new Vector2(-pq.y / det, pq.x / det),
                    BaryA = va.Bary, BaryB = vb.Bary, BaryC = vc.Bary,
                    DepthA = view.Orthographic ? za : 1 / za, DepthB = view.Orthographic ? zb : 1 / zb,
                    DepthC = view.Orthographic ? zc : 1 / zc, MinDepth = Mathf.Min(za, Mathf.Min(zb, zc)), Contact = contact });
                int x0 = X(Mathf.Min(p.x, Mathf.Min(q.x, r.x))), x1 = X(Mathf.Max(p.x, Mathf.Max(q.x, r.x)));
                int y0 = Y(Mathf.Min(p.y, Mathf.Min(q.y, r.y))), y1 = Y(Mathf.Max(p.y, Mathf.Max(q.y, r.y)));
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    int at = y * columns + x;
                    if (tiles[at] == null) tiles[at] = new List<int>();
                    tiles[at].Add(id);
                }
                references += (long)(y1 - y0 + 1) * (x1 - x0 + 1);
            }
        }
        internal bool Hidden(BrushSurface receiver, int face, Vector2 p, float depth, float axialCosine)
        {
            var list = tiles[Y(p.y) * columns + X(p.x)];
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                Face f = faces[list[i]];
                if (f.Tree == receiver && f.Index == face) continue;
                float threshold = depth - .000015f - (f.Tree == receiver ? 0f : f.Contact * axialCosine);
                if (f.MinDepth >= threshold) continue;
                Vector2 offset = p - f.Origin;
                float b = Vector2.Dot(f.GradB, offset), c = Vector2.Dot(f.GradC, offset), a = 1 - b - c;
                if (b < -1e-6f || c < -1e-6f || a < -1e-6f) continue;
                float z = a * f.DepthA + b * f.DepthB + c * f.DepthC;
                if (!view.Orthographic) z = 1 / z;
                if (z >= threshold) continue;
                var cutout = f.Tree.Cutout;
                if (cutout == null) return true;
                if (!view.Orthographic) { a *= f.DepthA * z; b *= f.DepthB * z; c *= f.DepthC * z; }
                Vector2 bary = a * f.BaryA + b * f.BaryB + c * f.BaryC;
                if (cutout.IsVisible(f.IA, f.IB, f.IC, bary.x, bary.y)) return true;
            }
            return false;
        }

        internal IEnumerable<int> WriteGpuDepth(BrushBoxGpuPacket packet)
        {
            packet.View.Columns = columns;
            packet.View.Rows = rows;
            packet.Depth = new TexturePaintGpuNative.BoxDepth[faces.Count];
            for (int i = 0; i < faces.Count; i++)
            {
                if ((i & 255) == 0) yield return 1;
                Face f = faces[i];
                Vector2 uv, ub, uc;
                int map = packet.AlphaMap(f.Tree.Cutout, f.IA, f.IB, f.IC, out uv, out ub, out uc);
                packet.Depth[i] = new TexturePaintGpuNative.BoxDepth {
                    Tree = packet.TreeId(f.Tree), Face = f.Index, Origin = f.Origin, GradB = f.GradB, GradC = f.GradC,
                    AlphaA = uv + ub * f.BaryA.x + uc * f.BaryA.y, AlphaB = uv + ub * f.BaryB.x + uc * f.BaryB.y,
                    AlphaC = uv + ub * f.BaryC.x + uc * f.BaryC.y, Map = map,
                    Za = f.DepthA, Zb = f.DepthB, Zc = f.DepthC, MinDepth = f.MinDepth, Contact = f.Contact };
            }
            packet.Starts = new int[tiles.Length + 1];
            packet.Indices = new int[checked((int)references)];
            int at = 0;
            for (int i = 0; i < tiles.Length; i++)
            {
                if ((i & 255) == 0) yield return 1;
                packet.Starts[i] = at;
                if (tiles[i] == null) continue;
                tiles[i].CopyTo(packet.Indices, at);
                at += tiles[i].Count;
            }
            packet.Starts[tiles.Length] = at;
        }
    }
}
