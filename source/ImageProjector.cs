using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.171): where a projected image may land (user's Reach choices).
    // Visible: what the projector sees. ThroughFolds: the checked garments don't hide each
    // other or themselves, other meshes still block, back sides stay untouched. ThroughBack:
    // nothing blocks, the far side gets it too. Wrap: bends around an upright axis like a label.
    internal enum ImageProjectionReach { Visible = 0, ThroughFolds = 1, ThroughBack = 2, Wrap = 3 }

    // By Claude (0.50.167): "Project across checked garments". The image is aimed from the
    // view at the time and then stays fixed to the character (the paint root), so the
    // camera can turn to check it from other sides. It is sent straight along the aiming
    // direction, like a slide projector far away: the image keeps its size at every depth
    // and lands on whatever the projector sees first. Sizes are in the root's local units.
    internal sealed class ImageProjector
    {
        internal const float DefaultSteepLimit = 75f, MinSteepLimit = 20f, MaxSteepLimit = 90f, FadeBand = 15f;
        internal const int MaxViewPixels = 2048;
        internal Transform Root;
        internal Vector3 Center, Forward = Vector3.forward, Up = Vector3.up;
        internal float BaseWidth = .25f, EyeDistance = 1f;
        internal float SteepLimit = DefaultSteepLimit;
        // By Claude (0.50.170): how many degrees the image takes to fade out before SteepLimit; 0 = a hard edge.
        internal const float MaxFadeWidth = 45f;
        internal float FadeWidth = FadeBand;
        internal Texture2D Bordered;
        internal int Revision;
        internal ImageProjectionReach Reach = ImageProjectionReach.ThroughFolds; // By Claude (0.50.171): user's default
        internal Vector3 WrapCenter; // root-local point on the wrap axis (the middle of the painting targets)
        internal bool HasWrapCenter;

        internal float WorldScale
        {
            get
            {
                if (!Root) return 1f;
                Vector3 s = Root.lossyScale;
                float v = (Mathf.Abs(s.x) + Mathf.Abs(s.y) + Mathf.Abs(s.z)) / 3f;
                return v > 1e-6f ? v : 1f;
            }
        }

        internal Vector3 WorldCenter { get { return Root ? Root.TransformPoint(Center) : Center; } }

        // The un-rotated right and up of the aim, in world space.
        internal void BaseAxes(out Vector3 forward, out Vector3 right, out Vector3 up)
        {
            forward = Root ? Root.TransformDirection(Forward) : Forward;
            if (forward.sqrMagnitude < 1e-12f) forward = Vector3.forward;
            forward.Normalize();
            up = Vector3.ProjectOnPlane(Root ? Root.TransformDirection(Up) : Up, forward);
            if (up.sqrMagnitude < 1e-10f) up = Vector3.ProjectOnPlane(Vector3.up, forward);
            if (up.sqrMagnitude < 1e-10f) up = Vector3.ProjectOnPlane(Vector3.forward, forward);
            up.Normalize();
            right = Vector3.Cross(up, forward).normalized;
        }

        // Aim from a camera: the projector looks along the view, keeps the view's up,
        // and starts where the camera stood (things in front of the model still block it).
        internal void Aim(Camera camera, Vector3 centerWorld)
        {
            Transform view = camera.transform;
            Vector3 forward = view.forward, up = view.up;
            float distance = Mathf.Max(.05f, Vector3.Dot(centerWorld - view.position, forward));
            float scale = WorldScale;
            Center = Root ? Root.InverseTransformPoint(centerWorld) : centerWorld;
            Forward = Root ? Root.InverseTransformDirection(forward) : forward;
            Up = Root ? Root.InverseTransformDirection(up) : up;
            EyeDistance = distance / scale;
            Revision++;
        }

        internal struct Frame
        {
            internal Vector3 Center, Forward, Right, Up, Eye;
            internal float HalfWidth, HalfHeight, CosLimit, CosFull, Far;
            internal bool FlipX, FlipY;
            // By Claude (0.50.171): TwoSided counts both cloth sides as facing the projector (all but
            // Through folds). Wrap maps around Axis: angle from RadialZero toward RadialRight times Radius.
            internal bool TwoSided, Wrap;
            internal Vector3 AxisOrigin, Axis, RadialZero, RadialRight;
            internal float Radius, AngleCos, AngleSin;

            // The angle around the wrap axis (0 at the image's center, positive to its right) and the height.
            internal float Theta(Vector3 world, out float height)
            {
                height = Vector3.Dot(world - Center, Axis);
                Vector3 v = world - AxisOrigin;
                Vector3 radial = v - Axis * Vector3.Dot(v, Axis);
                return Mathf.Atan2(Vector3.Dot(radial, RadialRight), Vector3.Dot(radial, RadialZero));
            }

            // 0..1 across the image (x to its right, y to its top), flips applied.
            internal Vector2 Image(Vector3 world)
            {
                float x, y;
                if (Wrap)
                {
                    float height, arc = Theta(world, out height) * Radius;
                    x = (AngleCos * arc + AngleSin * height) / (2f * HalfWidth) + .5f;
                    y = (-AngleSin * arc + AngleCos * height) / (2f * HalfHeight) + .5f;
                }
                else
                {
                    Vector3 d = world - Center;
                    x = Vector3.Dot(d, Right) / (2f * HalfWidth) + .5f; y = Vector3.Dot(d, Up) / (2f * HalfHeight) + .5f;
                }
                if (FlipX) x = 1f - x;
                if (FlipY) y = 1f - y;
                return new Vector2(x, y);
            }

            // The image's right and up directions at a point (they turn around a wrap).
            internal void LocalAxes(Vector3 world, out Vector3 right, out Vector3 up)
            {
                if (!Wrap) { right = Right; up = Up; return; }
                float height, theta = Theta(world, out height);
                Vector3 tangent = -Mathf.Sin(theta) * RadialZero + Mathf.Cos(theta) * RadialRight;
                right = AngleCos * tangent + AngleSin * Axis;
                up = -AngleSin * tangent + AngleCos * Axis;
            }

            // 1 on surfaces facing the projector, fading to 0 at the steepest allowed angle.
            // Two-sided: either side of the cloth counts, as the projector sees inner sides too.
            // A wrap reaches every surface in its band (Steep sides does not apply).
            internal float Fade(Vector3 normal)
            {
                if (Wrap) return 1f;
                float length = normal.magnitude;
                if (length < 1e-12f) return 1f;
                float facing = -Vector3.Dot(normal, Forward);
                float c = (TwoSided ? Mathf.Abs(facing) : facing) / length;
                if (c >= CosFull) return 1f;
                if (c <= CosLimit) return 0f;
                float t = (c - CosLimit) / Mathf.Max(1e-6f, CosFull - CosLimit);
                return t * t * (3f - 2f * t);
            }

            internal Vector3 Corner(float x, float y) { return Center + Right * (x * HalfWidth) + Up * (y * HalfHeight); }
        }

        internal Frame MakeFrame(ImagePlacement p)
        {
            Vector3 forward, right0, up0;
            BaseAxes(out forward, out right0, out up0);
            float r = p.Angle * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            float scale = WorldScale;
            var f = new Frame
            {
                Forward = forward, Right = c * right0 + s * up0, Up = -s * right0 + c * up0,
                HalfWidth = Mathf.Max(1e-5f, BaseWidth * p.ScaleX * scale * .5f),
                HalfHeight = Mathf.Max(1e-5f, BaseWidth * ((float)p.Height / Mathf.Max(1, p.Width)) * p.ScaleY * scale * .5f),
                Center = WorldCenter, FlipX = p.FlipX, FlipY = p.FlipY,
                TwoSided = Reach != ImageProjectionReach.ThroughFolds, AngleCos = c, AngleSin = s
            };
            if (Reach == ImageProjectionReach.Wrap)
            {
                // By Claude (0.50.171): around the character's upright axis through the middle of the targets.
                f.Wrap = true;
                f.Axis = Root ? Root.up : Vector3.up;
                if (f.Axis.sqrMagnitude < 1e-10f) f.Axis = Vector3.up;
                f.Axis.Normalize();
                Vector3 origin = HasWrapCenter ? (Root ? Root.TransformPoint(WrapCenter) : WrapCenter) : f.Center - forward * .1f * scale;
                f.AxisOrigin = origin;
                Vector3 radial = Vector3.ProjectOnPlane(f.Center - origin, f.Axis);
                if (radial.sqrMagnitude < 1e-10f) radial = Vector3.ProjectOnPlane(-forward, f.Axis);
                if (radial.sqrMagnitude < 1e-10f) radial = Vector3.ProjectOnPlane(Vector3.forward, f.Axis);
                f.Radius = Mathf.Max(.01f * scale, Vector3.ProjectOnPlane(f.Center - origin, f.Axis).magnitude);
                f.RadialZero = radial.normalized;
                f.RadialRight = Vector3.Cross(f.Axis, f.RadialZero).normalized;
                if (Vector3.Dot(f.RadialRight, right0) < 0f) f.RadialRight = -f.RadialRight;
            }
            float eye = Mathf.Max(.05f, EyeDistance * scale);
            f.Eye = f.Center - forward * eye;
            f.Far = eye + 50f * scale;
            float limit = Mathf.Clamp(SteepLimit, MinSteepLimit, MaxSteepLimit);
            f.CosLimit = Mathf.Cos(limit * Mathf.Deg2Rad);
            f.CosFull = Mathf.Cos(Mathf.Max(0f, limit - Mathf.Clamp(FadeWidth, 0f, MaxFadeWidth)) * Mathf.Deg2Rad);
            return f;
        }

        // The projector as a view for the Drag paint visibility test: an orthographic box
        // exactly covering the image, at most MaxViewPixels on its long side.
        internal static BrushBoxProjection View(Frame f)
        {
            float aspect = f.HalfWidth / f.HalfHeight;
            int w = aspect >= 1f ? MaxViewPixels : Mathf.Max(16, Mathf.RoundToInt(MaxViewPixels * aspect));
            int h = aspect >= 1f ? Mathf.Max(16, Mathf.RoundToInt(MaxViewPixels / aspect)) : MaxViewPixels;
            Matrix4x4 world = Matrix4x4.TRS(f.Eye, Quaternion.LookRotation(f.Forward, f.Up), Vector3.one);
            Matrix4x4 toCamera = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * world.inverse;
            Matrix4x4 projection = Matrix4x4.Ortho(-f.HalfWidth, f.HalfWidth, -f.HalfHeight, f.HalfHeight, .0005f, f.Far);
            return new BrushBoxProjection(toCamera, projection, new Rect(0, 0, w, h), .0005f, f.Far, f.Eye, f.Forward);
        }

        // A copy of the image with a clear one-pixel frame: clamped sampling then fades
        // to nothing outside the image instead of repeating its edge pixels.
        internal static Texture2D MakeBordered(Color32[] pixels, int width, int height, bool gray)
        {
            int w = width + 2, h = height + 2;
            var result = new Color32[w * h];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    Color32 c = pixels[y * width + x];
                    if (gray) { byte l = (byte)((c.r * 54 + c.g * 183 + c.b * 19 + 128) >> 8); c = new Color32(l, l, l, c.a); }
                    result[(y + 1) * w + x + 1] = c;
                }
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            { name = "Texture Painting projected image", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            try { texture.SetPixels32(result); texture.Apply(false, false); return texture; }
            catch { UnityEngine.Object.Destroy(texture); throw; }
        }

        // Image coordinates 0..1 to the bordered copy's texture coordinates.
        internal Vector2 BorderedUv(Vector2 image, int width, int height)
        {
            return new Vector2((image.x * width + 1f) / (width + 2f), (image.y * height + 1f) / (height + 2f));
        }

        // Weights of a, b and c for a point on (or near) their triangle.
        internal static Vector3 Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 v0 = b - a, v1 = c - a, v2 = p - a;
            float d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1);
            float d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1), denom = d00 * d11 - d01 * d01;
            if (Mathf.Abs(denom) < 1e-20f) return new Vector3(1f / 3f, 1f / 3f, 1f / 3f);
            float v = Mathf.Clamp01((d11 * d20 - d01 * d21) / denom), w = Mathf.Clamp01((d00 * d21 - d01 * d20) / denom);
            float u = 1f - v - w;
            if (u < 0f) { float s = v + w; v /= s; w /= s; u = 0f; }
            return new Vector3(u, v, w);
        }

        internal void Dispose()
        {
            if (Bordered) UnityEngine.Object.Destroy(Bordered);
            Bordered = null;
        }

        // How the image's own x and y axes lie in a texture triangle: the rotation (cos, sin)
        // that turns image directions into texture directions, and whether the mapping is
        // mirrored. Used to turn projected normal-map directions with the garment's UVs.
        internal static bool TextureAxes(Frame f, Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc,
            out float cos, out float sin, out bool mirrored)
        {
            cos = 1f; sin = 0f; mirrored = false;
            Vector3 e1 = b - a, e2 = c - a;
            Vector2 d1 = ub - ua, d2 = uc - ua;
            float det = d1.x * d2.y - d2.x * d1.y;
            if (Mathf.Abs(det) < 1e-12f) return false;
            float r = 1f / det;
            Vector3 t = (e1 * d2.y - e2 * d1.y) * r, bt = (e2 * d1.x - e1 * d2.x) * r;
            float sx = f.FlipX ? -1f : 1f, sy = f.FlipY ? -1f : 1f;
            Vector3 right, up;
            f.LocalAxes((a + b + c) / 3f, out right, out up); // By Claude (0.50.171): turns around a wrap
            // Image coordinates per texture pixel along u and v.
            float j00 = sx * Vector3.Dot(t, right) / f.HalfWidth, j01 = sx * Vector3.Dot(bt, right) / f.HalfWidth;
            float j10 = sy * Vector3.Dot(t, up) / f.HalfHeight, j11 = sy * Vector3.Dot(bt, up) / f.HalfHeight;
            float jd = j00 * j11 - j01 * j10;
            if (Mathf.Abs(jd) < 1e-20f) return false;
            // Image x axis in texture space: J^-1 (1, 0).
            float xu = j11 / jd, xv = -j10 / jd;
            float length = Mathf.Sqrt(xu * xu + xv * xv);
            if (length < 1e-20f) return false;
            cos = xu / length; sin = xv / length;
            mirrored = jd < 0f;
            return true;
        }
    }
}
