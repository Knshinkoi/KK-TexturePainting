using System;
using System.Collections.Generic;
using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static readonly string[] FormMainMapSlots = { "_NormalMap", "_BumpMap", "_NormalTex" };
        private static readonly string[] FormDetailMapSlots = { "_NormalMapDetail", "_DetailNormalMap", "_DetailNormalTex", "_BumpMap2" };
        private static readonly string[] FormMainMapStrengths = { "_NormalMapStrength", "_NormalMapScale" };
        private static readonly string[] FormDetailMapStrengths = { "_NormalMapDetailStrength", "_NormalMapDetailScale" };

        // The capture belongs to one bake. Materials can use the same pixels
        // with different mappings and strengths, so share the image alone.
        private sealed class FormNormalCapture
        {
            internal readonly Dictionary<Texture, NormalMapInput> Assigned = new Dictionary<Texture, NormalMapInput>();
            internal readonly Dictionary<TexturePaintDocument, ImageData> Working = new Dictionary<TexturePaintDocument, ImageData>();
            internal bool Main, Detail;
            internal long Bytes;
        }

        private FormNormalSources CaptureFormNormalSources(BakePiece piece, MeshData mesh, Material material, bool main, bool detail,
            FormNormalCapture capture)
        {
            if (!material || mesh == null || mesh.UV0 == null || mesh.UV0.Length != piece.Positions.Length || mesh.Positions.Length != piece.Positions.Length ||
                mesh.Triangles.Length != piece.Triangles.Length) return null;
            string shader = material.shader ? material.shader.name : "";
            bool standard = shader == "Standard" || shader == "Standard (Specular setup)";
            var primary = main ? CaptureFormNormalMap(piece, mesh, material, FormMainMapSlots, false, standard, capture) : null;
            var fine = detail ? CaptureFormNormalMap(piece, mesh, material, FormDetailMapSlots, true, standard, capture) : null;
            return primary == null && fine == null ? null : new FormNormalSources(mesh, primary, fine);
        }

        private NormalMapInput CaptureFormNormalMap(BakePiece piece, MeshData mesh, Material material, string[] slots,
            bool detail, bool standard, FormNormalCapture capture, bool useMaterialStrength = true)
        {
            foreach (string property in slots)
            {
                if (!material.HasProperty(property)) continue;
                float strength = useMaterialStrength ? FormMapStrength(material, property, detail) : 1f;
                if (strength <= 0f) continue;
                Texture assigned = AssignedPaintTexture(material, property);
                var entry = ExistingMultiEntry(MultiDocumentKey(piece.Renderer, piece.Slot, property), assigned);
                if (entry == null && assigned) entry = SharedMaterialEntry(piece.Renderer, piece.Slot, material, property, assigned);
                TexturePaintDocument working = entry != null ? entry.Document : null;
                if (working == null && !assigned) continue;

                string mapping = property;
                int uvChannel = 0;
                if (standard && property == "_BumpMap" && material.HasProperty("_MainTex")) mapping = "_MainTex";
                if (standard && property == "_DetailNormalMap")
                {
                    if (material.HasProperty("_DetailAlbedoMap")) mapping = "_DetailAlbedoMap";
                    if (material.HasProperty("_UVSec") && material.GetFloat("_UVSec") > .5f &&
                        mesh.UV1 != null && mesh.UV1.Length == mesh.Positions.Length) uvChannel = 1;
                }
                Vector2 scale = material.GetTextureScale(mapping), offset = material.GetTextureOffset(mapping);
                if (!NormalMath.Finite(scale.x) || !NormalMath.Finite(scale.y) ||
                    !NormalMath.Finite(offset.x) || !NormalMath.Finite(offset.y))
                    throw new InvalidOperationException("The " + (detail ? "detail normal map" : "normal map") + " has invalid tiling or offset.");

                NormalMapInput input;
                if (working != null)
                {
                    input = new NormalMapInput { Image = CaptureWorkingFormMap(working, capture), Encoding = NormalEncoding.UnityRG };
                }
                else
                {
                    NormalMapInput cached;
                    if (!capture.Assigned.TryGetValue(assigned, out cached))
                    {
                        long imageBytes = (long)assigned.width * assigned.height * 4;
                        EnsureWorkspaceGrowth(capture.Bytes + imageBytes * 3);
                        cached = RuntimeCapture.ReadMap(material, property, NormalEncoding.Rgb, 0, 1f, false);
                        cached.Encoding = GuessFormNormalEncoding(assigned, cached.Image);
                        capture.Assigned.Add(assigned, cached);
                        capture.Bytes += imageBytes;
                    }
                    input = new NormalMapInput { Image = cached.Image, Encoding = cached.Encoding };
                }
                input.Scale = new V2(scale.x, scale.y);
                input.Offset = new V2(offset.x, offset.y);
                input.UvChannel = uvChannel;
                input.Repeat = !assigned || assigned.wrapMode == TextureWrapMode.Repeat;
                input.Strength = strength;
                return input;
            }
            return null;
        }

        private static float FormMapStrength(Material material, string property, bool detail)
        {
            string unity = property == "_BumpMap" ? "_BumpScale" : property == "_DetailNormalMap" ? "_DetailNormalMapScale" : null;
            if (unity != null && material.HasProperty(unity))
                return BoundedFormMapStrength(material.GetFloat(unity));
            foreach (string name in detail ? FormDetailMapStrengths : FormMainMapStrengths)
                if (material.HasProperty(name)) return BoundedFormMapStrength(material.GetFloat(name));
            return 1f;
        }

        private static float BoundedFormMapStrength(float value)
        {
            return NormalMath.Finite(value) ? Mathf.Clamp(value, 0f, 4f) : 1f;
        }

        private static NormalEncoding GuessFormNormalEncoding(Texture texture, ImageData image)
        {
            Texture2D packed = texture as Texture2D;
            if (packed && (packed.format == TextureFormat.BC5 || packed.format == TextureFormat.RG16 ||
                packed.format == TextureFormat.RGHalf || packed.format == TextureFormat.RGFloat))
                return NormalEncoding.UnityRG;

            byte[] pixels = image.RgbaBytes;
            int count = image.Width * image.Height, stride = Math.Max(1, count / 4096);
            int alphaPacked = 0, sampled = 0;
            for (int i = 0; i < count; i += stride)
            {
                int at = i * 4, red = pixels[at];
                if (pixels[at + 3] < 248 && (red >= 248 || red <= 8)) alphaPacked++;
                sampled++;
            }
            return alphaPacked * 4 >= sampled ? NormalEncoding.UnityAG : NormalEncoding.Rgb;
        }

        private ImageData CaptureWorkingFormMap(TexturePaintDocument working, FormNormalCapture capture)
        {
            ImageData image;
            if (capture.Working.TryGetValue(working, out image)) return image;

            long bytes = (long)working.Width * working.Height * 4;
            EnsureWorkspaceGrowth(capture.Bytes + bytes);
            working.EndStroke();
            working.RecomposeDirty();
            byte[] pixels = (byte[])working.Composite.Clone();
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var decode = new byte[256];
            for (int i = 0; i < decode.Length; i++)
            {
                float value = i / 255f;
                decode[i] = (byte)Mathf.RoundToInt(255f * (linear ?
                    (value <= .04045f ? value / 12.92f : Mathf.Pow((value + .055f) / 1.055f, 2.4f)) : value));
            }
            // The editor writes X into alpha with white red. A working texture
            // can also contain untouched RGB source pixels with opaque alpha.
            // Unity's RG-or-AG unpacking reads red multiplied by alpha.
            for (int at = 0; at < pixels.Length; at += 4)
            {
                pixels[at] = (byte)((decode[pixels[at]] * pixels[at + 3] + 127) / 255);
                pixels[at + 1] = decode[pixels[at + 1]];
            }
            image = new ImageData { Width = working.Width, Height = working.Height, RgbaBytes = pixels };
            capture.Working.Add(working, image);
            capture.Bytes += bytes;
            return image;
        }

        // Managed snapshots only. Both maps use the posed UV0 tangent frame,
        // even when the material samples detail colors in a secondary UV set.
        private sealed class FormNormalSources
        {
            private readonly MeshData mesh;
            private readonly NormalMapInput main, detail;

            internal FormNormalSources(MeshData mesh, NormalMapInput main, NormalMapInput detail)
            {
                this.mesh = mesh;
                this.main = main;
                this.detail = detail;
            }

            private struct FaceFrame
            {
                internal V3 Normal, Du, Dv;
                internal bool HasVertexTangents;
            }

            internal AmbientOcclusionBake.TexelSample Sampler(Vector3 light, Func<bool> cancel)
            {
                Vector3 aim = light.normalized;
                NormalDelta delta = DeltaSampler(cancel);
                return delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    return Mathf.Clamp01((-Vector3.Dot(delta(face, a, b, c, weights), aim) - .006f) * 3.5f);
                };
            }

            internal delegate Vector3 NormalDelta(int face, int a, int b, int c, Vector3 weights);

            internal NormalDelta DeltaSampler(Func<bool> cancel)
            {
                FaceFrame[] faces = CaptureFrames(cancel);
                V2[] mainUv = main == null || main.UvChannel == 0 ? mesh.UV0 : mesh.UV1;
                V2[] detailUv = detail == null || detail.UvChannel == 0 ? mesh.UV0 : mesh.UV1;
                return delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    FaceFrame frame = faces[face];
                    V3 n = mesh.Normals != null && mesh.Normals.Length == mesh.Positions.Length ?
                        Interpolate(mesh.Normals, a, b, c, weights).Normalized : frame.Normal;
                    if (n.LengthSquared < 1e-8f) n = frame.Normal;
                    float hand = frame.HasVertexTangents ?
                        mesh.Handedness[a] * weights.x + mesh.Handedness[b] * weights.y + mesh.Handedness[c] * weights.z : 0f;
                    V3 t = Math.Abs(hand) > 1e-5f ? Interpolate(mesh.Tangents, a, b, c, weights) : frame.Du;
                    t = (t - n * V3.Dot(t, n)).Normalized;
                    if (t.LengthSquared < 1e-8f)
                    {
                        t = (frame.Du - n * V3.Dot(frame.Du, n)).Normalized;
                        if (t.LengthSquared < 1e-8f) return Vector3.zero;
                        hand = 0f;
                    }
                    V3 bitangent = V3.Cross(n, t);
                    if (Math.Abs(hand) <= 1e-5f) hand = V3.Dot(bitangent, frame.Dv);

                    V3 mapped = MappedNormal(mainUv, detailUv, a, b, c, weights);

                    V3 delta = n * (mapped.Z - 1f) + t * mapped.X + bitangent * (mapped.Y * (hand < 0f ? -1f : 1f));
                    return new Vector3(delta.X, delta.Y, delta.Z);
                };
            }

            private V3 MappedNormal(V2[] mainUv, V2[] detailUv, int a, int b, int c, Vector3 weights)
            {
                if (main == null) return NormalMath.Sample(detail, Interpolate(detailUv, a, b, c, weights));
                V3 primary = NormalMath.Sample(main, Interpolate(mainUv, a, b, c, weights));
                return detail == null ? primary : NormalMath.Blend(primary, NormalMath.Sample(detail, Interpolate(detailUv, a, b, c, weights)));
            }

            internal long CreaseFilterBytes
            {
                get
                {
                    int count = (main == null ? 0 : 1) + (detail == null ? 0 : 1);
                    return CreaseNormalFilter.WorkspaceBytes(main) + CreaseNormalFilter.WorkspaceBytes(detail) +
                        (long)(mesh.Triangles.Length / 3) * count * 20;
                }
            }

            private delegate V3 CreaseNormalSample(int face, int a, int b, int c, Vector3 weights);

            private CreaseNormalSample FilteredCreaseMap(NormalMapInput map, V2[] uv, CreaseTriangle[] triangles, float radius, Func<bool> cancel)
            {
                var footprints = new CreaseNormalFilter.Footprint[triangles.Length];
                int highest = 0;
                for (int face = 0; face < triangles.Length; face++)
                {
                    if ((face & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    CreaseTriangle tri = triangles[face];
                    if (tri.Step <= 0f) continue;
                    int at = face * 3, a = mesh.Triangles[at], b = mesh.Triangles[at + 1], c = mesh.Triangles[at + 2];
                    var footprint = CreaseNormalFilter.Measure(map, uv[b] - uv[a], uv[c] - uv[a], tri.GradientB, tri.GradientC, radius);
                    footprints[face] = footprint;
                    highest = Math.Max(highest, footprint.Lower + (footprint.Blend > 0f ? 1 : 0));
                }
                var filter = new CreaseNormalFilter(map, highest, cancel);
                return delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    return filter.Sample(Interpolate(uv, a, b, c, weights), footprints[face]);
                };
            }

            internal AmbientOcclusionBake.TexelSample CreaseSampler(CreaseTriangle[] triangles, float radius, float filterRadius, Func<bool> cancel)
            {
                FaceFrame[] frames = CaptureFrames(cancel);
                var gradientB = new Vector2[frames.Length];
                var gradientC = new Vector2[frames.Length];
                for (int face = 0; face < frames.Length; face++)
                {
                    if ((face & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    CreaseTriangle tri = triangles[face];
                    if (tri.Step <= 0f) continue;
                    FaceFrame f = frames[face];
                    f.Normal = f.Normal * tri.Facing;
                    V3 t = f.Du;
                    float hand = 0f;
                    if (f.HasVertexTangents)
                    {
                        int at = face * 3, a = mesh.Triangles[at], b = mesh.Triangles[at + 1], c = mesh.Triangles[at + 2];
                        t = mesh.Tangents[a] + mesh.Tangents[b] + mesh.Tangents[c];
                        hand = mesh.Handedness[a] + mesh.Handedness[b] + mesh.Handedness[c];
                    }
                    t = (t - f.Normal * V3.Dot(t, f.Normal)).Normalized;
                    V3 bitangent = V3.Cross(f.Normal, t);
                    if (hand == 0f) hand = V3.Dot(bitangent, f.Dv);
                    if (hand < 0f) bitangent = bitangent * -1f;
                    var tx = new Vector3(t.X, t.Y, t.Z);
                    var ty = new Vector3(bitangent.X, bitangent.Y, bitangent.Z);
                    float factor = -radius / tri.Step;
                    gradientB[face] = factor * new Vector2(Vector3.Dot(tx, tri.GradientB), Vector3.Dot(ty, tri.GradientB));
                    gradientC[face] = factor * new Vector2(Vector3.Dot(tx, tri.GradientC), Vector3.Dot(ty, tri.GradientC));
                }
                V2[] mainUv = main == null || main.UvChannel == 0 ? mesh.UV0 : mesh.UV1;
                V2[] detailUv = detail == null || detail.UvChannel == 0 ? mesh.UV0 : mesh.UV1;
                CreaseNormalSample sample = delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    return MappedNormal(mainUv, detailUv, a, b, c, weights);
                };
                if (filterRadius > 0f)
                {
                    var primary = main == null ? null : FilteredCreaseMap(main, mainUv, triangles, filterRadius, cancel);
                    var fine = detail == null ? null : FilteredCreaseMap(detail, detailUv, triangles, filterRadius, cancel);
                    sample = primary ?? fine;
                    if (primary != null && fine != null)
                        sample = delegate(int face, int a, int b, int c, Vector3 weights)
                        {
                            return NormalMath.Blend(primary(face, a, b, c, weights), fine(face, a, b, c, weights));
                        };
                }
                return delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    // Center three probes around the texel, pulling the footprint
                    // inside this triangle at its edges to avoid sampling another UV island.
                    float step = triangles[face].Step;
                    if (step <= 0f) return 0f;
                    float inset = step / 3f;
                    Vector3 baseWeights = new Vector3(Mathf.Max(0, weights.x - inset), Mathf.Max(0, weights.y - inset), Mathf.Max(0, weights.z - inset));
                    baseWeights *= (1f - step) / (baseWeights.x + baseWeights.y + baseWeights.z);
                    V3 left = sample(face, a, b, c, new Vector3(baseWeights.x + step, baseWeights.y, baseWeights.z));
                    V3 db = sample(face, a, b, c, new Vector3(baseWeights.x, baseWeights.y + step, baseWeights.z)) - left;
                    V3 dc = sample(face, a, b, c, new Vector3(baseWeights.x, baseWeights.y, baseWeights.z + step)) - left;
                    return db.X * gradientB[face].x + db.Y * gradientB[face].y + dc.X * gradientC[face].x + dc.Y * gradientC[face].y;
                };
            }

            private FaceFrame[] CaptureFrames(Func<bool> cancel)
            {
                var frames = new FaceFrame[mesh.Triangles.Length / 3];
                bool tangentArray = mesh.Tangents != null && mesh.Handedness != null &&
                    mesh.Tangents.Length == mesh.Positions.Length && mesh.Handedness.Length == mesh.Positions.Length;
                for (int face = 0; face < frames.Length; face++)
                {
                    if ((face & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    int at = face * 3, a = mesh.Triangles[at], b = mesh.Triangles[at + 1], c = mesh.Triangles[at + 2];
                    V3 ab = mesh.Positions[b] - mesh.Positions[a], ac = mesh.Positions[c] - mesh.Positions[a];
                    V2 buv = mesh.UV0[b] - mesh.UV0[a], cuv = mesh.UV0[c] - mesh.UV0[a];
                    float determinant = buv.X * cuv.Y - buv.Y * cuv.X;
                    frames[face].Normal = V3.Cross(ab, ac).Normalized;
                    frames[face].HasVertexTangents = tangentArray && mesh.Handedness[a] != 0f &&
                        mesh.Handedness[b] != 0f && mesh.Handedness[c] != 0f;
                    if (Math.Abs(determinant) > 1e-12f)
                    {
                        frames[face].Du = ((ab * cuv.Y - ac * buv.Y) / determinant).Normalized;
                        frames[face].Dv = ((ac * buv.X - ab * cuv.X) / determinant).Normalized;
                    }
                }
                return frames;
            }

            private static V3 Interpolate(V3[] values, int a, int b, int c, Vector3 weights)
            { return values[a] * weights.x + values[b] * weights.y + values[c] * weights.z; }

            private static V2 Interpolate(V2[] values, int a, int b, int c, Vector3 weights)
            { return values[a] * weights.x + values[b] * weights.y + values[c] * weights.z; }
        }
    }
}
