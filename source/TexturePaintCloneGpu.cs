using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintSurface
    {
        internal void CopyCloneFaces(TexturePaintGpuNative.CloneFace[] faces, int offset, TexturePaintDocument doc, int id)
        {
            Vector2 size = new Vector2(doc.Width, doc.Height), half = new Vector2(.5f, .5f);
            for (int i = 0; i < Triangles.Length / 3; ++i)
            {
                int a = Triangles[3*i], b = Triangles[3*i+1], c = Triangles[3*i+2];
                faces[offset+i] = new TexturePaintGpuNative.CloneFace {
                    A = Vector2.Scale(TextureUv(UV[a]), size) - half,
                    B = Vector2.Scale(TextureUv(UV[b]), size) - half,
                    C = Vector2.Scale(TextureUv(UV[c]), size) - half,
                    Document = id, Repeat = Repeat ? 1 : 0
                };
            }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private static void CheckCloneGpuSupport()
        {
            var clone = runningClone;
            if (clone == null) return;
            if (!TexturePaintGpuNative.SupportsClone)
                throw new NotSupportedException("This GPU helper predates Clone. Using CPU cloning for this stroke.");
            if (clone.Heal != null && !TexturePaintGpuNative.SupportsHeal)
                throw new NotSupportedException("This GPU helper predates Heal. Using CPU painting for this stroke.");
            if ((clone.LayerOnly || (clone.Heal != null && clone.Heal.Blend != 0)) && !TexturePaintGpuNative.SupportsCloneLayerAndHealBlend)
                throw new NotSupportedException("These Clone settings need the updated GPU helper. Using CPU painting for this stroke.");
        }

        private const long CloneScratchBytes = 256L * 256 * 24;

        // All destinations in one multimesh stroke use the same source UVs and document IDs.
        private TexturePaintGpuNative.CloneFace[] multiCloneFaces;
        private int[] multiCloneDonors;
        private void ClearMultiCloneSource() { multiCloneFaces = null; multiCloneDonors = null; }

        private IEnumerable<int> ConfigureCloneGpu(CloneStroke clone, GpuPaintTarget item)
        {
            if (clone.GpuConfigured.Contains(item.Id)) yield break;
            var view = new Vector4[12];
            int[] donors = {item.Id};
            int pickedDocument = item.Document == clone.LayerDocument ? item.Id : 0;
            TexturePaintGpuNative.CloneFace[] faces = null;
            bool multi = !clone.Canvas && multiGpuBook != null && multiGpuStrokeTargets.Contains(item);
            if (!clone.Canvas)
            {
                Camera camera = clone.Camera;
                if (!camera) throw new InvalidOperationException("The Clone camera has closed.");
                Matrix4x4 project = camera.projectionMatrix * camera.worldToCameraMatrix, inverse = project.inverse;
                for (int row = 0; row < 4; row++) { view[row] = project.GetRow(row); view[row+4] = inverse.GetRow(row); }
                Rect rect = camera.pixelRect;
                view[8] = new Vector4(rect.width*.5f, -rect.height*.5f, rect.center.x, Screen.height-rect.center.y);
                Vector3 forward = camera.transform.forward;
                view[11] = new Vector4(forward.x, forward.y, forward.z, -Vector3.Dot(camera.transform.position, forward));
                if (multi)
                {
                    if (multiCloneFaces == null)
                    {
                        var ids = new Dictionary<TexturePaintDocument,int>();
                        multiCloneDonors = new int[multiGpuStrokeTargets.Count];
                        for (int i = 0; i < multiCloneDonors.Length; i++)
                        {
                            var target = multiGpuStrokeTargets[i];
                            multiCloneDonors[i] = target.Id;
                            ids.Add(target.Document, target.Id);
                        }
                        var onlyDocument = clone.LayerOnly ? clone.LayerDocument : clone.DonorDocument;
                        multiCloneFaces = multiGpuBook.CloneFacesForSource(ids, clone.DonorSurface, onlyDocument);
                        if (onlyDocument != null)
                            multiCloneDonors = new[] { ids[onlyDocument] };
                    }
                    donors = multiCloneDonors;
                    if (clone.LayerOnly) pickedDocument = donors[0];
                    faces = multiCloneFaces;
                }
                else
                {
                    faces = new TexturePaintGpuNative.CloneFace[surface.Triangles.Length / 3];
                    surface.CopyCloneFaces(faces, 0, item.Document, item.Id);
                }
            }
            Vector2 offset = clone.Canvas ? clone.TexelOffset : clone.Offset;
            int sourceFlags = (clone.LayerOnly ? 1 : 0) | (clone.RespectAlpha ? 2 : 0) | (clone.Heal != null ? 4 : 0);
            if (clone.LayerOnly && pickedDocument != 0)
                sourceFlags |= (clone.LayerDocument.Layers.IndexOf(clone.PickedLayer) + 1) << 3;
            view[9] = new Vector4(offset.x, offset.y, clone.Canvas ? 1 : 0, sourceFlags);
            view[10] = new Vector4(item.Id, clone.Canvas ? (clone.CanvasRepeat ? 1 : 0) : pickedDocument, faces == null ? 0 : faces.Length, multi ? 1 : 0);
            int result;
            do
            {
                result = TexturePaintGpuNative.SetCloneSource(item.Id, view, faces, donors);
                if (result == -2) yield return 0;
            } while (result == -2);
            TexturePaintGpuNative.Check(item.Id, result);
            clone.GpuConfigured.Add(item.Id);
        }
    }
}
