using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // Estimate local tones once per brush mark. A few threads, seam highlights or
    // bits of a decal in the sampled ring should not tint the whole impression.
    internal sealed class CloneHealTones
    {
        internal const int Samples = 16;
        internal static readonly Vector2[] Directions = MakeDirections();
        internal readonly Ring Source = new Ring(), Destination = new Ring();
        internal int Blend;
        internal float ColorMatch = 1f;

        private static Vector2[] MakeDirections()
        {
            var points = new Vector2[Samples];
            for (int i = 0; i < points.Length; i++)
            {
                double angle = (i + .5) * Math.PI * 2 / Samples;
                points[i] = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
            }
            return points;
        }

        internal sealed class Ring
        {
            private readonly byte[] red = new byte[Samples], green = new byte[Samples], blue = new byte[Samples];
            internal int Count;

            internal void Add(Color32 color)
            {
                red[Count] = color.r; green[Count] = color.g; blue[Count] = color.b;
                Count++;
            }

            private float Tone(byte[] values)
            {
                Array.Sort(values, 0, Count);
                int trim = Count / 4, sum = 0;
                for (int i = trim; i < Count - trim; i++) sum += values[i];
                return (float)sum / (Count - 2 * trim);
            }

            internal Vector3 Tone()
            {
                return new Vector3(Tone(red), Tone(green), Tone(blue));
            }
        }

        internal static Color32 Correct(Color32 sample, Vector3 correction)
        {
            return new Color32(Adjust(sample.r, correction.x), Adjust(sample.g, correction.y),
                Adjust(sample.b, correction.z), sample.a);
        }

        internal static Color32 BlendAt(TexturePaintDocument destination, int x, int y, Color32 ink, int blend)
        {
            if (blend == 0) return ink;
            // Multiple dabs in a stroke use the same backdrop, including when painting
            // over the donor. Flow and stroke opacity are applied after this step.
            float red, green, blue, alpha, coverage;
            destination.CloneTexel(x, y, false, out red, out green, out blue, out alpha, out coverage, true);
            return new Color32(TexturePaintDocument.RoundByte(TexturePaintDocument.BlendChannel(blend, red, ink.r)),
                TexturePaintDocument.RoundByte(TexturePaintDocument.BlendChannel(blend, green, ink.g)),
                TexturePaintDocument.RoundByte(TexturePaintDocument.BlendChannel(blend, blue, ink.b)), ink.a);
        }

        private static byte Adjust(byte value, float offset)
        {
            return (byte)Mathf.Clamp(value + offset + .5f, 0, 255);
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private int healBlend;
        private float healColorMatch = 1f;

        private CloneHealTones NewHealSettings()
        {
            return new CloneHealTones { Blend = healBlend, ColorMatch = healColorMatch };
        }

        private void SampleHealRingPoint(CloneStroke clone, Vector2 point, TexturePaintDocument wanted,
            bool source, CloneHealTones.Ring result)
        {
            TexturePaintDocument target = clone.CanvasDocument;
            bool repeat = clone.CanvasRepeat;
            if (!clone.Canvas)
            {
                var tap = CloneTap(clone, Mathf.FloorToInt(point.x), Mathf.FloorToInt(point.y), source);
                if (!tap.Hit || (wanted != null && tap.Document != wanted)) return;
                target = tap.Document; point = tap.Texel; repeat = tap.Repeat;
            }
            Color32 color; float coverage;
            bool useAlpha = !source || clone.RespectAlpha;
            if (target.SampleCloneLayerAt(point.x, point.y, repeat, source && clone.LayerOnly, useAlpha,
                true, source ? clone.SourceLayer(target) : null, out color, out coverage) && coverage >= .05f) result.Add(color);
        }

        private bool CloneHealCorrection(CloneStroke clone, TexturePaintDocument destination, Vector3 point,
            float brushRadius, out Vector3 correction)
        {
            correction = Vector3.zero;
            if (clone.Heal.ColorMatch <= 0f) return true;
            Vector2 at, offset;
            float radiusPixels;
            TexturePaintDocument donor = clone.CanvasDocument;
            if (clone.Canvas)
            {
                // The 2D canvas stores both axes in texture heights.
                at = new Vector2(point.x * destination.Height - .5f, point.y * destination.Height - .5f);
                radiusPixels = brushRadius * destination.Height;
                offset = clone.TexelOffset;
            }
            else
            {
                var camera = clone.Camera;
                if (!camera) return false;
                Vector3 projected = camera.WorldToScreenPoint(point);
                if (projected.z <= 0) return false;
                at = new Vector2(projected.x, Screen.height - projected.y);
                radiusPixels = Math.Abs(camera.WorldToScreenPoint(point + camera.transform.right * brushRadius).x - projected.x);
                offset = clone.Offset;
                Vector2 source = at + offset;
                donor = CloneTap(clone, Mathf.FloorToInt(source.x), Mathf.FloorToInt(source.y)).Document;
            }

            CloneHealTones.Ring from = clone.Heal.Source, to = clone.Heal.Destination;
            from.Count = to.Count = 0;
            float reach = Math.Max(1.5f, radiusPixels * 1.2f);
            foreach (Vector2 direction in CloneHealTones.Directions)
            {
                Vector2 rim = at + reach * direction;
                SampleHealRingPoint(clone, rim, destination, false, to);
                SampleHealRingPoint(clone, rim + offset, donor, true, from);
            }
            // A small isolated design can have an empty source ring on Active layer
            // only. Its centre is still a valid donor. Never take the destination
            // tone from the logo in the middle of the brush.
            if (from.Count == 0) SampleHealRingPoint(clone, at + offset, donor, true, from);
            if (to.Count == 0 || from.Count == 0) return false;
            correction = (to.Tone() - from.Tone()) * clone.Heal.ColorMatch;
            return true;
        }
    }
}
