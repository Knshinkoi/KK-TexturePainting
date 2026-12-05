using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Only islands actually pointed at or selected get display geometry. Reuse
        // it across hover changes and update its vertices when the picking pose changes.
        private readonly Dictionary<int, UvIslandTint> uvIslandTints = new Dictionary<int, UvIslandTint>();
        private readonly Dictionary<int, int> uvTintRemap = new Dictionary<int, int>();
        private TextureUvIslands uvTintLayout;
        private Material uvIslandTintMaterial, uvIslandMaskMaterial;
        private readonly Dictionary<long, UvTintMask> uvTintMasks = new Dictionary<long, UvTintMask>();
        private readonly List<int> uvTintFacing = new List<int>();
        private bool uvIslandTintFailed;

        private sealed class UvIslandTint
        {
            internal UvEditPart Part;
            internal readonly List<UvTintChunk> Chunks = new List<UvTintChunk>();
            internal int LastPose = -1;
        }

        private sealed class UvTintMask
        {
            internal byte[] Coverage;
            internal float Threshold;
            internal Texture2D Texture;
        }

        private sealed partial class UvTintChunk
        {
            internal Mesh Mesh { get; private set; }
            internal readonly int Slot;
            private readonly int[] indices;
            private Vector2[] cutoutUv;
            private bool filtered, wasOrtho;
            private CullMode lastCull;
            private Vector3 lastEye;
            private readonly int[] source;
            private readonly Vector3[] vertices;

            internal UvTintChunk(int[] faces, int start, int count, int partOffset, Vector3[] pose,
                Dictionary<int, int> remap, int slotIndex)
            {
                remap.Clear();
                Slot = slotIndex;
                indices = new int[count];
                for (int i = 0; i < count; ++i)
                {
                    int vertex = faces[start + i] - partOffset;
                    int local;
                    if (!remap.TryGetValue(vertex, out local)) remap.Add(vertex, local = remap.Count);
                    indices[i] = local;
                }
                source = new int[remap.Count];
                foreach (var vertex in remap) source[vertex.Value] = vertex.Key;
                vertices = new Vector3[source.Length];
                InitializeMesh(pose);
            }

            private void InitializeMesh(Vector3[] pose)
            {
                var colors = new Color32[vertices.Length];
                for (int i = 0; i < colors.Length; ++i) colors[i] = new Color32(255, 255, 255, 255);
                Mesh = new Mesh { name = "UV island highlight", hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    Mesh.MarkDynamic();
                    UpdatePose(pose);
                    Mesh.colors32 = colors;
                    Mesh.triangles = indices;
                }
                catch { UnityEngine.Object.Destroy(Mesh); throw; }
            }

            internal void UpdatePose(Vector3[] pose)
            {
                if (samples == null)
                    for (int i = 0; i < source.Length; ++i) vertices[i] = pose[source[i]];
                else
                    for (int i = 0; i < samples.Length; ++i) vertices[i] = samples[i].Position(pose);
                Mesh.vertices = vertices;
                if (CheckerMaskMesh) CheckerMaskMesh.vertices = vertices;
            }

            internal void PrepareMask(PaintCutout cutout, CullMode cull, Camera camera, bool moved, List<int> facing)
            {
                if (cutout == null)
                {
                    if (filtered) Mesh.triangles = indices;
                    filtered = false;
                    return;
                }
                if (cutoutUv != cutout.UV)
                {
                    var uv = new Vector2[vertices.Length];
                    if (samples == null)
                        for (int i = 0; i < uv.Length; ++i) uv[i] = cutout.UV[source[i]];
                    else
                        for (int i = 0; i < uv.Length; ++i) uv[i] = samples[i].MaskUv(cutout.UV);
                    Mesh.uv = uv;
                    cutoutUv = cutout.UV;
                }
                PrepareFacing(cull, camera, moved, facing);
            }

            private void RestoreFacing()
            {
                Mesh.triangles = indices;
                if (CheckerMaskMesh) CheckerMaskMesh.triangles = indices;
            }

            internal void PrepareFacing(CullMode cull, Camera camera, bool moved, List<int> facing)
            {
                // UI/Default can sample the mask but draws both windings. Apply the
                // original material's face culling to that pass only.
                if (cull == CullMode.Off)
                {
                    if (filtered) RestoreFacing();
                    filtered = false;
                    return;
                }
                Vector3 eye = camera.orthographic ? -camera.transform.forward : camera.transform.position;
                if (filtered && !moved && cull == lastCull && camera.orthographic == wasOrtho && eye.Equals(lastEye)) return;
                facing.Clear();
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i+1], c = indices[i+2];
                    Vector3 normal = Vector3.Cross(vertices[b]-vertices[a], vertices[c]-vertices[a]);
                    bool front = Vector3.Dot(normal, camera.orthographic ? eye : eye-vertices[a]) > 0;
                    if ((cull == CullMode.Back) == front) { facing.Add(a); facing.Add(b); facing.Add(c); }
                }
                Mesh.SetTriangles(facing, 0);
                if (CheckerMaskMesh) CheckerMaskMesh.SetTriangles(facing, 0);
                filtered = true; lastCull = cull; wasOrtho = camera.orthographic; lastEye = eye;
            }
        }

        private Texture2D UvTintMaskTexture(Renderer renderer, int slotIndex, PaintCutout cutout)
        {
            long key = ((long)renderer.GetInstanceID() << 32) | (uint)slotIndex;
            UvTintMask mask;
            if (!uvTintMasks.TryGetValue(key, out mask)) uvTintMasks.Add(key, mask = new UvTintMask());
            if (!mask.Texture || mask.Texture.width != cutout.Width || mask.Texture.height != cutout.Height)
            {
                if (mask.Texture) UnityEngine.Object.Destroy(mask.Texture);
                mask.Texture = new Texture2D(cutout.Width, cutout.Height, TextureFormat.Alpha8, false, true);
                mask.Texture.hideFlags = HideFlags.HideAndDontSave;
                mask.Coverage = null;
            }
            if (mask.Coverage != cutout.Coverage || mask.Threshold != cutout.Threshold)
            {
                var alpha = new byte[cutout.Coverage.Length];
                float threshold = cutout.Threshold * 255f;
                for (int i = 0; i < alpha.Length; ++i) alpha[i] = cutout.Coverage[i] >= threshold ? (byte)255 : (byte)0;
                mask.Texture.LoadRawTextureData(alpha);
                mask.Texture.Apply(false, false);
                mask.Threshold = cutout.Threshold; mask.Coverage = cutout.Coverage;
            }
            mask.Texture.filterMode = cutout.PointFilter ? FilterMode.Point : FilterMode.Bilinear;
            mask.Texture.wrapMode = cutout.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            return mask.Texture;
        }

        private Material UvTintMaterial(Renderer renderer, int slotIndex, PaintCutout cutout, CullMode cull)
        {
            if (cutout == null)
            {
                uvIslandTintMaterial.SetInt("_Cull", (int)cull);
                return uvIslandTintMaterial;
            }
            if (!uvIslandMaskMaterial)
            {
                var shader = Shader.Find("UI/Default");
                if (!shader) throw new InvalidOperationException("The mask display shader is unavailable.");
                uvIslandMaskMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                uvIslandMaskMaterial.SetVector("_ClipRect", new Vector4(-32767, -32767, 32767, 32767));
                uvIslandMaskMaterial.SetFloat("unity_GUIZTestMode", (float)CompareFunction.LessEqual);
                uvIslandMaskMaterial.SetFloat("_ColorMask", 15);
                uvIslandMaskMaterial.SetVector("_TextureSampleAdd", new Vector4(1,1,1,0));
            }
            uvIslandMaskMaterial.SetTexture("_MainTex", UvTintMaskTexture(renderer, slotIndex, cutout));
            return uvIslandMaskMaterial;
        }

        private void BuildUvTintChunks(UvIslandTint tint, int island, Vector3[] pose)
        {
            var part = tint.Part;
            foreach (int slotIndex in part.Slots)
            {
                int[] faces = uvIslands.Faces[island];
                int offset = part.Offset;
                if (part.Slots.Count > 1)
                {
                    // An island may span slots with different transparency/culling.
                    var group = new List<int>();
                    int[] triangles = part.Mesh.GetTriangles(PaintingMeshIdentity.SubmeshForMaterial(part.Mesh, slotIndex));
                    for (int i = 0; i < triangles.Length; i += 3)
                        if (uvIslands.IslandOf[offset + triangles[i]] == island)
                        { group.Add(triangles[i]); group.Add(triangles[i+1]); group.Add(triangles[i+2]); }
                    faces = group.ToArray();
                    offset = 0;
                }
                // 60,000 indices per chunk also fit the KK player's 16-bit mesh limit.
                for (int start = 0; start < faces.Length; start += 60000)
                    tint.Chunks.Add(new UvTintChunk(faces, start, Math.Min(60000, faces.Length - start),
                        offset, pose, uvTintRemap, slotIndex));
            }
        }

        private void DrawUvModelIsland(Camera camera, int island, Color ink, Matrix4x4 offset)
        {
            if (island < 0 || island >= uvIslands.Faces.Length) return;
            UvIslandTint tint;
            if (!uvIslandTints.TryGetValue(island, out tint))
            {
                int first = uvIslands.Faces[island][0];
                // Combined layouts assign a separate vertex range to each renderer.
                var part = UvTintPart(first);
                if (part == null) return;
                tint = new UvIslandTint { Part = part };
                uvIslandTints.Add(island, tint);
            }
            if (tint == null) return;
            ink.a *= .45f;
            DrawUvTint(camera, tint, island, ink, offset);
        }

        // Whole-island selection and clipped overlap patches share the material,
        // transparency, skinning, culling and depth rules of the same model preview.
        private void DrawUvTint(Camera camera, UvIslandTint tint, int island, Color ink, Matrix4x4 offset)
        {
            var renderer = tint.Part.Renderer;
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) return;
            int revision;
            Vector3[] pose = UvModelWorldPositions(tint.Part, out revision);
            if (pose == null || pose.Length != tint.Part.Count) return;
            bool moved = tint.LastPose != revision;
            if (tint.Chunks.Count == 0 && island >= 0) BuildUvTintChunks(tint, island, pose);
            else if (moved) foreach (var chunk in tint.Chunks) chunk.UpdatePose(pose);
            tint.LastPose = revision;
            var materials = UvModelMaterials(renderer, tint.Part.Mesh);
            int lastSlot = -1;
            PaintCutout cutout = null;
            CullMode cull = CullMode.Back;
            bool draw = false;
            foreach (var chunk in tint.Chunks)
            {
                if (lastSlot != chunk.Slot)
                {
                    lastSlot = chunk.Slot;
                    Material source = lastSlot < materials.Length ? materials[lastSlot] : null;
                    if (!PaintSurfaceVisibility.DrawsPaintSurface(renderer, source)) { draw = false; continue; }
                    cutout = UvModelCutout(renderer, lastSlot, tint.Part.Mesh, source);
                    cull = UvModelCullMode(renderer, source);
                    Material display = UvTintMaterial(renderer, lastSlot, cutout, cull);
                    display.SetColor("_Color", ink);
                    draw = display.SetPass(0);
                }
                if (!draw) continue;
                chunk.PrepareMask(cutout, cull, camera, moved, uvTintFacing);
                Graphics.DrawMeshNow(chunk.Mesh, offset);
            }
        }

        private void RenderUvModelIslands(Camera camera)
        {
            if (disposed || !InProjectWork || !uvEditActive || !uvPickIsland || uvIslandTintFailed ||
                (uvIsland < 0 && uvModelHoverIsland < 0) || !camera || camera != Camera.main ||
                !CanEditTarget || !UvTargetCurrent() || originalShown) return;
            try
            {
                if (uvTintLayout != uvIslands) { ClearUvIslandTints(); uvTintLayout = uvIslands; }
                if (!uvIslandTintMaterial)
                {
                    var shader = Shader.Find("Hidden/Internal-Colored");
                    if (!shader) throw new InvalidOperationException("The model highlight shader is unavailable.");
                    uvIslandTintMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    uvIslandTintMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    uvIslandTintMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    uvIslandTintMaterial.SetInt("_Cull", (int)CullMode.Back);
                    uvIslandTintMaterial.SetInt("_ZWrite", 0);
                    uvIslandTintMaterial.SetInt("_ZTest", (int)CompareFunction.LessEqual);
                }
                // Lift the tint slightly so it remains visible on its own surface.
                // Geometry in front still wins the scene depth test.
                var offset = Matrix4x4.Translate(-camera.transform.forward * .00005f);
                GL.PushMatrix();
                try
                {
                    GL.LoadProjectionMatrix(camera.projectionMatrix);
                    GL.modelview = camera.worldToCameraMatrix;
                    DrawUvModelIsland(camera, uvIsland, uvHighlightColor, offset);
                    if (uvModelHoverIsland != uvIsland && (!uvSolo || uvIsland < 0))
                        DrawUvModelIsland(camera, uvModelHoverIsland, UvIslandHoverColor, offset);
                    DrawUvOverlapTints(camera, offset);
                }
                finally { GL.PopMatrix(); }
            }
            catch (Exception ex)
            {
                uvIslandTintFailed = true;
                ClearUvIslandTints();
                Message("UV island highlight: " + ex.Message);
            }
        }

        private void ClearUvIslandTints()
        {
            foreach (var tint in uvIslandTints.Values)
                foreach (var chunk in tint.Chunks) UnityEngine.Object.Destroy(chunk.Mesh);
            uvIslandTints.Clear();
            ClearUvOverlapTints();
            uvTintRemap.Clear();
            uvTintLayout = null;
            ClearUvTintMasks();
            uvTintFacing.Clear();
        }

        private void ClearUvTintMasks()
        {
            foreach (var mask in uvTintMasks.Values) if (mask.Texture) UnityEngine.Object.Destroy(mask.Texture);
            uvTintMasks.Clear();
        }

        private void CloseUvModelHighlight()
        {
            Camera.onPreRender -= PrepareUvCheckerCamera;
            ReleaseUvCheckerPreview();
            uvCheckerFailed = false;
            Camera.onPostRender -= RenderUvModelIslands;
            ClearUvIslandTints();
            if (uvIslandTintMaterial) UnityEngine.Object.Destroy(uvIslandTintMaterial);
            uvIslandTintMaterial = null;
            if (uvIslandMaskMaterial) UnityEngine.Object.Destroy(uvIslandMaskMaterial);
            uvIslandMaskMaterial = null;
            uvIslandTintFailed = false;
        }
    }
}
