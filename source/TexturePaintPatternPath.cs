using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal struct PatternMirrorPoint
    {
        internal Vector3 Position, Inward;
        internal int Receiver; // Zero is an unmatched point.
    }

    internal static class PatternPathMirror
    {
        internal static Vector3 ReflectInward(Vector3 inward, Vector3 planeNormal, Vector3 receivingNormal)
        {
            // Reflect the existing across-band direction. Recomputing a cross
            // product from the reflected tangent and normal would reverse it.
            Vector3 reflected = inward - 2f * Vector3.Dot(inward, planeNormal) * planeNormal;
            return (reflected - receivingNormal * Vector3.Dot(reflected, receivingNormal)).normalized;
        }

        internal static void AppendRuns(List<BorderLine> lines, IList<PatternMirrorPoint> points, bool closed, float maximumGap)
        {
            int count = points.Count;
            if (count < 2) return;
            float gapSquared = maximumGap * maximumGap;
            int start = 0;
            if (closed)
            {
                // Start after a gap so the visible run that crosses the first
                // point stays together, while the missing span stays open.
                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count;
                    if (Connected(points[i], points[next], gapSquared)) continue;
                    start = next;
                    closed = false;
                    break;
                }
            }

            BorderLine run = null;
            PatternMirrorPoint previous = default(PatternMirrorPoint);
            for (int i = 0; i < count; i++)
            {
                var point = points[(start + i) % count];
                if (run != null && !Connected(previous, point, gapSquared))
                {
                    if (run.Points.Count > 1) lines.Add(run);
                    run = null;
                }
                if (point.Receiver == 0) continue;
                if (run == null) run = new BorderLine { Receivers = new List<int>() };
                run.Points.Add(point.Position);
                run.Inward.Add(point.Inward);
                run.Receivers.Add(point.Receiver);
                previous = point;
            }
            if (run != null && run.Points.Count > 1)
            {
                run.Closed = closed && run.Points.Count >= 3;
                lines.Add(run);
            }
        }

        private static bool Connected(PatternMirrorPoint a, PatternMirrorPoint b, float gapSquared)
        {
            return a.Receiver != 0 && b.Receiver != 0 && (b.Position - a.Position).sqrMagnitude <= gapSquared;
        }
    }
}
