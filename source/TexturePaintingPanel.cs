using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;


namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel : IDisposable
    {
        private sealed class Target { internal Renderer Renderer; internal string Name; internal int Category, MaterialCount; }
        private sealed class DocumentEntry { internal TexturePaintDocument Document; internal Renderer Renderer; internal int Slot; internal Texture MainSource; internal bool SourceObserved,MissingImageBlocked; internal PaintSourceState LastSource; internal string SourceError,ExpectedMaterialName; internal ClothingColorMaskBinding ObservedMask; internal int PendingGeneratorState; }
        private const int ClothingMaskMode = 4;
        private const int HairGlossMode = 8;
        internal const string HairGlossProperty = "_HairGloss";
        private const string ClothingMaskProperty = "_ColorMask";
        private static readonly List<string> Modes = new List<string> { "Main texture", "Alpha mask", "Line mask", "Detail mask", "Color mask", "Skin overlay", "Normal map", "Detail normal map", "Hair gloss" };
        private static readonly List<string> Properties = new List<string> { "_MainTex", "_AlphaMask", "_LineMask", "_DetailMask", ClothingMaskProperty, "ksox:BodyOver", "_NormalMap", "_NormalMapDetail", HairGlossProperty };
        private ClothingColorMaskBinding activeMaskBinding;
        private Renderer maskProbeRenderer;
        private int maskProbeSlot;
        private float maskProbeUntil;
        private string maskProbeIssue;
        private readonly Action<string> publish;
        private readonly Action<System.Collections.IEnumerator> startRoutine;
        private readonly List<Target> targets = new List<Target>();
        private readonly Dictionary<string, DocumentEntry> documents = new Dictionary<string, DocumentEntry>();
        private readonly ColorWheelPicker picker = new ColorWheelPicker();
        private TexturePaintSurface surface, companionSurface;
        private bool mainTransparency;
        private bool paintOvertex1 = true;
        private TexturePaintMaterialMapping.OverlayCache companionCache;
        private string companionStatus = "";
        private TexturePaintDocument document;
        private Renderer target;
        private ChaControl character;
        private int selectedTool;
        private int tool
        {
            get { return selectedTool; }
            set { if (value != CloneTool) pickingCloneSource = false; selectedTool = value; }
        }
        private int slot, mode, channels, inspect, lastInspect = -1, uvChannel;
        private bool active, enabled, disposed, showMirror, showFiles, showHelp;
        private bool showInspect = true, disableBodyDynamics;
        private bool previewEnabled = true, originalShown, straight, gesture, finishStroke;
        private string rename = "", projectPath = "", lastExport = "";
        private string message = "Choose a mesh, material and texture. Save texture edits to keep layers, or export a PNG to use the image.";
        private Vector2 layerScroll;
        private const float MaximumPaintRadius = 600f;
        private static readonly Color DefaultColorInk = new Color(.9f,.15f,.25f,1);
        private Color mirrorColor = new Color(.2f,.8f,1,.35f);
        private Color paintColor
        {
            get { return ColorPreferences.Get(PaintColorPreferenceId, mode==1 && !unlockAlphaColors ? Color.white : DefaultColorInk); }
            set { ColorPreferences.Set(PaintColorPreferenceId,value); }
        }
        private float radius = 36, opacity = 1, flow = 1f, softness = .6f, nextUpload, nextCapture; // By Claude (0.43.5): Flow starts at 100%
        private Vector3 mirrorPosition, mirrorRotation;
        private ClothingDynamicsFreeze dynamics;
        private bool freezeAccessoryPhysics;
        private float nextAccessoryPhysicsRefresh;
        private HashSet<Transform> accessoryPhysicsRoots = new HashSet<Transform>();
        private HashSet<Transform> accessoryPhysicsScratch = new HashSet<Transform>();
        private bool textureGeometryReady;
        // A hidden garment pauses actual input without changing the user's chosen tool state.
        private bool editingWanted=true, resumeVisibleTarget;

        private void ResumeSelectedMaterial()
        {
            resumeVisibleTarget=editingWanted && PaintTargetsHidden;
            if(!editingWanted || enabled || !CanEditTarget || HasPendingConfirmation)return;
            enabled=true;nextUpload=0;nextCapture=0;
            if(previewEnabled)ApplyPreview();
        }
        private Material originalMaterial, previewMaterial;
        private Renderer previewRenderer;
        private int previewSlot;
        private Texture2D paintedTexture, inspectionTexture;
        private readonly Queue<IEnumerator<int>> jobs = new Queue<IEnumerator<int>>();
        private readonly Stopwatch frameClock = new Stopwatch();
        private Vector2 lastStrokePoint, lineStart, lastPointer;
        private bool hasHover, hasMirroredHover;
        private TexturePaintSurface.Hit hover, mirroredHover;
        private float hoverRadius;
        internal bool IsEditing { get { return enabled && CanEditTarget; } }
        internal bool Busy { get { return jobs.Count != 0 || GpuBusy; } }
        private bool characterReloadPending;
        private bool TargetHidden { get { return target && (!target.enabled || !target.gameObject.activeInHierarchy); } }
        private bool PaintTargetsHidden { get { return PaintAcrossCheckedMeshes ? !multiTargets.Exists(item=>item.Visible) : TargetHidden; } }
        private bool CanEditTarget
        {
            get
            {
                return active && !PaintSourceBlocked && !characterReloadPending && PaintRoot && target && document != null &&
                    !PaintTargetsHidden && (!MultiMeshPainting || PaintAcrossCheckedMeshes || HasCheckedPaintFocus) &&
                    OwnsPaintTransform(target.transform);
            }
        }

        internal TexturePaintingPanel(Action<string> status, Action<System.Collections.IEnumerator> coroutine = null)
        {
            ResetWetValues();
            ResetWaterRunValues();
            publish = status; startRoutine = coroutine;
            Camera.onPreCull += OnCamera;
            Camera.onPostRender += RenderMirrorPlane;
            Camera.onPostRender += RenderColorSelection;
            Camera.onPostRender += RenderMultiSelection;
            Camera.onPostRender += RenderFaceSelectionEdges;
            Camera.onPostRender += RenderNormalLines;
            KKAPI.Chara.CharacterApi.CharacterReloaded += CharacterReloaded;
            if (startRoutine != null) startRoutine(GpuRenderPump());
        }
        private void CharacterReloaded(object sender, KKAPI.Chara.CharaReloadEventArgs args)
        {
            // Maker can load a card into the existing ChaControl. Coordinate
            // loads have a different KKAPI event and do not clear texture edits.
            if (!disposed && character && (args == null || !args.ReloadedCharacter || args.ReloadedCharacter == character)) characterReloadPending = true;
        }
        private void Message(string text) { message = text; if (publish != null) publish(text); }
        private void Attempt(Action action)
        {
            try { action(); }
            catch (Exception ex) { CancelJobs(); StopEditing(); Message("Texture painting: " + ex.Message); }
        }

        internal void SetWindowActive(bool value)
        {
            if (!value && linkedSettings != null) CommitLayerSettings();
            if (active && !value) { ReleaseModelTexturePreviews(); ReleasePlacementGrid3D(); }
            active = value;
            if (!active) CameraInputGuard.Release(this);
        }

        private void UpdateCameraInput()
        {
            CameraInputGuard.Set(this, active && (HasPendingConfirmation || (enabled && CanEditTarget && !AltKey.Held)));
        }

        internal void Tick(ChaControl current, bool isActive, Studio.OCIItem selectedItem = null)
        {
            if (disposed) return;
            // A slider can lose its MouseUp when the layer window closes or loses focus.
            if (linkedSettings != null && (!Input.GetMouseButton(0) || document != linkedSettings.Source ||
                document.Active != linkedSettings.Owner)) CommitLayerSettings();
            // Wardrobe changes can queue a project prompt even on a hidden tick.
            SetWindowActive(isActive);
            TickRainbow(isActive); // By Claude (0.50.154)
            UpdateBrushAdjust();
            try { SyncOverlayEdits(); }
            catch (Exception ex) { Message("Skin overlay preview paused: "+ex.Message); }
            ApplyRoundBrushRequest(isActive && character==current && InProjectWork && !characterReloadPending);
            if(queuedBrushSteps!=0)
            {
                if(isActive && character==current && InProjectWork && !characterReloadPending)ApplyQueuedBrushSteps();
                else queuedBrushSteps=0;
            }
            CleanRetiredPreviews();
            string misfits = ClothingUvController.TakeMisfitNotices(); // By Claude (0.50.233): saved edits that no longer fit
            if (misfits != null) Message("Texture painting: " + misfits);
            bool uniformChanged = ProjectOpen && character && character == current && projectUniform >= 0 && character.fileStatus.coordinateType != projectUniform;
            // By Claude (0.50.49, audit #1): a Uniform Type change no longer drops unsaved painting. The project
            // is held (no painting, no wardrobe tracking) until the user saves or discards it, and is then
            // closed through the normal project-close cleanup. A new card or character still resets below.
            // By Claude (0.50.226): the project's Studio character was removed: hold the project (Save / Discard)
            // instead of throwing its edits away. It stays attached to the removed character until then.
            RememberProjectCharacterName();
            bool lostCharacter = StudioProjectCharacterLost;
            if (lostCharacter) { characterReloadPending = false; HoldProjectForLostCharacter(); }
            else characterLostHeld = false;
            bool reloaded = !lostCharacter && (character != current || studioItem != selectedItem || characterReloadPending);
            if (uniformChanged && !reloaded) HoldProjectForUniformChange();
            if (reloaded)
            {
                uniformHeld = false;
                characterSession++; // By Claude (0.50.128): body rows checked for the previous character no longer count
                characterReloadPending = false; previewEnabled = true;
                ForgetNamedProject(); ResetProjectBrowserContext();
                ClearConfirmation(); DisposeEyedropper();
                StopEditing(); CancelJobs(); RestorePreview(); DestroyTextures();
                LeaveMultiPainting();multiHistory.Clear();multiAliases.Clear();
                foreach (DocumentEntry entry in documents.Values) if (entry.Document != null) entry.Document.MemoryAllowance = null;
                ClearSelectionMasters(); // By Claude (0.50.235)
                ResetPaintSourceWatch(); documents.Clear(); target = null; surface = null; document = null; targets.Clear();
                activeMaskBinding=null; maskProbeRenderer=null; maskProbeUntil=0; ClearClothingMaskLookup();
                projectPath = ""; lastExport = ""; hasHover = hasMirroredHover = false;
                character = current; studioItem = selectedItem; studioOwner = null; slot = 0; if (PaintRoot) RefreshTargets();
            }
            TickMaterialEditorSend();
            if (active && ProjectOpen && PaintRoot && !Busy && !gesture && !uniformHeld)
            {
                if (character) TickProjectWardrobe();
                TickWorkMaterialSlots();
                RestoreChangedCleanupEntries();
                ReclaimUnusedCleanupBuffers();
            }
            if (!active) { ClearConfirmation(); StopEditing(); }
            AdoptCopiedMultiMaterials(); // By Claude (0.43.11)
            if (active && PaintRoot && !Busy && !gesture)
                try { TickPaintSources(); }
                catch(Exception ex) { StopEditing();Message("Material check paused. "+ex.Message); }
            if(MultiMeshPainting && multiTargets.Count>0 && (!target || !PaintRoot || !ActiveMultiTargetsCurrent()))
            {
                if(Busy || gesture)CancelJobs(false);
                if(!target && document!=null)emptyViewReason="No mesh material selected.";
                ClearChangedMultiBindings();
                InvalidateChecklistBindings();
                Message("A painting target changed. The checklist will reconnect matching equipped items.");

            }
            if(active && MultiMeshPainting && !Busy && !gesture)RefreshChecklistMembership(false);
            if(active && InProjectWork && !Busy && !gesture)RefreshEditingVisibility();
            if (!target && document != null) { ClearConfirmation(); StopEditing(); CancelJobs(); document = null; surface = null; activeMaskBinding=null; }
            if(active && mode==ClothingMaskMode && document!=null && activeMaskBinding!=null && !Busy && !gesture)
            {
                var currentBinding=ResolveClothingMask();
                if(!RebindSelectedMask(currentBinding))
                {
                    StopEditing(); DestroyTextures(); document=null; surface=null; activeMaskBinding=null; maskProbeUntil=0;
                    Message("The clothing piece changed. Your previous texture edits are still listed; choose the new painting target.");
                }
            }
            if (PaintTargetsHidden && enabled)
            {
                // Stop accepting new stamps immediately. Already queued samples
                // finish their current stroke so hiding a garment loses no paint.
                StopEditing(); resumeVisibleTarget=editingWanted; hasHover = hasMirroredHover = false;
                Message("Mesh is hidden. Painting resumes when a selected mesh is visible.");
            }
            else if(active && resumeVisibleTarget && !Busy && CanEditTarget && !HasPendingConfirmation)
            {
                Attempt(ResumeSelectedMaterial);
            }
            SyncFaceRestriction();
            TickColorSelection();
            // Process queued Place and completed imports after owner, wardrobe, target and selection changes.
            try { TickImagePlacement(); }
            catch (Exception ex)
            {
                try { CancelImagePlacement("The image placement stopped: " + ex.Message); }
                catch (Exception) { DisposeImagePlacement(); Message("The image placement stopped: " + ex.Message); }
            }
            TickGpuWarmUp(); // By Claude (0.43.97): prepare the GPU before the first click
            TickNormals(); // By Claude (0.46.0): show painted normals while the stroke is held
            TickSpray(); // By Claude (0.43.96): spray dots keep coming while the click is held
            if (drawing != null && (!active || !enabled || !CanEditTarget || AltKey.Held || !Application.isFocused)) CancelJobs();
            PumpJobs();
            // Let queued strokes finish with the visibility they started with.
            if ((!active || !InProjectWork) && HasEditingVisibilityOverrides && !Busy && !gesture)
                RestoreEditingVisibility();
            TickBrushSelection();
            TickSelectionRecord(); // By Claude (0.43.34)
            TickUvTextureCopy(); // By Claude (0.43.21)
            TickUvMultiResume(); // By Claude (0.50.121)
            TickLayerTransfer(); // By Claude (0.43.23)
            TickLayerStackSwitch(); // By Claude (0.50.114)
            TickBakeWorkspace();
            TickLayerRelief();
            TickNoiseBake();
            TickGridBake(); // By Claude (0.50.213)
            TickWaterRuns(); // By Claude (0.50.248)
            TickBodyNormalsBake();
            PenPressure.SetListening(active && !disposed); PenPressure.SaveWhenIdle(); // By Claude (0.43.22)
            TickFalloff(); // By Claude (0.50.277)
            TickMemoryGuard(isActive);
            RefreshPaintingDimensions();
            try {
                TickGpuPreview();
                if(!gpuLoaded && mode==ClothingMaskMode && enabled && active && previewEnabled && !originalShown && previewMaterial)
                {
                    if(ClothingMaskCanPreviewOnMesh) RenderClothingMaskPreview(paintedTexture);
                    else RestorePreview();
                }
            }
            catch(Exception ex) { gpuFailed=true;gpuFallback=ex.Message;CancelJobs();StopEditing();Message("GPU painting paused: "+ex.Message+" The current stroke was cancelled; earlier layers are kept. CPU painting is available."); }
            if (document != null && (!paintedTexture || document.HasDirty || composing || CpuPresentationDue || CompanionNeedsUpload) && Time.realtimeSinceStartup >= nextUpload)
            {
                try { Upload(); }
                catch (Exception ex)
                {
                    // Preview failure is not a failed paint operation. Keep the
                    // queued samples and let PumpJobs finish the stroke normally.
                    // Upload has retained dirty tiles and disabled automatic retry.
                    StopEditing();
                    Message("2D view paused: " + ex.Message + " Your painting layers are kept. If memory is full, save and close another texture's edits, then turn editing on to retry.");
                }
            }
            if(MultiMeshPainting)
            {
                try { UpdateMultiPreviews(); }
                catch(Exception ex){CancelJobs(false);StopEditing();Message("Multi-mesh preview stopped: "+ex.Message);}
            }
            if (enabled && !active) StopEditing();
            UpdateReferencePreviews();
            UpdateCameraInput();
            TickProjectAutosave();
        }
        private void OnCamera(Camera camera)
        {
            if (!camera || paintIdle) return; // By Claude (0.50.228): idle while the window is closed
            if (camera != Camera.main)
            {
                if (camera == rawCamera) ReleaseModelTexturePreviews();
                if (camera == gridCamera) ReleasePlacementGrid3D(); // By Claude (0.50.219)
                return;
            }
            if (!CanEditTarget || !enabled) { ReleaseModelTexturePreviews(); ReleasePlacementGrid3D(); return; }
            try
            {
                if (character) RefreshAccessoryPhysicsRoots();
                if (character && dynamics == null)
                {
                    var skins = new List<SkinnedMeshRenderer>(); var skin = target as SkinnedMeshRenderer; if (skin) skins.Add(skin);
                    foreach(var item in multiTargets){skin=item.Renderer as SkinnedMeshRenderer;if(skin && item.Visible && !skins.Contains(skin))skins.Add(skin);}
                    dynamics = ClothingDynamicsFreeze.AcquireForEditing(character, skins, disableBodyDynamics,
                        freezeAccessoryPhysics ? accessoryPhysicsRoots : null);
                }
                if (dynamics != null) dynamics.Hold();
                if (!Busy && !gesture && (!textureGeometryReady || surface == null || Time.realtimeSinceStartup >= nextCapture))
                {
                    if (!textureGeometryReady) InvalidateGpuSeams(false); // By Claude (0.50.12): a new capture is not a layout change
                    CaptureSurface();
                    if(PaintAcrossCheckedMeshes)CaptureMultiSurfaces();
                    // Picking must see the pose held for rendering, not the pose
                    // captured while a texture was chosen before editing began.
                    textureGeometryReady = true;
                }
                RefreshRawTextureView(camera);
                RefreshPlacementGrid3D(camera); // By Claude (0.50.219): after the raw texture and guide, so it draws on top
            }
            catch (Exception ex) { StopEditing(); Message("Texture editing paused: " + ex.Message); }
        }
        internal void StopEditing()
        {
            CancelOmbrePick();
            StopEditingCore(false);
        }

        private void StopEditingCore(bool retainProjectReferences)
        {
            ReleaseLiningPreview();
            liningGuards = null;
            liningNoPair = false;
            if (drawing != null) CancelJobs();
            drawing = null;
            CancelBrushBoxWork();
            groupedSmearDab = null;
            lastEraserShortcut = -10f;
            pickingCloneSource = false;
            glossPickTarget = null;
            gridPickTarget = null; // By Claude (0.50.213)
            if (retainProjectReferences) nextReferenceRefresh = 0;
            else ClearReferencePreviews();
            textureGeometryReady = false;
            resumeVisibleTarget=false;
            CloseBrushMaker();
            EndUvEditing();
            ReleaseInspectionControl();
            ResetQuickClicks();
            enabled = false; gesture = false; finishStroke = true; picker.Close(); CameraInputGuard.Release(this); ReleasePaintControl();
            ClearTextureGeometryCaches();
            if (!Busy)
            {
                if(multiHistory.IsOpen)multiHistory.Commit();
                else if(document!=null)document.EndStroke();
                // The stop completed synchronously. Closing the last viewed texture
                // leaves no document for PumpJobs to finish on the next frame.
                finishStroke = false;
            }
            ReleaseEditingDynamics();
            accessoryPhysicsRoots.Clear();
            accessoryPhysicsScratch.Clear();
            ReleaseMultiPreviews();RestorePreview();
        }
        private void ClearChangedMultiBindings()
        {
            bool resume=resumeVisibleTarget || (enabled && multiTargets.Exists(t=>t.Renderer && !t.Visible));
            ClearMultiBindings();
            resumeVisibleTarget=resume;
        }

        private void SetBodyDynamicsDisabled(bool value)
        {
            if (disableBodyDynamics == value) return;
            InvalidateEditingPose();
            disableBodyDynamics = value;
        }

        // By Claude (0.50.64): every project starts (created or opened) with the body dynamic bones paused and
        // the accessory physics frozen while editing, so the model holds still under the brush. Both stay
        // switchable in the 3D preview row.
        private void StartProjectPhysicsPause()
        {
            if (!character) return;
            SetBodyDynamicsDisabled(true);
            SetAccessoryPhysicsFrozen(true);
        }

        private void SetAccessoryPhysicsFrozen(bool value)
        {
            if (freezeAccessoryPhysics == value) return;
            InvalidateEditingPose();
            freezeAccessoryPhysics = value;
            if (!value)
            {
                accessoryPhysicsRoots.Clear();
                accessoryPhysicsScratch.Clear();
            }
        }

        private void RefreshAccessoryPhysicsRoots()
        {
            if (!freezeAccessoryPhysics) return;

            // Look for replaced or newly equipped slots between gestures without
            // enumerating DynamicBone components again when the roots match.
            float now = Time.realtimeSinceStartup;
            if (dynamics != null && (Busy || gesture || now < nextAccessoryPhysicsRefresh)) return;
            nextAccessoryPhysicsRefresh = now + .3f;
            RuntimeGuards.CollectAccessoryPhysicsRoots(character, accessoryPhysicsScratch);
            if (accessoryPhysicsRoots.SetEquals(accessoryPhysicsScratch)) return;

            var prior = accessoryPhysicsRoots;
            accessoryPhysicsRoots = accessoryPhysicsScratch;
            accessoryPhysicsScratch = prior;
            accessoryPhysicsScratch.Clear();
            if (dynamics != null) InvalidateEditingPose();
        }

        private void ReleaseEditingDynamics()
        {
            var previous = dynamics;
            dynamics = null;
            if (previous != null) previous.Dispose();
        }

        private void InvalidateEditingPose()
        {
            ReleaseEditingDynamics();
            nextCapture = 0; textureGeometryReady = false;
            // Nothing may display or pick the previous physics pose while the
            // new lease is waiting for its camera-boundary capture.
            hasHover = hasMirroredHover = false;
            ClearTextureGeometryCaches();
        }
        private void ChangePaintUvChannel(int requested)
        {
            if (requested == uvChannel) return;

            int previous = uvChannel;
            uvChannel = requested;
            try { CaptureSurface(); }
            catch
            {
                uvChannel = previous;
                throw;
            }

            if (uvChannel != previous) InvalidatePaintUvMapping();
        }

        private void InvalidatePaintUvMapping()
        {
            // Painting waits for the next posed capture after a layout change.
            textureGeometryReady = hasHover = hasMirroredHover = false;
            nextCapture = 0;
            ClearInspectionUvCaches();
            ClearTextureGeometryCaches();
            InvalidateGpuSeams();
            ReleaseGpuTargets();
        }

        private void FallBackToPrimaryPaintUvs()
        {
            uvChannel = 0;
            InvalidatePaintUvMapping();
            Message("This mesh has no Secondary UVs. Using Primary UVs.");
        }

        private void CaptureFocusedPaintSurface(TexturePaintSurface geometry, Renderer renderer, int index, Material material, string property)
        {
            try { CaptureMappedPaintSurface(geometry, renderer, index, material, property, uvChannel); }
            catch (TexturePaintSurface.MissingSecondaryUvsException)
            {
                FallBackToPrimaryPaintUvs();
                CaptureMappedPaintSurface(geometry, renderer, index, material, property, uvChannel);
            }
        }

        private void CaptureSurface() { CaptureSurface(false); }

        private void CaptureSurface(bool uvMaskMoveChecked)
        {
            if (!target) return;
            if (enabled && dynamics != null) dynamics.Hold();
            if (surface == null) surface = new TexturePaintSurface();
            Material material = SourceMaterial();
            string property = document == null ? (mode == OverlayMode ? OverlayProperty(overlayType) : Properties[mode]) : document.Property;
            CaptureFocusedPaintSurface(surface, target, slot, material, property);
            BindPaintFaceSelection(document, target, slot, material, surface);
            surface.Restrict = restrict;
            Vector2 scale, offset; Texture tex;
            PaintTextureMapping(material, property, out scale, out offset, out tex, uvMaskMoveChecked);
            surface.Scale = scale; surface.Offset = offset;
            surface.Repeat = !tex || tex.wrapMode == TextureWrapMode.Repeat;
            // Keep the editable mask and main alpha reachable even when they
            // currently hide this surface. Flat texture painting has its own plane.
            surface.Surface.Cutout=enabled && mode!=1 && !(mode==0 && mainTransparency)
                ? ResolvePaintCutout(target,slot,ClothingUvController.MeshForRenderer(target),material,surface.UvChannel==0?surface.UV:null)
                : null;
            nextCapture = Time.realtimeSinceStartup + .3f;
        }
        private void RefreshTargets()
        {
            InvalidateChecklistBindings();
            InvalidateWorkGarments();
            targets.Clear();
            if (studioItem != null) { RefreshStudioItemTargets(); return; }
            if (!character) return;
            WorkAccessoryFingerprint(1);
            List<Transform> fitRoots = RuntimeGuards.FitRoots(character);
            foreach (Renderer renderer in character.GetComponentsInChildren<Renderer>(true))
            {
                var skin = renderer as SkinnedMeshRenderer; var filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
                if (!mesh || mesh.vertexCount == 0) continue;
                int materialCount=renderer.sharedMaterials.Length;
                if (materialCount == 0) continue;
                bool accessory = false, clothing = false, highlight = false;
                for (Transform node = renderer.transform; node && node != character.transform; node = node.parent)
                {
                    if (node.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) || node.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) highlight = true;
                    if (node.name.StartsWith("ca_slot", StringComparison.OrdinalIgnoreCase) || node.name.StartsWith("N_move", StringComparison.OrdinalIgnoreCase)) accessory = true;
                }
                if (highlight) continue;
                foreach (Transform root in fitRoots) if (root && renderer.transform.IsChildOf(root)) { clothing = true; break; }
                if (character.objAccessory != null) foreach (GameObject item in character.objAccessory)
                    if (item && renderer.transform.IsChildOf(item.transform)) { accessory = true; break; }
                targets.Add(new Target { Renderer = renderer, MaterialCount = materialCount, Category = accessory ? 2 : clothing ? 1 : 0,
                    Name = renderer.name + (renderer.enabled && renderer.gameObject.activeInHierarchy ? "" : " [hidden]") });
            }
            targets.Sort(delegate(Target a, Target b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
        }
        private Material SourceMaterial()
        {
            if (!target) throw new InvalidOperationException("Choose a mesh first.");
            Material actual=LookupOriginalMaskMaterial(target,slot);
            if (actual) return actual;
            throw new InvalidOperationException("Choose an available material slot.");
        }
        private static Texture AssignedPaintTexture(Material material, string property)
        {
            if (!material || !material.HasProperty(property)) return null;
            Texture texture = material.GetTexture(property);
            if (property != "_MainTex" && (texture == Texture2D.blackTexture || texture == Texture2D.whiteTexture)) return null;
            return texture;
        }
        // Use the same shader-specific base when opening an empty slot and when restoring its saved layers.
        private static byte[] CreateUnassignedTextureBase(string property, int width, int height)
        {
            var pixels = new byte[checked(width * height * 4)];
            if (property == "_NormalMap" || property == "_NormalMapDetail")
                NormalPaintMath.FillFlat(pixels, QualitySettings.activeColorSpace == ColorSpace.Linear);
            else if (property == "_MainTex" || string.Equals(property, "_AlphaMask", StringComparison.OrdinalIgnoreCase) ||
                IsCustomTextureProperty(property)) // By Claude (0.50.275): empty custom slots start white
                for (int i = 0; i < pixels.Length; ++i) pixels[i] = 255;
            else if (property == ClothingMaskProperty)
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
        private string Identity()
        {
            return MaterialIdentity(target,slot,SourceMaterial());
        }
        private string MaterialIdentity(Renderer piece,int index,Material material)
        {
            if (studioItem != null && PaintRoot)
                return ProjectPath(PaintRoot, piece) + "|" + index + "|" + CleanMultiMaterialName(material.name);
            string path = piece.name; Transform node = piece.transform.parent;
            while (node && character && node != character.transform) { path = node.name + "/" + path; node = node.parent; }
            return path + "|" + index + "|" + material.name.Replace(" (Instance)", "");
        }
        private bool IsClothingPaintTarget
        {
            get
            {
                if(!target)return false;
                foreach(Target item in targets) if(item.Renderer==target && item.Category==1)return true;
                // A garment subpiece can have an accessory-like name in the list.
                // Its actual garment generator still identifies it as a valid target.
                return ResolveClothingMask()!=null;
            }
        }
        private bool TryGetClothingMaskProblem(out string problem)
        {
            if(target!=maskProbeRenderer || slot!=maskProbeSlot || Time.realtimeSinceStartup>=maskProbeUntil)
            {
                maskProbeRenderer=target; maskProbeSlot=slot; maskProbeUntil=Time.realtimeSinceStartup+.5f;
                var binding=IsClothingPaintTarget?ResolveClothingMask():null;
                maskProbeIssue=binding==null || !binding.CanEdit ? "This material has no Color mask slot or available Maker clothing mask." : null;
            }
            problem=maskProbeIssue; return problem!=null;
        }
        private static string MaskDocumentKey(ClothingColorMaskBinding binding) { return "clothing-mask:"+binding.Key; }
        private TexturePaintDocument ColorMaskDocument(ClothingColorMaskBinding binding)
        {
            DocumentEntry entry;
            return binding!=null && documents.TryGetValue(MaskDocumentKey(binding),out entry)?entry.Document:null;
        }
        private void PaintTextureMapping(Material material,string property,out Vector2 scale,out Vector2 offset,out Texture texture,
            bool uvMaskMoveChecked = false)
        {
            if(property==ClothingMaskProperty)
            {
                var binding=ResolveClothingMask();
                if(binding==null || activeMaskBinding==null || binding.Key!=activeMaskBinding.Key || !binding.CanEdit)
                    throw new InvalidOperationException("The clothing piece or its color mask has changed. Choose the painting target again.");
                binding.MeshToMask(material,out scale,out offset,uvMaskMoveChecked || surface==null?null:surface.UV,surface==null?null:surface.Triangles);
                texture=binding.Mask; return;
            }
            if(IsOverlayProperty(property))property="_MainTex"; // skin overlays share the skin's mapping
            scale=material.GetTextureScale(property); offset=material.GetTextureOffset(property); texture=material.GetTexture(property);
        }
        private void ChooseTarget(Renderer renderer, int selectedSlot, int selectedMode, bool retainMulti=false,
            Action retry=null, bool retainProjectReferences=false, bool uvMaskMoveChecked=false)
        {
            if (Busy) throw new InvalidOperationException("Let the current stroke finish before changing the painting target.");
            KeepCurrentSelection(); // By Claude (0.50.235): the selection shown now goes into the master selection first
            ChangeBakeView();
            bool keepEditing=enabled && renderer==target && selectedSlot==slot;
            if(MultiMeshPainting && !retainMulti)LeaveMultiPainting();
            StopEditingCore(retainProjectReferences);
            if (retainProjectReferences) ReleaseReferenceSlot(renderer, selectedSlot);
            RestorePreview(); DestroyTextures();
            target=renderer;slot=selectedSlot;mode=selectedMode;surface=null;companionSurface=null;companionCache=null;document=null;originalShown=false;
            activeMaskBinding=null; maskProbeUntil=0;
            companionStatus="";sharedMeshCount=0;sharedMeshNames=""; // By Claude (0.50.172): names
            if(!target)return;
            if (!ProjectOpen) throw new InvalidOperationException("Open or create a painting project first.");
            string property=mode==OverlayMode?OverlayProperty(overlayType):Properties[mode];Material material=SourceMaterial();
            if(mode==OverlayMode)
            {
                SkinOverlayBridge.Initialize();
                if(SkinPart(target,slot)==0){Message("Skin overlays belong to the body or face skin material. Choose that material first.");return;}
                if(!SkinOverlayBridge.Available || !SkinOverlayBridge.Ready(character)){Message(SkinOverlayBridge.Problem??"The Skin Overlay Mod is not ready on this character.");return;}
            }
            else if(mode==ClothingMaskMode)
            {
                activeMaskBinding=ResolveClothingMask();
                if(activeMaskBinding==null || !activeMaskBinding.CanEdit)
                { Message("No material ColorMask or Maker clothing mask is available for this slot. Choose another mesh or material slot."); return; }
            }
            else if(!material.HasProperty(property)){Message("This material has no "+Modes[mode]+" texture slot. Choose another material or texture.");return;}
            string key=target.GetInstanceID()+":"+slot+":"+property;
            if(activeMaskBinding!=null) key=MaskDocumentKey(activeMaskBinding);
            DocumentEntry saved;
            Texture input=activeMaskBinding!=null?activeMaskBinding.Mask:AssignedPaintTexture(material,property);
            if(activeMaskBinding==null)input=CustomAlphaMaskFromSiblings(target,slot,material,property,input); // By Claude (0.50.174): never start from the game's undress mask
            if(activeMaskBinding!=null && !activeMaskBinding.IsMaterialMask && !input)
            { Message("The garment’s Maker color mask could not be loaded. Choose the painting target again."); return; }
            if(activeMaskBinding!=null)CaptureSurface(uvMaskMoveChecked);
            BindReturningProjectTarget(renderer,slot,material,property,key,input);
            bool canonical=documents.TryGetValue(key,out saved);
            if(!canonical && MultiModeSupported(mode))saved=ExistingMultiEntry(key,input); // By Claude (0.43.5)
            if(!canonical && saved==null && activeMaskBinding==null && mode!=OverlayMode)
            {
                // Another mesh of this item may already edit the same material image.
                var sibling=SharedMaterialEntry(target,slot,material,property,input);
                if(sibling!=null){saved=AttachSharedMaterial(sibling,target,slot,material,property,key);canonical=true;}
            }
            // By Claude (0.43.34): continue a texture already saved for this mesh instead of starting a second one.
            if(saved==null && ResolveProjectRival(target,slot,material,property,retry ?? delegate{ChooseTarget(renderer,selectedSlot,selectedMode,retainMulti);}))
            { Message("Choose whether to continue the saved texture or start a new one."); return; }
            if(saved==null && documents.TryGetValue(key,out saved))canonical=true;
            if (saved == null && activeMaskBinding != null && MultiMeshPainting && multiMode == ClothingMaskMode)
            {
                // Keep 2D focus on the chosen mesh when its mask is already painted on a sibling.
                // Resolve the saved checked slots before making a new blank document.
                if (ResolveCheckedMaskRival(renderer, selectedSlot, material, activeMaskBinding,
                    retry ?? delegate { ChooseTarget(renderer, selectedSlot, selectedMode, retainMulti); })) return;
                var maskOwner = OpenMultiMaskOwner(renderer, selectedSlot, material, activeMaskBinding);
                if (maskOwner != null) { saved = AttachSharedMaterial(maskOwner, renderer, selectedSlot, material, property, key); canonical = true; }
                else if (documents.TryGetValue(key, out saved)) canonical = true;
            }
            if(mode==HairGlossMode && (saved==null || input))
            {
                string problem=HairGlossSourceProblem(input);
                if(problem!=null){Message(problem);return;}
            }
            if(saved!=null)
            {
                document=saved.Document;
                // A Maker Color mask can have one runtime key shared by several distinct saved mesh rows.
                if (canonical && (activeMaskBinding==null || !saved.Renderer || saved.Renderer==target && saved.Slot==slot))
                { saved.Renderer=target; saved.Slot=slot; }
            }
            else if(mode==OverlayMode)
            {
                document=CreateOverlayDocument(overlayType,Identity());
                var created=new DocumentEntry{Document=document,Renderer=target,Slot=slot};
                RegisterProjectTexture(created,target,slot,material,property);
                documents.Add(key,created);
            }
            else
            {
                byte[] pixels;int width,height;
                if(input){CheckLargeTexture(input);WorkingSize(input,out width,out height);EnsureDocumentBudget(width,height);pixels=ReadPaintPixels(input,width,height);} // By Claude (0.50.276): reduced when too large
                else
                {
                    if (mode==ClothingMaskMode) BlankColorMaskSize(material, out width, out height);
                    else UnassignedStartSize(property, material, out width, out height); // By Claude (0.50.290)
                    EnsureDocumentBudget(width,height);
                    if (mode==ClothingMaskMode) pixels=CreateUnassignedTextureBase(property,width,height);
                    else pixels=UnassignedStart(property, material, out width, out height);
                }
                document=new TexturePaintDocument(width,height,pixels,activeMaskBinding==null?Identity():activeMaskBinding.EditIdentity,property,true);
                var created=new DocumentEntry{Document=document,Renderer=target,Slot=slot,MainSource=mode==0?input:null};
                RegisterProjectTexture(created,target,slot,material,property);
                documents.Add(key,created);
            }
            DocumentEntry ownEntry;
            if(!documents.TryGetValue(key,out ownEntry))ownEntry=saved;
            AttachUnopenedSiblings(ownEntry,material,property,input);
            NoteWorkTextureViewed(renderer,selectedSlot,document);
            SeedPaintSource(renderer,selectedSlot,document,material,input);
            RegisterDocumentBudget(document);
            if(activeMaskBinding==null)
            {
                var grouped = MultiMeshPainting && mode == multiMode ? FindMultiTarget(target, slot) : null;
                if (IsPrimaryGroupPreview(grouped)) surface = grouped.Surface;
                CaptureSurface();
                if (IsPrimaryGroupPreview(grouped)) grouped.Surface = surface;
            }
            else BindPaintFaceSelection(document, target, slot, material, surface);
            if(mode==0 && !mainTransparency && paintOvertex1 && !PaintAcrossCheckedMeshes)EnsureCompanion(material);
            ConfigureNormalDocument();rename=document.Active.Name;document.DirtyAll();Upload();CenterMirror();
            if(keepEditing)ResumeSelectedMaterial();
            string missing=input||mode==OverlayMode?"":" No image is assigned to "+property+"; this is a new working texture.";
            sharedMeshCount=SharedMeshCount(document,target,slot);
            sharedMeshNames=SharedMeshNames(document,target,slot); // By Claude (0.50.172)
            string shared=sharedMeshCount==0?"":" This image is shared with "+sharedMeshCount+(sharedMeshCount==1?" other mesh":" other meshes")+" using the same material on this item, so edits appear on all of them.";
            Message("Painting target: "+target.name+" / "+material.name+" / "+(mode==OverlayMode?OverlayLabel(overlayType):Modes[mode])+"."+missing+shared+(TargetHidden?" Mesh is hidden.":"")+(companionStatus.Length==0?"":" "+companionStatus));
        }
        private void EnsureCompanion(Material material)
        {
            if(!material.HasProperty("_overtex1")||!material.GetTexture("_overtex1"))return;
            Texture input=material.GetTexture("_overtex1");
            try
            {
                if(companionCache==null)companionCache=new TexturePaintMaterialMapping.OverlayCache();
                companionSurface=companionCache.Update(target,slot,material,input.width,input.height,surface.Positions,surface.Triangles);
                if(companionSurface!=null)companionCache.SetCutout(surface.Surface.Cutout);
                if(companionSurface==null)return;
                if(document.Companion==null)
                {
                    EnsureDocumentBudget(input.width,input.height,false);
                    var prepared=new TexturePaintDocument(input.width,input.height,ReadPaintPixels(input),document.Identity,"_overtex1",true);
                    // A new link follows the existing layer structure without inventing
                    // strokes for edits made before this overlay was attached.
                    prepared.Layers.Clear();
                    foreach(var layer in document.Layers)prepared.Layers.Add(layer.EmptyCompanion());
                    prepared.FillOriginalPartners();
                    prepared.ActiveLayer=document.ActiveLayer;
                    document.AttachCompanion(prepared);
                }
                if(document.Companion.Width!=input.width||document.Companion.Height!=input.height)throw new InvalidOperationException("The overtex1 size changed. Save and close these texture edits before reopening them.");
                document.Companion.MemoryAllowance=document.MemoryAllowance;
                companionStatus="Main color painting also paints overtex1; saving edits keeps both, and PNG export creates both images.";
            }
            catch(Exception ex){companionSurface=null;companionStatus="overtex1: "+ex.Message;}
        }
        private bool PrepareCompanion()
        {
            if(!paintOvertex1||mode!=0||mainTransparency||document==null||PaintAcrossCheckedMeshes)return false;
            Material material=SourceMaterial();
            if(!material.HasProperty("_overtex1")||!material.GetTexture("_overtex1"))
            {
                if(document.Companion!=null)throw new InvalidOperationException("The linked overtex1 image is no longer assigned. Restore it before painting both textures; your layers are kept.");
                return false;
            }
            // Refresh the current pose at each stroke; reuse the UV subdivision recipe.
            // Queued samples within a gesture share the captured surface.
            if(!gesture||companionSurface==null||document.Companion==null)EnsureCompanion(material);
            if(companionSurface==null)return false;
            companionSurface.Restrict=surface.Restrict;companionSurface.SelectedFaces.Clear();
            foreach(int face in surface.SelectedFaces)companionSurface.SelectedFaces.Add(face);
            MapCompanionColorSelection();
            return true;
        }
        private float Slider(string label, float value, float min, float max, string suffix) { GUILayout.Label(label + ": " + Mathf.RoundToInt(value) + suffix); return GUILayout.HorizontalSlider(value, min, max); }
        // By Claude (0.43.76): Select by color compares what you see. In the Main texture's
        // transparency mode ChannelBits is alpha only (8), which made an opaque garment match
        // everywhere (the whole texture got selected); colors and alpha are compared instead.
        private int SelectionChannelBits { get { return mode == 0 && mainTransparency ? 15 : ChannelBits; } }
        // By Claude (0.50.109): a mask is painted on all four channels (its hidden amount is the largest coverage).
        private bool PaintingMask { get { return document != null && document.ActiveIsMask; } }
        // By Claude (0.50.110): on a mask Paint hides and the Eraser brings the layer back, inverted or not.
        // (A normal mask's paint is the hidden amount; an inverted mask's paint is the shown amount.)
        private bool StrokeErases { get { return PaintingMask && (tool == 0 || tool == 1) ? (document.Active.MaskInverted ? tool == 0 : tool == 1) : tool == 1; } }
        private static bool HasPaintChannelChoice(int paintMode)
        {
            return paintMode == 2 || paintMode == 3 || paintMode >= FirstCustomTextureMode;
        }

        private int PaintChannel
        {
            get { return mode >= FirstCustomTextureMode ? (document == null ? 0 : document.CustomPaintChannel) : channels; }
            set
            {
                if (mode < FirstCustomTextureMode) channels = value;
                else if (document != null) document.CustomPaintChannel = value;
            }
        }

        private int ChannelBits { get { return PaintingMask ? 15 : IsNormalTarget ? 15 : mode == OverlayMode ? 15 : mode == 1 || mode == ClothingMaskMode ? 7 : mode == 0 ? (mainTransparency ? 8 : 7) : PaintChannel == 0 ? 7 : 1 << (PaintChannel - 1); } }
        private void BeginFill()
        {
            if (FillAcrossCheckedMaterials) { BeginMultiFill(); return; }
            NotePaintForPathUndo(); // By Claude (0.43.65)
            if(IsNormalTarget)throw new InvalidOperationException("Use the normal painting actions to edit relief; color fills are unavailable for normal maps.");
            if (!enabled || !CanEditTarget || !textureGeometryReady || surface == null) return;
            SyncFaceRestriction();
            bool linked=PrepareCompanion();
            if(FillDetailStrength>0)
            {
                // Flush any detached CPU composition batch before reading the
                // current appearance. Each filled pixel then reads its own backdrop once.
                document.RecomposeRegion(0,0,document.Width,document.Height);
                if(linked)document.Companion.RecomposeRegion(0,0,document.Companion.Width,document.Companion.Height);
            }
            BeginModelPaintStroke("Fill area"); finishStroke = true; jobs.Enqueue(FillLinked(linked).GetEnumerator());
        }
        private IEnumerable<int> FillLinked(bool linked)
        {
            if(TryPrepareGpu(linked))
            {
                foreach(int work in WaitGpuReady())yield return work;
                if(gpuStroke)
                {
                    foreach(int work in SubmitGpuFill(gpuMain,surface))yield return work;
                    if(linked)foreach(int work in SubmitGpuFill(gpuLinked,companionSurface))yield return work;
                    yield break;
                }
            }
            foreach(int work in surface.Fill(document,paintColor,ChannelBits,opacity,FillDetailStrength))yield return work;
            if(linked)foreach(int work in companionSurface.Fill(document.Companion,paintColor,7,opacity,FillDetailStrength))yield return work;
        }
        private void PumpJobs()
        {
            frameClock.Reset(); frameClock.Start();
            try
            {
                while (jobs.Count != 0 && frameClock.ElapsedMilliseconds < 6)
                {
                    if (!jobs.Peek().MoveNext()) { jobs.Peek().Dispose(); jobs.Dequeue(); }
                    else if(jobs.Peek().Current==0) break; // waiting for render-thread or background map work
                }
                if (jobs.Count == 0 && finishStroke && document != null)
                {
                    if(multiHistory.IsOpen)
                    {
                        if(gpuStroke){if(FinishMultiGpuStroke())finishStroke=false;}
                        else {multiHistory.Commit();groupedSmearDab=null;finishStroke=false;}
                    }
                    else if(!gpuStroke) { document.EndStroke(); finishStroke=false; }
                    else if(FinishGpuStroke())finishStroke=false;
                }
            }
            catch (Exception ex)
            {
                // A rejected surface map says nothing about GPU availability.
                // Keep the normal cancellation/undo path, but allow the next
                // impression to use the user's chosen painting engine.
                if(gpuStroke && !(ex is TexturePaintWrapException) && !(ex is GpuSmearCapacityException))
                {gpuFailed=true;gpuFallback=ex.Message;if(multiHistory.IsOpen)multiGpuStatus="GPU stroke cancelled · "+ex.Message;}
                CancelJobs(); StopEditing(); Message("Paint stroke cancelled: " + ex.Message);
            }
        }
        private void CancelCurrentPaint()
        {
            if (!Busy) return;
            bool wasSelecting = selectingColors || multiBrushEdits != null;
            CancelJobs(false);
            nextUpload = 0; lastInspect = -1;
            Message(wasSelecting ? "Selection cancelled. The previous selection was kept." : "Current stroke cancelled. Its unfinished paint was removed; earlier strokes and layers were kept. You can keep painting.");
        }
        private static void RestoreMultiBrushEdits(List<MultiSelectEdit> edits)
        {
            foreach (var edit in edits)
            {
                var doc = edit.Document;
                var before = edit.Mark;
                if (doc.InStroke || doc.Width != before.Width || doc.Height != before.Height) continue;
                doc.SetColorSelection(before.Mask);
                doc.SelectionByBrush = before.ByBrush;
                doc.SelectionByColor = before.ByColor;
                doc.ColorSelectionEnabled = before.Enabled;
            }
        }

        private void CancelJobs(bool recompose = true)
        {
            drawing = null;
            CancelBrushBoxWork();
            groupedSmearDab = null;
            CancelStampFitJobs();
            while (jobs.Count != 0) jobs.Dequeue().Dispose();
            if (multiBrushEdits != null)
            {
                EndMultiSelectionGpu();
                RestoreMultiBrushEdits(multiBrushEdits);
                multiBrushEdits = null;
                brushSelecting = false;
                colorDisplayDirty = true;
                colorDisplayRefreshAt = 0;
            }
            CancelGpuPaint();
            if(multiHistory.IsOpen)multiHistory.Cancel();
            else if (document != null) document.CancelStroke(recompose);
            gesture = false; finishStroke = false; ReleasePaintControl();
        }
        public void Dispose()
        {
            RestoreEditingVisibility();
            if(!disposed){InvalidateMultiOccluders(true);multiHistory.Clear();multiAliases.Clear();}
            if (disposed) return;
            EndProjectUv();
            ClearBakeWorkspace();
            DisposeBorderEditor();
            CloseBrushEditor(); CloseStartingTemplate(); startPicker.Dispose(); EndBrushAdjust(); try { DisposeImagePlacement(); } catch (Exception) { } try { ReleaseAllOverlayEdits(); } catch (Exception) { } ClearConfirmation(); ClearBrushShape(); DisposeBrushThumbnails(); DisposeFalloffPictures(); /* By Claude (0.50.277) */ DisposeOptionFinder(); /* By Claude (0.50.283) */ DisposeEyedropper(); DisposeMirrorOverlay(); DisposeColorSelectionDisplay(); colorDisplayBuffer = null; /* By Claude (0.47.4) */ disposed = true; Camera.onPreCull -= OnCamera; Camera.onPostRender -= RenderMirrorPlane; Camera.onPostRender -= RenderColorSelection; Camera.onPostRender -= RenderMultiSelection; Camera.onPostRender -= RenderFaceSelectionEdges; Camera.onPostRender -= RenderNormalLines; DisposeNormalLines(); /* By Claude (0.50.18) */ KKAPI.Chara.CharacterApi.CharacterReloaded -= CharacterReloaded; CancelJobs(); stampFitWorker.Dispose(); DisposeStampFitHover(); selectionWorker.Dispose(); /* By Claude (0.43.40) */ StopEditing(); RestorePreview(); DestroyTextures(); picker.Dispose(); editorPicker.Dispose(); documents.Clear();
            activeMaskBinding=null; maskProbeRenderer=null; ClearClothingMaskLookup();
            PenPressure.SetListening(false); // By Claude (0.43.22)
        }
    }
}



