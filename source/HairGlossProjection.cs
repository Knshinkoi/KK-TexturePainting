using System;
using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class HairGlossProjection
    {
        // Vanilla Plus 1.7.2 uses the second UV set and moves the primary
        // gloss read with the camera and light before applying the texture ST.
        internal static V2 ProjectVertex(V2 uv, V3 point, V3 normal, V3 tangent, float handedness,
            V3 eye, V3 toLight, float height, bool invertHeight, bool front)
        {
            V3 view = (eye - point).Normalized;
            V3 bitangent = V3.Cross(normal, tangent).Normalized * handedness;
            float lambert = Math.Max(0f, Math.Min(1f, V3.Dot(toLight, normal)));
            float x = front ? .99f + .02f * lambert : .005f * lambert;
            float y = (height - 1f) * (invertHeight ? -1f : 1f) * V3.Dot(view, bitangent);
            return new V2(uv.X + x, uv.Y + y);
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private static int hairGlossLightFrame = -1;
        private static Vector3 hairGlossLight;

        private static void ApplyHairGlossPhase(MeshData data, Material material)
        {
            Camera view = Camera.main;
            if (!view || data.UV1 == null || data.UV1.Length != data.Positions.Length) return;

            bool front = material.shader.name.StartsWith("xukmi/HairFrontPlus", StringComparison.Ordinal);
            float height = material.HasProperty("_SpeclarHeight") ? material.GetFloat("_SpeclarHeight") : 1f;
            if (!NormalMath.Finite(height)) height = 1f;
            bool invert = material.HasProperty("_SpecularHeightInvert") && material.GetFloat("_SpecularHeightInvert") != 0f;
            Vector3 eyePoint = view.transform.position, light = HairGlossLightDirection(view);
            var eye = new V3(eyePoint.x, eyePoint.y, eyePoint.z);
            var towardLight = new V3(light.x, light.y, light.z);
            bool hasTangents = data.Tangents != null && data.Tangents.Length == data.Positions.Length &&
                data.Handedness != null && data.Handedness.Length == data.Positions.Length;
            for (int i = 0; i < data.UV1.Length; i++)
            {
                V3 tangent = hasTangents ? data.Tangents[i] : default(V3);
                float hand = hasTangents ? data.Handedness[i] : 0f;
                // Approximate the shader's per-fragment light phase with the
                // active directional light and the captured vertex normal.
                data.UV1[i] = HairGlossProjection.ProjectVertex(data.UV1[i], data.Positions[i], data.Normals[i],
                    tangent, hand, eye, towardLight, height, invert, front);
            }
        }

        private static Vector3 HairGlossLightDirection(Camera camera)
        {
            if (hairGlossLightFrame == Time.frameCount) return hairGlossLight;
            hairGlossLightFrame = Time.frameCount;
            Light sun = RenderSettings.sun;
            Light chosen = IsHairGlossDirectional(sun, camera) ? sun : null;
            if (!chosen)
            {
                float strongest = 0f;
                foreach (Light light in UnityEngine.Object.FindObjectsOfType<Light>())
                {
                    if (!IsHairGlossDirectional(light, camera)) continue;
                    Color color = light.color;
                    float strength = light.intensity * Mathf.Max(color.r, Mathf.Max(color.g, color.b));
                    if (strength <= strongest) continue;
                    strongest = strength;
                    chosen = light;
                }
            }
            hairGlossLight = chosen ? -chosen.transform.forward : Vector3.zero;
            return hairGlossLight;
        }

        private static bool IsHairGlossDirectional(Light light, Camera camera)
        {
            return light && light.type == LightType.Directional && light.enabled && light.gameObject.activeInHierarchy &&
                light.intensity > 0f && (light.cullingMask & camera.cullingMask) != 0;
        }
    }
}
