using System;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class BakeGlossHighlight
    {
        internal static Vector3 AimLight(Vector3 normal, Vector3 towardViewer)
        {
            return 2f * Vector3.Dot(normal, towardViewer) * normal - towardViewer;
        }

        internal static float Coverage(Vector3 normal, Vector3 view, Vector3 light, Vector3 halfway,
            float cutoff, float core)
        {
            if (Vector3.Dot(normal, view) <= 0 || Vector3.Dot(normal, light) <= 0) return 0;
            float alignment = Vector3.Dot(normal, halfway);
            return Mathf.SmoothStep(0, 1, Mathf.InverseLerp(cutoff, core, alignment));
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private TexturePaintDocument glossPickTarget, glossPlacementTarget;
        private Vector3 glossViewLocal, glossLightLocal;
        private int glossPlacementRevision;
        private float glossWidth = 10, glossSoften = 1, glossStrength = 100;

        private bool GlossPlaced { get { return glossPlacementTarget == document && glossPlacementTarget != null; } }
        private bool PlacingGloss { get { return glossPickTarget != null && glossPickTarget == document && bakeOpen && bakeEffect == BakeGloss; } }

        private void DrawGlossSettings(UiTheme theme)
        {
            bool armed = PlacingGloss;
            bool before = GUI.enabled;
            GUI.enabled = before && enabled && !Busy && !gesture && !document.IsNormalMap && !UvEditing && placement == null;
            if (GUILayout.Button(new GUIContent(armed ? "Stop placing highlight" : "Place highlight",
                "Click a visible spot to aim the shine. Each click moves the same highlight. Orbiting the camera afterward leaves it in place."), armed ? theme.BakeSettingOn : theme.BakeSettingAction))
                glossPickTarget = armed ? null : document;
            GUI.enabled = before;
            if (armed) GUILayout.Label("Click the model to move the highlight. Backspace stops placing.", theme.MeshDetail);
            else if (!enabled && !GlossPlaced) GUILayout.Label("Turn on editing to place the highlight on the model.", theme.MeshDetail);
            if (GlossPlaced) DrawFormLightGuideToggle(theme);
            glossWidth = Mathf.Round(PaintSlider("Width", glossWidth, 1, 35, "°",
                "How wide the highlight spreads around the spot that catches the light. Use a small value for a thin shine.", theme, false));
            glossStrength = Mathf.Round(PaintSlider("Strength", glossStrength, 10, 200, "%",
                "How strongly the highlight shows over the texture.", theme, false));
            glossSoften = Mathf.Round(PaintSlider("Soften", glossSoften, 0, 16, " px",
                "Soften the edge of the highlight in the texture. Use 0 for a crisp cartoon edge.", theme, false));
        }

        private bool HandleGlossPick(Event e, bool overUi)
        {
            if (glossPickTarget == null) return false;
            if (!PlacingGloss || !enabled || UvEditing)
            {
                glossPickTarget = null;
                return false;
            }
            if (CancelKey.Pressed(e)) // By Claude (0.50.64): Backspace, never Escape (user rule)
            {
                glossPickTarget = null;
                e.Use();
                return true;
            }
            if (overUi || e.button != 0 || (e.type != EventType.MouseDown && e.type != EventType.MouseDrag && e.type != EventType.MouseUp)) return false;
            if (e.type == EventType.MouseDown)
            {
                GUIUtility.keyboardControl = 0;
                if (!Busy && !gesture && !multiHistory.IsOpen && PaintRoot)
                    Attempt(delegate { PickGlossHighlight(e.mousePosition); });
            }
            e.Use();
            return true;
        }

        private bool DrawGlossPlacementCursor(Rect window, Camera camera, Vector2 pointer)
        {
            if (!PlacingGloss) return false;
            if (AltKey.Held) DrawTextureToolCursor(window, false);
            else if (!inputSuspended && GUIUtility.hotControl == 0 && !PointerOverPaintUi(pointer))
            {
                TexturePaintSurface.Hit hit;
                Color ink = !Busy && PaintRaycast(camera, pointer, out hit) ? FormLightGuideInk : Color.gray;
                Circle(pointer, 7f, FormLightGuideOutline, 3f);
                Circle(pointer, 7f, ink, 1f);
            }
            return true;
        }

        private void PickGlossHighlight(Vector2 pointer)
        {
            Camera camera = Camera.main;
            TexturePaintSurface.Hit hit;
            if (!camera || !PaintRaycast(camera, pointer, out hit))
            {
                Message("Click a visible part of the painting target to place the highlight.");
                return;
            }
            TexturePaintSurface owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
            var targetPart = PaintAcrossCheckedMeshes ? multiTargets.Find(t => t.Surface == owner) : null;
            if (owner == null || (PaintAcrossCheckedMeshes && targetPart == null)) return;
            var capture = BakeNormalCapture(BakeGloss, false);
            var piece = targetPart != null
                ? MakeBakePiece(targetPart.Document, targetPart.Renderer, targetPart.Slot, owner, targetPart.Original, true, capture)
                : MakeBakePiece(document, target, slot, owner, SourceMaterial(), true, capture);
            int index = hit.Face * 3;
            int a = piece.Triangles[index], b = piece.Triangles[index + 1], c = piece.Triangles[index + 2];
            if (piece.Faces != null && !piece.Faces.Contains(hit.Face))
            {
                Message("Click a selected face to place the highlight inside the selection.");
                return;
            }
            Vector3 weights = PaintPathCurve.Barycentric(hit.Point, piece.Positions[a], piece.Positions[b], piece.Positions[c]);
            var normals = BakeMore.PointNormals(piece.Positions, piece.Normals, piece.Triangles, piece.Faces);
            Vector3 normal = (normals[a] * weights.x + normals[b] * weights.y + normals[c] * weights.z).normalized;
            if (piece.FormMaps != null)
                normal = (normal + piece.FormMaps.DeltaSampler(null)(hit.Face, a, b, c, weights)).normalized;
            Vector3 view = camera.orthographic ? -camera.transform.forward : (camera.transform.position - hit.Point).normalized;
            if (Vector3.Dot(normal, view) <= 0) normal = hit.Normal;
            if (Vector3.Dot(normal, view) <= 0)
            {
                Message("Choose a spot that faces the camera to place the highlight.");
                return;
            }
            Transform frame = PaintRoot;
            glossViewLocal = frame.InverseTransformDirection(view);
            glossLightLocal = frame.InverseTransformDirection(BakeGlossHighlight.AimLight(normal, view));
            glossPlacementTarget = document;
            glossPlacementRevision++;
            if (bakeJob != null && bakeJob.Effect == BakeGloss && !bakeJob.AsSelection && !bakeJob.Cancel)
                bakeJob.GlossMoved = true;
            else if (bakePreview != null && bakePreview.Effect == BakeGloss && bakeJob == null)
                StartBakeEffect(BakeGloss);
            else Message("Highlight placed. Click another spot to move it, or preview it in Bake effects.");
        }

        private static float[] RasterizeSurfaceLight(BakePiece piece, BakeFrame frame, int effect, int width, int height, Func<bool> cancel)
        {
            var normals = BakeMore.PointNormals(piece.Positions, piece.Normals, piece.Triangles, piece.Faces);
            var delta = piece.FormMaps == null ? null : piece.FormMaps.DeltaSampler(cancel);
            bool gloss = effect == BakeGloss, dust = effect == BakeDust;
            float none, scale;
            BakeMore.DustRange(frame.DustSpread, out none, out scale);
            float[] vertex = gloss ? null : dust ? BakeMore.Dust(normals, frame.Up, frame.DustSpread) : BakeMore.TopLight(normals, frame.Light);
            Vector3 halfway = (frame.GlossView + frame.GlossLight).normalized;
            float cutoff = Mathf.Cos(frame.GlossAngle), core = Mathf.Cos(frame.GlossAngle * .93f);
            return AmbientOcclusionBake.RasterizeSamples(piece.UV, piece.Triangles, piece.Faces, null, width, height,
                piece.Scale, piece.Offset, piece.Repeat, delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    if (gloss && piece.Cutout != null && !piece.Cutout.IsVisible(a, b, c, weights.y, weights.z)) return -1;
                    Vector3 normal = (normals[a] * weights.x + normals[b] * weights.y + normals[c] * weights.z).normalized;
                    Vector3 offset = delta == null ? Vector3.zero : delta(face, a, b, c, weights);
                    Vector3 mapped = offset.sqrMagnitude > 0f ? (normal + offset).normalized : normal;
                    if (gloss) return BakeGlossHighlight.Coverage(mapped, frame.GlossView, frame.GlossLight, halfway, cutoff, core);
                    // Preserve the original interpolation on curved triangles when the map is flat.
                    float baseline = vertex[a] * weights.x + vertex[b] * weights.y + vertex[c] * weights.z;
                    float change = dust ? BakeMore.DustFacing(Vector3.Dot(mapped, frame.Up), none, scale)
                        - BakeMore.DustFacing(Vector3.Dot(normal, frame.Up), none, scale)
                        : .5f * Vector3.Dot(mapped - normal, frame.Light);
                    return Mathf.Clamp01(baseline + change);
                }, cancel);
        }
    }
}
