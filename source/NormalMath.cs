using System;

namespace BodyNormalBaker
{
    internal struct V2
    {
        public float X, Y;
        public V2(float x, float y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) { return new V2(a.X + b.X, a.Y + b.Y); }
        public static V2 operator -(V2 a, V2 b) { return new V2(a.X - b.X, a.Y - b.Y); }
        public static V2 operator *(V2 a, float b) { return new V2(a.X * b, a.Y * b); }
        public static V2 operator *(float b, V2 a) { return a * b; }
        public static V2 operator /(V2 a, float b) { return new V2(a.X / b, a.Y / b); }
    }

    internal struct V3
    {
        public float X, Y, Z;
        public V3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public float LengthSquared { get { return X * X + Y * Y + Z * Z; } }
        public float Length { get { return (float)Math.Sqrt(LengthSquared); } }
        public V3 Normalized { get { float length = Length; return length > 1e-20f && !float.IsInfinity(length) ? this / length : new V3(0, 0, 0); } }
        public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 operator -(V3 a) { return new V3(-a.X, -a.Y, -a.Z); }
        public static V3 operator *(V3 a, float b) { return new V3(a.X * b, a.Y * b, a.Z * b); }
        public static V3 operator *(float b, V3 a) { return a * b; }
        public static V3 operator /(V3 a, float b) { return new V3(a.X / b, a.Y / b, a.Z / b); }
        public static float Dot(V3 a, V3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public static V3 Cross(V3 a, V3 b) { return new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
    }

    internal struct Rgba
    {
        public float R, G, B, A;
        public Rgba(float r, float g, float b, float a) { R = r; G = g; B = b; A = a; }
    }

    internal static class NormalMath
    {
        internal static readonly V3 Flat = new V3(0, 0, 1);

        // The same sampler is used for both explicit inputs; no shader-name heuristics.
        // Input rows run bottom to top, with UV (0,0) on the bottom-left texel corner.
        public static V3 Sample(NormalMapInput input, V2 uv)
        {
            if (input == null || input.Image == null) return Flat;
            if (!Finite(input.Strength)) throw new ArgumentException("Normal map coordinates and strength must be finite.");
            return Decode(SampleRaw(input, uv), input.Encoding, input.Strength, input.FlipGreen);
        }

        // Masks are channel data, not vectors. Do not decode, normalize, change
        // strength, flip green, or premultiply them by their alpha channel.
        public static Rgba SampleRaw(NormalMapInput input, V2 uv)
        {
            if (input == null || input.Image == null) throw new ArgumentException("A source texture is required.");
            return SampleMappedRaw(input, new V2(uv.X * input.Scale.X + input.Offset.X, uv.Y * input.Scale.Y + input.Offset.Y));
        }

        internal static Rgba SampleMappedRaw(NormalMapInput input, V2 mapped)
        {
            ImageData image = input.Image;
            long pixelCount = (long)image.Width * image.Height;
            bool validBuffer = image.RgbaBytes != null ? image.RgbaBytes.Length == pixelCount * 4
                : image.Pixels != null && image.Pixels.Length == pixelCount;
            if (image.Width <= 0 || image.Height <= 0 || !validBuffer)
                throw new ArgumentException("Texture dimensions do not match its pixel buffer.");
            float u = mapped.X, v = mapped.Y;
            if (!Finite(u) || !Finite(v))
                throw new ArgumentException("Texture coordinates must be finite.");
            // Normalize before converting to int, including for large repeated UVs.
            u = input.Repeat ? u - (float)Math.Floor(u) : Clamp(u, 0, 1);
            v = input.Repeat ? v - (float)Math.Floor(v) : Clamp(v, 0, 1);
            float px = u * image.Width - 0.5f, py = v * image.Height - 0.5f;
            int x = (int)Math.Floor(px), y = (int)Math.Floor(py);
            float fx = px - x, fy = py - y;
            Rgba bottom = Mix(Pixel(image, x, y, input.Repeat), Pixel(image, x + 1, y, input.Repeat), fx);
            Rgba top = Mix(Pixel(image, x, y + 1, input.Repeat), Pixel(image, x + 1, y + 1, input.Repeat), fx);
            Rgba value = Mix(bottom, top, fy);
            if (!Finite(value.R) || !Finite(value.G) || !Finite(value.B) || !Finite(value.A))
                throw new ArgumentException("Texture data contains a non-finite channel.");
            return value;
        }

        public static V3 Decode(Rgba pixel, NormalEncoding encoding, float strength, bool flipGreen)
        {
            if (!Finite(pixel.R) || !Finite(pixel.G) || !Finite(pixel.B) || !Finite(pixel.A) || !Finite(strength))
                throw new ArgumentException("Normal map data contains a non-finite component.");
            if (strength <= 0) return Flat;
            float x = DecodeSigned(encoding == NormalEncoding.UnityAG ? pixel.A : pixel.R);
            float y = DecodeSigned(pixel.G);
            if (flipGreen) y = -y;
            float z;
            if (encoding == NormalEncoding.Rgb) z = Clamp(pixel.B, 0, 1) * 2 - 1;
            else if (encoding == NormalEncoding.UnityAG || encoding == NormalEncoding.UnityRG)
                z = (float)Math.Sqrt(Math.Max(0, 1 - x * x - y * y));
            else throw new ArgumentOutOfRangeException("encoding");
            return Unit(new V3(x * strength, y * strength, z), Flat);
        }

        private static float DecodeSigned(float value)
        {
            float signed = Clamp(value, 0, 1) * 2 - 1;
            // 8-bit neutral (128) is slightly above 0.5. Restrict the neutral
            // deadband to the single quantization half-step around zero.
            return Math.Abs(signed) <= 1f / 255f + 0.0000001f ? 0 : signed;
        }

        // Reoriented normal mapping. Unlike averaging RGB, a neutral layer
        // leaves the other layer unchanged and two tilted layers retain detail.
        public static V3 Blend(V3 main, V3 detail)
        {
            main = Unit(main, Flat); detail = Unit(detail, Flat);
            V3 t = main + Flat;
            if (t.Z < 0.00001f)
                return Unit(RotateBetween(detail, Flat, main, new V3(1, 0, 0)), main);
            V3 u = new V3(-detail.X, -detail.Y, detail.Z);
            return Unit(t * (V3.Dot(t, u) / t.Z) - u, main);
        }

        // Transfer the TEXTURE tilt. First rotate the source base normal onto
        // the destination base normal; only then encode in its tangent frame.
        // A direct world-normal conversion would incorrectly bake body shape.
        public static V3 Transfer(V3 tangentNormal, V3 sourceNormal, V3 sourceTangent, float sourceHandedness,
            V3 targetNormal, V3 targetTangent, float targetHandedness)
        {
            tangentNormal = Unit(tangentNormal, Flat);
            if (Math.Abs(tangentNormal.X) < 0.0000001f && Math.Abs(tangentNormal.Y) < 0.0000001f && tangentNormal.Z > 0)
                return Flat;
            V3 sn, st, sb, tn, tt, tb;
            Frame(sourceNormal, sourceTangent, sourceHandedness, out sn, out st, out sb);
            Frame(targetNormal, targetTangent, targetHandedness, out tn, out tt, out tb);
            V3 world = st * tangentNormal.X + sb * tangentNormal.Y + sn * tangentNormal.Z;
            V3 moved = RotateBetween(world, sn, tn, st);
            return Unit(new V3(V3.Dot(moved, tt), V3.Dot(moved, tb), V3.Dot(moved, tn)), Flat);
        }

        public static V3 ToWorld(V3 tangentNormal, V3 normal, V3 tangent, float handedness)
        {
            V3 n, t, b; Frame(normal, tangent, handedness, out n, out t, out b);
            return Unit(t * tangentNormal.X + b * tangentNormal.Y + n * tangentNormal.Z, n);
        }

        public static V3 ToTangent(V3 worldNormal, V3 normal, V3 tangent, float handedness)
        {
            V3 n, t, b; Frame(normal, tangent, handedness, out n, out t, out b);
            return Unit(new V3(V3.Dot(worldNormal, t), V3.Dot(worldNormal, b), V3.Dot(worldNormal, n)), Flat);
        }

        private static void Frame(V3 normal, V3 tangent, float handedness, out V3 n, out V3 t, out V3 b)
        {
            n = Unit(normal, Flat);
            tangent = tangent - n * V3.Dot(tangent, n);
            if (!Finite(tangent) || tangent.LengthSquared < 0.00000001f)
            {
                V3 axis = Math.Abs(n.X) < 0.8f ? new V3(1, 0, 0) : new V3(0, 1, 0);
                tangent = axis - n * V3.Dot(axis, n);
            }
            t = Unit(tangent, new V3(1, 0, 0));
            b = V3.Cross(n, t) * (handedness < 0 ? -1 : 1);
        }

        private static V3 RotateBetween(V3 vector, V3 from, V3 to, V3 oppositeAxis)
        {
            float cosine = Clamp(V3.Dot(from, to), -1, 1);
            if (cosine > 0.999999f) return vector;
            if (cosine < -0.999999f)
            {
                V3 axis = Unit(oppositeAxis - from * V3.Dot(oppositeAxis, from), new V3(1, 0, 0));
                return axis * (2 * V3.Dot(axis, vector)) - vector;
            }
            V3 cross = V3.Cross(from, to);
            // Rodrigues' formula without acos and without normalizing a tiny axis.
            return vector + V3.Cross(cross, vector) + V3.Cross(cross, V3.Cross(cross, vector)) / (1 + cosine);
        }

        public static void Encode(V3 normal, byte[] rgb, int pixelIndex, bool flipGreen)
        {
            normal = Unit(normal, Flat);
            if (flipGreen) normal.Y = -normal.Y;
            int offset = checked(pixelIndex * 3);
            rgb[offset] = Channel(normal.X);
            rgb[offset + 1] = Channel(normal.Y);
            rgb[offset + 2] = Channel(normal.Z);
        }

        public static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        public static bool Finite(V3 value) { return Finite(value.X) && Finite(value.Y) && Finite(value.Z); }
        private static V3 Unit(V3 value, V3 fallback)
        {
            if (!Finite(value)) return fallback;
            float length = value.Length;
            return length > 0.00000001f && Finite(length) ? value / length : fallback;
        }
        private static byte Channel(float signed) { return (byte)Math.Floor((Clamp(signed, -1, 1) * 0.5f + 0.5f) * 255f + 0.5f); }
        private static float Clamp(float value, float low, float high) { return Math.Max(low, Math.Min(high, value)); }
        internal static Rgba Mix(Rgba a, Rgba b, float f) { return new Rgba(a.R + (b.R - a.R) * f, a.G + (b.G - a.G) * f, a.B + (b.B - a.B) * f, a.A + (b.A - a.A) * f); }
        internal static Rgba Pixel(ImageData image, int x, int y, bool repeat)
        {
            if (repeat) { x = (x % image.Width + image.Width) % image.Width; y = (y % image.Height + image.Height) % image.Height; }
            else { x = Math.Max(0, Math.Min(image.Width - 1, x)); y = Math.Max(0, Math.Min(image.Height - 1, y)); }
            int index = y * image.Width + x;
            if (image.RgbaBytes == null) return image.Pixels[index];
            int offset = index * 4;
            byte[] bytes = image.RgbaBytes;
            const float inverseByte = 1f / 255f;
            return new Rgba(bytes[offset] * inverseByte, bytes[offset + 1] * inverseByte,
                bytes[offset + 2] * inverseByte, bytes[offset + 3] * inverseByte);
        }
    }
}
