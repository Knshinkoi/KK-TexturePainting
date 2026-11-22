using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Renderer NormalSurfaceOwner(TexturePaintSurface geometry)
        {
            if (geometry == null) return null;
            if (!PaintAcrossCheckedMeshes) return geometry == surface ? target : null;
            foreach (var item in multiTargets)
                if (item.Visible && item.Surface == geometry) return item.Renderer;
            return null;
        }

        private bool TryMirrorNormalsDab(TexturePaintSurface.Hit hit, TexturePaintSurface source, float worldRadius,
            out TexturePaintSurface.Hit mirrored, out TexturePaintSurface receiver)
        {
            mirrored = default(TexturePaintSurface.Hit);
            receiver = null;
            if (!showMirror || !character) return false;
            Renderer sourceRenderer = NormalSurfaceOwner(source);
            if (NormalPaintProblemThisFrame(sourceRenderer) != null) return false;
            bool selected = NormalSelectionRestricted(sourceRenderer, source);
            // Match the local tolerance used when a Path selection is reflected.
            // The brush keeps its own size once a point on the other surface is found.
            const float selectionProbeRadius = .05f;
            return MirrorDabHit(hit, Mathf.Max(worldRadius, selectionProbeRadius), out mirrored, out receiver,
                delegate(TexturePaintSurface geometry, TexturePaintSurface.Hit candidate)
                {
                    Renderer piece = NormalSurfaceOwner(geometry);
                    if (NormalPaintProblemThisFrame(piece) != null ||
                        (selected && !NormalSelectionRestricted(piece, geometry))) return false;
                    var cutout = geometry.Surface == null ? null : geometry.Surface.Cutout;
                    if (cutout == null) return true;
                    int at = candidate.Face * 3;
                    if (at < 0 || at + 2 >= geometry.Triangles.Length) return false;
                    int a = geometry.Triangles[at], b = geometry.Triangles[at + 1], c = geometry.Triangles[at + 2];
                    Vector3 bary = PaintPathCurve.Barycentric(candidate.Point,
                        geometry.Positions[a], geometry.Positions[b], geometry.Positions[c]);
                    return cutout.IsVisible(a, b, c, bary.y, bary.z);
                }, true);
        }

        // Both brush passes can touch the same welded points at the plane.
        // Keep the stronger contribution and smooth once against one snapshot.
        private void CollectPairedNormalSmooth(NormalMesh mesh)
        {
            if (mesh.Adjacency == null) mesh.Adjacency = AdjacencyFor(mesh.Renderer);
            if (mesh.Adjacency == null || mesh.Adjacency.Group.Length != mesh.Working.Length) return;
            if (mesh.SmoothGroupIndices == null)
            {
                mesh.SmoothGroupIndices = new Dictionary<int, int>();
                mesh.SmoothVertices = new List<int>();
                mesh.SmoothWeights = new List<float>();
            }
            for (int i = 0; i < normalCandidates.Count; i++)
            {
                int vertex = normalCandidates[i], group = mesh.Adjacency.Group[vertex], index;
                float weight = normalWeights[i];
                if (mesh.SmoothGroupIndices.TryGetValue(group, out index))
                {
                    if (weight > mesh.SmoothWeights[index]) mesh.SmoothWeights[index] = weight;
                    continue;
                }
                mesh.SmoothGroupIndices.Add(group, mesh.SmoothVertices.Count);
                mesh.SmoothVertices.Add(vertex);
                mesh.SmoothWeights.Add(weight);
            }
        }

        private void ApplyPairedNormalSmooth()
        {
            foreach (var mesh in normalStroke.Values)
            {
                if (mesh.SmoothVertices == null || mesh.SmoothVertices.Count == 0) continue;
                SmoothNormals(mesh, mesh.SmoothVertices, mesh.SmoothWeights, .5f);
                mesh.SmoothGroupIndices.Clear();
                mesh.SmoothVertices.Clear();
                mesh.SmoothWeights.Clear();
            }
        }
    }
}
