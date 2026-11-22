using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class PatternBorder
    {
        // Equal offsets in surface distance prevent dense runs of texel
        // stairs from pulling the pattern toward either side of the edge.
        private static readonly float[] CutoutFilter = { .9330127f, .75f, .5f, .25f, .0669873f };

        private static BorderLine SmoothCutoutLine(BorderLine line, float width)
        {
            int count = line.Points.Count;
            float radius = Mathf.Min(.003f, width / 6f);
            if (count < 3 || radius < .0001f) return line;

            var distance = new float[count + (line.Closed ? 1 : 0)];
            for (int i = 1; i < distance.Length; i++)
                distance[i] = distance[i - 1] + (line.Points[i % count] - line.Points[i - 1]).magnitude;
            float total = distance[distance.Length - 1];
            if (total < radius * 2f) return line;

            float maxShift = Mathf.Min(.0006f, width * .04f);
            var smooth = new BorderLine { Closed = line.Closed, Rounded = line.Rounded, Cutout = true };
            for (int i = 0; i < count; i++)
            {
                Vector3 point = line.Points[i], inward = line.Inward[i];
                float center = distance[i];
                float reach = line.Closed ? radius : Mathf.Min(radius, Mathf.Min(center, total - center));
                if (reach >= .0001f)
                {
                    Vector3 left, right, leftInward, rightInward;
                    SampleCutout(line, distance, center - reach, out left, out leftInward);
                    SampleCutout(line, distance, center + reach, out right, out rightInward);
                    // Preserve a true corner seen over the full neighborhood.
                    if (Vector3.Dot((point - left).normalized, (right - point).normalized) >= .5f)
                    {
                        Vector3 filtered = point, filteredInward = inward;
                        float weight = 1f;
                        for (int tap = 0; tap < CutoutFilter.Length; tap++)
                        {
                            float offset = reach * (tap + 1) / (CutoutFilter.Length + 1);
                            SampleCutout(line, distance, center - offset, out left, out leftInward);
                            SampleCutout(line, distance, center + offset, out right, out rightInward);
                            float w = CutoutFilter[tap];
                            filtered += (left + right) * w;
                            filteredInward += (leftInward + rightInward) * w;
                            weight += 2f * w;
                        }
                        Vector3 shift = filtered / weight - point;
                        if (shift.sqrMagnitude > maxShift * maxShift) shift = shift.normalized * maxShift;
                        point += shift;
                        if (Vector3.Dot(filteredInward, inward) > 0f) inward = filteredInward.normalized;
                    }
                }
                smooth.Points.Add(point);
                smooth.Inward.Add(inward);
            }
            return smooth;
        }

        private static void SampleCutout(BorderLine line, float[] distance, float at, out Vector3 point, out Vector3 inward)
        {
            float total = distance[distance.Length - 1];
            if (at < 0f) at = line.Closed ? at + total : 0f;
            else if (at > total) at = line.Closed ? at - total : total;
            int index = Array.BinarySearch(distance, at);
            int count = line.Points.Count;
            if (index >= 0)
            {
                point = line.Points[index % count];
                inward = line.Inward[index % count];
                return;
            }
            int upper = ~index;
            int lower = upper - 1;
            float t = (at - distance[lower]) / (distance[upper] - distance[lower]);
            int next = upper % count;
            point = Vector3.Lerp(line.Points[lower], line.Points[next], t);
            inward = Vector3.Lerp(line.Inward[lower], line.Inward[next], t);
        }
    }
}
