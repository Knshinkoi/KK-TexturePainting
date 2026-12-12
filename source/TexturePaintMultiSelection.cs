using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.87): selections in Paint across multiple meshes (phase 1). A pixel
    // selection (Brush selection / Select by color, made in normal painting) keeps
    // painting inside it on every checked texture that has one: the CPU and GPU paths
    // already check each texture's own selection. This file shows the selection grid on
    // every checked mesh (the mesh shown in 2D keeps the normal display) and adds the
    // selection status, "Paint only inside" and "Select none" for all checked textures.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class MultiGrid { internal Texture2D Texture; internal byte[] Mask, Display; internal int Revision = -1, Period, Look; internal float NextRefresh; }
        private sealed class MultiGridMesh { internal readonly List<Mesh> Meshes = new List<Mesh>(); internal readonly List<Vector3[]> Positions = new List<Vector3[]>(); internal int Revision = -1; internal Vector2[] UV; internal Vector2 Scale, Offset; internal Vector3 Eye = new Vector3(float.NaN, 0, 0); }
        private readonly Dictionary<TexturePaintDocument, MultiGrid> multiGrids = new Dictionary<TexturePaintDocument, MultiGrid>();
        private readonly Dictionary<TexturePaintSurface, MultiGridMesh> multiGridMeshes = new Dictionary<TexturePaintSurface, MultiGridMesh>();
        private Material multiGridMaterial;
        private bool multiGridFailed;

        // Checked textures with a selection that limits painting.
        private int MultiSelectionCount(out int textures)
        {
            var seen = new HashSet<TexturePaintDocument>(); int limited = 0;
            foreach (var item in multiTargets)
            {
                if (item.Document == null || !seen.Add(item.Document)) continue;
                if (item.Document.ColorSelectionMask != null) limited++;
            }
            textures = seen.Count;
            return limited;
        }

        // In the Paint tools while painting across meshes (shown only when a selection exists).
        private void DrawMultiSelectionStatus(UiTheme theme, Color accent)
        {
            int textures, limited = MultiSelectionCount(out textures), meshes;
            int faces = MultiSelectedFaceCount(out meshes);
            if (limited == 0 && faces == 0) return;
            if (faces > 0) GUILayout.Label(faces.ToString("N0") + " faces selected on " + meshes + (meshes == 1 ? " checked mesh." : " checked meshes.") +
                " Checked meshes with no selection are protected.", theme.MeshDetail);
            if (limited == 0) return; // By Claude (0.50.115): Clear all selections replaces this status' Select none
            bool anyOn = false;
            foreach (var item in multiTargets) if (item.Document != null && item.Document.HasColorRestriction) anyOn = true;
            GUILayout.Label(limited + " of " + textures + (textures == 1 ? " checked texture has" : " checked textures have") + " a selected area." +
                (anyOn ? " Painting stays inside the selection across all checked meshes." : " Selected areas are currently ignored."), theme.MeshDetail);
            GUILayout.BeginHorizontal();
            bool only = Chip(anyOn, "Paint only inside the selected area", "Only selected parts of checked meshes can be painted or erased. Turn this off to keep the selected areas without limiting the brush. Selected faces and UV islands still apply.", theme, accent);
            if (only != anyOn)
            {
                foreach (var item in multiTargets) if (item.Document != null && item.Document.ColorSelectionMask != null) item.Document.ColorSelectionEnabled = only;
                SyncMultiRestrictions();
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (tool != 2) GUILayout.Label("To change the selections, use Select area (S). Clear all selections, at the top, removes them.", theme.MeshDetail);
            if (!(tool == 2 && SelectingFacesOrIslands)) DrawSelectionDisplayOptions(theme);
        }

        private void DrawMultiSelectNoneButton(UiTheme theme)
        {
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Select none", "Remove the selected areas and selected faces from every checked texture and mesh. One Undo brings them all back."), theme.LayerToolDanger, GUILayout.ExpandWidth(false)))
                Attempt(ClearMultiSelections);
            GUI.enabled = before;
        }

        // One Undo step for all the checked textures (areas and faces).
        private void ClearMultiSelections()
        {
            // By Claude (0.43.89): faces too, through the shared multi-mesh selection action.
            MultiSelectionAction(delegate
            {
                foreach (var item in multiTargets)
                {
                    if (item.Document != null && item.Document.ColorSelectionMask != null) item.Document.SetColorSelection(null);
                    if (item.Surface != null) item.Surface.SelectedFaces.Clear();
                }
            }, "Removed the selected areas and faces from the checked textures. Undo brings them back.");
            DisposeColorSelectionDisplay();
        }

        // 0.43.87 version (areas only), kept for reference; not used.
        private void ClearMultiSelectionsAreasOnly()
        {
            if (Busy || gesture) return;
            FlushSelectionRecord();
            var docs = new List<TexturePaintDocument>(); var installs = new List<Action>();
            foreach (var item in multiTargets)
            {
                var doc = item.Document;
                if (doc == null || doc.ColorSelectionMask == null || docs.Contains(doc)) continue;
                docs.Add(doc);
                installs.Add(delegate
                {
                    var mark = doc.MarkSelection(null);
                    doc.SetColorSelection(null);
                    doc.RecordSelection(mark, null);
                });
            }
            if (docs.Count == 0) return;
            multiHistory.ApplyPreparedResizes(docs, installs, HistoryDocument);
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            DisposeColorSelectionDisplay();
            Message("Removed the selected area from " + docs.Count + (docs.Count == 1 ? " texture." : " textures.") + " Undo brings it back.");
        }

        // Grid of one texture's selection (same look as the normal display).
        private MultiGrid MultiGridFor(TexturePaintDocument doc)
        {
            MultiGrid grid;
            if (!multiGrids.TryGetValue(doc, out grid)) multiGrids[doc] = grid = new MultiGrid();
            byte[] mask = doc.ColorSelectionMask;
            int period = SelectionLookPeriod(doc.Width, doc.Height), look = SelectionLookSignature(period);
            uint[] inside = SelectionInsideMask(doc); // By Claude (0.49.5): UV seams draw no outline
            unchecked { look = look * 397 + (inside == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(inside)); }
            // By Claude (0.43.89): while a selection is being brushed or filled in place, redraw
            // on the same short timer as the normal display (it used to wait for the end).
            bool due = Time.realtimeSinceStartup >= grid.NextRefresh;
            bool live = (brushSelecting || grid.Look != look || grid.Period != period) && due;
            if (grid.Texture && grid.Mask == mask && grid.Revision == doc.SelectionRevision && !live) return grid;
            grid.NextRefresh = Time.realtimeSinceStartup + .08f;
            if (!grid.Texture || grid.Texture.width != doc.Width || grid.Texture.height != doc.Height)
            {
                if (grid.Texture) UnityEngine.Object.Destroy(grid.Texture);
                EnsureWorkspaceGrowth((long)doc.Width * doc.Height * 2);
                grid.Texture = new Texture2D(doc.Width, doc.Height, TextureFormat.RGBA32, false, false); // By Claude (0.43.91): the new look
                grid.Texture.hideFlags = HideFlags.HideAndDontSave; grid.Texture.filterMode = FilterMode.Point;
            }
            if (grid.Display == null || grid.Display.Length != mask.Length * 4) grid.Display = new byte[mask.Length * 4];
            BuildSelectionLook(mask, doc.Width, doc.Height, period, grid.Display, inside);
            grid.Texture.LoadRawTextureData(grid.Display); grid.Texture.Apply(false, false);
            grid.Mask = mask; grid.Revision = doc.SelectionRevision; grid.Period = period; grid.Look = look;
            return grid;
        }

        // The mesh's faces as overlay meshes (rebuilt when the mesh is captured again).
        private MultiGridMesh MultiGridMeshFor(TexturePaintSurface s)
        {
            MultiGridMesh entry;
            if (!multiGridMeshes.TryGetValue(s, out entry)) multiGridMeshes[s] = entry = new MultiGridMesh();
            if (entry.Meshes.Count > 0 && entry.Revision == s.Surface.Revision && entry.UV == s.UV && entry.Scale == s.Scale && entry.Offset == s.Offset) return entry;
            foreach (var mesh in entry.Meshes) if (mesh) UnityEngine.Object.Destroy(mesh);
            entry.Meshes.Clear(); entry.Positions.Clear(); entry.Eye = new Vector3(float.NaN, 0, 0);
            int faces = s.Triangles.Length / 3;
            EnsureWorkspaceGrowth((long)faces * 3 * 64);
            for (int start = 0; start < faces; start += 20000)
            {
                int vertices = Math.Min(20000, faces - start) * 3;
                var positions = new Vector3[vertices]; var uv = new Vector2[vertices]; var colors = new Color32[vertices]; var indices = new int[vertices];
                for (int i = 0; i < vertices; i++)
                {
                    int source = s.Triangles[(start + i / 3) * 3 + i % 3];
                    positions[i] = s.Positions[source]; uv[i] = Vector2.Scale(s.UV[source], s.Scale) + s.Offset;
                    colors[i] = new Color32(255, 255, 255, 255); indices[i] = i;
                }
                var made = new Mesh(); made.hideFlags = HideFlags.HideAndDontSave;
                made.vertices = positions; made.uv = uv; made.colors32 = colors; made.triangles = indices;
                entry.Meshes.Add(made); entry.Positions.Add(positions);
            }
            entry.Revision = s.Surface.Revision; entry.UV = s.UV; entry.Scale = s.Scale; entry.Offset = s.Offset;
            return entry;
        }

        // Front faces only, lifted toward the eye like the normal display (skin-tight clothing).
        private static readonly List<int> multiFacing = new List<int>();
        private static readonly List<Vector3> multiLifted = new List<Vector3>();
        private static void FaceMultiGrid(MultiGridMesh entry, Vector3 eye)
        {
            if ((eye - entry.Eye).sqrMagnitude < 1e-12f) return;
            entry.Eye = eye;
            float lift = Mathf.Max(.00002f, BrushSurface.BodyContactDistance);
            for (int chunk = 0; chunk < entry.Meshes.Count; chunk++)
            {
                Mesh mesh = entry.Meshes[chunk]; Vector3[] p = entry.Positions[chunk];
                if (!mesh) continue;
                multiFacing.Clear(); multiLifted.Clear();
                for (int i = 0; i + 2 < p.Length; i += 3)
                {
                    Vector3 normal = Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]);
                    Vector3 center = (p[i] + p[i + 1] + p[i + 2]) / 3f, toEye = eye - center;
                    float facing = Vector3.Dot(normal, toEye);
                    if (facing > 0) { multiFacing.Add(i); multiFacing.Add(i + 1); multiFacing.Add(i + 2); }
                    float denominator = normal.magnitude * toEye.magnitude;
                    float cosine = denominator > 0 ? Mathf.Max(0, facing) / denominator : 0;
                    float amount = lift / Mathf.Max(cosine, 1f / 6f);
                    for (int k = 0; k < 3; k++)
                    {
                        Vector3 towards = eye - p[i + k]; float length = towards.magnitude;
                        multiLifted.Add(length > 0 ? p[i + k] + towards * (Mathf.Min(amount, length * .5f) / length) : p[i + k]);
                    }
                }
                mesh.SetVertices(multiLifted);
                mesh.SetTriangles(multiFacing, 0);
            }
        }

        private void RenderMultiSelection(Camera camera)
        {
            if (paintIdle) return; // By Claude (0.50.228): the window is closed and nothing needs the plugin
            bool relief=reliefOverlay && reliefShowArea && ReliefPanelActive;
            if (disposed || !active || !PaintAcrossCheckedMeshes || (!relief && (!enabled || !showColorSelection || tool==3)) ||
                multiGridFailed || originalShown || !camera || camera != Camera.main) return;
            try
            {
                // Forget meshes and textures no longer checked.
                if (multiGridMeshes.Count > multiTargets.Count || multiGrids.Count > multiTargets.Count)
                {
                    var keepSurfaces = new HashSet<TexturePaintSurface>(); var keepDocs = new HashSet<TexturePaintDocument>();
                    foreach (var item in multiTargets) { if (item.Surface != null) keepSurfaces.Add(item.Surface); if (item.Document != null) keepDocs.Add(item.Document); }
                    foreach (var key in new List<TexturePaintSurface>(multiGridMeshes.Keys))
                        if (!keepSurfaces.Contains(key)) { foreach (var mesh in multiGridMeshes[key].Meshes) if (mesh) UnityEngine.Object.Destroy(mesh); multiGridMeshes.Remove(key); }
                    foreach (var key in new List<TexturePaintDocument>(multiGrids.Keys))
                        if (!keepDocs.Contains(key)) { if (multiGrids[key].Texture) UnityEngine.Object.Destroy(multiGrids[key].Texture); multiGrids.Remove(key); }
                }
                bool any = false;
                foreach (var item in multiTargets)
                    if (item.Visible && item.Document != null && (relief?item.Document==document:item.Document.ColorSelectionMask!=null) && item.Surface != null && item.Surface != surface && item.Surface.Positions != null) { any = true; break; }
                if (!any) return;
                if (!multiGridMaterial)
                {
                    Shader shader = Shader.Find("UI/Default");
                    if (!shader) throw new InvalidOperationException("The selection display shader is unavailable.");
                    multiGridMaterial = new Material(shader); multiGridMaterial.hideFlags = HideFlags.HideAndDontSave;
                    multiGridMaterial.name = "Clothing Fit selection grid (checked meshes)";
                    multiGridMaterial.SetVector("_TextureSampleAdd", new Vector4(0, 0, 0, 0));
                    multiGridMaterial.SetVector("_ClipRect", new Vector4(-32767, -32767, 32767, 32767));
                    multiGridMaterial.SetFloat("unity_GUIZTestMode", 4f);
                    multiGridMaterial.SetFloat("_ColorMask", 15f);
                }
                multiGridMaterial.SetColor("_Color", Color.white);
                Vector3 eye = camera.transform.position;
                GL.PushMatrix();
                try
                {
                    GL.LoadProjectionMatrix(camera.projectionMatrix); GL.modelview = camera.worldToCameraMatrix;
                    foreach (var item in multiTargets)
                    {
                        // The mesh shown in 2D keeps the normal display.
                        if (!item.Visible || item.Document == null || (relief?item.Document!=document:item.Document.ColorSelectionMask==null) || item.Surface == null || item.Surface == surface || item.Surface.Positions == null) continue;
                        var texture=relief?reliefOverlay:MultiGridFor(item.Document).Texture;
                        texture.wrapMode = item.Surface.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                        MultiGridMesh meshes = MultiGridMeshFor(item.Surface);
                        FaceMultiGrid(meshes, eye);
                        multiGridMaterial.SetTexture("_MainTex", texture);
                        if (!multiGridMaterial.SetPass(0)) continue;
                        foreach (Mesh mesh in meshes.Meshes) if (mesh) Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
                    }
                }
                finally { GL.PopMatrix(); }
            }
            catch (Exception error) { multiGridFailed = true; Message("Selection display on the checked meshes: " + error.Message + " The selections still limit painting."); }
        }

        private void DisposeMultiSelectionDisplay()
        {
            foreach (var grid in multiGrids.Values) if (grid.Texture) UnityEngine.Object.Destroy(grid.Texture);
            multiGrids.Clear();
            foreach (var entry in multiGridMeshes.Values) foreach (var mesh in entry.Meshes) if (mesh) UnityEngine.Object.Destroy(mesh);
            multiGridMeshes.Clear();
            if (multiGridMaterial) UnityEngine.Object.Destroy(multiGridMaterial);
            multiGridMaterial = null; multiGridFailed = false;
            DisposeFaceEdgeDisplay();
        }
    }
}
