using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool pickingScreenColor;
        private bool eyedropperScreenColorOnly;
        private Texture2D screenColorPixel;
        private int screenPickGeneration;

        private void PickEyedropper3D(Camera camera, Vector2 point)
        {
            if (PointerOverPaintUi(point)) return;
            if (eyedropperScreenColorOnly || !camera || !camera.pixelRect.Contains(new Vector2(point.x, Screen.height - point.y)))
            {
                RequestScreenColor(point);
                return;
            }
            if (Busy || gesture || composing || multiHistory.IsOpen)
            {
                Message("Let the texture update finish before sampling its preview.");
                return;
            }

            CaptureSurface();
            bool multi = PaintAcrossCheckedMeshes;
            if (multi) CaptureMultiSurfaces();
            Ray ray = ScreenRay(camera, point);
            float closest = float.PositiveInfinity;
            var checkedSlots = new HashSet<long>();
            MultiPaintTarget picked = null;
            Vector2 uv = Vector2.zero;
            if (multi)
            {
                var focused = FindMultiTarget(target, slot);
                if (focused != null)
                    ConsiderEyedropperTarget(camera, ray, focused, checkedSlots, ref closest, ref picked, ref uv);
                foreach (var item in multiTargets)
                    if (item != focused)
                        ConsiderEyedropperTarget(camera, ray, item, checkedSlots, ref closest, ref picked, ref uv);
            }
            else
            {
                Material original = SourceMaterial();
                var item = new MultiPaintTarget { Renderer = target, Slot = slot, Surface = surface, Original = original,
                    Document = document, Property = document.Property, Source = AssignedPaintTexture(original, document.Property) };
                ConsiderEyedropperTarget(camera, ray, item, checkedSlots, ref closest, ref picked, ref uv);
            }

            if (picked == null || EyedropperOccluded(camera, ray, closest - .000015f, checkedSlots))
                RequestScreenColor(point);
            else
                PickTextureColor(picked.Document, uv, picked.Surface.Repeat);
        }

        private void ConsiderEyedropperTarget(Camera camera, Ray ray, MultiPaintTarget item, HashSet<long> checkedSlots,
            ref float closest, ref MultiPaintTarget picked, ref Vector2 uv)
        {
            TexturePaintSurface geometry = item.Surface;
            if (!item.Visible || (camera.cullingMask & (1 << item.Renderer.gameObject.layer)) == 0 ||
                !PaintSurfaceVisibility.DrawsPaintSurface(item.Renderer, item.Original) || geometry == null ||
                geometry.Surface == null || geometry.MissingHairGlossUvs || item.Document == null) return;
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(ClothingUvController.MeshForRenderer(item.Renderer), item.Slot);
            checkedSlots.Add(GarmentGuideKey(item.Renderer, submesh));
            if (!geometry.Bounds.IntersectRay(ray)) return;

            // Brush reach can deliberately include invisible faces. For a click, test the material's
            // visible pixels. The raw RGB overlay can also expose RGB beneath zero alpha.
            PaintCutout mask = null;
            BrushSurface.FaceVisibility other = null;
            if (!previewEnabled || originalShown || !rawTextureOn3D || rawTextureOpacity <= 0f)
                EyedropperVisibility(item, out mask, out other);
            TexturePaintSurface.Hit hit;
            bool found = geometry.RaycastWithin(ray, closest, mask, other, out hit);
            if (geometry == displacedSurface)
            {
                var screen = camera.WorldToScreenPoint(ray.GetPoint(1f));
                found = CorrectDisplacedHit(camera, new Vector2(screen.x,Screen.height-screen.y), ray, geometry, found, ref hit);
            }
            if (!found) return;
            float distance = Vector3.Dot(hit.Point - ray.origin, ray.direction);
            if (distance >= closest || camera.WorldToViewportPoint(hit.Point).z > camera.farClipPlane) return;
            closest = distance;
            picked = item;
            uv = Vector2.Scale(hit.UV, geometry.Scale) + geometry.Offset;
        }

        private void EyedropperVisibility(MultiPaintTarget item, out PaintCutout mask, out BrushSurface.FaceVisibility other)
        {
            var geometry = item.Surface;
            var mesh = ClothingUvController.MeshForRenderer(item.Renderer);
            var uv0 = geometry.UvChannel == 0 ? geometry.UV : null;
            var doc = item.Document;
            bool point = item.Source && item.Source.filterMode == FilterMode.Point;
            bool editMask = previewEnabled && !originalShown && item.Property == CutoutMaskProperty;
            bool editMain = previewEnabled && !originalShown && item.Property == "_MainTex";
            float threshold = MainAlphaThreshold(item.Original);
            CutoutChannels channels = CutoutChannels.Alpha;
            other = null;
            mask = editMask ? null : ResolveMaskCutout(item.Renderer, item.Slot, mesh, item.Original, uv0);
            if (!editMain && threshold > 0f)
            {
                var main = ResolveMainAlphaCutout(item.Renderer, item.Slot, mesh, item.Original, uv0);
                if (mask == null) mask = main;
                else if (main != null) other = main.IsVisible;
            }
            if (doc.HasDirty || (!editMain && !editMask)) return;
            if (editMask && (!item.Original.HasProperty(CutoutMaskProperty) ||
                !TryMaskCutoutRule(item.Original, point, out channels, out threshold))) return;
            if (threshold <= 0f) return;

            // Only read the few texels intersected by this ray. Alpha and mask gates may use
            // different UV sets or repeats, and the working document can include unsaved edits.
            byte[] pixel = new byte[4];
            other = delegate(int a, int b, int c, float v, float w)
            {
                Vector2 start = geometry.UV[a];
                Vector2 at = start + (geometry.UV[b] - start) * v + (geometry.UV[c] - start) * w;
                at = Vector2.Scale(at, geometry.Scale) + geometry.Offset;
                UvTextureCopy.Sample(doc.Composite, doc.Width, doc.Height, geometry.Repeat,
                    new Vector2(at.x * doc.Width, at.y * doc.Height), point, pixel);
                int value;
                switch (channels)
                {
                    case CutoutChannels.Alpha: value = pixel[3]; break;
                    case CutoutChannels.Red: value = pixel[0]; break;
                    case CutoutChannels.Green: value = pixel[1]; break;
                    case CutoutChannels.DarkOnly: value = Math.Max(pixel[0], Math.Max(pixel[1], pixel[2])); break;
                    default: value = Math.Min(pixel[0], pixel[1]); break;
                }
                return value / 255f >= threshold;
            };
        }

        private bool EyedropperOccluded(Camera camera, Ray ray, float limit, HashSet<long> checkedSlots)
        {
            // Other Studio items and characters can cover an editable piece too. Inspect meshes only
            // for this click, and only read their triangles when their bounds are in front of the hit.
            foreach (var renderer in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (!(renderer is SkinnedMeshRenderer || renderer is MeshRenderer) || !renderer.enabled ||
                    (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
                Bounds bounds = renderer.bounds;
                float enter;
                if (!bounds.Contains(ray.origin) && (!bounds.IntersectRay(ray, out enter) || enter > limit)) continue;
                var mesh = ClothingUvController.MeshForRenderer(renderer);
                if (!mesh) continue;
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; ++i)
                {
                    int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, i);
                    if (submesh < 0 || checkedSlots.Contains(GarmentGuideKey(renderer, submesh)) ||
                        !PaintSurfaceVisibility.DrawsPaintSurface(renderer, materials[i]) || mesh.GetTopology(submesh) != MeshTopology.Triangles) continue;
                    var blocker = new MultiBlocker { Painter = this, Renderer = renderer, Slot = i, Mesh = mesh, Material = materials[i], Bounds = bounds };
                    if (blocker.BlocksRay(ray, limit, true)) return true;
                }
            }
            return false;
        }

        private void SupersedeScreenPick()
        {
            ++screenPickGeneration;
            pickingScreenColor = false;
        }

        private void RequestScreenColor(Vector2 point)
        {
            if(inputWindow.Contains(point)||ToolbarContains(point))return;
            if(startRoutine==null){Message("Screen color sampling is unavailable in this host.");return;}
            pickingScreenColor=true;startRoutine(ReadScreenColor(point,++screenPickGeneration));
        }
        private IEnumerator ReadScreenColor(Vector2 point,int generation)
        {
            // Wait one whole frame so the cursor/brush overlay has disappeared,
            // then read the finished game image rather than the source texture.
            yield return null;yield return new WaitForEndOfFrame();
            // A queued screen pick must not survive a tab/tool change and read
            // another tool's badge or assign a color into a different context.
            if(generation!=screenPickGeneration)yield break;
            if(disposed||!active||!enabled||tool!=3||!CanEditTarget)
            {pickingScreenColor=false;yield break;}
            RenderTexture previous=RenderTexture.active;
            try
            {
                if(!screenColorPixel){screenColorPixel=new Texture2D(1,1,TextureFormat.RGBA32,false,false);screenColorPixel.hideFlags=HideFlags.HideAndDontSave;}
                RenderTexture.active=null;
                int x=Mathf.Clamp(Mathf.FloorToInt(point.x),0,Screen.width-1),y=Mathf.Clamp(Screen.height-1-Mathf.FloorToInt(point.y),0,Screen.height-1);
                screenColorPixel.ReadPixels(new Rect(x,y,1,1),0,0,false);screenColorPixel.Apply(false,false);
                Color selected=screenColorPixel.GetPixel(0,0);selected.a=1;
                if(mode==1&&!unlockAlphaColors){float gray=selected.grayscale;selected=new Color(gray,gray,gray,gray);}
                else if(mode==0&&mainTransparency)selected.a=selected.grayscale;
                UsePickedColor(selected);
                Message("Picked the visible color from the game view, including its lighting.");
            }
            catch(Exception ex){Message("Screen color could not be sampled: "+ex.Message);}
            finally{RenderTexture.active=previous;pickingScreenColor=false;}
        }
        // By Claude (0.43.49): multi-mesh main-color strokes read the shared paint color
        // preference, not paintColor, so a picked color is stored there as well.
        private void UsePickedColor(Color selected)
        {
            paintColor=selected;
            ColorPreferences.Set(PaintColorPreferenceId,selected);
            if(PaintAcrossCheckedMeshes&&MultiPaintsMainColor)ColorPreferences.Set(SharedInkPreference,selected);
            UseBakeColor(selected); // By Claude (0.43.79): Bake effects color follows the Eyedropper
        }
        private void DisposeEyedropper()
        {
            SupersedeScreenPick();
            if(screenColorPixel)UnityEngine.Object.Destroy(screenColorPixel);screenColorPixel=null;
        }
    }
}
