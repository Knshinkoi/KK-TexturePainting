using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly Dictionary<TexturePaintSurface, FaceEdgeMesh> faceEdgeMeshes = new Dictionary<TexturePaintSurface, FaceEdgeMesh>();
        private readonly List<FaceEdgeMesh> visibleFaceEdgeMeshes = new List<FaceEdgeMesh>();
        private readonly List<TexturePaintSurface> expiredFaceEdgeSurfaces = new List<TexturePaintSurface>();
        private Material faceEdgeMaterial;
        private bool faceEdgeDisplayFailed;

        private void RenderFaceSelectionEdges(Camera camera)
        {
            if (paintIdle) return; // By Claude (0.50.228): the window is closed and nothing needs the plugin
            if (showLiningPreview) RenderLiningPreview(camera);
            if (disposed || !enabled || !textureGeometryReady || !CanEditTarget || originalShown ||
                UvEditing || pickingScreenColor || picker.IsOpen || !camera || camera != Camera.main ||
                faceEdgeDisplayFailed) return;

            try
            {
                visibleFaceEdgeMeshes.Clear();
                bool showAll = tool == 2 && SelectingFacesOrIslands && alwaysShowEdges;
                if (!showAll && selectedEdgeColor.a <= 0f) return;
                if (showAll || tool == 2 || restrict) DrawEdgesFrom(surface, showAll);
                if (PaintAcrossCheckedMeshes)
                {
                    foreach (var item in multiTargets)
                        if (item.Visible && item.Surface != surface && (camera.cullingMask & (1 << item.Renderer.gameObject.layer)) != 0)
                            DrawEdgesFrom(item.Surface, false);
                }
                ExpireUnusedFaceEdgeMeshes();
                if (visibleFaceEdgeMeshes.Count == 0 || !PrepareFaceEdgeMaterial()) return;

                // A small depth bias avoids z-fighting where a line sits on its
                // own surface. Scene depth tests the whole edge as it is drawn.
                float bias = Mathf.Max(.00005f, BrushSurface.BodyContactDistance * 1.5f);
                Matrix4x4 offset = Matrix4x4.Translate(-camera.transform.forward * bias);
                GL.PushMatrix();
                try
                {
                    GL.LoadProjectionMatrix(camera.projectionMatrix);
                    GL.modelview = camera.worldToCameraMatrix;
                    if (faceXray)
                    {
                        DrawFaceEdgePass(0, unselectedEdgeColor, .45f, CompareFunction.Greater, offset);
                        DrawFaceEdgePass(2, unselectedEdgeColor, .45f, CompareFunction.Always, offset);
                    }
                    DrawFaceEdgePass(0, unselectedEdgeColor, 1, CompareFunction.LessEqual, offset);
                    if (faceXray)
                    {
                        DrawFaceEdgePass(1, selectedEdgeColor, .5f, CompareFunction.Greater, offset);
                        DrawFaceEdgePass(3, selectedEdgeColor, .5f, CompareFunction.Always, offset);
                    }
                    DrawFaceEdgePass(1, selectedEdgeColor, 1, CompareFunction.LessEqual, offset);
                }
                finally { GL.PopMatrix(); }
            }
            catch (Exception error)
            {
                faceEdgeDisplayFailed = true;
                ClearFaceEdgeMeshes();
                Message("Face edge display: " + error.Message + " Face selection is still available.");
            }
        }

        private void DrawEdgesFrom(TexturePaintSurface targetSurface, bool all)
        {
            if (targetSurface == null || targetSurface.Surface == null || targetSurface.Positions == null ||
                (!all && targetSurface.SelectedFaces.Count == 0)) return;
            FaceEdgeMesh display;
            if (!faceEdgeMeshes.TryGetValue(targetSurface, out display))
                faceEdgeMeshes.Add(targetSurface, display = new FaceEdgeMesh());
            if (visibleFaceEdgeMeshes.Contains(display)) return;
            display.Refresh(targetSurface, all, faceXray);
            visibleFaceEdgeMeshes.Add(display);
        }

        private bool PrepareFaceEdgeMaterial()
        {
            if (faceEdgeMaterial) return true;
            Shader shader = Shader.Find("UI/Default");
            if (!shader) return false;
            faceEdgeMaterial = new Material(shader);
            faceEdgeMaterial.hideFlags = HideFlags.HideAndDontSave;
            faceEdgeMaterial.SetVector("_TextureSampleAdd", Vector4.zero);
            faceEdgeMaterial.SetVector("_ClipRect", new Vector4(-32767, -32767, 32767, 32767));
            faceEdgeMaterial.SetFloat("_ColorMask", 15f);
            faceEdgeMaterial.SetTexture("_MainTex", Texture2D.whiteTexture);
            return true;
        }

        private void DrawFaceEdgePass(int submesh, Color color, float opacity, CompareFunction depth, Matrix4x4 offset)
        {
            color.a *= opacity;
            if (color.a <= 0f) return;
            faceEdgeMaterial.SetColor("_Color", color);
            faceEdgeMaterial.SetFloat("unity_GUIZTestMode", (float)depth);
            if (!faceEdgeMaterial.SetPass(0)) return;
            foreach (var display in visibleFaceEdgeMeshes)
                foreach (var chunk in display.Chunks)
                    if (chunk.HasLines[submesh]) Graphics.DrawMeshNow(chunk.Mesh, offset, submesh);
        }

        private void ExpireUnusedFaceEdgeMeshes()
        {
            expiredFaceEdgeSurfaces.Clear();
            foreach (var entry in faceEdgeMeshes)
                if (!visibleFaceEdgeMeshes.Contains(entry.Value)) expiredFaceEdgeSurfaces.Add(entry.Key);
            foreach (var key in expiredFaceEdgeSurfaces)
            {
                faceEdgeMeshes[key].Dispose();
                faceEdgeMeshes.Remove(key);
            }
            expiredFaceEdgeSurfaces.Clear();
        }

        private void ClearFaceEdgeMeshes()
        {
            visibleFaceEdgeMeshes.Clear();
            expiredFaceEdgeSurfaces.Clear();
            foreach (var display in faceEdgeMeshes.Values) display.Dispose();
            faceEdgeMeshes.Clear();
        }

        private void DisposeFaceEdgeDisplay()
        {
            ClearFaceEdgeMeshes();
            if (faceEdgeMaterial) UnityEngine.Object.Destroy(faceEdgeMaterial);
            faceEdgeMaterial = null;
            faceEdgeDisplayFailed = false;
        }

        private sealed class FaceEdgeChunk
        {
            internal readonly Mesh Mesh;
            internal readonly bool[] HasLines = new bool[4];
            private readonly int[] sourceVertices;
            private readonly Vector3[] vertices;

            internal FaceEdgeChunk(List<int> source, List<int>[] indices, TexturePaintSurface owner)
            {
                sourceVertices = source.ToArray();
                vertices = new Vector3[sourceVertices.Length];
                Mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "Clothing Fit face edges" };
                try
                {
                    Mesh.MarkDynamic();
                    UpdatePositions(owner);
                    var colors = new Color32[vertices.Length];
                    for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(255, 255, 255, 255);
                    Mesh.colors32 = colors;
                    Mesh.subMeshCount = indices.Length;
                    for (int i = 0; i < indices.Length; i++)
                    {
                        HasLines[i] = indices[i].Count != 0;
                        Mesh.SetIndices(indices[i].ToArray(), MeshTopology.Lines, i);
                    }
                }
                catch { UnityEngine.Object.Destroy(Mesh); throw; }
            }

            internal void UpdatePositions(TexturePaintSurface owner)
            {
                for (int i = 0; i < vertices.Length; i++) vertices[i] = owner.Positions[sourceVertices[i]];
                Mesh.vertices = vertices;
                Mesh.bounds = owner.Bounds;
            }
        }

        private sealed class FaceEdgeMesh : IDisposable
        {
            // Stay within legacy Unity's 16-bit mesh index limit.
            private const int VerticesPerChunk = 60000;
            internal readonly List<FaceEdgeChunk> Chunks = new List<FaceEdgeChunk>();
            private readonly HashSet<int> selection = new HashSet<int>();
            private int[] triangles;
            private Vector3[] positions;
            private BrushSurface tree;
            private PaintCutout cutout;
            private int revision;
            private bool showAll, xray;

            internal void Refresh(TexturePaintSurface owner, bool all, bool includeHidden)
            {
                if (triangles != owner.Triangles || cutout != owner.Surface.Cutout || showAll != all ||
                    xray != includeHidden || !selection.SetEquals(owner.SelectedFaces))
                {
                    Dispose();
                    Rebuild(owner, all, includeHidden);
                    triangles = owner.Triangles;
                    cutout = owner.Surface.Cutout;
                    showAll = all;
                    xray = includeHidden;
                    selection.Clear();
                    selection.UnionWith(owner.SelectedFaces);
                }
                else if (tree != owner.Surface || positions != owner.Positions || revision != owner.Surface.Revision)
                    foreach (var chunk in Chunks) chunk.UpdatePositions(owner);
                tree = owner.Surface;
                positions = owner.Positions;
                revision = tree.Revision;
            }

            private void Rebuild(TexturePaintSurface owner, bool all, bool includeHidden)
            {
                var edges = new Dictionary<long, int>();
                if (all)
                    for (int face = 0; face < owner.Triangles.Length / 3; face++)
                        AddFace(owner, face, owner.SelectedFaces.Contains(face), includeHidden, edges);
                else
                    foreach (int face in owner.SelectedFaces) AddFace(owner, face, true, includeHidden, edges);

                var vertices = new List<int>();
                var indices = new[] { new List<int>(), new List<int>(), new List<int>(), new List<int>() };
                foreach (var edge in edges)
                {
                    // Bit 0 means selected, bit 1 means a non-cutout face shares the edge.
                    int submesh = (edge.Value & 1) + ((edge.Value & 2) == 0 ? 2 : 0);
                    indices[submesh].Add(vertices.Count);
                    indices[submesh].Add(vertices.Count + 1);
                    vertices.Add((int)(edge.Key >> 32));
                    vertices.Add((int)(uint)edge.Key);
                    if (vertices.Count == VerticesPerChunk)
                    {
                        Chunks.Add(new FaceEdgeChunk(vertices, indices, owner));
                        vertices.Clear();
                        foreach (var part in indices) part.Clear();
                    }
                }
                if (vertices.Count != 0) Chunks.Add(new FaceEdgeChunk(vertices, indices, owner));
            }

            private static void AddFace(TexturePaintSurface owner, int face, bool selected, bool includeHidden, Dictionary<long, int> edges)
            {
                if ((uint)face >= (uint)(owner.Triangles.Length / 3)) return;
                int at = face * 3;
                int a = owner.Triangles[at], b = owner.Triangles[at + 1], c = owner.Triangles[at + 2];
                bool solid = owner.Surface.Cutout == null || owner.Surface.Cutout.IsVisible(a, b, c, 1f / 3f, 1f / 3f);
                if (!solid && !includeHidden) return;
                int flags = (selected ? 1 : 0) | (solid ? 2 : 0);
                AddEdge(a, b, flags, edges);
                AddEdge(b, c, flags, edges);
                AddEdge(c, a, flags, edges);
            }

            private static void AddEdge(int a, int b, int flags, Dictionary<long, int> edges)
            {
                if (a == b) return;
                long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                int current;
                edges.TryGetValue(key, out current);
                edges[key] = current | flags;
            }

            public void Dispose()
            {
                foreach (var chunk in Chunks) if (chunk.Mesh) UnityEngine.Object.Destroy(chunk.Mesh);
                Chunks.Clear();
            }
        }
    }
}
