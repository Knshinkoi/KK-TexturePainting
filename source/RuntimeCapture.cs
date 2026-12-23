using System;
using System.Collections.Generic;
using UnityEngine;

namespace BodyNormalBaker
{
    // Call only on Unity's main thread. Returned arrays belong to the baker and
    // retain no live renderer, texture, material or mesh references.
    internal static class RuntimeCapture
    {
        private const int MaximumVertices = 500000;
        private const int MaximumTextureDimension = 4096;

        internal static MeshData CaptureMesh(Renderer renderer, int materialSlot)
        {
            if (!renderer) throw new InvalidOperationException("The selected renderer is no longer available.");
            SkinnedMeshRenderer skin = renderer as SkinnedMeshRenderer;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Mesh source = skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
            if (!source) throw new InvalidOperationException("The selected renderer has no readable mesh.");
            int submesh = ClothingFitPreview.PaintingMeshIdentity.SubmeshForMaterial(source, materialSlot);
            if (submesh < 0 || materialSlot >= renderer.sharedMaterials.Length)
                throw new InvalidOperationException("Choose an existing material slot with mesh faces.");
            if (source.vertexCount == 0 || source.vertexCount > MaximumVertices)
                throw new InvalidOperationException("This prototype accepts meshes with 1 to 500,000 vertices.");
            if (source.GetTopology(submesh) != MeshTopology.Triangles)
                throw new InvalidOperationException("The selected material slot does not use triangular faces.");

            Mesh temporary = null;
            try
            {
                Mesh snapshot = source;
                Matrix4x4 effective;
                if (skin)
                {
                    Vector3 scale = renderer.transform.lossyScale;
                    if (!Finite(scale) || Math.Abs(scale.x) < 1e-8f || Math.Abs(scale.y) < 1e-8f || Math.Abs(scale.z) < 1e-8f)
                        throw new InvalidOperationException("The selected skinned renderer has zero or invalid scale.");
                    temporary = new Mesh();
                    temporary.name = "Body Normal Baker private posed snapshot";
                    temporary.hideFlags = HideFlags.HideAndDontSave;
                    skin.BakeMesh(temporary);
                    snapshot = temporary;
                    // Unity 5.6 BakeMesh already includes hierarchy scale/shear.
                    // Reapply rotation/translation only, matching Clothing Fit's
                    // verified Fitter.BakeWorld. localToWorld / lossyScale leaves
                    // shear behind and distorts converted clothing accessories.
                    effective = Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one);
                }
                else effective = renderer.transform.localToWorldMatrix;

                RequireFinite(effective);
                float determinant = effective.determinant;
                if (!Finite(determinant) || Math.Abs(determinant) < 1e-12f)
                    throw new InvalidOperationException("The selected mesh has a non-invertible transform.");
                Matrix4x4 normalMatrix = effective.inverse.transpose;
                Vector3[] positions = snapshot.vertices;
                Vector3[] normals = snapshot.normals;
                Vector4[] tangents = snapshot.tangents;
                Vector2[] uv0 = snapshot.uv;
                Vector2[] uv1 = snapshot.uv2;
                int[] triangles = snapshot.GetTriangles(submesh);
                int count = positions.Length;
                if (count != source.vertexCount || uv0.Length != count)
                    throw new InvalidOperationException("The mesh must have matching positions and primary UVs. No live mesh data was changed.");
                // Unity returns private copies of these arrays. Keep indices unchanged,
                // including faces that collapse in one expression and reopen in another.
                if (normals.Length != count) normals = new Vector3[count];
                if (triangles.Length == 0 || triangles.Length % 3 != 0)
                    throw new InvalidOperationException("The selected material has no valid triangle faces.");
                for (int i = 0; i < triangles.Length; i++)
                    if (triangles[i] < 0 || triangles[i] >= count)
                        throw new InvalidOperationException("The selected mesh contains an invalid triangle index.");
                bool hasTangents = tangents.Length == count;
                bool hasUv1 = uv1.Length == count;
                MeshData result = new MeshData
                {
                    Positions = new V3[count], Normals = new V3[count],
                    // Empty tangent arrays explicitly request the kernel's
                    // geometry/UV-derived fallback; do not invent shading data.
                    Tangents = hasTangents ? new V3[count] : new V3[0],
                    Handedness = hasTangents ? new float[count] : new float[0],
                    UV0 = new V2[count], UV1 = hasUv1 ? new V2[count] : new V2[0],
                    Triangles = triangles
                };
                float parity = determinant < 0 ? -1 : 1;
                bool[] used = null;
                bool repair = false;
                for (int i = 0; i < count; i++)
                {
                    Vector3 p = effective.MultiplyPoint3x4(positions[i]);
                    Vector3 n = normalMatrix.MultiplyVector(normals[i]);
                    if (!Finite(p) || !Finite(uv0[i]) || (hasUv1 && !Finite(uv1[i])))
                    {
                        if (used == null)
                        {
                            used = new bool[count];
                            foreach (int vertex in triangles) used[vertex] = true;
                        }
                        if (used[i])
                        {
                            string what = !Finite(p) ? "position" : !Finite(uv0[i]) ? "primary UV" : "secondary UV";
                            throw new InvalidOperationException(renderer.name + " has an invalid " + what +
                                " at vertex " + i + " on the selected material. Check the current pose or blendshapes.");
                        }
                        // Keep unused data finite for bounds and GPU buffers. Do not invent
                        // coordinates for any vertex belonging to the selected material.
                        if (!Finite(p)) p = effective.MultiplyPoint3x4(positions[triangles[0]]);
                        if (!Finite(uv0[i])) uv0[i] = Vector2.zero;
                        if (hasUv1 && !Finite(uv1[i])) uv1[i] = Vector2.zero;
                    }
                    float lengthSquared = n.sqrMagnitude;
                    if (!Finite(lengthSquared) || lengthSquared < 1e-12f)
                    {
                        repair = true;
                        n = Vector3.zero;
                    }
                    else n /= Mathf.Sqrt(lengthSquared);
                    positions[i] = p;
                    normals[i] = n;
                    result.Positions[i] = Convert(p);
                    result.Normals[i] = Convert(n);
                    result.UV0[i] = new V2(uv0[i].x, uv0[i].y);
                    if (hasUv1)
                    {
                        result.UV1[i] = new V2(uv1[i].x, uv1[i].y);
                    }
                    if (hasTangents && n != Vector3.zero)
                    {
                        Vector4 original = tangents[i];
                        Vector3 t = effective.MultiplyVector(new Vector3(original.x, original.y, original.z));
                        t -= n * Vector3.Dot(n, t);
                        // Zero/invalid tangents cannot represent the material's
                        // frame. Let the kernel derive a frame for that face.
                        if (Finite(t) && Finite(original.w) && t.sqrMagnitude > 1e-12f && Math.Abs(original.w) > 1e-6f)
                        {
                            t.Normalize();
                            result.Tangents[i] = Convert(t);
                            result.Handedness[i] = (original.w < 0 ? -1 : 1) * parity;
                        }
                    }
                }
                CheckFacesAndRepairNormals(source, positions, normals, triangles, normalMatrix, parity, repair, result);
                return result;
            }
            finally { if (temporary) UnityEngine.Object.Destroy(temporary); }
        }

        // A zero normal can be produced by a blendshape at exactly 100%. Rebuild
        // only missing directions from the posed faces in this material. The CPU
        // and GPU painters already reject zero-area faces by their Gram determinant.
        private static void CheckFacesAndRepairNormals(Mesh source, Vector3[] points, Vector3[] normals,
            int[] triangles, Matrix4x4 normalMatrix, float parity, bool repair, MeshData result)
        {
            Vector3[] sums = repair ? new Vector3[points.Length] : null;
            Vector3[] largest = repair ? new Vector3[points.Length] : null;
            bool usable = false;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i+1], c = triangles[i+2];
                Vector3 face = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                if (!Finite(face) || (face.x == 0 && face.y == 0 && face.z == 0)) continue;
                if (!repair) return;
                usable = true;
                face *= parity;
                // Keep custom shading orientation when the material uses inverted normals.
                if (Vector3.Dot(face, normals[a] + normals[b] + normals[c]) < 0) face = -face;
                for (int j = i; j < i+3; ++j)
                {
                    int v = triangles[j];
                    if (normals[v] != Vector3.zero) continue;
                    sums[v] += face;
                    if (face.sqrMagnitude > largest[v].sqrMagnitude) largest[v] = face;
                }
            }
            if (!usable) throw new InvalidOperationException("The selected material has no surface left in this pose. Check the blendshapes or choose another mesh.");
            Vector3[] original = null;
            for (int i = 0; i < points.Length; ++i)
            {
                if (normals[i] != Vector3.zero) continue;
                Vector3 n = ClothingFitPreview.TexturePaintGeometryNormals.Unit(sums[i]);
                if (n == Vector3.zero)
                {
                    if (original == null) original = source.normals;
                    if (i < original.Length) n = ClothingFitPreview.TexturePaintGeometryNormals.Unit(normalMatrix.MultiplyVector(original[i]));
                    if (n == Vector3.zero) n = ClothingFitPreview.TexturePaintGeometryNormals.Unit(largest[i]);
                }
                // An unreferenced point or a point only on collapsed faces cannot
                // receive paint. Keep its slot valid until the next pose capture.
                result.Normals[i] = Convert(n == Vector3.zero ? Vector3.forward : n);
            }
        }

        internal static NormalMapInput ReadMap(Material material, string property, NormalEncoding encoding, int uvChannel, float strength, bool flipGreen)
        {
            if (!material) throw new InvalidOperationException("The body material is no longer available.");
            property = (property ?? "").Trim();
            if (property.Length == 0 || !material.HasProperty(property))
                throw new InvalidOperationException("The body material has no texture property named '" + property + "'. Choose or enter the texture property.");
            if (uvChannel != 0 && uvChannel != 1) throw new InvalidOperationException("Choose UV0 or UV1 for the source map.");
            if (!Finite(strength) || strength < 0 || strength > 4)
                throw new InvalidOperationException("Normal-map strength must be between 0 and 4.");
            Texture source;
            try { source = material.GetTexture(property); }
            catch (Exception) { throw new InvalidOperationException("'" + property + "' is not an accessible texture property."); }
            if (!source) throw new InvalidOperationException("No texture is assigned to '" + property + "'. Disable that layer or choose a populated property.");
            if (!(source is Texture2D) && !(source is RenderTexture))
                throw new InvalidOperationException("This prototype reads two-dimensional textures only.");
            if (source.width < 1 || source.height < 1 || source.width > MaximumTextureDimension || source.height > MaximumTextureDimension)
                throw new InvalidOperationException("Source textures must be 4096 x 4096 or smaller in this prototype.");
            if (source.wrapMode != TextureWrapMode.Repeat && source.wrapMode != TextureWrapMode.Clamp)
                throw new InvalidOperationException("This prototype supports Repeat and Clamp texture wrapping only.");
            Vector2 scale = material.GetTextureScale(property), offset = material.GetTextureOffset(property);
            if (!Finite(scale) || !Finite(offset)) throw new InvalidOperationException("The source texture has invalid tiling or offset.");

            RenderTexture previous = RenderTexture.active;
            bool previousSrgbWrite = GL.sRGBWrite;
            RenderTexture target = null;
            Texture2D readable = null;
            try
            {
                // A GPU copy handles non-readable imported/DXT5 textures. Keep
                // alpha (Unity's AG packing stores normal X there), disable
                // destination sRGB conversion, and read unlit linear samples.
                target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                GL.sRGBWrite = false;
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                readable = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
                readable.hideFlags = HideFlags.HideAndDontSave;
                readable.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
                readable.Apply(false, false);
                // Unity 5.6's non-generic GetRawTextureData returns an owned
                // managed byte[] copy. This private RGBA32 texture has no mip
                // levels, so layout is exactly bottom-row-first R,G,B,A bytes.
                // Keep it packed: two 4K maps cost 128 MB instead of 512 MB.
                byte[] values = readable.GetRawTextureData();
                if (values == null || values.Length != source.width * source.height * 4)
                    throw new InvalidOperationException("Unity returned an unexpected RGBA32 readback layout.");
                return new NormalMapInput
                {
                    Image = new ImageData { Width = source.width, Height = source.height, RgbaBytes = values },
                    Encoding = encoding, UvChannel = uvChannel, Strength = strength, FlipGreen = flipGreen,
                    Scale = new V2(scale.x, scale.y), Offset = new V2(offset.x, offset.y),
                    Repeat = source.wrapMode == TextureWrapMode.Repeat
                };
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = previousSrgbWrite;
                if (target) RenderTexture.ReleaseTemporary(target);
                if (readable) UnityEngine.Object.Destroy(readable);
            }
        }

        private static V3 Convert(Vector3 value) { return new V3(value.x, value.y, value.z); }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        private static bool Finite(Vector2 value) { return Finite(value.x) && Finite(value.y); }
        private static bool Finite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }
        private static void RequireFinite(Matrix4x4 matrix)
        {
            for (int i = 0; i < 16; i++)
                if (!Finite(matrix[i])) throw new InvalidOperationException("The selected renderer has an invalid transform.");
        }
    }
}
