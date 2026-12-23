using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal struct FineRoundCoverage
    {
        private Vector2 baryX, baryY;
        private Vector3 worldX, worldY, normal, arrivals, edges;
        private float radius, softness, span, reach, areaWeight;
        private bool wrap;

        internal bool Configure(Vector3 ab, Vector3 ac, Vector2 uvAb, Vector2 uvAc, float det,
            int width, int height, float radius, float softness, Vector3 normal, bool wrap,
            Vector3 squaredArrivals, Vector3 squaredEdges)
        {
            baryX = new Vector2(uvAc.y, -uvAb.y) / (det * width);
            baryY = new Vector2(-uvAc.x, uvAb.x) / (det * height);
            worldX = ab * baryX.x + ac * baryX.y;
            worldY = ab * baryY.x + ac * baryY.y;
            float x = worldX.magnitude, y = worldY.magnitude;
            span = Math.Max(x, y);
            if (!(span > radius)) return false;

            this.radius = radius; this.softness = softness; this.normal = normal; this.wrap = wrap;
            arrivals = squaredArrivals; edges = squaredEdges;
            reach = radius + .5f * (x + y);
            // A disc smaller than a sampling cell may miss all sample points.
            // Its area in this texel bounds the small fallback contribution.
            float texelArea = Vector3.Cross(worldX, worldY).magnitude;
            areaWeight = Math.Min(1f / 16f, Mathf.PI * radius * radius / Math.Max(texelArea, 1e-20f));
            return true;
        }

        internal float At(float v, float w, Vector3 delta, Vector2 brushOffset, out float limit)
        {
            limit = 0f;
            if (delta.sqrMagnitude > reach * reach) return 0f;
            float coverage = 0;
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                {
                    float distance;
                    coverage += Weight(v, w, delta, x * .25f - .375f, y * .25f - .375f, out distance);
                }
            coverage *= 1f / 16f;
            if (coverage == 0f)
            {
                float distance;
                float weight = Weight(v, w, delta, Mathf.Clamp(brushOffset.x, -.5f, .5f),
                    Mathf.Clamp(brushOffset.y, -.5f, .5f), out distance);
                coverage = areaWeight * weight * Mathf.Clamp01(1f - distance);
            }
            // Convert a single dab's area to a bound for overlapping dabs
            // sweeping through the texel. Dense sampling cannot make a
            // coarse edge fully opaque just by repeatedly touching it.
            limit = Mathf.Clamp01(coverage * Math.Max(1f, span / (2f * radius)));
            return coverage;
        }

        private float Weight(float v, float w, Vector3 delta, float x, float y, out float distance)
        {
            v += baryX.x * x + baryY.x * y;
            w += baryX.y * x + baryY.y * y;
            float u = 1 - v - w;
            distance = 1f;
            if (u < -.00001f || v < -.00001f || w < -.00001f) return 0f;
            Vector3 point = delta + worldX * x + worldY * y;
            if (!wrap && Math.Abs(Vector3.Dot(point, normal)) > radius * .45f) return 0f;
            float squared = point.sqrMagnitude;
            if (wrap) squared = TexturePaintWrapMetric.DistanceSquared(u, v, w, arrivals, edges, squared);
            if (squared >= radius * radius) return 0f;
            distance = (float)Math.Sqrt(squared) / radius;
            if (softness <= .001f) return 1f;
            float t = Mathf.Clamp01((distance - (1f - softness)) / softness);
            if (BrushFalloff.Custom) return BrushFalloff.Weight(t); // By Claude (0.50.277)
            return 1f - (3f * t * t - 2f * t * t * t);
        }
    }
}
