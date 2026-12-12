using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool mirrorSection = true, mirrorRenderFailed;
        private bool showMirrorPlane = true;
        private bool showMirroredCursor = true;
        private float mirrorOpacity = .12f;
        private Material mirrorOverlay;
        internal const string MirrorActionsHelp =
            "Copy 3D strokes, including the Normals brush, Path selections, and pattern borders that follow a path across this plane. " +
            "With several meshes checked, mirroring uses matching surfaces in the checked group. The 2D view has its own mirror controls.";
        private const string NormalsMirrorHelp =
            "Mirror the Normals brush across this plane on the model. Each side uses its own surface and selection. " +
            "With several meshes checked, the mirror looks for a matching surface among those meshes.";

        private void DrawMirror(UiTheme theme)
        {
            // By Claude (0.43.30): the toolbar has this switch as an icon in its first row.
            if(!toolbarFlow)showMirror=GUILayout.Toggle(showMirror,new GUIContent("Mirror painting across an adjustable plane",
                tool == NormalsTool ? NormalsMirrorHelp : MirrorActionsHelp));
            if(!showMirror)return;
            GUILayout.BeginVertical(theme.MeshPanel);
            if(!SectionHeader("Mirror plane",ref mirrorSection,theme.SectionHeader)){GUILayout.EndVertical();return;}
            showMirrorPlane=GUILayout.Toggle(showMirrorPlane,new GUIContent("Show mirror plane","Show the plane's tint, grid and outline. In multi-mesh mode the guide fits all visible checked meshes. Surfaces in front of it hide the guide. Hiding it keeps the same mirror position and rotation for painting."));
            showMirroredCursor=GUILayout.Toggle(showMirroredCursor,new GUIContent("Show mirrored cursor","Show the second cursor on the 3D model for painting, the Normals brush, and Brush selection. This includes the mirrored image outline when using an image brush. The mirror continues to edit when the cursor is hidden. Starts on each game session."));
            if(GUILayout.Button(new GUIContent("Reset mirror","Put the mirror back at the character's center and reset its rotation to left/right mirroring.")))CenterMirror();
            GUILayout.BeginHorizontal();
            if(GUILayout.Button(new GUIContent("Left / right","Turn the mirror to copy between the character's left and right sides.")))mirrorRotation=Vector3.zero;
            if(GUILayout.Button(new GUIContent("Front / back","Turn the mirror to copy between the character's front and back.")))mirrorRotation=new Vector3(0,90,0);
            if(GUILayout.Button(new GUIContent("Top / bottom","Turn the mirror to copy between areas above and below it.")))mirrorRotation=new Vector3(0,0,90);
            GUILayout.EndHorizontal();
            mirrorPosition.x=Slider("Side to side",mirrorPosition.x*1000,-2000,2000," mm")/1000;
            mirrorPosition.y=Slider("Up / down",mirrorPosition.y*1000,-1000,3000," mm")/1000;
            mirrorPosition.z=Slider("Forward / back",mirrorPosition.z*1000,-2000,2000," mm")/1000;
            mirrorRotation.x=Slider("Rotation X",mirrorRotation.x,-180,180,"°");
            mirrorRotation.y=Slider("Rotation Y",mirrorRotation.y,-180,180,"°");
            mirrorRotation.z=Slider("Rotation Z",mirrorRotation.z,-180,180,"°");
            if(showMirrorPlane)
            {
                mirrorColor=picker.Draw("texture-paint-mirror","Mirror plane color",mirrorColor,theme,"Display color");
                mirrorOpacity=Slider("Mirror tint opacity",mirrorOpacity*100,0,40,"%")/100;
            }
            GUILayout.Label("Mirrored edits need a nearby matching surface. Empty space is skipped.",theme.MeshDetail);
            GUILayout.EndVertical();
        }

        // By Claude (0.50.2): where a dab lands on the other side of the mirror plane. Single mesh: on the
        // painted mesh, as before. Multi-mesh: the nearest matching spot on any checked mesh (the other
        // glove, the other shoe, the other half of the face), which then paints like any multi-mesh dab.
        private bool MirrorDabHit(TexturePaintSurface.Hit hit, float radius, out TexturePaintSurface.Hit mirror, out TexturePaintSurface owner,
            Func<TexturePaintSurface, TexturePaintSurface.Hit, bool> accepts = null, bool forNormals = false, TexturePaintSurface brushSource = null)
        {
            mirror = new TexturePaintSurface.Hit(); owner = null;
            if (!PaintRoot) return false;
            if (!PaintAcrossCheckedMeshes)
            {
                owner = surface;
                return surface != null && surface.MirrorBrushHit(hit, MirrorOrigin, MirrorNormal, radius, out mirror, brushSource) &&
                    (mirror.Point - hit.Point).sqrMagnitude > 1e-10f && (accepts == null || accepts(surface, mirror));
            }
            Camera camera = Camera.main;
            if (!camera) return false;
            CollectMultiBlockers(camera, forNormals);
            Vector3 origin = MirrorOrigin, normal = MirrorNormal;
            Vector3 expected = TexturePaintSurface.ReflectPoint(hit.Point, origin, normal);
            float best = float.PositiveInfinity;
            foreach (var t in multiViewTargets)
            {
                if (!t.Visible || t.Surface == null || t.Surface.Surface == null) continue;
                Bounds near = t.Surface.Bounds; near.Expand(.02f);
                if (!near.Contains(expected)) continue;
                TexturePaintSurface.Hit candidate;
                if (!t.Surface.MirrorBrushHit(hit, origin, normal, radius, out candidate, brushSource) ||
                    (candidate.Point - hit.Point).sqrMagnitude <= 1e-10f || (accepts != null && !accepts(t.Surface, candidate))) continue;
                float d = (candidate.Point - expected).sqrMagnitude;
                if (d < best) { best = d; mirror = candidate; owner = t.Surface; }
            }
            return owner != null;
        }

        private void RenderMirrorPlane(Camera camera)
        {
            if (paintIdle) return; // By Claude (0.50.228): the window is closed and nothing needs the plugin
            if (disposed || !active || !enabled || !showMirror || !showMirrorPlane || surface == null || !PaintRoot || // By Claude (0.50.2): also in multi-mesh
                !camera || camera != Camera.main || HasPendingConfirmation || mirrorRenderFailed) return;
            try
            {
                if (!mirrorOverlay)
                {
                    Shader shader = Shader.Find("Hidden/Internal-Colored");
                    if (!shader) throw new InvalidOperationException("The mirror display shader is unavailable.");
                    mirrorOverlay = new Material(shader); mirrorOverlay.hideFlags = HideFlags.HideAndDontSave;
                    mirrorOverlay.SetInt("_SrcBlend", 5); mirrorOverlay.SetInt("_DstBlend", 10);
                    // Render against the camera's scene depth without writing our own depth.
                    // The guide must not cover nearer body/clothing or obscure later guides.
                    mirrorOverlay.SetInt("_Cull", 0); mirrorOverlay.SetInt("_ZWrite", 0); mirrorOverlay.SetInt("_ZTest", 4);
                }
                if (!mirrorOverlay.SetPass(0)) return;
                Vector3 center = MirrorOrigin; Quaternion rotation = MirrorOrientation;
                Vector3 up = rotation * Vector3.up, forward = rotation * Vector3.forward;
                Rect guide = MirrorGuideBounds(camera, center, up, forward);
                Vector3 bottom = up * guide.yMin, top = up * guide.yMax;
                Vector3 left = forward * guide.xMin, right = forward * guide.xMax;
                GL.PushMatrix();
                try
                {
                    GL.LoadProjectionMatrix(camera.projectionMatrix); GL.modelview = camera.worldToCameraMatrix;
                    GL.Begin(GL.QUADS);
                    try
                    {
                        GL.Color(new Color(mirrorColor.r, mirrorColor.g, mirrorColor.b, mirrorOpacity));
                        GL.Vertex(center + bottom + left); GL.Vertex(center + top + left);
                        GL.Vertex(center + top + right); GL.Vertex(center + bottom + right);
                    }
                    finally { GL.End(); }
                    GL.Begin(GL.LINES);
                    try
                    {
                        // A dozen subdivisions keep the plane legible without
                        // placing a dense mesh of distracting lines over paint.
                        for (int i = 0; i <= 12; i++)
                        {
                            float t = i / 12f;
                            bool major = i == 0 || i == 6 || i == 12;
                            Color color = major ? Color.Lerp(mirrorColor, Color.white, .25f) : mirrorColor;
                            color.a = major ? .85f : .32f; GL.Color(color);
                            Vector3 row = center + Vector3.Lerp(bottom, top, t);
                            Vector3 column = center + Vector3.Lerp(left, right, t);
                            GL.Vertex(row + left); GL.Vertex(row + right);
                            GL.Vertex(column + bottom); GL.Vertex(column + top);
                        }
                    }
                    finally { GL.End(); }
                }
                finally { GL.PopMatrix(); }
            }
            catch (Exception ex)
            {
                mirrorRenderFailed = true;
                Message("Mirror display: " + ex.Message + " Mirror painting is still available.");
            }
        }

        private Rect MirrorGuideBounds(Camera camera, Vector3 origin, Vector3 up, Vector3 forward)
        {
            if (PaintAcrossCheckedMeshes)
            {
                var group = new MirrorPlaneBounds();
                foreach (var item in multiTargets)
                {
                    if (!item.Visible || item.Surface == null || item.Surface.Positions == null ||
                        (camera.cullingMask & (1 << item.Renderer.gameObject.layer)) == 0) continue;
                    group.Include(item.Surface.Bounds, origin, up, forward);
                }
                if (group.HasBounds) return group.PaddedRect();
            }
            float extent = Mathf.Max(.1f, surface.Bounds.extents.magnitude);
            return Rect.MinMaxRect(-extent, -extent, extent, extent);
        }

        private struct MirrorPlaneBounds
        {
            private float left, right, bottom, top;
            internal bool HasBounds;

            internal void Include(Bounds bounds, Vector3 origin, Vector3 up, Vector3 forward)
            {
                Vector3 offset = bounds.center - origin;
                float x = Vector3.Dot(offset, forward), y = Vector3.Dot(offset, up);
                float halfWidth = ProjectExtent(bounds.extents, forward);
                float halfHeight = ProjectExtent(bounds.extents, up);
                left = HasBounds ? Mathf.Min(left, x - halfWidth) : x - halfWidth;
                right = HasBounds ? Mathf.Max(right, x + halfWidth) : x + halfWidth;
                bottom = HasBounds ? Mathf.Min(bottom, y - halfHeight) : y - halfHeight;
                top = HasBounds ? Mathf.Max(top, y + halfHeight) : y + halfHeight;
                HasBounds = true;
            }

            private static float ProjectExtent(Vector3 extent, Vector3 axis)
            {
                return Mathf.Abs(axis.x) * extent.x + Mathf.Abs(axis.y) * extent.y + Mathf.Abs(axis.z) * extent.z;
            }

            internal Rect PaddedRect()
            {
                float width = right - left, height = top - bottom;
                float margin = Mathf.Max(.02f, Mathf.Max(width, height) * .06f);
                float x = (left + right) * .5f, y = (bottom + top) * .5f;
                float halfWidth = Mathf.Max(.1f, width * .5f + margin);
                float halfHeight = Mathf.Max(.1f, height * .5f + margin);
                return new Rect(x - halfWidth, y - halfHeight, halfWidth * 2, halfHeight * 2);
            }
        }
        private void DisposeMirrorOverlay()
        {
            if (mirrorOverlay) UnityEngine.Object.Destroy(mirrorOverlay);
            mirrorOverlay = null;
        }
    }
}
