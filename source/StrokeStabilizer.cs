using System;
using System.Diagnostics;
using UnityEngine;

namespace ClothingFitPreview
{
    // The pointer and pressure share a clock, even when Unity sends several
    // events per frame. No sample queue or per-stroke allocations.
    internal struct StrokeStabilizer
    {
        private Vector3 previous, filtered;
        private double time;
        internal float Pressure { get { return filtered.z; } }
        internal static double Now { get { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; } }

        internal void Begin(Vector2 point, float pressure, double now)
        {
            previous = filtered = new Vector3(point.x, point.y, pressure);
            time = now;
        }

        internal Vector2 Follow(Vector2 point, float pressure, int strength, double now)
        {
            Vector3 input = new Vector3(point.x, point.y, pressure);
            double elapsed = Math.Max(0, now - time);
            time = now;
            if (strength <= 0) filtered = input;
            else if (elapsed > 0)
            {
                // Exact first-order response to linear motion between samples.
                // At 45%, steady motion trails by ~20 ms, close to the former
                // 45% per event at 60 Hz. At 100% the delay is 100 ms.
                double ratio = elapsed / (.00001 * strength * strength);
                double blend = 1 - Math.Exp(-ratio);
                filtered += (previous - filtered) * (float)blend +
                    (input - previous) * (float)(1 - blend / ratio);
            }
            previous = input;
            return new Vector2(filtered.x, filtered.y);
        }
    }
}
