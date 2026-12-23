using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class TexturePaintWrapMetric
    {
        // Interpolating distances directly erases the centre of a brush that
        // sits inside a coarse triangle. Squared-distance interpolation with
        // this edge correction is exact for a flat triangle, including the
        // seed. Shared edges give the same value from either incident face.
        // Curved-surface vertex arrivals are approximate; straight-line world
        // distance remains a necessary lower bound on any surface journey.
        internal static float DistanceSquared(float u, float v, float w,
            Vector3 squaredArrivals, Vector3 squaredEdges, float worldSquared)
        {
            float value=u*squaredArrivals.x+v*squaredArrivals.y+w*squaredArrivals.z
                -u*v*squaredEdges.x-v*w*squaredEdges.y-w*u*squaredEdges.z;
            // The nearly equal terms cancel at the seed. Account only for
            // active terms so both sides of a shared edge use the same bound.
            // Without this, floating-point residue can erase a tiny brush's
            // centre on a large triangle. Real travel above that uncertainty
            // still contributes to the distance gate.
            float roundoff=2e-6f*(Math.Abs(u*squaredArrivals.x)+Math.Abs(v*squaredArrivals.y)+Math.Abs(w*squaredArrivals.z)
                +Math.Abs(u*v*squaredEdges.x)+Math.Abs(v*w*squaredEdges.y)+Math.Abs(w*u*squaredEdges.z));
            if(value-worldSquared<=roundoff)return worldSquared;
            return Math.Max(worldSquared,Math.Max(0,value));
        }

        // Flexible charts stay injective by centering and rotating one disk,
        // then continuously widening its outline into the brush square.
        internal static Vector2 TransformChart(Vector2 raw, TexturePaintWrapMode mode,
            Vector2 center, Vector2 rotation, float radius)
        {
            if (mode != TexturePaintWrapMode.FlexibleImage) return raw;
            Vector2 z = raw / radius, n = z - center;
            float dr = 1 - Vector2.Dot(center, z), di = center.y * z.x - center.x * z.y;
            float denominator = Math.Max(1e-12f, dr * dr + di * di);
            Vector2 f = new Vector2(n.x * dr + n.y * di, n.y * dr - n.x * di) / denominator;
            f = new Vector2(f.x * rotation.x - f.y * rotation.y, f.x * rotation.y + f.y * rotation.x);
            float major = Math.Max(Math.Abs(f.x), Math.Abs(f.y));
            return major > 1e-12f ? f * (f.magnitude / major * radius) : Vector2.zero;
        }

        // Unity's Vector2.normalized drops small nonzero directions. Flexible
        // charts can have small differentials, so match the shader explicitly.
        internal static Vector2 NormalizeChartDirection(Vector2 value,Vector2 fallback)
        {
            float length=value.magnitude;
            return length>1e-12f?value/length:fallback;
        }

        internal static Vector2 TransformDifferential(Vector2 raw, Vector2 step,
            TexturePaintWrapMode mode, Vector2 center, Vector2 rotation, float radius)
        {
            return TransformChart(raw + step * .5f, mode, center, rotation, radius)
                - TransformChart(raw - step * .5f, mode, center, rotation, radius);
        }

        // The round height profile follows distance on the surface too. Using
        // dummy artwork coordinates here would leave relief flat in recovered
        // regions or point its slopes in unrelated directions.
        internal static Vector2 RoundHeightGradient(float u, float v, float w,
            Vector3 arrivals, Vector3 edges, Vector3 delta, Vector3 ab, Vector3 ac,
            Vector3 worldX, Vector3 worldY, float radius, float softness, bool rounded)
        {
            return new Vector2(RoundDirectionalGradient(u,v,w,arrivals,edges,delta,ab,ac,worldX,radius,softness,rounded),
                RoundDirectionalGradient(u,v,w,arrivals,edges,delta,ab,ac,worldY,radius,softness,rounded));
        }
        private static float RoundDirectionalGradient(float u, float v, float w,
            Vector3 arrivals, Vector3 edges, Vector3 delta, Vector3 ab, Vector3 ac,
            Vector3 direction, float radius, float softness, bool rounded)
        {
            float length=direction.magnitude;
            float aa=Vector3.Dot(ab,ab), bb=Vector3.Dot(ab,ac), cc=Vector3.Dot(ac,ac), determinant=aa*cc-bb*bb;
            if(length<1e-12f || Math.Abs(determinant)<1e-20f)return 0;
            Vector3 step=direction*(radius*.01f/length);
            float ad=Vector3.Dot(step,ab), cd=Vector3.Dot(step,ac);
            float dv=(ad*cc-cd*bb)/determinant, dw=(cd*aa-ad*bb)/determinant, du=-dv-dw;
            float positive=DistanceSquared(u+du,v+dv,w+dw,arrivals,edges,(delta+step).sqrMagnitude);
            float negative=DistanceSquared(u-du,v-dv,w-dw,arrivals,edges,(delta-step).sqrMagnitude);
            return (RoundHeight(Mathf.Sqrt(positive)/radius,softness,rounded)-RoundHeight(Mathf.Sqrt(negative)/radius,softness,rounded))/.02f;
        }
        private static float RoundHeight(float distance,float softness,bool rounded)
        {
            if(distance>=1)return 0;
            if(rounded)return Mathf.Sqrt(Math.Max(0,1-distance*distance));
            float soft=Math.Max(.02f,softness), t=Mathf.Clamp01((distance-(1-soft))/soft);
            if(softness>.001f && BrushFalloff.Custom)return BrushFalloff.Weight(t); // By Claude (0.50.277)
            return 1-t*t*(3-2*t);
        }
    }
}
