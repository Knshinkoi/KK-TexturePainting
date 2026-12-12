using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool showLiningPreview;
        private Material liningPreviewMaterial;
        private List<int> liningPreviewFaces;
        private TexturePaintSurface liningHoverOwner;

        private void ReleaseLiningPreview()
        {
            liningHoverOwner = null;
            if (liningPreviewMaterial) UnityEngine.Object.Destroy(liningPreviewMaterial);
            liningPreviewMaterial = null;
            liningPreviewFaces = null;
        }

        // A temporary view through the cloth. Draw directly from the working
        // image after scene rendering. Never replace the garment's material or
        // change its visibility, picking, UVs or export data.
        private void RenderLiningPreview(Camera camera)
        {
            if (!active || disposed || !enabled || !textureGeometryReady || !CanEditTarget || originalShown ||
                !previewEnabled || !camera || camera != Camera.main || !LiningTool || !LiningPreferences.Enabled ||
                UvEditing || pickingScreenColor || picker.IsOpen || placement != null || canvasStroke) return;
            try
            {
                PaintLining pair;
                float reach;
                if (drawing != null)
                {
                    if (drawing.Canvas || !drawing.LiningPairs.TryGetValue(-1, out pair) || pair == null) return;
                    reach = Mathf.Max(drawing.Reach,110f) * drawing.Units;
                }
                else
                {
                    if (!hasHover || liningHoverOwner == null || liningHoverOwner.Surface == null ||
                        hover.Face < 0 || hover.Face >= liningHoverOwner.Surface.FaceCount) return;
                    reach = hoverRadius * Mathf.Max(1.6f, 110f/Mathf.Max(1f, radius));
                    var probe = new PaintSample { OwnerSurface = liningHoverOwner, Hit = hover,
                        View = camera.transform.position, Radius = reach, LiningMaximum = LiningPreferences.Millimeters * .001f };
                    pair = PairLining(probe, PaintAcrossCheckedMeshes);
                    if (pair == null) return;
                }
                Texture source;
                if (pair.Document == document) source = GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture;
                else
                {
                    source = ExtraGpuPreview(pair.Document);
                    MultiPaintImage image;
                    if (!source && multiImages.TryGetValue(pair.Document, out image)) source = image.Texture;
                }
                if (source) DrawLiningPreview(camera, pair, reach, source);
            }
            catch (Exception)
            {
                showLiningPreview = false;
                ReleaseLiningPreview();
                ShowLayerToast("Lining preview unavailable", "You can still paint and erase.");
            }
        }

        private void DrawLiningPreview(Camera camera, PaintLining pair, float reach, Texture image)
        {
            if (reach <= 0f || !image) return;
            if (!liningPreviewMaterial)
            {
                Shader shader = Shader.Find("UI/Default");
                if (!shader) throw new InvalidOperationException("Preview shader unavailable.");
                liningPreviewMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                liningPreviewMaterial.SetVector("_TextureSampleAdd", Vector4.zero);
                liningPreviewMaterial.SetVector("_ClipRect", new Vector4(-32767,-32767,32767,32767));
                liningPreviewMaterial.SetFloat("_ColorMask", 15f);
                liningPreviewMaterial.SetFloat("unity_GUIZTestMode", (float)CompareFunction.Always);
            }
            var part = pair.Inner;
            if (liningPreviewFaces == null) liningPreviewFaces = new List<int>();
            var faces = liningPreviewFaces;
            var center = pair.Hit.Point;
            part.Surface.QuerySphere(center,reach,faces);
            // Bound visibility work even on dense meshes or with a very large brush.
            for (int i=0; faces.Count>1024 && i<6; i++)
            {
                reach *= .65f;
                part.Surface.QuerySphere(center,reach,faces);
            }
            int count = 0;
            int candidates = Mathf.Min(faces.Count,1024);
            for (int i=0; i<candidates; i++)
            {
                int face = faces[i];
                Vector3 a,b,c;
                part.Surface.GetWorldTriangle(face,out a,out b,out c);
                Vector3 point = (a+b+c)/3f;
                if (face != pair.Hit.Face)
                {
                    if (Vector3.Dot(PaintLining.Winding(part,face),pair.SignedMaximum>0 ? pair.Outward : -pair.Outward)
                        >= -PaintLining.Facing) continue;
                    var footprint = new BrushSurface.TexelFootprint(a,b,c,Vector3.zero,Vector3.zero);
                    // The middle of a large triangle can be behind a seam
                    // even though its near corner is right under the pointer.
                    if (!pair.Accept(face,point,ref footprint))
                    {
                        Vector3 nearest = (a-center).sqrMagnitude<(b-center).sqrMagnitude ? a : b;
                        if ((c-center).sqrMagnitude < (nearest-center).sqrMagnitude) nearest=c;
                        if ((nearest-center).sqrMagnitude >= reach*reach ||
                            !pair.Accept(face,Vector3.Lerp(nearest,point,.08f),ref footprint)) continue;
                    }
                }
                faces[count++] = face;
            }
            if (count == 0) return;
            GL.PushMatrix();
            try
            {
                GL.LoadProjectionMatrix(camera.projectionMatrix);
                GL.modelview = camera.worldToCameraMatrix;
                liningPreviewMaterial.mainTexture = image;
                if (!liningPreviewMaterial.SetPass(0)) throw new InvalidOperationException("Preview pass unavailable.");
                GL.Begin(GL.TRIANGLES);
                try
                {
                    int remaining = 4096;
                    for (int j=0; j<count && remaining>0; j++)
                    {
                        int at=3*faces[j], i=part.Triangles[at], k=part.Triangles[at+1], l=part.Triangles[at+2];
                        PreviewLiningTriangle(center,reach,part.Positions[i],part.Positions[k],part.Positions[l],
                            part.Transform(part.UV[i]),part.Transform(part.UV[k]),part.Transform(part.UV[l]),0,ref remaining);
                    }
                }
                finally { GL.End(); }
            }
            finally
            {
                GL.PopMatrix();
                liningPreviewMaterial.mainTexture = null;
            }
        }

        // Subdivide only near the faded rim. A low-poly triangle can be
        // larger than the entire lens, with all three corners outside it.
        private static void PreviewLiningTriangle(Vector3 center,float reach,Vector3 a,Vector3 b,Vector3 c,
            Vector2 u,Vector2 v,Vector2 w,int depth,ref int remaining)
        {
            if (remaining<=0) return;
            float r2=reach*reach;
            float da=(a-center).sqrMagnitude, db=(b-center).sqrMagnitude, dc=(c-center).sqrMagnitude;
            float far=Mathf.Max(da,Mathf.Max(db,dc));
            if (far>r2*.46f && depth<7)
            {
                var min=Vector3.Min(a,Vector3.Min(b,c));
                var max=Vector3.Max(a,Vector3.Max(b,c));
                if ((Vector3.Max(min,Vector3.Min(max,center))-center).sqrMagnitude>=r2) return;
                if ((max-min).sqrMagnitude>r2*.06f)
                {
                    var ab=(a+b)*.5f; var bc=(b+c)*.5f; var ca=(c+a)*.5f;
                    var uv=(u+v)*.5f; var vw=(v+w)*.5f; var wu=(w+u)*.5f;
                    PreviewLiningTriangle(center,reach,a,ab,ca,u,uv,wu,depth+1,ref remaining);
                    PreviewLiningTriangle(center,reach,ab,b,bc,uv,v,vw,depth+1,ref remaining);
                    PreviewLiningTriangle(center,reach,ca,bc,c,wu,vw,w,depth+1,ref remaining);
                    PreviewLiningTriangle(center,reach,ab,bc,ca,uv,vw,wu,depth+1,ref remaining);
                    return;
                }
            }
            if (da>=r2 && db>=r2 && dc>=r2) return;
            remaining--;
            PreviewLiningVertex(a,u,da/r2);
            PreviewLiningVertex(b,v,db/r2);
            PreviewLiningVertex(c,w,dc/r2);
        }

        private static void PreviewLiningVertex(Vector3 vertex,Vector2 uv,float distanceSquared)
        {
            GL.Color(new Color(1f,1f,1f,.95f*Mathf.Clamp01((1f-distanceSquared)*2f)));
            GL.TexCoord2(uv.x,uv.y);
            GL.Vertex(vertex);
        }
    }
}
