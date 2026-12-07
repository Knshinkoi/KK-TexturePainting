using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.49.0): Normals step 3, part 1. Spherize: Set direction turns each point straight
    // out from a centre, like the surface of a ball or egg. A face-centred shape follows the head.
    internal sealed partial class TexturePaintingPanel
    {
        private const int SpherizeSource = 2;
        private Vector3 spherizeCenterLocal, spherizeAxisX = Vector3.right, spherizeAxisY = Vector3.up, spherizeAxisZ = Vector3.forward;
        private Vector3 spherizeSize = Vector3.one; // relative radii: width, height, depth
        private float spherizeShown = .05f;          // ring size in the centre's local space
        private bool spherizePlaced, spherizeMoving, spherizeHeadRelative;
        // By Claude (0.49.1): the sphere's display colour (saved), and its Undo states.
        private const string SpherizeColorId = "texture-paint-spherize-color";
        private Color SpherizeColor
        {
            get { return ColorPreferences.Get(SpherizeColorId, ToolAccent(NormalsTool)); }
            set { ColorPreferences.Set(SpherizeColorId, value); }
        }
        private sealed class SphereState { internal Vector3 Center, X, Y, Z, Size; internal float Shown; internal bool Placed, HeadRelative; }
        private SphereState spherePending; // the state before a drag or slider change, recorded when the mouse is released

        private SphereState CaptureSphere()
        {
            return new SphereState { Center = spherizeCenterLocal, X = spherizeAxisX, Y = spherizeAxisY, Z = spherizeAxisZ, Size = spherizeSize, Shown = spherizeShown, Placed = spherizePlaced, HeadRelative = spherizeHeadRelative };
        }
        private void RestoreSphere(SphereState s)
        {
            if (s == null) return;
            spherizeCenterLocal = s.Center; spherizeAxisX = s.X; spherizeAxisY = s.Y; spherizeAxisZ = s.Z; spherizeSize = s.Size; spherizeShown = s.Shown; spherizePlaced = s.Placed; spherizeHeadRelative = s.HeadRelative;
        }
        private static bool SameSphere(SphereState a, SphereState b)
        {
            return a.Placed == b.Placed && a.HeadRelative == b.HeadRelative && a.Center == b.Center && a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.Size == b.Size && a.Shown == b.Shown;
        }
        private void BeginSphereChange() { if (spherePending == null) spherePending = CaptureSphere(); }
        // One Undo step for the change since BeginSphereChange (nothing when it ended where it started).
        private void FinishSphereChange()
        {
            if (spherePending == null) return;
            SphereState before = spherePending, after = CaptureSphere(); spherePending = null;
            if (!SameSphere(before, after)) PushNormalStep(new NormalStep { SphereBefore = before, SphereAfter = after });
        }
        private void ChangeSphere(Action change) { BeginSphereChange(); change(); FinishSphereChange(); }

        // By Claude (0.49.1): every point of the painted meshes (or of the selection, when one is made)
        // turned out from the sphere; by the Strength slider since 0.49.2 (100% = fully). One Undo step.
        private void SpherizeEverything()
        {
            SpherizeShape shape;
            if (!SpherizeNow(out shape)) { Message("Place the Spherize centre first."); return; }
            if (!PaintAcrossCheckedMeshes) CaptureSurface();
            var step = new NormalStep(); var scratch = new Dictionary<Renderer, NormalMesh>();
            int stamp = -Time.frameCount - 11, changed = 0; bool limited = false; string problem = null;
            foreach (var pair in NormalSurfaces())
            {
                NormalMesh m = PrepareNormalMesh(pair.Key, scratch);
                if (m.Problem != null) { problem = m.Problem; continue; }
                Vector3[] positions = pair.Value.Positions;
                if (positions == null || positions.Length != m.Working.Length) continue;
                bool[] allowed = NormalSelectionMask(pair.Key, pair.Value);
                if (allowed != null) limited = true;
                int before = changed;
                for (int v = 0; v < positions.Length; v++)
                {
                    if (allowed != null && (v >= allowed.Length || !allowed[v])) continue;
                    Vector3 want = SpherizeAt(shape, positions[v], false);
                    if (want == Vector3.zero) continue;
                    m.Working[v] = VertexNormalBrushMath.Turn(m.Working[v], VertexNormalBrushMath.RestFromWorld(NormalRestToWorld(m, v, stamp), want), Mathf.Clamp01(normalsStrength)); // By Claude (0.49.2): Strength
                    changed++;
                }
                if (changed == before) continue;
                CommitPaintedNormals(pair.Key, m.Working);
                step.Renderers.Add(pair.Key); step.Before.Add(m.StrokeStart); step.After.Add((Vector3[])m.Working.Clone());
            }
            normalsVersion++;
            PushNormalStep(step);
            if (changed == 0) Message(problem ?? (limited ? "No selected points to change." : "No points to change."));
            else Message("Spherized " + changed.ToString("N0") + (limited ? " selected points." : " points.") + " " + PaintUndoShortcut.Label + " undoes it.");
        }

        private Transform SpherizeFrame()
        {
            if (!character) return null;
            return spherizeHeadRelative && character.objHeadBone ? character.objHeadBone.transform : character.transform;
        }

        // Keep the familiar face centre when the face is checked.
        private void PlaceSpherizeOnTargets()
        {
            if (!character) { Message("Load a character first."); return; }
            Bounds bounds = new Bounds(); bool any = false, face = false;
            foreach (var pair in NormalSurfaces())
            {
                if (NormalPaintProblemThisFrame(pair.Key) != null) continue;
                bool isFace = ClothingUvController.PartOf(character, pair.Key) == CharacterUvPart.Face;
                if (isFace && !face) { any = false; face = true; }
                if (face && !isFace) continue;
                if (!any) { bounds = pair.Key.bounds; any = true; } else bounds.Encapsulate(pair.Key.bounds);
            }
            if (!any) { Message("Choose or check a mesh first, then place the centre."); return; }
            spherizeHeadRelative = face;
            Transform frame = SpherizeFrame();
            spherizeCenterLocal = frame.InverseTransformPoint(bounds.center);
            // Start with the character's right, up and forward directions.
            Transform body = character.transform;
            spherizeAxisX = frame.InverseTransformDirection(body.right).normalized;
            spherizeAxisY = frame.InverseTransformDirection(body.up).normalized;
            spherizeAxisZ = frame.InverseTransformDirection(body.forward).normalized;
            float lossy = Mathf.Max(1e-6f, frame.lossyScale.x);
            spherizeShown = Mathf.Max(bounds.extents.x, bounds.extents.y) / lossy;
            spherizePlaced = true;
        }

        private struct SpherizeShape { internal Vector3 Center, X, Y, Z; }

        private bool SpherizeNow(out SpherizeShape shape)
        {
            shape = new SpherizeShape();
            Transform frame = SpherizeFrame();
            if (!spherizePlaced || !frame) return false;
            shape.Center = frame.TransformPoint(spherizeCenterLocal);
            shape.X = frame.TransformDirection(spherizeAxisX).normalized;
            shape.Y = frame.TransformDirection(spherizeAxisY).normalized;
            shape.Z = frame.TransformDirection(spherizeAxisZ).normalized;
            return true;
        }

        // The world direction for a point. The mirrored side uses the mirror image of the shape,
        // so both sides come out as exact mirror images.
        private Vector3 SpherizeAt(SpherizeShape shape, Vector3 point, bool mirrored)
        {
            if (!mirrored) return VertexNormalBrushMath.Spherize(point, shape.Center, shape.X, shape.Y, shape.Z, spherizeSize);
            Vector3 there = TexturePaintSurface.ReflectPoint(point, MirrorOrigin, MirrorNormal);
            Vector3 d = VertexNormalBrushMath.Spherize(there, shape.Center, shape.X, shape.Y, shape.Z, spherizeSize);
            return d == Vector3.zero ? d : TexturePaintSurface.ReflectDirection(d, MirrorNormal);
        }

        private bool SpherizeActive { get { return normalsMode == 0 && normalsSource == SpherizeSource; } }

        private bool SpherizeCenterHit(Camera camera, Vector2 mouse)
        {
            SpherizeShape shape;
            if (!camera || !SpherizeActive || !SpherizeNow(out shape)) return false;
            Vector3 s = camera.WorldToScreenPoint(shape.Center);
            return s.z > 0 && Vector2.Distance(new Vector2(s.x, Screen.height - s.y), mouse) <= 12f;
        }

        // The centre follows the pointer across the view, at its own depth.
        private void MoveSpherizeCenter(Camera camera, Vector2 mouse)
        {
            SpherizeShape shape; Transform frame = SpherizeFrame();
            if (!camera || !frame || !SpherizeNow(out shape)) return;
            var plane = new Plane(-camera.transform.forward, shape.Center);
            Ray ray = ScreenRay(camera, mouse); float along;
            if (!plane.Raycast(ray, out along)) return;
            spherizeCenterLocal = frame.InverseTransformPoint(ray.GetPoint(along));
        }

        // By Claude (0.49.1): the pointer is over something on the model that can be dragged.
        private bool NormalsHandleHover(Camera camera, Vector2 mouse)
        { return SpherizeCenterHit(camera, mouse) || (normalsMode == 0 && normalsSource == 1 && NormalsGizmoTipHit(camera, mouse)); }

        // By Claude (0.50.0): rotating the sphere by dragging one of its rings (it turns around that ring's
        // axis). Ring 0 lies across width/height (turns around depth), 1 across width/depth (turns around
        // height), 2 across height/depth (turns around width).
        private int spherizeRotateRing = -1;
        private Vector2 spherizeRotateMouse;

        private void RingVectors(SpherizeShape shape, float r, int ring, out Vector3 a, out Vector3 b, out Vector3 axis)
        {
            if (ring == 0) { a = shape.X * r * spherizeSize.x; b = shape.Y * r * spherizeSize.y; axis = shape.Z; }
            else if (ring == 1) { a = shape.X * r * spherizeSize.x; b = shape.Z * r * spherizeSize.z; axis = shape.Y; }
            else { a = shape.Y * r * spherizeSize.y; b = shape.Z * r * spherizeSize.z; axis = shape.X; }
        }

        private float SpherizeRingRadius() { Transform frame = SpherizeFrame(); return frame ? spherizeShown * Mathf.Max(1e-6f, frame.lossyScale.x) : 0f; }

        // The ring under the pointer (within 7 pixels of its line), or -1.
        private int SpherizeRingHit(Camera camera, Vector2 mouse)
        {
            SpherizeShape shape;
            if (!camera || !SpherizeActive || !SpherizeNow(out shape)) return -1;
            float r = SpherizeRingRadius(), best = 7f; int found = -1;
            for (int ring = 0; ring < 3; ring++)
            {
                Vector3 a, b, axis; RingVectors(shape, r, ring, out a, out b, out axis);
                Vector2 prior = Vector2.zero; bool havePrior = false;
                for (int i = 0; i <= 48; i++)
                {
                    float t = i * Mathf.PI * 2f / 48f;
                    Vector3 s = camera.WorldToScreenPoint(shape.Center + a * Mathf.Cos(t) + b * Mathf.Sin(t));
                    if (s.z <= 0) { havePrior = false; continue; }
                    Vector2 p = new Vector2(s.x, Screen.height - s.y);
                    if (havePrior)
                    {
                        float d = SegmentDistance(mouse, prior, p);
                        if (d < best) { best = d; found = ring; }
                    }
                    prior = p; havePrior = true;
                }
            }
            return found;
        }

        private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a; float l = ab.sqrMagnitude;
            float t = l > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / l) : 0f;
            return (a + ab * t - p).magnitude;
        }

        // Turns the sphere around the dragged ring's axis by the angle the pointer travelled around the
        // centre on that ring's plane.
        private void RotateSpherize(Camera camera, Vector2 mouse)
        {
            SpherizeShape shape; Transform frame = SpherizeFrame();
            if (!camera || !frame || spherizeRotateRing < 0 || !SpherizeNow(out shape)) return;
            Vector3 a, b, axis; RingVectors(shape, 1f, spherizeRotateRing, out a, out b, out axis);
            var plane = new Plane(axis, shape.Center);
            Ray from = ScreenRay(camera, spherizeRotateMouse), to = ScreenRay(camera, mouse);
            float d0, d1;
            if (Mathf.Abs(Vector3.Dot(to.direction, axis)) < .05f || !plane.Raycast(from, out d0) || !plane.Raycast(to, out d1)) { spherizeRotateMouse = mouse; return; }
            float angle = VertexNormalBrushMath.TurnAngle(from.GetPoint(d0) - shape.Center, to.GetPoint(d1) - shape.Center, axis);
            spherizeRotateMouse = mouse;
            if (Mathf.Abs(angle) < 1e-4f) return;
            angle = Mathf.Clamp(angle, -30f, 30f);
            Quaternion turn = Quaternion.AngleAxis(angle, frame.InverseTransformDirection(axis).normalized);
            Vector3 x = turn * spherizeAxisX, y = turn * spherizeAxisY;
            VertexNormalBrushMath.Orthonormal(ref x, ref y, out spherizeAxisZ);
            spherizeAxisX = x; spherizeAxisY = y;
        }

        // 0 nothing to drag, 1 something to move (the centre dot, the arrow tip), 2 a ring to turn.
        private int NormalsHandleUnder(Camera camera, Vector2 mouse)
        {
            if (NormalsHandleHover(camera, mouse)) return 1;
            return SpherizeRingHit(camera, mouse) >= 0 ? 2 : 0;
        }

        // Repaint: the centre dot and three rings showing the shape.
        private void DrawSpherizeGizmo(Camera camera)
        {
            SpherizeShape shape; Transform frame = SpherizeFrame();
            if (!camera || !frame || !SpherizeNow(out shape)) return;
            Color color = SpherizeColor; // By Claude (0.49.1): the chosen sphere colour
            float r = spherizeShown * Mathf.Max(1e-6f, frame.lossyScale.x);
            for (int ring = 0; ring < 3; ring++) // By Claude (0.50.0): the ring being turned shows white
            {
                Vector3 a, b, axis; RingVectors(shape, r, ring, out a, out b, out axis);
                Ring(camera, shape.Center, a, b, spherizeRotateRing == ring ? Color.white : color);
            }
            Vector3 c = camera.WorldToScreenPoint(shape.Center);
            if (c.z <= 0) return;
            Vector2 at = new Vector2(c.x, Screen.height - c.y);
            DrawBrushBoundary(at, 8f, spherizeMoving ? Color.white : color, 2f);
            DrawBrushBoundary(at, 2f, color, 2f);
        }

        private void Ring(Camera camera, Vector3 center, Vector3 a, Vector3 b, Color color)
        {
            Vector2 prior = Vector2.zero; bool havePrior = false;
            for (int i = 0; i <= 48; i++)
            {
                float t = i * Mathf.PI * 2f / 48f;
                Vector3 s = camera.WorldToScreenPoint(center + a * Mathf.Cos(t) + b * Mathf.Sin(t));
                if (s.z <= 0) { havePrior = false; continue; }
                Vector2 p = new Vector2(s.x, Screen.height - s.y);
                if (havePrior) Line(prior, p, color, 1.5f);
                prior = p; havePrior = true;
            }
        }

        private void DrawSpherizeOptions(UiTheme theme, Color accent)
        {
            GUILayout.BeginHorizontal();
            // By Claude (0.50.1): "Reset position" (was "Centre on the head"); it also undoes turns since 0.50.0.
            if (GUILayout.Button(new GUIContent(spherizePlaced ? "Reset position" : "Place the centre", spherizePlaced
                ? "Put the sphere back in the middle of the meshes being edited and turn it upright. When the face is included, the sphere centres on the face. Width, Height and Depth stay as they are. One Undo (" + PaintUndoShortcut.Label + ")."
                : "Place the centre in the middle of the meshes being edited, with the face taking priority when included. Then drag the centre dot to move it and a ring to turn it.")))
                Attempt(delegate { ChangeSphere(PlaceSpherizeOnTargets); });
            if (GUILayout.Button(new GUIContent("Reset proportions", "Set Width, Height and Depth back to 100%, so the shape is a round ball again. Its position and turn stay. One Undo (" + PaintUndoShortcut.Label + ")."))) ChangeSphere(delegate { spherizeSize = Vector3.one; }); // By Claude (0.50.1): was "Round"
            GUILayout.EndHorizontal();
            // By Claude (0.49.1)
            if (GUILayout.Button(new GUIContent("Spherize all", "Turn every point of the painted meshes out from the sphere at once, by the Strength slider (100% turns them fully; lower values blend with how they face now). " +
                "With a selection made (Select area), only the selected points change. One Undo (" + PaintUndoShortcut.Label + ").")))
                Attempt(SpherizeEverything);
            Vector3 oldSize = spherizeSize;
            GUILayout.Label(spherizePlaced ? "Drag the centre dot to move the sphere; drag a ring to turn it around that ring's axis." : "Place the centre first.", theme.MeshDetail); // By Claude (0.50.0)
            spherizeSize.x = PaintSlider("Width", spherizeSize.x * 100, 1, 400, "%", // By Claude (0.50.0): down to 1% (0.49.5: 5%)
                "Stretch the shape sideways. Wider makes the sides of the face turn less to the side (flatter shading across the cheeks).", theme, false) / 100;
            spherizeSize.y = PaintSlider("Height", spherizeSize.y * 100, 1, 400, "%",
                "Stretch the shape up and down. Taller makes the forehead and chin turn less up and down.", theme, false) / 100;
            spherizeSize.z = PaintSlider("Depth", spherizeSize.z * 100, 1, 400, "%",
                "Stretch the shape front to back. Deeper makes the face turn more to the sides; shallower makes it face more to the front.", theme, false) / 100;
            // By Claude (0.49.1): a slider drag is one Undo step, recorded when the mouse is released.
            if (spherizeSize != oldSize && spherePending == null) { spherePending = CaptureSphere(); spherePending.Size = oldSize; }
            SpherizeColor = picker.Draw(SpherizeColorId, "Sphere color", SpherizeColor, theme, "Display color");
        }
    }
}
