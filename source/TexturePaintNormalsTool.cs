using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.46.0, step 2 in 0.47.0): the Normals tool (key X). It paints the direction
    // surfaces face (vertex normals) on the body, face, clothing and accessories.
    //   Set direction: turns the surface toward the camera, or toward a picked direction (picked
    //     on the model, aimed with a 3D arrow whose round tip you drag).
    //   Restore: paints the game's own normals back.   Smooth: blends neighbouring normals.
    // A Set direction / Restore stroke turns each vertex at most Strength of the way (100% snaps);
    // Smooth builds up while you scrub. Fill selection applies the mode to the whole selection.
    // Directions are stored in the resting pose, so the shading follows each mesh as it moves.
    // Works on one mesh or on every checked mesh, with the 3D mirror. Saved with the
    // character card (ClothingUvController, "N" entries next to UV edits); one stroke is one Undo.
    internal sealed partial class TexturePaintingPanel
    {
        private const int NormalsTool = 7;
        private bool NormalsToolAvailable { get { return !toolbarDetached; } }
        private int normalsMode; // 0 set direction, 1 restore, 2 smooth
        private int normalsSource; // 0 toward the camera, 1 picked direction (0.47.0), 2 Spherize (0.49.0)
        private float normalsStrength = .5f;
        private bool showNormalLines = true, normalsStroke, normalsDirty;
        private int normalsHotControl, normalsDab, normalsVersion;
        private Vector2 normalsLast;
        private string normalsNote;
        // Picked direction and its arrow, kept relative to the character (0.47.0).
        private Vector3 normalsPickedLocal = Vector3.forward, normalsAnchorLocal;
        private bool normalsHasPicked, normalsPickArmed, normalsGizmoDrag;
        private Color normalLineColor = new Color(.55f, .8f, 1f, .95f);
        private bool normalsColorView, normalsHolding;
        private readonly Dictionary<Renderer, Vector3[]> normalsHeld = new Dictionary<Renderer, Vector3[]>();
        private NormalColorView normalColorView;

        private sealed class NormalMesh
        {
            internal Renderer Renderer;
            internal Vector3[] Working, StrokeStart, Original;
            internal float[] Reach;
            internal BoneWeight[] Weights;
            internal Matrix4x4[] Bindposes, BoneMatrices;
            internal Transform[] Bones;
            internal int BoneStamp = -1, Version = -1;
            internal bool Changed;
            internal string Problem;
            internal NormalAdjacency Adjacency;
            internal Dictionary<int, int> SmoothGroupIndices;
            internal List<int> SmoothVertices;
            internal List<float> SmoothWeights;
            internal bool[] Allowed; // By Claude (0.47.3): the selected points (null: no selection limits painting)
            internal bool SelectionChecked;
            internal long SelectionStamp; // By Claude (0.47.4): which selection Allowed was made from
        }
        private readonly Dictionary<Renderer, NormalMesh> normalStroke = new Dictionary<Renderer, NormalMesh>();
        private readonly Dictionary<Renderer, NormalMesh> normalDisplay = new Dictionary<Renderer, NormalMesh>();
        private readonly Dictionary<Renderer, string> normalPaintProblems = new Dictionary<Renderer, string>();
        private int normalPaintProblemsFrame = -1;
        private sealed class NormalStep { internal readonly List<Renderer> Renderers = new List<Renderer>(); internal readonly List<Vector3[]> Before = new List<Vector3[]>(), After = new List<Vector3[]>(); internal SphereState SphereBefore, SphereAfter; } // By Claude (0.49.1): + sphere moves
        private readonly List<NormalStep> normalUndo = new List<NormalStep>(), normalRedo = new List<NormalStep>();
        private const int NormalUndoSteps = 30;

        private void ClearProjectNormalState()
        {
            if ((normalsStroke || normalsGizmoDrag) && Event.current != null && GUIUtility.hotControl == normalsHotControl)
                GUIUtility.hotControl = 0;
            normalsHotControl = 0;
            normalsStroke = normalsGizmoDrag = normalsDirty = normalsHolding = normalsPickArmed = false;
            spherizeMoving = false; spherizeRotateRing = -1; spherePending = null;
            normalStroke.Clear(); normalsHeld.Clear(); normalDisplay.Clear();
            normalUndo.Clear(); normalRedo.Clear(); normalPaintProblems.Clear();
            normalsNote = null; normalsVersion++;
        }

        // Neighbours for Smooth, kept per original mesh.
        private readonly Dictionary<Mesh, NormalAdjacency> normalAdjacency = new Dictionary<Mesh, NormalAdjacency>();

        private NormalAdjacency AdjacencyFor(Renderer renderer)
        {
            Mesh source = ClothingUvController.OriginalMeshFor(character, renderer);
            if (!source) return null;
            NormalAdjacency found;
            if (normalAdjacency.TryGetValue(source, out found)) return found;
            if (normalAdjacency.Count > 24) normalAdjacency.Clear();
            Vector3[] positions = source.vertices;
            int[] triangles = source.triangles;
            found = VertexNormalBrushMath.BuildAdjacency(positions, triangles);
            normalAdjacency[source] = found == null ? null : found;
            return found;
        }

        // The meshes the brush reaches: the painted mesh, or every checked mesh.
        private IEnumerable<KeyValuePair<Renderer, TexturePaintSurface>> NormalSurfaces()
        {
            if (!PaintAcrossCheckedMeshes)
            {
                if (target && surface != null) yield return new KeyValuePair<Renderer, TexturePaintSurface>(target, surface);
                yield break;
            }
            // Vertex editing has its own stroke history, outside BeginMultiStroke.
            SyncMultiRestrictions();
            var seen = new HashSet<Renderer>();
            foreach (var item in multiTargets)
                if (item.Visible && item.Renderer && item.Surface != null && seen.Add(item.Renderer))
                    yield return new KeyValuePair<Renderer, TexturePaintSurface>(item.Renderer, item.Surface);
        }

        // Repaints and mirror hits can check the same mesh repeatedly in a frame.
        private string NormalPaintProblemThisFrame(Renderer renderer)
        {
            if (!renderer) return "Choose a mesh to edit.";
            if (normalPaintProblemsFrame != Time.frameCount)
            {
                normalPaintProblemsFrame = Time.frameCount;
                normalPaintProblems.Clear();
            }
            string problem;
            if (!normalPaintProblems.TryGetValue(renderer, out problem))
            {
                ClothingUvController.CanEditNormals(character, renderer, out problem);
                normalPaintProblems.Add(renderer, problem);
            }
            return problem;
        }

        private NormalMesh PrepareNormalMesh(Renderer renderer, Dictionary<Renderer, NormalMesh> into)
        {
            NormalMesh m;
            if (into.TryGetValue(renderer, out m)) return m;
            m = new NormalMesh { Renderer = renderer };
            into[renderer] = m;
            string reason;
            if (!ClothingUvController.CanEditNormals(character, renderer, out reason)) { m.Problem = reason; return m; }
            Mesh mesh = ClothingUvController.MeshForRenderer(renderer);
            m.Working = mesh.normals;
            m.Original = ClothingUvController.OriginalNormals(character, renderer);
            if (m.Original == null || m.Original.Length != m.Working.Length) { m.Problem = "This mesh's normals don't match its original layout."; return m; }
            m.StrokeStart = (Vector3[])m.Working.Clone();
            m.Reach = new float[m.Working.Length];
            m.Version = normalsVersion;
            var skin = renderer as SkinnedMeshRenderer;
            if (skin && skin.sharedMesh)
            {
                var weights = skin.sharedMesh.boneWeights;
                var bones = skin.bones;
                var bindposes = skin.sharedMesh.bindposes;
                if (weights.Length == m.Working.Length && bones.Length > 0 && bindposes.Length == bones.Length)
                { m.Weights = weights; m.Bones = bones; m.Bindposes = bindposes; m.BoneMatrices = new Matrix4x4[bones.Length]; }
            }
            return m;
        }

        // Rest pose -> world for vertex v (its bones, or the object's transform).
        private Matrix4x4 NormalRestToWorld(NormalMesh m, int v, int stamp)
        {
            if (m.Weights == null) return m.Renderer.transform.localToWorldMatrix;
            if (m.BoneStamp != stamp)
            {
                for (int i = 0; i < m.Bones.Length; i++)
                    m.BoneMatrices[i] = m.Bones[i] ? m.Bones[i].localToWorldMatrix * m.Bindposes[i] : Matrix4x4.identity;
                m.BoneStamp = stamp;
            }
            return VertexNormalBrushMath.Blend(m.BoneMatrices, m.Weights[v]);
        }

        // The direction Set direction turns toward, in the world.
        private Vector3 NormalsDirection(Camera camera)
        {
            if (normalsSource == 1 && character) return character.transform.TransformDirection(normalsPickedLocal).normalized;
            return -camera.transform.forward;
        }

        private void HandleNormalsInput(Event e, Camera camera, int control)
        {
            if (e.type == EventType.MouseDown && e.button == 0 && !normalsStroke && !normalsGizmoDrag)
            {
                if (Busy || multiHistory.IsOpen) { Message("Let the current stroke finish before starting another."); e.Use(); return; }
                GUIUtility.keyboardControl = 0;
                // By Claude (0.47.0): drag the arrow's round tip to aim the picked direction.
                // By Claude (0.49.0): drag Spherize's centre dot.
                if (SpherizeCenterHit(camera, e.mousePosition))
                {
                    normalsGizmoDrag = spherizeMoving = true; normalsHotControl = paintHotControl = control; GUIUtility.hotControl = control;
                    BeginSphereChange(); // By Claude (0.49.1): the move is one Undo step
                    e.Use(); return;
                }
                int ring = SpherizeRingHit(camera, e.mousePosition); // By Claude (0.50.0): drag a ring to turn the sphere
                if (ring >= 0)
                {
                    normalsGizmoDrag = true; spherizeRotateRing = ring; spherizeRotateMouse = e.mousePosition;
                    normalsHotControl = paintHotControl = control; GUIUtility.hotControl = control;
                    BeginSphereChange();
                    e.Use(); return;
                }
                if (normalsMode == 0 && normalsSource == 1 && NormalsGizmoTipHit(camera, e.mousePosition))
                {
                    // By Claude (0.47.1): also the painter's own control, or later drag events are ignored.
                    normalsGizmoDrag = true; normalsHotControl = paintHotControl = control; GUIUtility.hotControl = control;
                    e.Use(); return;
                }
                if (!PaintAcrossCheckedMeshes) Attempt(CaptureSurface);
                // By Claude (0.47.0): pick a direction on the model.
                if (normalsPickArmed)
                {
                    Vector2 at = e.mousePosition;
                    Attempt(delegate { PickNormalsDirection(camera, at); });
                    e.Use(); return;
                }
                normalStroke.Clear(); normalsStroke = true; normalsHotControl = paintHotControl = control; GUIUtility.hotControl = control; normalsNote = null;
                normalsLast = e.mousePosition;
                Vector2 first = e.mousePosition;
                Attempt(delegate { NormalsDab(camera, first); });
                e.Use(); return;
            }
            if (e.type == EventType.MouseDrag && e.button == 0 && normalsGizmoDrag)
            {
                Vector2 at = e.mousePosition;
                if (spherizeMoving) Attempt(delegate { MoveSpherizeCenter(camera, at); }); // By Claude (0.49.0)
                else if (spherizeRotateRing >= 0) Attempt(delegate { RotateSpherize(camera, at); }); // By Claude (0.50.0)
                else Attempt(delegate { AimNormalsGizmo(camera, at); });
                e.Use(); return;
            }
            if (e.type == EventType.MouseDrag && e.button == 0 && normalsStroke)
            {
                Vector2 to = e.mousePosition;
                float step = Mathf.Max(2f, radius * .25f), distance = Vector2.Distance(normalsLast, to);
                int count = Mathf.Clamp(Mathf.CeilToInt(distance / step), 1, 256);
                Vector2 from = normalsLast;
                Attempt(delegate { for (int i = 1; i <= count; i++) NormalsDab(camera, Vector2.Lerp(from, to, i / (float)count)); });
                normalsLast = to;
                e.Use();
            }
        }

        private void NormalsDab(Camera camera, Vector2 screen)
        {
            if (!camera || PointerOverPaintUi(screen)) return;
            TexturePaintSurface.Hit hit;
            if (!PaintRaycast(camera, screen, out hit, true)) return;
            TexturePaintSurface source = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
            float worldRadius = WorldRadius(camera, hit.Point);
            Vector3 direction = NormalsDirection(camera);
            normalsDab++;
            TexturePaintSurface.Hit mirrored;
            TexturePaintSurface receiver;
            Renderer mirrorRenderer = TryMirrorNormalsDab(hit, source, worldRadius, out mirrored, out receiver)
                ? NormalSurfaceOwner(receiver) : null;
            bool combineSmooth = mirrorRenderer && normalsMode == 2;
            ApplyNormalsAt(camera, hit.Point, worldRadius, direction, null, combineSmooth);
            if (mirrorRenderer)
                ApplyNormalsAt(camera, mirrored.Point, worldRadius,
                    TexturePaintSurface.ReflectDirection(direction, MirrorNormal), mirrorRenderer, combineSmooth);
            if (combineSmooth) ApplyPairedNormalSmooth();
        }

        private readonly List<int> normalCandidates = new List<int>();
        private readonly List<float> normalWeights = new List<float>();

        private void ApplyNormalsAt(Camera camera, Vector3 center, float worldRadius, Vector3 direction, Renderer receiver, bool combineSmooth)
        {
            bool mirrored = receiver != null;
            SpherizeShape shape = new SpherizeShape(); bool spherize = SpherizeActive && SpherizeNow(out shape); // By Claude (0.49.0)
            if (SpherizeActive && !spherize) { normalsNote = "Place the Spherize centre first."; return; }
            var reach = new Bounds(center, Vector3.one * worldRadius * 2f);
            // By Claude (0.46.1): the mirrored side is judged from the mirrored camera.
            Vector3 eye = mirrored ? TexturePaintSurface.ReflectPoint(camera.transform.position, MirrorOrigin, MirrorNormal) : camera.transform.position;
            Vector3 forward = mirrored ? TexturePaintSurface.ReflectDirection(camera.transform.forward, MirrorNormal) : camera.transform.forward;
            float centerDepth = Vector3.Dot(center - eye, forward);
            foreach (var pair in NormalSurfaces())
            {
                if (mirrored && pair.Key != receiver) continue;
                var positions = pair.Value.Positions;
                if (positions == null || !pair.Value.Bounds.Intersects(reach)) continue;
                NormalMesh m = PrepareNormalMesh(pair.Key, normalStroke);
                if (m.Problem != null) { normalsNote = m.Problem; continue; }
                if (positions.Length != m.Working.Length) continue;
                if (!m.SelectionChecked) { m.Allowed = NormalAllowedMask(pair.Key, pair.Value); m.SelectionChecked = true; m.SelectionStamp = NormalSelectionStamp(pair.Key, pair.Value); }
                float r2 = worldRadius * worldRadius;
                normalCandidates.Clear(); normalWeights.Clear();
                for (int v = 0; v < positions.Length; v++)
                {
                    float d2 = (positions[v] - center).sqrMagnitude;
                    if (d2 >= r2) continue;
                    if (m.Allowed != null && !m.Allowed[v]) continue; // By Claude (0.47.3): only the selection changes
                    float weight = VertexNormalBrushMath.Falloff(Mathf.Sqrt(d2), worldRadius, softness) * Mathf.Clamp01(normalsStrength);
                    if (weight <= 0 || (normalsMode != 2 && weight <= m.Reach[v])) continue;
                    Matrix4x4 restToWorld = NormalRestToWorld(m, v, normalsDab);
                    // The far side of thin parts (it faces away from the camera) is left alone.
                    // A shading edit can turn a line away without moving the surface.
                    Vector3 facing = VertexNormalBrushMath.WorldFromRest(restToWorld, m.Original[v]);
                    if (!normalsXray && Vector3.Dot(facing, (eye - positions[v]).normalized) < -.25f) continue; // By Claude (0.49.4): X-ray reaches these too
                    // By Claude (0.46.1): points hidden behind the surface you see are left alone.
                    if (!normalsXray && !mirrored && !NormalPointVisible(camera, positions[v], centerDepth, worldRadius)) continue;
                    normalCandidates.Add(v); normalWeights.Add(weight);
                }
                if (normalCandidates.Count == 0) continue;
                if (normalsMode == 2)
                {
                    if (combineSmooth) CollectPairedNormalSmooth(m);
                    else SmoothNormals(m, normalCandidates, normalWeights, .5f);
                    continue;
                }
                for (int k = 0; k < normalCandidates.Count; k++)
                {
                    int v = normalCandidates[k]; float weight = normalWeights[k];
                    Vector3 want = spherize ? SpherizeAt(shape, positions[v], mirrored) : direction; // By Claude (0.49.0)
                    if (normalsMode != 1 && want == Vector3.zero) continue;
                    Vector3 goal = normalsMode == 1 ? m.Original[v] : VertexNormalBrushMath.RestFromWorld(NormalRestToWorld(m, v, normalsDab), want);
                    m.Reach[v] = weight;
                    m.Working[v] = VertexNormalBrushMath.Turn(m.StrokeStart[v], goal, weight);
                    m.Changed = true; normalsDirty = true;
                }
            }
        }

        // By Claude (0.47.0): Smooth: each chosen point turns toward the average of its neighbours
        // (at most 'rate' x weight of the way per dab, so scrubbing builds it up gradually).
        private void SmoothNormals(NormalMesh m, List<int> vertices, List<float> weights, float rate)
        {
            if (m.Adjacency == null) m.Adjacency = AdjacencyFor(m.Renderer);
            var adjacency = m.Adjacency;
            if (adjacency == null || adjacency.Group.Length != m.Working.Length) return;
            // Targets from one snapshot, so the order points are visited never matters.
            var targets = new Vector3[vertices.Count];
            for (int k = 0; k < vertices.Count; k++)
                targets[k] = VertexNormalBrushMath.NeighbourAverage(adjacency.Group[vertices[k]], adjacency.Members, adjacency.Neighbours, m.Working);
            for (int k = 0; k < vertices.Count; k++)
            {
                int group = adjacency.Group[vertices[k]];
                foreach (int member in adjacency.Members[group])
                    if (m.Allowed == null || m.Allowed[member] || member == vertices[k])
                        m.Working[member] = VertexNormalBrushMath.Turn(m.Working[member], targets[k], weights[k] * rate);
            }
            m.Changed = true; normalsDirty = true;
        }

        // Each frame: show a stroke's new normals right away (saved when it ends), keep the colour
        // view and Hold to show original up to date.
        private void TickNormals()
        {
            if (tool == NormalsTool && !NormalsToolAvailable) tool = 0;
            if (normalsHolding && (!Input.GetMouseButton(0) || normalsStroke || normalsGizmoDrag)) HoldNormalsOriginal(false);
            if (spherePending != null && !spherizeMoving && spherizeRotateRing < 0 && !Input.GetMouseButton(0)) FinishSphereChange(); // By Claude (0.49.1): a slider drag ended
            bool wantView = normalsColorView && tool == NormalsTool && active && enabled;
            if (wantView)
            {
                if (normalColorView == null) normalColorView = new NormalColorView();
                var renderers = new List<Renderer>();
                foreach (var pair in NormalSurfaces())
                    if (NormalPaintProblemThisFrame(pair.Key) == null) renderers.Add(pair.Key);
                try { normalColorView.Set(renderers, normalsVersion); }
                catch (Exception ex) { normalsColorView = false; Message("The normals colour view stopped: " + ex.Message); }
            }
            else if (normalColorView != null) { normalColorView.Dispose(); normalColorView = null; }
            if (!normalsDirty) return;
            normalsDirty = false;
            foreach (var m in normalStroke.Values)
            {
                if (!m.Changed || m.Problem != null || !m.Renderer) continue;
                if (!ClothingUvController.PreviewNormals(character, m.Renderer, m.Working))
                {
                    var current = m;
                    Attempt(delegate { CommitPaintedNormals(current.Renderer, current.Working); });
                }
            }
            normalsVersion++;
        }

        // Ends a stroke or an arrow drag (called when the button is released anywhere).
        private void EndNormalsStroke()
        {
            if (normalsGizmoDrag)
            {
                normalsGizmoDrag = false; spherizeMoving = false; spherizeRotateRing = -1; FinishSphereChange(); // By Claude (0.49.1; 0.50.0: + ring turns)
                if (GUIUtility.hotControl == normalsHotControl) GUIUtility.hotControl = 0;
            }
            if (!normalsStroke) return;
            normalsStroke = false;
            if (GUIUtility.hotControl == normalsHotControl) GUIUtility.hotControl = 0;
            var step = new NormalStep();
            foreach (var m in normalStroke.Values)
            {
                if (!m.Changed || m.Problem != null || !m.Renderer) continue;
                var current = m; bool saved = false;
                Attempt(delegate { CommitPaintedNormals(current.Renderer, current.Working); saved = true; });
                if (!saved) continue;
                step.Renderers.Add(m.Renderer); step.Before.Add(m.StrokeStart); step.After.Add((Vector3[])m.Working.Clone());
            }
            normalStroke.Clear(); normalsDirty = false; normalsVersion++;
            PushNormalStep(step);
        }

        // A finished stroke belongs to the current project until sent to the character.
        private void CommitPaintedNormals(Renderer renderer, Vector3[] normals)
        {
            ClothingUvController.CommitNormals(character, renderer, normals);
            NoteProjectNormalsEdit(renderer);
        }

        private void PushNormalStep(NormalStep step)
        {
            if (step.Renderers.Count == 0 && step.SphereBefore == null) return;
            normalUndo.Add(step); normalRedo.Clear();
            if (normalUndo.Count > NormalUndoSteps) normalUndo.RemoveAt(0);
        }

        private void ApplyNormalStep(NormalStep step, bool forward)
        {
            for (int i = 0; i < step.Renderers.Count; i++)
                if (step.Renderers[i]) CommitPaintedNormals(step.Renderers[i], forward ? step.After[i] : step.Before[i]);
            if (step.SphereBefore != null) RestoreSphere(forward ? step.SphereAfter : step.SphereBefore); // By Claude (0.49.1)
            normalsVersion++;
        }
        private void UndoNormals()
        {
            FinishSphereChange(); // By Claude (0.49.1): a change still waiting for the mouse release counts first
            if (normalUndo.Count == 0 || normalsStroke) return;
            var step = normalUndo[normalUndo.Count - 1]; normalUndo.RemoveAt(normalUndo.Count - 1);
            ApplyNormalStep(step, false); normalRedo.Add(step);
        }
        private void RedoNormals()
        {
            if (normalRedo.Count == 0 || normalsStroke) return;
            var step = normalRedo[normalRedo.Count - 1]; normalRedo.RemoveAt(normalRedo.Count - 1);
            ApplyNormalStep(step, true); normalUndo.Add(step);
        }

        // Every mesh the brush reaches back to the game's normals (one Undo step).
        private void RestoreAllNormals()
        {
            var step = new NormalStep();
            foreach (var pair in NormalSurfaces())
            {
                string reason;
                if (!ClothingUvController.CanEditNormals(character, pair.Key, out reason)) continue;
                Vector3[] current = ClothingUvController.MeshForRenderer(pair.Key).normals;
                Vector3[] original = ClothingUvController.OriginalNormals(character, pair.Key);
                if (original == null || original.Length != current.Length) continue;
                CommitPaintedNormals(pair.Key, original);
                step.Renderers.Add(pair.Key); step.Before.Add(current); step.After.Add(original);
            }
            normalsVersion++;
            PushNormalStep(step);
        }

        // By Claude (0.47.0): the current mode on every selected point (Select area: faces, brushed
        // or color-picked areas), with the Strength. One Undo step.
        private void FillNormalsSelection(Camera camera)
        {
            if (!camera) return;
            Vector3 direction = NormalsDirection(camera);
            SpherizeShape shape = new SpherizeShape(); bool spherize = SpherizeActive && SpherizeNow(out shape); // By Claude (0.49.0)
            if (SpherizeActive && !spherize) { Message("Place the Spherize centre first."); return; }
            var step = new NormalStep();
            bool anySelection = false;
            var scratch = new Dictionary<Renderer, NormalMesh>();
            foreach (var pair in NormalSurfaces())
            {
                bool[] allowed = NormalSelectionMask(pair.Key, pair.Value);
                if (allowed == null) continue;
                anySelection = true;
                NormalMesh m = PrepareNormalMesh(pair.Key, scratch);
                if (m.Problem != null || allowed.Length != m.Working.Length) continue;
                m.Allowed = allowed; m.SelectionChecked = true;
                var vertices = new List<int>();
                for (int v = 0; v < allowed.Length; v++) if (allowed[v]) vertices.Add(v);
                if (vertices.Count == 0) continue;
                var weights = new List<float>();
                for (int k = 0; k < vertices.Count; k++) weights.Add(Mathf.Clamp01(normalsStrength));
                if (normalsMode == 2) SmoothNormals(m, vertices, weights, 1f);
                else
                {
                    int stamp = -Time.frameCount - 7;
                    var positions = pair.Value.Positions;
                    foreach (int v in vertices)
                    {
                        Vector3 want = spherize && positions != null && v < positions.Length ? SpherizeAt(shape, positions[v], false) : direction; // By Claude (0.49.0)
                        if (normalsMode != 1 && want == Vector3.zero) continue;
                        Vector3 goal = normalsMode == 1 ? m.Original[v] : VertexNormalBrushMath.RestFromWorld(NormalRestToWorld(m, v, stamp), want);
                        m.Working[v] = VertexNormalBrushMath.Turn(m.Working[v], goal, normalsStrength);
                    }
                }
                CommitPaintedNormals(pair.Key, m.Working);
                step.Renderers.Add(pair.Key); step.Before.Add(m.StrokeStart); step.After.Add((Vector3[])m.Working.Clone());
            }
            normalsVersion++;
            if (!anySelection) { Message("Make a selection first with Select area (S), then Fill selection."); return; }
            PushNormalStep(step);
        }

        // By Claude (0.47.3): the points of a mesh inside the selection that limits painting (picked
        // faces and/or a brushed or color-picked area), or null when nothing limits it.
        private bool[] NormalSelectionMask(Renderer renderer, TexturePaintSurface s)
        {
            if (s == null || s.Positions == null || !NormalSelectionRestricted(renderer, s)) return null;
            var allowed = new bool[s.Positions.Length];
            if (!PaintAcrossCheckedMeshes) AddNormalSelectionVertices(document, s, allowed);
            else
                foreach (var item in multiTargets)
                    if (item.Visible && item.Renderer == renderer)
                        AddNormalSelectionVertices(item.Document, item.Surface, allowed);
            return allowed;
        }

        // By Claude (0.50.51, audit #9): the points the brush, its smoothing and the guide may use. With a
        // selection, its points (already built from the checked material slots only). Without one, in
        // multi-mesh painting, the points used by a checked material slot of this mesh: a large brush near
        // the border no longer changes points used only by an unchecked material. Points shared by a
        // checked and an unchecked slot stay allowed. Null when nothing limits the mesh.
        private bool[] NormalAllowedMask(Renderer renderer, TexturePaintSurface s)
        {
            bool[] selection = NormalSelectionMask(renderer, s);
            if (selection != null || !PaintAcrossCheckedMeshes || s == null || s.Positions == null) return selection;
            var surfaces = new List<int[]>();
            foreach (var item in multiTargets)
                if (item.Visible && item.Renderer == renderer && item.Surface != null && item.Surface.Triangles != null &&
                    item.Surface.Positions != null && item.Surface.Positions.Length == s.Positions.Length) surfaces.Add(item.Surface.Triangles);
            return NormalMaterialMask(s.Positions.Length, surfaces);
        }

        // Points used by the given triangle lists (one per checked material slot); null when they use every point.
        internal static bool[] NormalMaterialMask(int vertexCount, List<int[]> slotTriangles)
        {
            if (slotTriangles == null || slotTriangles.Count == 0) return null;
            var allowed = new bool[vertexCount]; int count = 0;
            foreach (var triangles in slotTriangles)
                foreach (int v in triangles)
                    if (v >= 0 && v < vertexCount && !allowed[v]) { allowed[v] = true; count++; }
            return count == vertexCount ? null : allowed;
        }

        private bool NormalSelectionRestricted(Renderer renderer, TexturePaintSurface s)
        {
            if (!PaintAcrossCheckedMeshes) return HasNormalSelection(document, s);
            foreach (var item in multiTargets)
                if (item.Visible && item.Renderer == renderer && HasNormalSelection(item.Document, item.Surface)) return true;
            return false;
        }

        private static bool HasNormalSelection(TexturePaintDocument doc, TexturePaintSurface s)
        {
            return s != null && s.Positions != null && s.Triangles != null && (s.Restrict || NormalPixelsRestricted(doc, s));
        }

        private static bool NormalPixelsRestricted(TexturePaintDocument doc, TexturePaintSurface s)
        {
            return doc != null && doc.HasColorRestriction && s.UV != null && s.UV.Length == s.Positions.Length;
        }

        private static void AddNormalSelectionVertices(TexturePaintDocument doc, TexturePaintSurface s, bool[] allowed)
        {
            if (!HasNormalSelection(doc, s) || s.Positions.Length != allowed.Length) return;
            bool faces = s.Restrict, pixels = NormalPixelsRestricted(doc, s);
            for (int f = 0; f * 3 + 2 < s.Triangles.Length; f++)
            {
                if (faces && !s.SelectedFaces.Contains(f)) continue;
                for (int c = 0; c < 3; c++)
                {
                    int v = s.Triangles[f * 3 + c];
                    if (v < 0 || v >= allowed.Length || (pixels && !PixelSelected(doc, s, v))) continue;
                    allowed[v] = true;
                }
            }
        }

        // By Claude (0.47.4): changes when the selection that limits this mesh changes (cheap to read).
        private long NormalSelectionStamp(Renderer renderer, TexturePaintSurface s)
        {
            if (!PaintAcrossCheckedMeshes) return NormalSurfaceSelectionStamp(document, s);
            unchecked
            {
                long k = 0;
                foreach (var item in multiTargets)
                    if (item.Visible && item.Renderer == renderer)
                        k = k * 1000003 + item.Slot * 31 + NormalSurfaceSelectionStamp(item.Document, item.Surface);
                return k;
            }
        }

        // By Claude (0.50.49): an order-independent fingerprint of a set of face indices (each face mixed,
        // then summed), cheap enough to read every frame.
        internal static long FaceSetFingerprint(HashSet<int> faces)
        {
            unchecked
            {
                ulong sum = 0, xor = 0;
                foreach (int face in faces)
                {
                    ulong z = (ulong)(uint)face + 0x9E3779B97F4A7C15UL;
                    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL; z ^= z >> 31;
                    sum += z; xor ^= z * 0x2545F4914F6CDD1DUL;
                }
                return (long)(sum ^ (xor << 1));
            }
        }

        private static long NormalSurfaceSelectionStamp(TexturePaintDocument doc, TexturePaintSurface s)
        {
            unchecked
            {
                long k = s != null && s.Restrict ? 1 : 2;
                k = k * 1000003 + (s == null ? 0 : s.SelectedFaces.Count);
                // By Claude (0.50.49, audit #17): which faces, not only how many. Replacing one selected
                // face with another keeps the count, so the guide kept showing the old face.
                if (s != null) k = k * 1000003 + FaceSetFingerprint(s.SelectedFaces);
                if (s != null && s.UV != null)
                {
                    k = k * 1000003 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.UV);
                    k = k * 1000003 + s.Scale.GetHashCode();
                    k = k * 1000003 + s.Offset.GetHashCode();
                    k = k * 1000003 + (s.Repeat ? 1 : 0);
                }
                if (doc != null && doc.HasColorRestriction)
                {
                    k = k * 1000003 + doc.SelectionRevision; // By Claude (0.50.49): undo and redo of a color selection
                    k = k * 1000003 + doc.ColorSelectionCount;
                    k = k * 1000003 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(doc.ColorSelectionMask);
                }
                return k;
            }
        }

        private bool NormalsLimitedBySelection()
        {
            foreach (var pair in NormalSurfaces())
                if (NormalSelectionRestricted(pair.Key, pair.Value)) return true;
            return false;
        }

        private static bool PixelSelected(TexturePaintDocument doc, TexturePaintSurface s, int v)
        {
            int pixel = VertexNormalBrushMath.SelectionPixel(s.UV[v], s.Scale, s.Offset, s.Repeat, doc.Width, doc.Height);
            return pixel >= 0 && doc.ColorSelectionMask[pixel] != 0;
        }

        // By Claude (0.47.0): take the direction the surface faces where you click.
        private void PickNormalsDirection(Camera camera, Vector2 screen)
        {
            normalsPickArmed = false;
            TexturePaintSurface.Hit hit;
            if (!character || !PaintRaycast(camera, screen, out hit, true)) { Message("Click on the model to pick a direction."); return; }
            Vector3 picked = hit.Normal;
            // The shading direction there (painted normals included): the average of the face's points.
            TexturePaintSurface s = surface; Renderer owner = target;
            if (PaintAcrossCheckedMeshes) { s = multiHitSurface; owner = null; foreach (var item in multiTargets) if (item.Surface == s) { owner = item.Renderer; break; } }
            if (owner && s != null && s.Triangles != null && hit.Face >= 0 && hit.Face * 3 + 2 < s.Triangles.Length)
            {
                NormalMesh m = PrepareNormalMesh(owner, new Dictionary<Renderer, NormalMesh>());
                if (m.Problem == null)
                {
                    Vector3 sum = Vector3.zero; int stamp = -Time.frameCount - 3;
                    for (int c = 0; c < 3; c++) { int v = s.Triangles[hit.Face * 3 + c]; sum += VertexNormalBrushMath.WorldFromRest(NormalRestToWorld(m, v, stamp), m.Working[v]); }
                    if (sum.sqrMagnitude > 1e-8f) picked = sum.normalized;
                }
            }
            normalsPickedLocal = character.transform.InverseTransformDirection(picked).normalized;
            normalsAnchorLocal = character.transform.InverseTransformPoint(hit.Point);
            normalsHasPicked = true; normalsSource = 1;
        }

        // Reflect in view space once, then keep the result in the same character space as a picked or dragged arrow.
        private static Vector3 ReflectPickedDirection(Vector3 pickedLocal, Vector3 viewAxisLocal)
        {
            return Vector3.Reflect(pickedLocal, viewAxisLocal.normalized).normalized;
        }

        private void FlipPickedDirection(bool horizontal)
        {
            Camera camera = Camera.main;
            if (!camera || !character || !normalsHasPicked) return;
            Vector3 axis = horizontal ? camera.transform.right : camera.transform.up;
            normalsPickedLocal = ReflectPickedDirection(normalsPickedLocal, character.transform.InverseTransformDirection(axis));
        }

        // The arrow: from its anchor along the picked direction, about 80 pixels long.
        private bool NormalsGizmo(Camera camera, out Vector3 anchor, out float length, out Vector2 anchorScreen, out Vector2 tipScreen)
        {
            anchor = Vector3.zero; length = 0; anchorScreen = tipScreen = Vector2.zero;
            if (!camera || !character || !normalsHasPicked) return false;
            anchor = character.transform.TransformPoint(normalsAnchorLocal);
            Vector3 direction = character.transform.TransformDirection(normalsPickedLocal).normalized;
            length = WorldRadius(camera, anchor) / Mathf.Max(1f, radius) * 80f;
            Vector3 a = camera.WorldToScreenPoint(anchor), b = camera.WorldToScreenPoint(anchor + direction * length);
            if (a.z <= 0 || b.z <= 0) return false;
            anchorScreen = new Vector2(a.x, Screen.height - a.y); tipScreen = new Vector2(b.x, Screen.height - b.y);
            return true;
        }

        private bool NormalsGizmoTipHit(Camera camera, Vector2 mouse)
        {
            Vector3 anchor; float length; Vector2 a, b;
            return NormalsGizmo(camera, out anchor, out length, out a, out b) && Vector2.Distance(b, mouse) <= 12f;
        }

        // The tip follows the pointer on a ball around the anchor (front half; past its edge, the
        // arrow lies across the view).
        private void AimNormalsGizmo(Camera camera, Vector2 mouse)
        {
            Vector3 anchor; float length; Vector2 a, b;
            if (!NormalsGizmo(camera, out anchor, out length, out a, out b)) return;
            Ray ray = ScreenRay(camera, mouse);
            Vector3 toCenter = ray.origin - anchor;
            float along = Vector3.Dot(ray.direction, toCenter), c = toCenter.sqrMagnitude - length * length, disc = along * along - c;
            Vector3 point = disc >= 0 ? ray.origin + ray.direction * (-along - Mathf.Sqrt(disc)) : ray.origin + ray.direction * (-along);
            Vector3 direction = point - anchor;
            if (direction.sqrMagnitude < 1e-12f) return;
            normalsPickedLocal = character.transform.InverseTransformDirection(direction.normalized).normalized;
        }

        // Repaint: the arrow (with Set direction and a picked direction).
        private void DrawNormalsGizmo(Camera camera)
        {
            if (Event.current.type != EventType.Repaint || normalsMode != 0) return;
            if (normalsSource == SpherizeSource) { DrawSpherizeGizmo(camera); return; } // By Claude (0.49.0)
            if (normalsSource != 1) return;
            Vector3 anchor; float length; Vector2 a, b;
            if (!NormalsGizmo(camera, out anchor, out length, out a, out b)) return;
            Color color = ToolAccent(NormalsTool); color.a = 1f;
            Line(a, b, color, 3f);
            Vector2 along = (b - a).sqrMagnitude > 1e-4f ? (b - a).normalized : Vector2.up;
            Vector2 side = new Vector2(-along.y, along.x);
            Line(b, b - along * 12f + side * 6f, color, 2f); Line(b, b - along * 12f - side * 6f, color, 2f);
            DrawBrushBoundary(b, 8f, normalsGizmoDrag ? Color.white : color, 2f);
            DrawBrushBoundary(a, 3f, color, 2f);
        }

        // By Claude (0.46.1): whether a point under the brush can be seen. Points near the depth of
        // the surface under the brush pass at once; only deeper ones are checked with a ray.
        private bool NormalPointVisible(Camera camera, Vector3 point, float centerDepth, float worldRadius)
        {
            Vector3 eye = camera.transform.position, forward = camera.transform.forward;
            float depth = Vector3.Dot(point - eye, forward);
            if (depth <= 0) return false;
            if (depth <= centerDepth + Mathf.Max(.004f, worldRadius * .35f)) return true;
            Vector3 screen = camera.WorldToScreenPoint(point);
            TexturePaintSurface.Hit front;
            if (!PaintRaycast(camera, new Vector2(screen.x, Screen.height - screen.y), out front, true)) return true;
            return Vector3.Dot(front.Point - eye, forward) >= depth - .004f;
        }

        // Short lines showing where the normals inside the brush point (Repaint only).
        private void DrawNormalLines(Camera camera, Vector3 center, float worldRadius)
        {
            if (!showNormalLines || !camera || Event.current.type != EventType.Repaint) return;
            normalBrushCenter = center; normalBrushRadius = worldRadius; normalBrushFrame = Time.frameCount; // By Claude (0.50.19): whole-mesh lines hide here
            float reach = worldRadius, reach2 = reach * reach, length = worldRadius * .35f;
            int drawn = 0, stamp = Time.frameCount;
            Vector3 eye = camera.transform.position;
            float centerDepth = Vector3.Dot(center - eye, camera.transform.forward);
            foreach (var pair in NormalSurfaces())
            {
                var positions = pair.Value.Positions;
                if (positions == null || !pair.Value.Bounds.Intersects(new Bounds(center, Vector3.one * reach * 2f))) continue;
                NormalMesh m;
                if (normalsStroke && normalStroke.TryGetValue(pair.Key, out m) && m.Problem == null) { }
                else
                {
                    if (normalDisplay.TryGetValue(pair.Key, out m) && m.Version != normalsVersion) { normalDisplay.Remove(pair.Key); m = null; }
                    if (m == null) m = PrepareNormalMesh(pair.Key, normalDisplay);
                    if (m.Problem != null) continue;
                }
                if (positions.Length != m.Working.Length) continue;
                // By Claude (0.47.4): no lines outside the selection that limits the brush.
                long selection = NormalSelectionStamp(pair.Key, pair.Value);
                if (!m.SelectionChecked || m.SelectionStamp != selection)
                { m.Allowed = NormalAllowedMask(pair.Key, pair.Value); m.SelectionChecked = true; m.SelectionStamp = selection; }
                for (int v = 0; v < positions.Length && drawn < (normalLineOutline ? 600 : 1000); v++) // By Claude (0.50.19): up to 5 draws per line now
                {
                    float d2 = (positions[v] - center).sqrMagnitude;
                    if (d2 >= reach2) continue;
                    if (m.Allowed != null && (v >= m.Allowed.Length || !m.Allowed[v])) continue;
                    Matrix4x4 restToWorld = NormalRestToWorld(m, v, -stamp);
                    Vector3 n = VertexNormalBrushMath.WorldFromRest(restToWorld, m.Working[v]);
                    if (!normalsXray && Vector3.Dot(VertexNormalBrushMath.WorldFromRest(restToWorld, m.Original[v]),
                        (eye - positions[v]).normalized) < -.25f) continue; // By Claude (0.49.4)
                    if (!normalsXray && !NormalPointVisible(camera, positions[v], centerDepth, worldRadius)) continue;
                    Vector3 a = camera.WorldToScreenPoint(positions[v]), b = camera.WorldToScreenPoint(positions[v] + n * length);
                    if (a.z <= 0 || b.z <= 0) continue;
                    DrawBrushNormalLine(new Vector2(a.x, Screen.height - a.y), new Vector2(b.x, Screen.height - b.y), NormalEdited(m.Working[v], m.Original[v])); // By Claude (0.50.19)
                    drawn++;
                }
            }
        }

        // By Claude (0.47.0): while held, the meshes show the game's own normals.
        private void HoldNormalsOriginal(bool hold)
        {
            if (hold == normalsHolding) return;
            normalsHolding = hold;
            if (hold)
            {
                normalsHeld.Clear();
                foreach (var pair in NormalSurfaces())
                {
                    string reason;
                    if (!ClothingUvController.CanEditNormals(character, pair.Key, out reason)) continue;
                    Vector3[] original = ClothingUvController.OriginalNormals(character, pair.Key);
                    Vector3[] current = ClothingUvController.MeshForRenderer(pair.Key).normals;
                    if (original == null || original.Length != current.Length) continue;
                    if (ClothingUvController.PreviewNormals(character, pair.Key, original,true)) normalsHeld[pair.Key] = current;
                }
            }
            else
            {
                foreach (var held in normalsHeld) if (held.Key) ClothingUvController.PreviewNormals(character, held.Key, held.Value,true);
                normalsHeld.Clear();
            }
            normalsVersion++;
        }

        // The Normals card in Paint tools.
        private void DrawNormalsPanel(UiTheme theme, Color accent)
        {
            GUILayout.BeginVertical(theme.ToolCard(1, accent));
            GUILayout.Label("Normals", theme.ToolTitle(accent));
            DrawMeshSendPointer(true, theme); // By Claude (0.50.143): the Send button lives in Save and export only
            normalsMode = GUILayout.Toolbar(normalsMode, new[] {
                new GUIContent("Set direction", "Turn the surface under the brush to face the chosen direction. The shading follows: lit where it faces the light. Good for simple anime face shading."),
                new GUIContent("Restore", "Paint the game's own surface directions back where the brush passes."),
                new GUIContent("Smooth", "Blend each point's direction with its neighbours, to soften the shading or the edge of a painted area. Builds up while you scrub.") });
            if (normalsMode == 0)
            {
                int source = GUILayout.Toolbar(normalsSource, new[] {
                    new GUIContent("Toward the camera", "The surface turns to face you. Look at the mesh from where the light should come from, then paint."),
                    new GUIContent("Picked direction", "The surface turns toward a direction you pick on the model and aim with the arrow. It stays the same while you move the camera, and turns with the character."),
                    new GUIContent("Spherize", "Each point turns out from a centre, like the surface of a ball or an egg shape. Drag the centre dot to move it. A sphere centred on the face follows the head.") });
                if (source != normalsSource)
                {
                    normalsSource = source;
                    if (source == 1 && !normalsHasPicked) normalsPickArmed = true;
                    if (source == SpherizeSource && !spherizePlaced) Attempt(delegate { ChangeSphere(PlaceSpherizeOnTargets); }); // By Claude (0.49.0)
                }
                if (normalsSource == SpherizeSource) DrawSpherizeOptions(theme, accent);
                if (normalsSource == 1)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(new GUIContent(normalsPickArmed ? "Click the model…" : "Pick on the model",
                        "Click a point on the model: its direction (the way that spot faces now, painted or not) becomes the picked direction, and the arrow appears there."),
                        normalsPickArmed ? theme.ToolChip(accent) : GUI.skin.button)) normalsPickArmed = !normalsPickArmed;
                    GUILayout.EndHorizontal();
                    bool wasEnabled = GUI.enabled;
                    GUI.enabled = wasEnabled && character && normalsHasPicked && !normalsPickArmed && !normalsStroke && !normalsGizmoDrag;
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(new GUIContent("Flip horizontal", "Reverse the picked direction left to right in the current camera view. Click again from the same view to reverse it back.")))
                        FlipPickedDirection(true);
                    if (GUILayout.Button(new GUIContent("Flip vertical", "Reverse the picked direction up and down in the current camera view. Click again from the same view to reverse it back.")))
                        FlipPickedDirection(false);
                    GUILayout.EndHorizontal();
                    GUI.enabled = wasEnabled;
                    GUILayout.Label(normalsHasPicked ? "Drag the arrow's round tip on the model to aim it." : "Pick a point on the model first.", theme.MeshDetail);
                }
            }
            normalsStrength = PaintSlider("Strength", normalsStrength * 100, 1, 100, "%",
                normalsMode == 2 ? "How strongly Smooth blends each point with its neighbours. It builds up while you scrub over an area." :
                "How far one stroke turns the surface. 100% snaps fully; lower values blend, so you can feather the edge of the shading. Going over the same spot in one stroke doesn't add up; a new stroke turns it further.", theme, false) / 100;
            PairBegin();
            DrawBrushSizeSlider(theme, "Brush size");
            PairNext();
            DrawSoftnessSlider(theme, "Softness", false);
            PairEnd();
            if (!UiFlow.Active) DrawFalloff(theme); // By Claude (0.50.277)
            GUILayout.BeginHorizontal();
            showNormalLines = GUILayout.Toggle(showNormalLines, new GUIContent(" Show direction lines", showNormalLines ? theme.IconChipOn : theme.IconChipOff,
                "Draw short lines showing where each point of the surface faces: inside the brush circle, and with Edited points or All points also on the rest of the meshes (only points you can see, unless X-ray is on)."), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
            normalsColorView = GUILayout.Toggle(normalsColorView, new GUIContent(" Show as colours", normalsColorView ? theme.IconChipOn : theme.IconChipOff,
                "Show the painted meshes with each direction as its own colour (red: right, green: up, blue: toward the front of the scene). Smooth colour changes mean smooth shading; patches stand out. Display only."), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
            // By Claude (0.49.4)
            normalsXray = GUILayout.Toggle(normalsXray, new GUIContent(" X-ray", normalsXray ? theme.IconChipOn : theme.IconChipOff,
                "Paint through: the brush reaches every point inside it, also parts hidden behind another surface (for example the face under the eyelashes) and sides facing away. The direction lines show those points too. Off: only what you can see is painted."), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (showNormalLines)
            {
                // By Claude (0.50.18): where the lines show, and their colors.
                normalLinesScope = GUILayout.Toolbar(Mathf.Clamp(normalLinesScope, 0, 2), NormalLinesScopeContent);
                normalLineColor = picker.Draw("texture-paint-normal-lines", "Direction line color", normalLineColor, theme, "Display color");
                normalEditedLineColor = picker.Draw("texture-paint-normal-lines-edited", "Edited line color", normalEditedLineColor, theme, "Display color"); // By Claude (0.50.19): also under the brush
                // By Claude (0.50.19): readability.
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Thickness", "How thick the direction lines are on screen."), GUILayout.ExpandWidth(false));
                normalLineThickness = GUILayout.Toolbar(Mathf.Clamp(normalLineThickness, 1, 3) - 1, NormalLineThicknessContent, GUILayout.Width(180)) + 1;
                normalLineOutline = GUILayout.Toggle(normalLineOutline, new GUIContent(" Dark outline", normalLineOutline ? theme.IconChipOn : theme.IconChipOff,
                    "Draw a thin dark edge around every line so it stands out on skin, hair and bright colors."), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                if (normalLinesScope != 0)
                    normalLineLength = PaintSlider("Line length", normalLineLength * 100, 50, 400, "%",
                        "How long the lines on the rest of the meshes are, compared with the gap between them (100% = about the gap). Longer lines show the direction better but cross each other where they are crowded. The brush circle keeps its own length.", theme, false) / 100;
                normalUneditedOpacity = PaintSlider("Unedited lines", normalUneditedOpacity * 100, 10, 100, "%",
                    "How strongly lines on points you have not changed are drawn. Lower it so your edited points (Edited line color) stand out.", theme, false) / 100;
                GUILayout.Label("Each line starts with a dot on the surface and is darker near it, brighter at its tip, so you can tell which way it points even when it points at you.", theme.MeshDetail);
            }
            GUILayout.BeginHorizontal();
            // By Claude (0.47.2): counts only with the pointer on the button and no stroke running. Each
            // window numbers its controls on its own, so a stroke on the model could make the button
            // believe it was held (the painting flickered between painted and original).
            bool holdPressed = GUILayout.RepeatButton(new GUIContent("Hold to show original", "Hold to see the game's own shading on these meshes; release to see your painted normals again."));
            HoldNormalsOriginalButton(holdPressed && GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition) && !normalsStroke && !normalsGizmoDrag);
            if (GUILayout.Button(new GUIContent("Fill selection", "Apply the current mode (Set direction, Restore or Smooth) with the Strength to every point of the selection made with Select area (S): picked faces, a brushed or a color-picked area. One Undo.")))
            { Camera view = Camera.main; Attempt(delegate { FillNormalsSelection(view); }); }
            GUILayout.EndHorizontal();
            if (PaintAcrossCheckedMeshes && GUILayout.Button(new GUIContent("Match where meshes meet", // By Claude (0.49.4)
                "Give nearby points on touching checked meshes a shared direction to smooth the shading seam. With a selection made (Select area), only the selected points change. One Undo.")))
                Attempt(MatchNormalSeams);
            GUILayout.EndVertical();

            GUILayout.BeginVertical(theme.ToolCard(2, accent));
            GUILayout.Label("Normal edits", theme.ToolTitle(accent));
            GUILayout.BeginHorizontal();
            bool before = GUI.enabled;
            GUI.enabled = before && normalUndo.Count > 0 && !normalsStroke;
            if (GUILayout.Button(new GUIContent("Undo  " + PaintUndoShortcut.Label, "Undo the last normals stroke or fill, or the last move or reshape of the Spherize sphere."))) Attempt(UndoNormals);
            GUI.enabled = before && normalRedo.Count > 0 && !normalsStroke;
            if (GUILayout.Button(new GUIContent("Redo  Ctrl+Y", "Redo the normals change you undid."))) Attempt(RedoNormals);
            GUI.enabled = before && !normalsStroke;
            if (GUILayout.Button(new GUIContent("Restore all", PaintAcrossCheckedMeshes ? "Put the game's own normals back on every checked mesh (one Undo)." : "Put the game's own normals back on this mesh (one Undo)."), theme.DangerWrappedButton)) Attempt(RestoreAllNormals); // By Claude (0.49.5): red, like other undoable wipes
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            DrawNormalsCopyPaste(theme, accent); // By Claude (0.50.229)
            int usable = 0, total = 0; string problem = null;
            foreach (var pair in NormalSurfaces())
            {
                total++;
                string reason = NormalPaintProblemThisFrame(pair.Key);
                if (reason == null) usable++; else if (problem == null) problem = reason;
            }
            if (total == 0) GUILayout.Label("Choose or check meshes to paint their normals.", theme.MeshDetail);
            else if (problem != null) GUILayout.Label((usable > 0 ? usable + " of " + total + " meshes can be painted. " : "") + problem, theme.MeshDetail);
            GUILayout.Label("Save the project to keep editing these normals later. Send them to the character to keep them when the project closes. Finished strokes follow facial expressions.", theme.MeshDetail);
            if (!string.IsNullOrEmpty(normalsNote) && problem == null) GUILayout.Label(normalsNote, theme.MeshDetail);
            if (NormalsLimitedBySelection()) // By Claude (0.47.3)
                GUILayout.Label(new GUIContent("Only the selected area changes (Select area). Clear the selection to paint everywhere.",
                    "While a selection limits painting (picked faces, or a brushed or color-picked area), the Normals brush only turns the points inside it, so you can work on one area without touching the rest."), theme.MeshDetail);
            GUILayout.EndVertical();
            // By Claude (0.47.1): single-mesh painting shows the mirror in Surface and engine (it was twice).
            if (PaintAcrossCheckedMeshes)
            {
                GUILayout.BeginHorizontal();
                showMirror = GUILayout.Toggle(showMirror, new GUIContent(" Mirror", showMirror ? theme.IconChipOn : theme.IconChipOff,
                    NormalsMirrorHelp), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
        }

        private void HoldNormalsOriginalButton(bool held)
        {
            if (Event.current.type == EventType.Repaint || Event.current.rawType == EventType.MouseUp)
            {
                bool show = Event.current.rawType != EventType.MouseUp && held;
                if (show != normalsHolding) Attempt(delegate { HoldNormalsOriginal(show); });
            }
        }
    }

    // By Claude (0.47.0): "Show as colours": the painted meshes drawn with each direction as a
    // colour, after the camera renders (like the protection overlay). Display only.
    internal sealed class NormalColorView : IDisposable
    {
        private sealed class Entry
        {
            internal Renderer Renderer;
            internal Mesh Source, Display;
            internal Color32[] Colors;
            internal float NextBake;
            internal int Version = -1;
            internal bool Seen;
        }
        private readonly List<Entry> entries = new List<Entry>();
        private Material material;
        private int version;
        private bool disposed;

        internal NormalColorView()
        {
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (!shader) throw new InvalidOperationException("The colour view shader is missing.");
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            material.SetInt("_SrcBlend", 1); material.SetInt("_DstBlend", 0);
            material.SetInt("_Cull", 0); material.SetInt("_ZWrite", 0); material.SetInt("_ZTest", 4);
            material.SetFloat("_ZBias", -2);
            Camera.onPostRender += Render;
        }

        internal void Set(List<Renderer> renderers, int currentVersion)
        {
            if (disposed) return;
            version = currentVersion;
            foreach (var e in entries) e.Seen = false;
            foreach (var r in renderers)
            {
                Entry found = entries.Find(x => x.Renderer == r);
                if (found == null) { found = new Entry { Renderer = r }; entries.Add(found); }
                found.Seen = true;
            }
            for (int i = entries.Count - 1; i >= 0; i--)
                if (!entries[i].Seen) { if (entries[i].Display) UnityEngine.Object.Destroy(entries[i].Display); entries.RemoveAt(i); }
        }

        private void Render(Camera current)
        {
            if (disposed || !material || current != Camera.main) return;
            GL.PushMatrix();
            try
            {
                GL.LoadProjectionMatrix(current.projectionMatrix); GL.modelview = current.worldToCameraMatrix;
                foreach (var e in entries)
                {
                    Renderer renderer = e.Renderer;
                    if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                        (current.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
                    Mesh source = ClothingUvController.MeshForRenderer(renderer);
                    if (!source) continue;
                    var skin = renderer as SkinnedMeshRenderer;
                    Matrix4x4 pose = skin
                        ? Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one)
                        : renderer.transform.localToWorldMatrix;
                    if (!e.Display || e.Source != source)
                    {
                        if (e.Display) UnityEngine.Object.Destroy(e.Display);
                        e.Display = skin ? new Mesh() : UnityEngine.Object.Instantiate(source);
                        e.Display.hideFlags = HideFlags.HideAndDontSave;
                        e.Display.MarkDynamic();
                        e.Source = source;
                        e.Version = -1;
                    }
                    if (Time.realtimeSinceStartup >= e.NextBake || e.Version != version)
                    {
                        if (skin) skin.BakeMesh(e.Display);
                        Vector3[] normals = skin ? e.Display.normals : source.normals;
                        if (e.Colors == null || e.Colors.Length != normals.Length) e.Colors = new Color32[normals.Length];
                        Matrix4x4 normalMatrix = skin ? pose : pose.inverse.transpose;
                        for (int i = 0; i < normals.Length; i++)
                        {
                            Vector3 n = normalMatrix.MultiplyVector(normals[i]).normalized;
                            e.Colors[i] = new Color32((byte)(Mathf.Clamp01(n.x * .5f + .5f) * 255), (byte)(Mathf.Clamp01(n.y * .5f + .5f) * 255), (byte)(Mathf.Clamp01(n.z * .5f + .5f) * 255), 255);
                        }
                        e.Display.colors32 = e.Colors;
                        e.NextBake = Time.realtimeSinceStartup + .25f; e.Version = version;
                    }
                    if (!material.SetPass(0)) continue;
                    for (int sub = 0; sub < e.Display.subMeshCount; sub++) Graphics.DrawMeshNow(e.Display, pose, sub);
                }
            }
            catch (Exception) { }
            finally { GL.PopMatrix(); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true; Camera.onPostRender -= Render;
            foreach (var e in entries) if (e.Display) UnityEngine.Object.Destroy(e.Display);
            entries.Clear();
            if (material) UnityEngine.Object.Destroy(material);
            material = null;
        }
    }
}
