using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private float colorTolerance = .1f, colorSelectionRefreshAt;
        private const float MaxColorSelectionGridDensity = 256f;
        private float colorSelectionGridDensity = MaxColorSelectionGridDensity;
        private int displayedGridPeriod;
        private bool connectedColors = true, colorSelectionPending, selectingColors, showColorSelection = true;
        private TexturePaintDocument colorSelectionDocument;
        private bool preferClothingMask;
        private long pendingColorMaskBytes;
        private byte[] colorSourcePixels, colorPreviousMask;
        private int colorSeedX, colorSeedY, colorSelectionChannels;
        private Texture2D colorSelectionTexture;
        private byte[] displayedColorMask;
        // By Claude (0.43.18): Brush selection changes the mask in place; refresh
        // the grid a few times a second instead of rebuilding everything.
        private bool colorDisplayDirty;
        private float colorDisplayRefreshAt;
        private byte[] colorDisplayBuffer;
        // By Claude (0.43.32): per-column grid flags, so the full-image rebuild does
        // no per-pixel divisions.
        private Material colorSelectionMaterial;
        private bool colorOverlayFailed, colorMeshOverlayFailed;
        private readonly List<Mesh> colorSelectionMeshes = new List<Mesh>();
        private TexturePaintSurface colorMeshSurface;
        private Vector2[] colorMeshUv;
        private int[] colorMeshIndices;
        private int colorMeshRevision = -1;
        private Vector2 colorMeshScale, colorMeshOffset;
        private bool colorMeshRestricted;
        private readonly HashSet<int> colorMeshFaces = new HashSet<int>();
        // By Claude (0.43.35): the grid's display shader shows both sides of a face,
        // so through a transparent hole the grid appeared on the garment's inside
        // wall. Only faces turned toward the camera keep the grid. The positions are
        // the chunk meshes' own arrays; the index lists are reused.
        private readonly List<Vector3[]> colorMeshPositions = new List<Vector3[]>();
        private readonly List<int> colorFacingIndices = new List<int>();
        private Vector3 colorFacingEye = new Vector3(float.NaN, 0, 0);
        // By Claude (0.43.41): a fixed lift toward the camera hid the grid near the
        // silhouette, where the surface turns away and any small difference between the
        // captured and the drawn surface becomes a large depth difference. Each face is
        // now lifted along the line to the camera by the contact allowance divided by
        // how squarely it faces the camera (capped at 6x). Rebuilt when the camera moves.
        private readonly List<Vector3> colorLiftedVertices = new List<Vector3>();
        private float colorFacingLift = -1;
        private void ApplyColorSelectionFacing(Vector3 eye)
        {
            float lift = Mathf.Max(.00002f, BrushSurface.BodyContactDistance);
            if ((eye - colorFacingEye).sqrMagnitude < 1e-12f && lift == colorFacingLift) return;
            colorFacingEye = eye; colorFacingLift = lift;
            for (int chunk = 0; chunk < colorSelectionMeshes.Count && chunk < colorMeshPositions.Count; chunk++)
            {
                Mesh mesh = colorSelectionMeshes[chunk]; Vector3[] p = colorMeshPositions[chunk];
                if (!mesh) continue;
                colorFacingIndices.Clear(); colorLiftedVertices.Clear();
                for (int i = 0; i + 2 < p.Length; i += 3)
                {
                    Vector3 normal = Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]);
                    Vector3 center = (p[i] + p[i + 1] + p[i + 2]) / 3f, toEye = eye - center;
                    float facing = Vector3.Dot(normal, toEye);
                    if (facing > 0)
                    { colorFacingIndices.Add(i); colorFacingIndices.Add(i + 1); colorFacingIndices.Add(i + 2); }
                    float denominator = normal.magnitude * toEye.magnitude;
                    float cosine = denominator > 0 ? Mathf.Max(0, facing) / denominator : 0;
                    float amount = lift / Mathf.Max(cosine, 1f / 6f);
                    for (int k = 0; k < 3; k++)
                    {
                        Vector3 towards = eye - p[i + k]; float length = towards.magnitude;
                        colorLiftedVertices.Add(length > 0 ? p[i + k] + towards * (Mathf.Min(amount, length * .5f) / length) : p[i + k]);
                    }
                }
                mesh.SetVertices(colorLiftedVertices);
                mesh.SetTriangles(colorFacingIndices, 0);
            }
        }
        private byte[] linkedSelectionSource;
        private bool mainSelectionRepeat;
        private TexturePaintDocument linkedSelectionDocument;
        private Vector2 linkedSelectionScale, linkedSelectionOffset, mainSelectionScale, mainSelectionOffset;

        private bool PickingSelectionColor { get { return tool == 2 && selectionMethod == 2; } }
        private const string SelectionGridColorPreference="texture-paint-selection-grid";
        private Color SelectionGridColor
        {
            // Seed the separate preference from the user's previous display
            // color. Rendering restores it even before the picker is opened.
            get
            {
                Color seed = ColorPreferences.Get(SelectedEdgeColorId,selectedEdgeColor);
                seed.a = 1f;
                return ColorPreferences.Get(SelectionGridColorPreference,seed);
            }
            set { ColorPreferences.Set(SelectionGridColorPreference,value); }
        }
        private void DrawColorSelectionControls(UiTheme theme)
        {
            bool maskReference = DrawColorSelectionSource(theme);
            GUILayout.Label(customColorMode >= 0 ? "Click the mesh or the 2D view to select matching pixels from " + Modes[customColorMode] + " on this texture."
                : maskReference ? "Click the mesh or the Main 2D view. Selection follows the clothing Color mask beneath that point."
                : "Click a color on the mesh or in 2D view. Matching uses the texture's own pixels, without scene lighting.", theme.MeshDetail);
            int area = GUILayout.Toolbar(connectedColors ? 0 : 1, new[] {
                new GUIContent("Connected area", "Select matching pixels touching the clicked pixel in the texture image. Separate UV islands can be separate areas."),
                new GUIContent("All matching colors", "Select matching colors everywhere in this texture, including separate patches.") });
            bool connected = area == 0;
            float tolerance = PaintSlider("Tolerance", colorTolerance * 100, 0, 100, "%", "Allow more color differences from the clicked pixel. Zero matches the exact value; higher values include more shades. After picking a color, changing this recomputes that same selection.", theme, false) / 100;
            if (connected != connectedColors || tolerance != colorTolerance)
            { connectedColors = connected; colorTolerance = tolerance; colorSelectionPending = true; colorSelectionRefreshAt = Time.realtimeSinceStartup + .15f; }
            GUILayout.Label(new GUIContent("Click to select · Ctrl-click to add · Click selected to remove",
                "Click an unselected color to replace the selection. Hold Ctrl to add it. Clicking a selected color removes its matching pixels and keeps the other colors. Shift-click also removes."), theme.MeshDetail);
            DrawSelectionActionRow(theme, false); // By Claude (0.50.115): the same row in every selection method
            if (colorSourcePixels == null) GUILayout.Label("Pick a color first to see the effect of tolerance.", theme.MeshDetail);
            // By Claude (0.43.72): "Create brush from selection" is replaced by Capture brush (below the selection options).
        }

        private void DrawColorSelectionRestriction(UiTheme theme)
        {
            if (!PickingSelectionColor && document.ColorSelectionMask == null) return;
            GUILayout.BeginVertical(theme.OptionPanel);
            // By Claude (0.43.18): this area can come from Brush selection or Select by color.
            document.ColorSelectionEnabled = GUILayout.Toggle(document.ColorSelectionEnabled,
                new GUIContent("Paint only inside the selected area", "Keep Paint, Eraser, Smear and Fill inside the area chosen with Brush selection or Select by color, including mirrored strokes. Selected faces also apply when there are any. Turn this off to keep the selection while allowing paint anywhere."));
            GUILayout.Label(document.ColorSelectionCount.ToString("N0") + " texture pixels selected" + (document.ColorSelectionMask != null && document.ColorSelectionCount == 0 && document.ColorSelectionEnabled ? " — choose a color or clear the selection to paint." : "."), theme.MeshDetail);
            DrawSelectionDisplayOptions(theme);
            // By Claude (0.50.115): no clear button here; Select area changes it and Clear all selections removes it.
            if (!PickingSelectionColor) GUILayout.Label("Change it with Select area (S). Clear all selections, at the top, removes it.", theme.MeshDetail);
            GUILayout.EndVertical();
        }

        // By Claude (0.43.91): DrawSelectionDisplayOptions moved to TexturePaintSelectionLook.cs.

        private void PickSelectionColor(Vector2 textureUv, bool add, bool subtract, int bits, bool fromPreview = false)
        {
            if (document == null || Busy || gesture) return;
            if (fromPreview && PaintAcrossCheckedMeshes)
            {
                var shown = FindMultiTarget(target, slot);
                if (shown != null && shown.Document == document)
                {
                    PickCheckedSelectionColor(shown, textureUv, false, add, subtract, bits);
                    return;
                }
                if (customColorMode >= 0 || multiColorAll)
                {
                    Message("Show a checked painting texture in 2D to select across the checked meshes.");
                    return;
                }
            }
            EnsureWorkspaceGrowth((long)document.Width * document.Height * 16);
            ClothingMaskReference reference = null;
            if (customColorMode >= 0 && customColorOwner == document && !PaintAcrossCheckedMeshes)
            {
                try { reference = CaptureCustomSelectionReference(); }
                catch (InvalidOperationException ex) { Message("Cannot select from the custom texture: " + ex.Message); return; }
            }
            else if (mode == 0 && preferClothingMask)
            {
                try { reference = CaptureClothingSelectionReference(); }
                catch (InvalidOperationException ex) { Message("Cannot select from this Color mask: " + ex.Message); return; }
                if (reference == null) { Message("This clothing piece no longer has a Color mask to select from."); return; }
                bits = 7; // Maker's three color regions. Mask alpha is unused.
            }
            else
            {
                CompleteComposition();
                colorSourcePixels = (byte[])document.Composite.Clone();
            }
            colorSelectionDocument = document;
            // By Claude (0.43.34): one Undo step per click; tolerance changes refine it.
            colorClickToken = new object(); BeginSelectionRecord(colorClickToken);
            colorPreviousMask = document.ColorSelectionMask;
            colorSeedX = ColorUvPixel(textureUv.x, document.Width, !fromPreview && surface != null && surface.Repeat);
            colorSeedY = ColorUvPixel(textureUv.y, document.Height, !fromPreview && surface != null && surface.Repeat);
            colorSelectionChannels = bits;
            bool alreadySelected = colorPreviousMask != null && colorPreviousMask[colorSeedY * document.Width + colorSeedX] != 0;
            int operation = (alreadySelected || subtract) ? 2 : add ? 1 : 0;
            if (reference == null) QueueColorSelection(operation);
            else
            {
                colorSourcePixels = null;
                colorSelectionPending = false;
                lastColorOperation = operation;
                jobs.Enqueue(MatchColorMask(document, reference, operation).GetEnumerator());
            }
        }

        private void QueueColorSelection(int operation)
        {
            colorSelectionPending = false;
            BeginSelectionRecord(colorClickToken); // By Claude (0.43.34)
            var request = new TextureColorSelection(colorSourcePixels, document.Width, document.Height, colorSeedX, colorSeedY,
                colorSelectionChannels, connectedColors, operation, colorPreviousMask);
            // Remember the click's operation while tolerance changes. Modifiers
            // must not be reinterpreted after the mouse has been released.
            lastColorOperation = operation;
            jobs.Enqueue(ApplyColorSelection(document, request, colorTolerance).GetEnumerator());
        }
        private int lastColorOperation;
        private IEnumerable<int> ApplyColorSelection(TexturePaintDocument owner, TextureColorSelection request, float tolerance)
        {
            selectingColors = true;
            try
            {
                foreach (int work in request.Build(tolerance)) yield return work;
                if (document == owner)
                {
                    bool byBrush = owner.SelectionByBrush && lastColorOperation != 0;
                    owner.SetColorSelection(request.Result);
                    owner.SelectionByColor = owner.ColorSelectionMask != null; owner.SelectionByBrush = byBrush;
                    linkedSelectionSource = null; linkedSelectionDocument = null;
                    Message("Color selection updated: " + owner.ColorSelectionCount.ToString("N0") + " pixels.");
                }
            }
            finally { selectingColors = false; }
        }

        private void TickColorSelection()
        {
            if (colorSelectionDocument != document)
            {
                colorSelectionDocument = document; colorSourcePixels = colorPreviousMask = null;
                colorSelectionPending = false; linkedSelectionSource = null; linkedSelectionDocument = null; DisposeColorSelectionDisplay();
            }
            if (document != null && colorSourcePixels != null && colorSourcePixels.Length != document.Width * document.Height * 4)
            { colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false; }
            if (colorSelectionPending && colorSourcePixels != null && !Busy && !gesture && !Input.GetMouseButton(0) && Time.realtimeSinceStartup >= colorSelectionRefreshAt)
                Attempt(delegate { EnsureWorkspaceGrowth((long)document.Width * document.Height * 8); QueueColorSelection(lastColorOperation); });
        }

        private void ClearColorSelection()
        {
            BeginSelectionRecord(); // By Claude (0.43.34)
            if (document != null) document.SetColorSelection(null);
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            DisposeColorSelectionDisplay();
        }
        // By Claude (0.50.113): shared with Brush selection's Invert; the methods that held the area stay lit.
        private void InvertColorSelection() { InvertPixelSelection(false); }

        private static int ColorUvPixel(float uv, int size, bool repeat)
        {
            if (repeat) uv -= Mathf.Floor(uv);
            return Mathf.Clamp((int)Math.Floor(uv * size), 0, size - 1);
        }

        private void MapCompanionColorSelection()
        {
            var child = document.Companion;
            child.ColorSelectionEnabled = document.ColorSelectionEnabled;
            byte[] mask = document.ColorSelectionMask;
            if (mask == null) { if (child.ColorSelectionMask != null) child.SetColorSelection(null); return; }
            if (!document.ColorSelectionEnabled) return;
            if (linkedSelectionSource == mask && linkedSelectionDocument == child &&
                mainSelectionScale == surface.Scale && mainSelectionOffset == surface.Offset && mainSelectionRepeat == surface.Repeat &&
                linkedSelectionScale == companionSurface.Scale && linkedSelectionOffset == companionSurface.Offset) return;
            if (Mathf.Abs(companionSurface.Scale.x) < 1e-12f || Mathf.Abs(companionSurface.Scale.y) < 1e-12f)
                throw new InvalidOperationException("The linked overtex1 has a zero texture scale, so this color selection cannot be mapped to it. Turn off Paint overtex1 too for this stroke.");
            EnsureWorkspaceGrowth((long)child.Width * child.Height);
            byte[] mapped = new byte[child.Width * child.Height];
            for (int y = 0; y < child.Height; y++) for (int x = 0; x < child.Width; x++)
            {
                float u = (((x + .5f) / child.Width - companionSurface.Offset.x) / companionSurface.Scale.x) * surface.Scale.x + surface.Offset.x;
                float v = (((y + .5f) / child.Height - companionSurface.Offset.y) / companionSurface.Scale.y) * surface.Scale.y + surface.Offset.y;
                mapped[y * child.Width + x] = mask[ColorUvPixel(v, document.Height, surface.Repeat) * document.Width + ColorUvPixel(u, document.Width, surface.Repeat)];
            }
            child.SetColorSelection(mapped); linkedSelectionSource = mask; linkedSelectionDocument = child;
            mainSelectionScale = surface.Scale; mainSelectionOffset = surface.Offset; mainSelectionRepeat = surface.Repeat;
            linkedSelectionScale = companionSurface.Scale; linkedSelectionOffset = companionSurface.Offset;
        }

        private long ColorSelectionWorkspaceBytes()
        {
            long bytes = pendingColorMaskBytes + (colorSourcePixels == null ? 0 : colorSourcePixels.LongLength);
            if (makerImage != null) bytes += makerImage.Pixels.LongLength;
            if (colorPreviousMask != null && (document == null || colorPreviousMask != document.ColorSelectionMask)) bytes += colorPreviousMask.LongLength;
            if (colorSelectionTexture) bytes += (long)colorSelectionTexture.width * colorSelectionTexture.height * 4;
            if (colorDisplayBuffer != null) bytes += colorDisplayBuffer.LongLength;
            foreach(Mesh mesh in colorSelectionMeshes)if(mesh)bytes+=(long)mesh.vertexCount*64;
            return bytes;
        }
        private int displayedLook;
        // By Claude (0.43.91): the selection picture comes from SelectionLook (outline, tint or grid,
        // colors and opacity baked into an RGBA texture). Rebuilt on a short timer while it changes.
        private void EnsureColorSelectionDisplay()
        {
            byte[] mask = document == null ? null : document.ColorSelectionMask;
            if (mask == null) { DisposeColorSelectionDisplay(); return; }
            // By Claude (0.48.1): the GPU draws the picture of a brush selection it holds (no 16 MB upload).
            shownGpuPicture = GpuSelectionPicture();
            if (shownGpuPicture != null) return;
            int period = SelectionLookPeriod(document.Width, document.Height), look = SelectionLookSignature(period);
            uint[] inside = SelectionInsideMask(document); // By Claude (0.49.5): UV seams draw no outline
            unchecked { look = look * 397 + (inside == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(inside)); }
            bool due = Time.realtimeSinceStartup >= colorDisplayRefreshAt;
            bool stale = !colorSelectionTexture || displayedColorMask != mask || colorSelectionTexture.width != document.Width || colorSelectionTexture.height != document.Height;
            bool changed = colorDisplayDirty || displayedGridPeriod != period || displayedLook != look;
            if (!stale && !(changed && due))
            { colorSelectionTexture.wrapMode = surface != null && surface.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp; return; }
            colorDisplayDirty = false; colorDisplayRefreshAt = Time.realtimeSinceStartup + .08f;
            if (!colorSelectionTexture || colorSelectionTexture.width != document.Width || colorSelectionTexture.height != document.Height)
            {
                EnsureWorkspaceGrowth(mask.LongLength * 8);
                if (colorSelectionTexture) UnityEngine.Object.Destroy(colorSelectionTexture);
                colorSelectionTexture = new Texture2D(document.Width, document.Height, TextureFormat.RGBA32, false, false);
            }
            colorSelectionTexture.hideFlags = HideFlags.HideAndDontSave;
            colorSelectionTexture.wrapMode = surface != null && surface.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            colorSelectionTexture.filterMode = FilterMode.Point;
            // By Claude (0.47.2): during a brush stroke only the area it changed is redrawn (about 10 ms
            // saved per update on a 2048 texture). A new mask, look or size redraws everything.
            int dx0, dy0, dx1, dy1;
            bool area = document.TakeSelectionChange(out dx0, out dy0, out dx1, out dy1);
            bool partial = area && !stale && colorDisplayBuffer != null && colorDisplayBuffer.Length == mask.Length * 4 &&
                displayedGridPeriod == period && displayedLook == look && Mathf.RoundToInt(selectionOutlineWidth) <= 1;
            if (colorDisplayBuffer == null || colorDisplayBuffer.Length != mask.Length * 4) colorDisplayBuffer = new byte[mask.Length * 4];
            if (partial)
                SelectionLook.Build(mask, document.Width, document.Height, selectionLookStyle, SelectionOutlineColor, SelectionGridColor, colorSelectionOpacity,
                    Mathf.RoundToInt(selectionOutlineWidth), period, colorDisplayBuffer, dx0 - 1, dy0 - 1, dx1 + 1, dy1 + 1, inside);
            else BuildSelectionLook(mask, document.Width, document.Height, period, colorDisplayBuffer, inside);
            colorSelectionTexture.LoadRawTextureData(colorDisplayBuffer); colorSelectionTexture.Apply(false, false);
            displayedColorMask = mask; displayedGridPeriod = period; displayedLook = look;
        }
        private void DrawColorSelectionPreview(Rect image)
        {
            if(reliefOverlay && reliefShowArea && ReliefPanelActive)
            {
                Color tint=GUI.color;
                try {GUI.color=Color.white; GUI.DrawTextureWithTexCoords(image,reliefOverlay,new Rect(0,0,1,1),true);}
                finally {GUI.color=tint;}
                return;
            }
            if (!showColorSelection || !enabled || tool == 3 || document.ColorSelectionMask == null || colorOverlayFailed) return;
            try { EnsureColorSelectionDisplay(); }
            catch(Exception error) { colorOverlayFailed=true; Message("Color selection display: "+error.Message+" The pixel restriction still applies."); return; }
            Color previous = GUI.color;
            try { GUI.color = Color.white; GUI.DrawTextureWithTexCoords(image, SelectionTextureShown, new Rect(0, 0, 1, 1), true); } // By Claude (0.43.91): colors are in the texture
            finally { GUI.color = previous; }
        }

        private void PrepareColorSelectionMeshes(bool restrict)
        {
            int revision = surface.Surface.Revision;
            if (colorMeshSurface == surface && colorMeshUv == surface.UV && colorMeshIndices == surface.Triangles && colorMeshRevision == revision && colorMeshScale == surface.Scale && colorMeshOffset == surface.Offset &&
                colorMeshRestricted == restrict && (!restrict || colorMeshFaces.SetEquals(surface.SelectedFaces))) return;
            int faceCount = surface.Triangles.Length / 3;
            EnsureWorkspaceGrowth((long)faceCount * 3 * 64);
            foreach (Mesh mesh in colorSelectionMeshes) if (mesh) UnityEngine.Object.Destroy(mesh);
            colorSelectionMeshes.Clear(); colorMeshPositions.Clear(); colorFacingEye = new Vector3(float.NaN, 0, 0);
            var faces = new List<int>();
            for (int face=0;face<faceCount;face++) if(!restrict||surface.SelectedFaces.Contains(face))faces.Add(face);
            // Keep chunks within the older game's 16-bit mesh-index limit.
            for (int start=0;start<faces.Count;start+=20000)
            {
                int vertices=Math.Min(20000,faces.Count-start)*3;
                var positions=new Vector3[vertices];var uv=new Vector2[vertices];var colors=new Color32[vertices];var indices=new int[vertices];
                for (int i=0;i<vertices;i++)
                {
                    int source=surface.Triangles[faces[start+i/3]*3+i%3];
                    positions[i]=surface.Positions[source];uv[i]=Vector2.Scale(surface.UV[source],surface.Scale)+surface.Offset;
                    colors[i]=new Color32(255,255,255,255);indices[i]=i;
                }
                var mesh=new Mesh();mesh.hideFlags=HideFlags.HideAndDontSave;
                colorSelectionMeshes.Add(mesh);colorMeshPositions.Add(positions);mesh.vertices=positions;mesh.uv=uv;mesh.colors32=colors;mesh.triangles=indices;
            }
            colorMeshSurface=surface;colorMeshUv=surface.UV;colorMeshIndices=surface.Triangles;colorMeshRevision=revision;colorMeshScale=surface.Scale;colorMeshOffset=surface.Offset;colorMeshRestricted=restrict;
            colorMeshFaces.Clear();if(restrict)colorMeshFaces.UnionWith(surface.SelectedFaces);
        }
        private void RenderColorSelection(Camera camera)
        {
            if (paintIdle) return; // By Claude (0.50.228): the window is closed and nothing needs the plugin
            bool relief=reliefOverlay && reliefShowArea && ReliefPanelActive;
            if (disposed || !active || !CanEditTarget || !textureGeometryReady || colorMeshOverlayFailed ||
                (!relief && (!enabled || !showColorSelection || colorOverlayFailed || document.ColorSelectionMask==null || tool==3)) ||
                originalShown || !camera || camera != Camera.main || surface == null || surface.Surface==null) return;
            try
            {
                if(!relief)EnsureColorSelectionDisplay();
                if (!colorSelectionMaterial)
                {
                    Shader shader = Shader.Find("UI/Default");
                    if (!shader) throw new InvalidOperationException("The selection display shader is unavailable.");
                    colorSelectionMaterial = new Material(shader); colorSelectionMaterial.hideFlags = HideFlags.HideAndDontSave;
                    colorSelectionMaterial.name="Clothing Fit selection grid";
                    // Alpha8 has coverage, not RGB. UI/Default can supply white
                    // RGB before tinting instead of multiplying the tint by black.
                    // Keep the compact mask and its existing refresh/cache budget.
                    colorSelectionMaterial.SetVector("_TextureSampleAdd",new Vector4(0,0,0,0)); // By Claude (0.43.91): colors come from the texture
                    colorSelectionMaterial.SetVector("_ClipRect",new Vector4(-32767,-32767,32767,32767));
                    colorSelectionMaterial.SetFloat("unity_GUIZTestMode",4f); // LessEqual; UI shader keeps ZWrite off.
                    colorSelectionMaterial.SetFloat("_ColorMask",15f);
                }
                if(relief)reliefOverlay.wrapMode=surface.Repeat?TextureWrapMode.Repeat:TextureWrapMode.Clamp;
                colorSelectionMaterial.SetTexture("_MainTex", relief ? (Texture)reliefOverlay : SelectionTextureShown);
                colorSelectionMaterial.SetColor("_Color", Color.white);
                PrepareColorSelectionMeshes(!relief && restrict);
                ApplyColorSelectionFacing(camera.transform.position); // By Claude (0.43.35)
                if (!colorSelectionMaterial.SetPass(0)) return;
                GL.PushMatrix();
                try
                {
                    GL.LoadProjectionMatrix(camera.projectionMatrix);GL.modelview=camera.worldToCameraMatrix;
                    // By Claude (0.43.37): on skin-tight clothing the stored depth lies slightly in
                    // front of the garment (body showing through it or the clothing shader's own
                    // depth offset), so a 0.02 mm lift hid the grid everywhere. Lift it by the same
                    // body-contact allowance painting uses; the grid shows where paint is allowed.
                    // By Claude (0.43.41): the lift now happens per face in ApplyColorSelectionFacing.
                    Matrix4x4 offset=Matrix4x4.identity;
                    foreach(Mesh mesh in colorSelectionMeshes)Graphics.DrawMeshNow(mesh,offset);
                }
                finally { GL.PopMatrix(); }
            }
            catch (Exception error) { colorMeshOverlayFailed = true; Message("Color selection display: " + error.Message + " The pixel restriction still applies."); }
        }
        private void DisposeColorSelectionDisplay()
        {
            if (colorSelectionTexture) UnityEngine.Object.Destroy(colorSelectionTexture);
            if (colorSelectionMaterial) UnityEngine.Object.Destroy(colorSelectionMaterial);
            colorSelectionTexture = null; colorSelectionMaterial = null; displayedColorMask = null; colorOverlayFailed = colorMeshOverlayFailed = false;
            // By Claude (0.47.4): the 16 MB picture buffer is kept and reused (it was made again
            // after every emptied selection, which helped trigger the game's long memory pauses).
            // It is freed when Texture Painting closes.
            foreach(Mesh mesh in colorSelectionMeshes)if(mesh)UnityEngine.Object.Destroy(mesh);
            colorSelectionMeshes.Clear();colorMeshPositions.Clear();colorFacingEye=new Vector3(float.NaN,0,0);colorMeshSurface=null;colorMeshUv=null;colorMeshIndices=null;colorMeshRevision=-1;colorMeshFaces.Clear();
            DisposeMultiSelectionDisplay(); // By Claude (0.43.87): the checked meshes' grids too
        }
    }
}
