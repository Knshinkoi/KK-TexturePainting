using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // The red channel is still the post-effect coverage. On a tessellated primary
        // surface, store unscaled mesh UV in green and blue in the very same draw.
        private TexturePaintSurface displacedSurface;
        private Texture2D displacedRamp, displacedRead;
        private Rect displacedRect;
        private Matrix4x4 displacedView, displacedProjection;
        private int displacedReadPass = -1, displacedX, displacedY, displacedWidth, displacedHeight;
        private int[] displacedTriangles;
        private Vector2[] displacedUV;
        private const int DisplacedCells = 64;
        private List<int>[] displacedFaces;
        private bool displacedReadFailed;

        private DisplacedRaw pickOnly;
        private RenderTexture pickOnlyImage;
        private bool HeightPickingWanted()
        {
            bool uts;
            return !displacedReadFailed && document != null && target && surface != null && surface.UvChannel == 0 &&
                (document.Property == "_HeightTex" || document.Property == "_DisplaceTex") &&
                DisplacementShader(previewMaterial ? previewMaterial : target.sharedMaterial, out uts);
        }

        private void ReleaseHeightPicking()
        {
            if (pickOnly != null) pickOnly.Release();
            pickOnly = null;
            FreeDisplacedImage(ref pickOnlyImage);
        }

        // While painting height with raw display off, or inspecting texture alpha, the
        // post-effect mask is not available for UVs. Draw only the coordinates, into
        // a private depth buffer. This cannot write to the real camera's color or depth.
        private void UpdateHeightPicking(Camera camera, List<RawTextureSource> sources)
        {
            if (displacedSurface != null || !HeightPickingWanted() || camera.pixelWidth < 1 || camera.pixelHeight < 1)
            { ReleaseHeightPicking(); return; }
            foreach (var source in sources)
            {
                if (source.Renderer != target || source.Slot != slot || source.Surface != surface) continue;
                bool uts;
                var live = slot == 0 ? target.sharedMaterial : previewMaterial;
                if (!DisplacementShader(live, out uts)) break;
                int pass = live.FindPass("FORWARD");
                int sub = PaintingMeshIdentity.SubmeshForMaterial(ClothingUvController.MeshForRenderer(target), slot);
                if (pass < 0 || sub < 0) break;
                try
                {
                    if (pickOnly == null || !pickOnly.CoverPass || pickOnly.CoverPass.shader != live.shader)
                    {
                        ReleaseHeightPicking();
                        pickOnly = new DisplacedRaw { Uts = uts,
                            CoverPass = new Material(live) { hideFlags = HideFlags.HideAndDontSave } };
                    }
                    ConfigureDisplaced(pickOnly.CoverPass, live, uts);
                    PrepareDisplacedCoordinates(pickOnly, source, camera);
                    if (displacedSurface == null) break;
                    if (live.shader.name == "KKUTShair_Tess") PrepareHairImages(pickOnly, live, source);
                    int w=camera.pixelWidth, h=camera.pixelHeight;
                    if (pickOnlyImage && (pickOnlyImage.width != w || pickOnlyImage.height != h)) FreeDisplacedImage(ref pickOnlyImage);
                    if (!pickOnlyImage) pickOnlyImage = new RenderTexture(w,h,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                        { hideFlags=HideFlags.HideAndDontSave, name="Texture Painting - raised brush coordinates" };
                    if (!pickOnlyImage.IsCreated() && !pickOnlyImage.Create()) throw new InvalidOperationException();
                    rawTransparent.SetRenderTarget(new RenderTargetIdentifier(pickOnlyImage));
                    rawTransparent.ClearRenderTarget(true,true,Color.clear);
                    if (live.shader.name == "KKUTSalpha_Tess" && pass == 1)
                        DrawDisplacedPass(rawTransparent,target,sub,live,0);
                    DrawDisplacedPass(rawTransparent,target,sub,pickOnly.CoverPass,pass);
                    rawTransparent.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                    return;
                }
                catch (Exception)
                {
                    displacedSurface = null;
                    displacedReadFailed = true;
                    Message("Using the original mesh for brush placement. The raised surface could not be sampled.");
                    break;
                }
            }
            ReleaseHeightPicking();
        }

        private void PrepareDisplacedCoordinates(DisplacedRaw d, RawTextureSource source, Camera camera)
        {
            if (source.Surface == null || source.Renderer != target || source.Slot != slot ||
                source.Surface.UvChannel != 0 ||
                displacedReadFailed || trueColorFailed || !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf) ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
            {
                DisplacedImage(d.CoverPass, d.Uts, Texture2D.whiteTexture, Vector2.one, Vector2.zero);
                return;
            }
            if (!displacedRamp)
            {
                // Bilinear sampling between texel centres yields the exact UV,
                // independent of the height map's own tiling or resolution.
                displacedRamp = new Texture2D(256, 256, TextureFormat.RGBAHalf, false, true) {
                    hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                var ramp = new Color[256*256];
                for (int y=0;y<256;y++) for (int x=0;x<256;x++) ramp[y*256+x] = new Color(1,x/255f,y/255f,1);
                displacedRamp.SetPixels(ramp);
                displacedRamp.Apply(false, true);
            }
            DisplacedImage(d.CoverPass, d.Uts, displacedRamp, Vector2.one*(255f/256f), Vector2.one*(.5f/256f));
            displacedSurface = source.Surface;
            displacedRect = camera.pixelRect;
            displacedView = camera.worldToCameraMatrix;
            displacedProjection = camera.projectionMatrix;
        }

        private void ReleaseDisplacedCoordinates()
        {
            ReleaseHeightPicking();
            if (displacedRamp) UnityEngine.Object.Destroy(displacedRamp);
            if (displacedRead) UnityEngine.Object.Destroy(displacedRead);
            displacedRead = displacedRamp = null; displacedReadPass = -1;
            displacedFaces = null; displacedUV = null; displacedTriangles = null; displacedSurface = null;
        }

        // Only read the neighbourhood of an actual brush request. Interpolated dabs
        // and hover in the same frame can all use the same small CPU tile.
        private bool DisplacedUvAt(Camera camera, Vector2 screen, out Vector2 uv, out bool covered)
        {
            uv = Vector2.zero; covered = false;
            var buffer = pickOnlyImage ? pickOnlyImage : trueColorCover;
            if (camera != rawCamera || displacedReadFailed || !buffer || !buffer.IsCreated() ||
                buffer.format != RenderTextureFormat.ARGBHalf || camera.pixelRect != displacedRect ||
                camera.worldToCameraMatrix != displacedView || camera.projectionMatrix != displacedProjection) return false;
            int x = Mathf.FloorToInt(screen.x - displacedRect.x);
            // ReadPixels from the camera's intermediate target uses its render-target
            // orientation. D3D11 flips this vertically relative to the final display.
            int y = Mathf.FloorToInt(Screen.height - screen.y - displacedRect.y);
            int w = buffer.width, h = buffer.height;
            if (SystemInfo.graphicsUVStartsAtTop) y = h-1-y;
            if (x < 0 || y < 0 || x >= w || y >= h) return false;
            const int size = 96;
            if (displacedReadPass != rawPass || x < displacedX || y < displacedY ||
                x >= displacedX + displacedWidth || y >= displacedY + displacedHeight)
            {
                RenderTexture previous = RenderTexture.active;
                try
                {
                    if (!displacedRead) displacedRead = new Texture2D(size, size, TextureFormat.RGBAHalf, false, true)
                        { hideFlags = HideFlags.HideAndDontSave };
                    displacedWidth = Math.Min(w, size); displacedHeight = Math.Min(h, size);
                    displacedX = Mathf.Clamp(x-size/2, 0, w-displacedWidth);
                    displacedY = Mathf.Clamp(y-size/2, 0, h-displacedHeight);
                    RenderTexture.active = buffer;
                    displacedRead.ReadPixels(new Rect(displacedX, displacedY, displacedWidth, displacedHeight), 0, 0, false);
                    displacedReadPass = rawPass;
                }
                catch (Exception)
                {
                    displacedReadFailed = true;
                    Message("Using the original mesh for brush placement. The raised surface could not be sampled.");
                    return false;
                }
                finally { RenderTexture.active = previous; }
            }
            Color c = displacedRead.GetPixel(x-displacedX, y-displacedY);
            if (c.r <= 0f || c.a <= 0f) return true;
            covered = true;
            // Do not interpolate UVs across an antialiased edge or a second material.
            if (c.a < .999f || (c.g >= .9999f && c.b >= .9999f)) return false;
            uv = new Vector2(c.g,c.b);
            return uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f;
        }

        private static int DisplacedCell(float f)
        {
            return Mathf.Clamp((int)(f*DisplacedCells), 0, DisplacedCells-1);
        }

        private void IndexDisplacedFaces(TexturePaintSurface s)
        {
            if (displacedUV == s.UV && displacedTriangles == s.Triangles && displacedFaces != null) return;
            displacedUV = s.UV; displacedTriangles = s.Triangles;
            displacedFaces = new List<int>[DisplacedCells*DisplacedCells+1];
            for (int i=0; i<displacedTriangles.Length; i+=3)
            {
                Vector2 a=s.UV[s.Triangles[i]], b=s.UV[s.Triangles[i+1]], c=s.UV[s.Triangles[i+2]];
                Vector2 low=Vector2.Min(a,Vector2.Min(b,c)), high=Vector2.Max(a,Vector2.Max(b,c));
                int x0=DisplacedCell(low.x), x1=DisplacedCell(high.x), y0=DisplacedCell(low.y), y1=DisplacedCell(high.y);
                // Bound memory even for aggressively tiled geometry.
                if ((x1-x0+1)*(y1-y0+1)>64) { x0=x1=0; y0=y1=DisplacedCells; }
                for (int y=y0; y<=y1; ++y)
                    for (int x=x0; x<=x1; ++x)
                    {
                        int k=y*DisplacedCells+x;
                        if (displacedFaces[k]==null) displacedFaces[k]=new List<int>();
                        displacedFaces[k].Add(i);
                    }
            }
        }

        // Lift the displayed UV back onto the original paint geometry. Both CPU
        // and GPU dabs use this common face/point, including wrapping and mirroring.
        private bool CorrectDisplacedHit(Camera camera, Vector2 screen, Ray ray, TexturePaintSurface s,
            bool found, ref TexturePaintSurface.Hit hit)
        {
            if (s == null || s != displacedSurface || s.UV == null || s.Positions == null || s.Triangles == null ||
                s.UvChannel != 0 || !previewEnabled || originalShown) return found;
            if (found && (hit.UV.x < 0 || hit.UV.x > 1 || hit.UV.y < 0 || hit.UV.y > 1)) return true;
            Vector2 uv; bool covered;
            if (!DisplacedUvAt(camera,screen,out uv,out covered)) return found;
            if (!covered) return false;
            IndexDisplacedFaces(s);
            float best = float.PositiveInfinity;
            Vector3 reference = hit.Point;
            for (int group=0; group<2; group++)
            {
                var faces = displacedFaces[group==0 ? DisplacedCell(uv.x)+DisplacedCell(uv.y)*DisplacedCells : DisplacedCells*DisplacedCells];
                if (faces == null) continue;
                foreach (int i in faces)
                {
                    int ia=s.Triangles[i], ib=s.Triangles[i+1], ic=s.Triangles[i+2];
                    Vector2 a=s.UV[ia], e=s.UV[ib]-a, f=s.UV[ic]-a, p=uv-a;
                    float det=e.x*f.y-e.y*f.x;
                    if (Mathf.Abs(det)<1e-14f) continue;
                    float u=(p.x*f.y-p.y*f.x)/det, v=(p.y*e.x-p.x*e.y)/det;
                    if (u<-.0001f || v<-.0001f || u+v>1.0001f) continue;
                    Vector3 origin=s.Positions[ia], b=s.Positions[ib]-origin, c=s.Positions[ic]-origin;
                    Vector3 point=origin+u*b+v*c;
                    float depth=Vector3.Dot(point-ray.origin,ray.direction);
                    if (depth<=0f) continue;
                    float score = found ? (point-reference).sqrMagnitude :
                        (point-ray.GetPoint(depth)).sqrMagnitude + depth*depth*1e-7f;
                    if (score>=best) continue;
                    Vector3 normal=TexturePaintGeometryNormals.Unit(Vector3.Cross(b,c));
                    if (normal == Vector3.zero) continue;
                    if (Vector3.Dot(normal,ray.direction)>0f) normal=-normal;
                    hit = new TexturePaintSurface.Hit { Point=point, UV=uv, Face=i/3, Normal=normal };
                    best=score;
                }
            }
            return found || best < float.PositiveInfinity;
        }
    }
}
