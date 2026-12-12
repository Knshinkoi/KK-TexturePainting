using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Keep only the last canvas limit. The renderer caches an upload by byte[]
        // identity, so a change of layout or selection must produce a NEW array.
        private sealed class CanvasLimitCache
        {
            internal long Layout;
            internal CanvasPaintLimit Limit;
            internal byte[] Mask;
            internal WeakReference Selection;
            internal int Revision;

            internal bool Matches(long layout, CanvasPaintLimit limit, byte[] selection, int revision)
            {
                return Layout == layout && Limit == limit &&
                    (selection == null ? Selection == null :
                    Selection != null && Selection.Target == selection && Revision == revision);
            }
        }
        private CanvasLimitCache canvasLimitCache;

        private void BeginCanvasPaintStroke(string actionName = null)
        {
            byte[] mask = GetCanvasPaintMask();
            var pairs = canvasPaintLimit == CanvasPaintLimit.Inside ? DirectSkinStrokeSeams(document) : null;
            BeginPaintStroke(actionName);
            document.CanvasStrokeMask = mask;
            document.SetSkinStrokeSeams(pairs);
        }

        // Include all checked parts of the current image. Outside UV also protects
        // registered users of the same image, even with the wireframe hidden.
        private List<TexturePaintSurface> CanvasLimitSurfaces()
        {
            var parts = new List<TexturePaintSurface> { surface };
            if (MultiMeshPainting)
                foreach (var item in multiTargets)
                    if (item.Document == document && (item.Renderer != target || item.Slot != slot) &&
                        !parts.Contains(item.Surface)) parts.Add(item.Surface);

            if (canvasPaintLimit == CanvasPaintLimit.Outside)
                foreach (var other in SharedUvTargets())
                {
                    if (MultiMeshPainting && multiTargets.Exists(t => t.Document == document &&
                        t.Renderer == other.Renderer && t.Slot == other.Slot)) continue;
                    Material material = MultiOriginalMaterial(other.Renderer, other.Slot);
                    var mesh = GuideMesh(other.Renderer);
                    int sub = PaintingMeshIdentity.SubmeshForMaterial(mesh, other.Slot);
                    if (!material || sub < 0 || !mesh.isReadable || mesh.GetTopology(sub) != MeshTopology.Triangles)
                        throw new InvalidOperationException("Outside UV could not verify the shared UVs of " + other.Renderer.name + ".");
                    var part = new TexturePaintSurface();
                    string property = document.Property;
                    if (UsesHairGlossShaderMapping(material, property))
                        CaptureMappedPaintSurface(part, other.Renderer, other.Slot, material, property, uvChannel);
                    else
                    {
                        part.UvChannel = PaintUvChannel(material, property, uvChannel);
                        part.UV = part.UvChannel == 1 ? mesh.uv2 : mesh.uv;
                        part.Triangles = mesh.GetTriangles(sub);
                    }
                    Texture texture;
                    PaintTextureMapping(material, property, out part.Scale, out part.Offset, out texture);
                    part.Repeat = !texture || texture.wrapMode == TextureWrapMode.Repeat;
                    parts.Add(part);
                }
            return parts;
        }

        private static bool OutsideTextureTile(Vector2 uv)
        {
            return uv.x < 0f || uv.y < 0f || uv.x > 1f || uv.y > 1f;
        }

        private byte[] GetCanvasPaintMask()
        {
            if (canvasPaintLimit == CanvasPaintLimit.Everywhere) return null;
            int w = document.Width, h = document.Height;
            var parts = CanvasLimitSurfaces();
            long layout = 17;
            var options = new TexturePaintSeamOptions();
            foreach (var part in parts)
            {
                if (part == null || part.MissingHairGlossUvs || part.UV == null || part.UV.Length == 0 ||
                    part.Triangles == null || part.Triangles.Length == 0 || part.Triangles.Length % 3 != 0)
                    throw new InvalidOperationException("Paint limit needs readable UV islands. Check the UV set or choose everywhere.");
                // Captures can reuse and overwrite the same arrays. Include their contents.
                layout = unchecked(layout * 397 + TexturePaintGpuSeams.Fingerprint(part, null, w, h, options));
            }
            byte[] selection = document.HasColorRestriction ? document.ColorSelectionMask : null;
            if (canvasLimitCache != null && canvasLimitCache.Matches(layout, canvasPaintLimit, selection, document.SelectionRevision))
                return canvasLimitCache.Mask;

            int count = checked(w * h);
            EnsureWorkspaceGrowth(2L * count);
            var inside = new bool[count];
            long work = 0;
            bool wantInside = canvasPaintLimit == CanvasPaintLimit.Inside;
            // Inside uses the same pixel centers as padding donors. Outside must
            // protect all the texels a face can sample, including filtered edges.
            foreach (var part in parts)
            {
                var indices = part.Triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = part.Transform(part.UV[indices[i]]);
                    var b = part.Transform(part.UV[indices[i + 1]]);
                    var c = part.Transform(part.UV[indices[i + 2]]);
                    if (wantInside)
                    {
                        TexturePaintGpuSeams.CoverCenters(inside, w, h, a.x, a.y, b.x, b.y, c.x, c.y, part.Repeat, ref work);
                        continue;
                    }
                    TexturePaintGpuSeams.CoverTriangle(inside, w, h, a.x, a.y, b.x, b.y, c.x, c.y, part.Repeat, ref work);
                    // A repeated island can also hit the edge if the generated
                    // garment texture is clamped (e.g. the shifted jacket buttons).
                    // For a known clamp, don't tile off-image UVs across empty space.
                    if (part.Repeat && (OutsideTextureTile(a) || OutsideTextureTile(b) || OutsideTextureTile(c)))
                        TexturePaintGpuSeams.CoverTriangle(inside, w, h, a.x, a.y, b.x, b.y, c.x, c.y, false, ref work);
                }
            }
            bool hasIsland = false;
            var mask = new byte[count];
            for (int i = 0; i < count; i++)
            {
                hasIsland |= inside[i];
                if (inside[i] == wantInside && (selection == null || selection[i] != 0)) mask[i] = 255;
            }
            if (!hasIsland)
                throw new InvalidOperationException("No UV islands cover this image. Check the UV set or choose everywhere.");

            canvasLimitCache = new CanvasLimitCache {
                Layout = layout, Limit = canvasPaintLimit, Mask = mask, Revision = document.SelectionRevision,
                Selection = selection == null ? null : new WeakReference(selection)
            };
            return mask;
        }
    }
}
