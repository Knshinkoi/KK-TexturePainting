using System;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.277): the shape of the brush's soft edge. Softness sets how wide the fade is;
    // this curve sets how the paint fades inside it. One curve is shared by every brush tool.
    // Image brushes keep the fade of their own picture.
    internal sealed class BrushFalloff
    {
        internal const int Steps = 64, MaxPoints = 8;
        internal const float MinimumGap = .03f;
        internal static readonly string[] PresetNames = { "Sharp", "Linear", "Smooth", "Dome" };
        internal const int SmoothPreset = 2;
        private static readonly Vector2[][] PresetPoints = {
            new[] { new Vector2(0, 1), new Vector2(.25f, .421875f), new Vector2(.5f, .125f), new Vector2(.75f, .015625f), new Vector2(1, 0) },
            new[] { new Vector2(0, 1), new Vector2(1, 0) },
            new[] { new Vector2(0, 1), new Vector2(.25f, .84375f), new Vector2(.5f, .5f), new Vector2(.75f, .15625f), new Vector2(1, 0) },
            new[] { new Vector2(0, 1), new Vector2(.4f, .917f), new Vector2(.7f, .714f), new Vector2(.9f, .436f), new Vector2(.965f, .262f), new Vector2(1, 0) }
        };

        // Never changed after it is made, so painting threads can keep using the one they started with.
        internal readonly Vector2[] Points;
        internal readonly float[] Table = new float[Steps + 1];
        internal readonly int Preset; // -1 for a curve the painter drew

        private BrushFalloff(Vector2[] points, int preset)
        {
            Points = points; Preset = preset;
            for (int i = 0; i <= Steps; i++)
            {
                float t = i / (float)Steps;
                Table[i] = preset == SmoothPreset ? SmoothWeight(t) : Interpolate(points, t);
            }
            Table[Steps] = 0f;
        }

        internal string Name { get { return Preset < 0 ? "Custom" : PresetNames[Preset]; } }
        internal bool IsSmooth { get { return Preset == SmoothPreset; } }

        private static readonly BrushFalloff smooth = new BrushFalloff(PresetPoints[SmoothPreset], SmoothPreset);
        internal static BrushFalloff Edited = smooth;         // what the editor and the brush picture show
        private static volatile BrushFalloff active = smooth; // what new strokes paint with
        internal static BrushFalloff Active { get { return active; } }

        // The built-in fade keeps its original formula everywhere, so it paints exactly as before.
        internal static bool Custom { get { return !active.IsSmooth; } }
        // t: 0 where the soft edge starts, 1 at the brush edge.
        internal static float Weight(float t) { return active.At(t); }
        internal float At(float t)
        {
            float at = t * Steps;
            int i = Math.Max(0, Math.Min((int)at, Steps - 1));
            return Table[i] + (at - i) * (Table[i + 1] - Table[i]);
        }
        private static float SmoothWeight(float t) { return 1f - t * t * (3f - 2f * t); }

        // Called between strokes only: one stroke never changes its fade half way.
        internal static bool Apply()
        {
            if (ReferenceEquals(active, Edited)) return false;
            active = Edited;
            return true;
        }

        internal static void ChoosePreset(int index)
        {
            Edited = index == SmoothPreset ? smooth : new BrushFalloff((Vector2[])PresetPoints[index].Clone(), index);
            saveWanted = true;
        }

        // Returns the new point's index, or -1 when there is no room for one here.
        internal static int AddPoint(Vector2 point)
        {
            Vector2[] old = Edited.Points;
            if (old.Length >= MaxPoints) return -1;
            int at = 1;
            while (at < old.Length && old[at].x <= point.x) at++;
            if (at >= old.Length || point.x - old[at - 1].x < MinimumGap || old[at].x - point.x < MinimumGap) return -1;
            var points = new Vector2[old.Length + 1];
            Array.Copy(old, 0, points, 0, at);
            points[at] = new Vector2(point.x, Mathf.Clamp01(point.y));
            Array.Copy(old, at, points, at + 1, old.Length - at);
            Draw(points);
            return at;
        }

        // The first point moves up and down only. The last one stays at zero, at the brush edge.
        internal static void MovePoint(int index, Vector2 to)
        {
            Vector2[] old = Edited.Points;
            if (index < 0 || index >= old.Length - 1) return;
            float x = index == 0 ? 0f : Mathf.Clamp(to.x, old[index - 1].x + MinimumGap, old[index + 1].x - MinimumGap);
            var moved = new Vector2(x, Mathf.Clamp01(to.y));
            if (moved == old[index]) return;
            var points = (Vector2[])old.Clone();
            points[index] = moved;
            Draw(points);
        }

        internal static bool CanRemove(int index) { return index > 0 && index < Edited.Points.Length - 1; }
        internal static void RemovePoint(int index)
        {
            if (!CanRemove(index)) return;
            Vector2[] old = Edited.Points;
            var points = new Vector2[old.Length - 1];
            Array.Copy(old, 0, points, 0, index);
            Array.Copy(old, index + 1, points, index, old.Length - index - 1);
            Draw(points);
        }
        private static void Draw(Vector2[] points) { Edited = new BrushFalloff(points, -1); saveWanted = true; }

        // A smooth line through the points that never rises above or dips below its neighbours.
        internal static float Interpolate(Vector2[] p, float t)
        {
            int n = p.Length, i = 0;
            if (t <= 0f) return p[0].y;
            if (t >= 1f) return p[n - 1].y;
            while (i < n - 2 && t > p[i + 1].x) i++;
            float h = p[i + 1].x - p[i].x, u = (t - p[i].x) / h, u2 = u * u, u3 = u2 * u;
            return Mathf.Clamp01((2 * u3 - 3 * u2 + 1) * p[i].y + (u3 - 2 * u2 + u) * h * Slope(p, i) +
                (3 * u2 - 2 * u3) * p[i + 1].y + (u3 - u2) * h * Slope(p, i + 1));
        }
        private static float Slope(Vector2[] p, int i)
        {
            int last = p.Length - 1;
            if (last == 1) return Steepness(p, 0);
            if (i == 0) return EndSlope(p[1].x - p[0].x, p[2].x - p[1].x, Steepness(p, 0), Steepness(p, 1));
            if (i == last) return EndSlope(p[last].x - p[last - 1].x, p[last - 1].x - p[last - 2].x, Steepness(p, last - 1), Steepness(p, last - 2));
            float before = Steepness(p, i - 1), after = Steepness(p, i);
            if (before * after <= 0f) return 0f;
            float left = p[i].x - p[i - 1].x, right = p[i + 1].x - p[i].x, a = 2 * right + left, b = right + 2 * left;
            return (a + b) / (a / before + b / after);
        }
        private static float Steepness(Vector2[] p, int i) { return (p[i + 1].y - p[i].y) / (p[i + 1].x - p[i].x); }
        private static float EndSlope(float near, float far, float nearSlope, float farSlope)
        {
            float slope = ((2 * near + far) * nearSlope - near * farSlope) / (near + far);
            if (slope * nearSlope <= 0f) return 0f;
            return nearSlope * farSlope <= 0f && Mathf.Abs(slope) > 3 * Mathf.Abs(nearSlope) ? 3 * nearSlope : slope;
        }

        // ---- remembered between sessions
        private static ConfigEntry<string> entry;
        private static bool saveWanted;
        internal static void Initialize(ConfigFile config)
        {
            entry = config.Bind("Brush", "Falloff", PresetNames[SmoothPreset],
                "How paint fades inside the soft edge of the brush: Sharp, Linear, Smooth, Dome, or your own curve from the Falloff editor.");
            Edited = Read(entry.Value);
            Apply();
        }
        // Written once a point is released, not on every drag step.
        internal static void SaveWhenIdle()
        {
            if (!saveWanted || GUIUtility.hotControl != 0 || entry == null) return;
            saveWanted = false;
            string text = Write(Edited);
            if (entry.Value != text) entry.Value = text;
        }

        internal static string Write(BrushFalloff curve)
        {
            if (curve.Preset >= 0) return curve.Name;
            var text = new StringBuilder();
            foreach (Vector2 p in curve.Points)
            {
                if (text.Length != 0) text.Append(' ');
                text.Append(p.x.ToString("0.####", CultureInfo.InvariantCulture)).Append(':').Append(p.y.ToString("0.####", CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }
        // Anything that is not a usable curve opens as Smooth.
        internal static BrushFalloff Read(string text)
        {
            text = (text ?? "").Trim();
            for (int i = 0; i < PresetNames.Length; i++)
                if (string.Equals(text, PresetNames[i], StringComparison.OrdinalIgnoreCase))
                    return i == SmoothPreset ? smooth : new BrushFalloff((Vector2[])PresetPoints[i].Clone(), i);
            string[] parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts.Length > MaxPoints) return smooth;
            var points = new Vector2[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string[] pair = parts[i].Split(':');
                float x, y;
                if (pair.Length != 2 || !float.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                    !float.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
                    !(x >= 0f && x <= 1f && y >= 0f && y <= 1f) || (i > 0 && x - points[i - 1].x < MinimumGap * .9f)) return smooth;
                points[i] = new Vector2(x, y);
            }
            if (points[0].x != 0f || points[parts.Length - 1] != new Vector2(1, 0)) return smooth;
            return new BrushFalloff(points, -1);
        }
    }
}
