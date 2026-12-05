using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private int uvModelHoverIsland = -1, uvModelPressedIsland = -1;
        private Vector2 uvModelPress;
        private readonly Dictionary<Renderer, UvModelPose> uvModelPoses = new Dictionary<Renderer, UvModelPose>();
        private Renderer[] uvModelScene;
        private float uvModelSceneDue;
        private int uvModelRevision;
        private readonly List<Vector3> uvModelCapture = new List<Vector3>();

        private sealed class UvModelSlot
        {
            internal BrushSurface Tree;
            internal int Revision;
        }

        // All slots on one renderer use the same posed positions. The highlight
        // reads these too so it follows the very same geometry as the pick.
        private sealed class UvModelPose
        {
            internal Mesh Mesh, Baked;
            internal readonly BrushGeometryStamp Stamp = new BrushGeometryStamp();
            internal int Frame = -1, Revision, MaterialFrame = -1;
            internal Material[] Materials;
            internal Matrix4x4 Matrix;
            internal Vector3[] Points;
            internal float NextCapture;
            internal readonly Dictionary<int, UvModelSlot> Slots = new Dictionary<int, UvModelSlot>();
        }

        private void ClearUvModelPick()
        {
            CancelUvModelPointer();
            foreach (var pose in uvModelPoses.Values) if (pose.Baked) UnityEngine.Object.Destroy(pose.Baked);
            uvModelPoses.Clear();
            uvModelCapture.Clear();
            uvModelScene = null;
        }

        private void CancelUvModelPointer()
        {
            uvModelPressedIsland = -1;
            uvModelHoverIsland = -1;
        }

        private UvModelPose UvModelCacheFor(Renderer renderer, Mesh mesh)
        {
            UvModelPose pose;
            if (!uvModelPoses.TryGetValue(renderer, out pose) || pose.Mesh != mesh)
            {
                if (pose != null && pose.Baked) UnityEngine.Object.Destroy(pose.Baked);
                uvModelPoses[renderer] = pose = new UvModelPose { Mesh = mesh };
            }
            return pose;
        }

        // Unity 5.6 returns a fresh array from sharedMaterials. Sample only once
        // per renderer and frame for all pointer events, slots and highlight draws.
        private Material[] UvModelMaterials(Renderer renderer, Mesh mesh)
        {
            var cache = UvModelCacheFor(renderer, mesh);
            if (cache.MaterialFrame != Time.frameCount)
            {
                cache.Materials = renderer.sharedMaterials;
                cache.MaterialFrame = Time.frameCount;
            }
            return cache.Materials;
        }

        private UvModelPose UvModelPoseFor(Renderer renderer, Mesh mesh, bool editable)
        {
            var pose = UvModelCacheFor(renderer, mesh);
            var matrix = renderer.localToWorldMatrix;
            var skin = renderer as SkinnedMeshRenderer;
            float now = Time.realtimeSinceStartup;
            if (pose.Points != null && pose.Matrix.Equals(matrix))
            {
                if (!skin || pose.Frame == Time.frameCount) return pose;
                pose.Frame = Time.frameCount;
                if (now < pose.NextCapture && (!editable || !pose.Stamp.Changed(skin))) return pose;
            }
            var source = mesh;
            var transform = matrix;
            if (skin)
            {
                if (!pose.Baked)
                {
                    pose.Baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    pose.Baked.MarkDynamic();
                }
                skin.BakeMesh(pose.Baked);
                source = pose.Baked;
                // The baked positions already contain the renderer's scale.
                transform = Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one);
                if (editable) pose.Stamp.Capture(skin);
            }
            source.GetVertices(uvModelCapture);
            bool changed = pose.Points == null || pose.Points.Length != uvModelCapture.Count;
            if (changed) pose.Points = new Vector3[uvModelCapture.Count];
            for (int i = 0; i < uvModelCapture.Count; i++)
            {
                Vector3 point = transform.MultiplyPoint3x4(uvModelCapture[i]);
                if (!pose.Points[i].Equals(point)) { pose.Points[i] = point; changed = true; }
            }
            if (changed) pose.Revision = ++uvModelRevision;
            pose.Matrix = matrix;
            pose.Frame = Time.frameCount;
            pose.NextCapture = now + .15f;
            return pose;
        }

        private Vector3[] UvModelWorldPositions(UvEditPart part, out int revision)
        {
            var pose = UvModelPoseFor(part.Renderer, part.Mesh, true);
            revision = pose.Revision;
            return pose.Points;
        }

        private PaintCutout UvModelCutout(Renderer renderer, int slotIndex, Mesh mesh, Material material)
        {
            if (rawCamera && rawTextureOn3D && rawTextureOpacity > 0f)
                foreach (var source in rawSources)
                    if (source.Renderer == renderer && source.Slot == slotIndex && source.Image) return null;
            return ResolvePaintCutout(renderer, slotIndex, mesh, material, null, true);
        }

        private static CullMode UvModelCullMode(Renderer renderer, Material material)
        {
            CullMode mode = CullMode.Back;
            if (material.HasProperty("_Cull"))
                mode = (CullMode)material.GetInt("_Cull");
            else if (material.HasProperty("_CullMode"))
                mode = (CullMode)material.GetInt("_CullMode");
            else if (material.shader)
            {
                string name = material.shader.name;
                if (name.StartsWith("Sprites/", StringComparison.OrdinalIgnoreCase) ||
                    name.IndexOf("two-sided", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("two sided", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("doublesided", StringComparison.OrdinalIgnoreCase) >= 0)
                    mode = CullMode.Off;
            }
            if (mode != CullMode.Off && renderer.localToWorldMatrix.determinant < 0f)
                mode = mode == CullMode.Back ? CullMode.Front : CullMode.Back;
            return mode;
        }

        private bool UvModelFace(Renderer renderer, Mesh mesh, int index, Material material,
            Ray ray, float reach, bool editable, out BrushSurface.Hit hit)
        {
            var pose = UvModelPoseFor(renderer, mesh, editable);
            UvModelSlot entry;
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, index);
            if (!pose.Slots.TryGetValue(submesh, out entry))
            {
                entry = new UvModelSlot { Tree = new BrushSurface(pose.Points, mesh.GetTriangles(submesh)), Revision = pose.Revision };
                pose.Slots.Add(submesh, entry);
            }
            else if (entry.Revision != pose.Revision)
            {
                entry.Tree.Refit(pose.Points);
                entry.Revision = pose.Revision;
            }
            var mask = UvModelCutout(renderer, index, mesh, material);
            var cull = UvModelCullMode(renderer, material);
            BrushSurface.FaceVisibility facing = null;
            if (cull != CullMode.Off)
            {
                Vector3 towards = cull == CullMode.Front ? ray.direction : -ray.direction;
                var points = pose.Points;
                facing = delegate(int a, int b, int c, float v, float w)
                {
                    return Vector3.Dot(Vector3.Cross(points[b] - points[a], points[c] - points[a]), towards) > 0f;
                };
            }
            return entry.Tree.Raycast(ray, reach, mask, facing, out hit);
        }

        private static bool UvModelInRay(Camera camera, Renderer renderer, Ray ray, float reach, bool editable = false)
        {
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) return false;
            // Unity can leave a skinned renderer's broad-phase bounds at the
            // previous pose until camera culling. Our editable slot BVH already
            // tests its current posed bounds, including animated limbs.
            if (editable && renderer is SkinnedMeshRenderer) return true;
            Bounds bounds = renderer.bounds;
            float enter;
            return bounds.Contains(ray.origin) || (bounds.IntersectRay(ray, out enter) && enter <= reach);
        }

        private int PickUvModelIsland(Camera camera, Ray ray)
        {
            if (!camera || !UvEditing || !uvPickIsland || !UvTargetCurrent()) return -1;
            float closest = float.PositiveInfinity;
            int island = -1;
            foreach (var part in uvParts)
            {
                var renderer = part.Renderer;
                if (!UvModelInRay(camera, renderer, ray, closest, true)) continue;
                var materials = UvModelMaterials(renderer, part.Mesh);
                foreach (int index in part.Slots)
                {
                    if (index >= materials.Length || !PaintSurfaceVisibility.DrawsPaintSurface(renderer, materials[index])) continue;
                    BrushSurface.Hit hit;
                    if (!UvModelFace(renderer, part.Mesh, index, materials[index], ray, closest, true, out hit) ||
                        hit.Distance >= closest || camera.WorldToViewportPoint(hit.Point).z > camera.farClipPlane) continue;
                    // Identical UV values on two sleeves have distinct physical
                    // vertices. Use the hit triangle's actual mesh vertex index.
                    island = uvIslands.IslandOf[part.Offset + hit.A];
                    closest = hit.Distance;
                }
            }
            if (island < 0 || (uvSolo || uvFocus) && uvIsland >= 0 && island != uvIsland) return -1;
            return UvModelOccluded(camera, ray, closest - .000015f) ? -1 : island;
        }

        private bool UvModelOccluded(Camera camera, Ray ray, float limit)
        {
            // Include other characters and Studio props. Restrict triangle reads
            // to renderers whose bounds are actually between the hit and camera.
            float now = Time.realtimeSinceStartup;
            if (uvModelScene == null || now >= uvModelSceneDue)
            {
                uvModelScene = UnityEngine.Object.FindObjectsOfType<Renderer>();
                uvModelSceneDue = now + 1f;
            }
            foreach (var renderer in uvModelScene)
            {
                if (!(renderer is SkinnedMeshRenderer || renderer is MeshRenderer) ||
                    !UvModelInRay(camera, renderer, ray, limit)) continue;
                var mesh = ClothingUvController.MeshForRenderer(renderer);
                if (!mesh) continue;
                UvEditPart included = null;
                foreach (var part in uvParts)
                    if (part.Renderer == renderer) { included = part; break; }
                var materials = UvModelMaterials(renderer, mesh);
                if (included != null && included.Slots.Count == materials.Length) continue;
                for (int i = 0; i < materials.Length; i++)
                {
                    int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, i);
                    if (included != null && included.Slots.Contains(i) || submesh < 0 || mesh.GetTopology(submesh) != MeshTopology.Triangles ||
                        !PaintSurfaceVisibility.DrawsPaintSurface(renderer, materials[i])) continue;
                    BrushSurface.Hit hit;
                    try
                    {
                        if (UvModelFace(renderer, mesh, i, materials[i], ray, limit, false, out hit) && hit.Distance < limit) return true;
                    }
                    // An unreadable external mesh blocks conservatively, just as
                    // it does for the other visible-surface picking tools.
                    catch (UnityException) { return true; }
                    catch (System.IO.IOException) { return true; }
                    catch (ArgumentException) { return true; }
                }
            }
            return false;
        }

        private void ApplyUvModelPick(int island, bool select)
        {
            uvModelHoverIsland = island;
            if (!select || island < 0) return;
            uvStacked.Clear();
            uvOverlaps.Clear();
            activeStackedVertex = -1;
            SelectUvIsland(island);
        }

        private void HandleUvModelPointer(Event e, bool suspended)
        {
            if (!uvPickIsland || suspended || !GUI.enabled || e.alt || AltKey.Held ||
                Input.GetMouseButton(1) || Input.GetMouseButton(2) ||
                GUIUtility.hotControl != 0 || uvMouseId != 0 || uvBoxHeld || MirrorPositioning ||
                UvSpreadActive || (uvMirrorEnabled && uvPickPair) || HasPendingConfirmation || uvRoomReview != null ||
                Busy || !CanEditTarget || picker.IsOpen || pickingScreenColor || e.type == EventType.Ignore)
            {
                CancelUvModelPointer();
                return;
            }
            bool down = e.type == EventType.MouseDown && e.button == 0;
            bool up = e.rawType == EventType.MouseUp && e.button == 0;
            if (e.type == EventType.MouseDrag && (uvModelPress - e.mousePosition).sqrMagnitude > 16f)
                uvModelPressedIsland = -1;
            if (e.type != EventType.Repaint && !down && !up) return;
            var camera = Camera.main;
            var point = e.mousePosition;
            if (!camera || !camera.pixelRect.Contains(new Vector2(point.x, Screen.height - point.y)) ||
                PointerOverPaintUi(point))
            {
                CancelUvModelPointer();
                return;
            }
            int island = PickUvModelIsland(camera, ScreenRay(camera, point));
            bool click = up && e.type != EventType.Used && island >= 0 && uvModelPressedIsland == island &&
                (uvModelPress - point).sqrMagnitude <= 16f;
            ApplyUvModelPick(island, click);
            if (down)
            {
                uvModelPressedIsland = island;
                uvModelPress = point;
            }
            if (up) uvModelPressedIsland = -1;
            if (down && island >= 0 || click)
            {
                GUIUtility.keyboardControl = 0;
                e.Use();
            }
        }
    }
}
