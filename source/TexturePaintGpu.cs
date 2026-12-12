using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // The GPU owns only a live stroke and its preview. The existing sparse
        // document remains the owner of layers, files, budgets and Undo history.
        private sealed class GpuPaintTarget
        {
            internal int Id, ReadySequence, Stroke, Commit;
            internal long Revision = -1, StrokeRevision;
            internal TexturePaintDocument Document;
            internal TexturePaintDocument.GpuSnapshot PendingPreviewSnapshot;
            internal TexturePaintGpuNative.SurfaceTriangle[] Geometry;
            internal TextureBrushShape Shape;
            internal bool ShapeReady;
            internal bool Ready, Repeat;
            internal bool ForeignBlockers; // By Claude (0.43.36): scene carries blocker-only faces
            internal object SceneLayout; internal int SceneVersion; // By Claude (0.43.42): layout of the last geometry upload
            internal int AlphaStamp; internal byte[] AlphaCoverage; // By Claude (0.43.45): alpha data of the last geometry upload
            internal uint[] TexelMask; // By Claude (0.43.56): Blur's surface mask last uploaded
            internal RenderTexture Anchor;
            internal Texture2D Preview, Inspector;
            internal int InspectMode=-1, SeamRevision=-1;
            internal int InspectSequence, RawInspectFrame = -10;
            internal bool InspectorReady;
            internal Texture2D GuideMask;
            internal bool GuideRequested;
            internal float LastGuideUse = float.NegativeInfinity;
            internal int GuideSequence, GuideContentSequence;
            internal long GroupSeamFingerprint;
            internal bool HasGroupSeams, LayerPriorityPadding;
            internal int ColorMaskPresentedSequence=-1;
            internal byte[] PixelSelection;
            // By Claude (0.48.1): the helper's brush-selection picture and what it was last told.
            internal Texture2D SelectionPicture; internal int LookSignature = int.MinValue, LookSequence, SelectionSequence;
        }
        private sealed class GpuRetirement { internal GpuPaintTarget Target; internal int Sequence; }
        private GpuPaintTarget gpuMain, gpuLinked;
        private readonly List<GpuRetirement> gpuRetirements = new List<GpuRetirement>();
        // Always start a new painting panel on GPU; never restore an engine choice from disk.
        private bool preferGpu = true, gpuLoaded, gpuStroke, gpuDecided, gpuCommitting, showGpuOptions, gpuSubmitted;
        private string gpuFallback = "";
        private bool gpuFailed;
        // By Claude (0.44.2): padding width and which meshes pad / stay clear (see Edges and seams).
        private int paddingWidth = 8;
        private bool padAllMeshes = true, keepOtherUvSets = true, protectSameGarmentUvs;
        private TexturePaintSeamOptions SeamOptions
        {
            get
            {
                return new TexturePaintSeamOptions { Width = paddingWidth, PadAll = padAllMeshes, OtherUvSets = keepOtherUvSets,
                    Owner = PaintRoot, OwnsTransform = studioItem == null ? null : (System.Func<Transform,bool>)OwnsPaintTransform, ProtectSameGarment = protectSameGarmentUvs,
                    GarmentRoot = PaddingGarmentRoot };
            }
        }

        private Transform PaddingGarmentRoot(Renderer renderer)
        {
            if (studioItem != null) return renderer && OwnsPaintTransform(renderer.transform) ? PaintRoot : null;
            if (!character || !renderer) return null;
            int index = EquippedClothingSlot(renderer);
            var clothes = character.objClothes;
            if (index >= 0 && clothes != null && index < clothes.Length && clothes[index]) return clothes[index].transform;
            var owner = ProjectOwner(renderer);
            return owner != null && owner.Accessory ? owner.Root : null;
        }
        private uint[] gpuSeamPairs;
        private string gpuSeamNote="";
        private int gpuSeamRevision;
        private bool gpuSeamEnabled;
        private long gpuSeamFingerprint;
        private bool gpuSeamFingerprintValid;
        private IntPtr gpuRenderCallback;
        private bool GpuBusy { get { return gpuStroke || gpuCommitting; } }
        private bool ModelChannelVisible
        {
            get { return rawTextureOn3D && rawTextureOpacity > 0f && inspect >= 1 && inspect <= 4 &&
                active && enabled && previewEnabled && !originalShown; }
        }
        private long GuideAndChannelGpuBytes(TexturePaintDocument working)
        {
            int images = ModelChannelVisible ? 1 : 0;
            if (guideShown && guideUnderLayers && guideStrength > 0f && TexturePaintGpuNative.SupportsGuideVisibility &&
                guideProperty != working.Property && (working == document || GarmentGuideWanted)) ++images;
            return images * 4L * working.Width * working.Height;
        }

        private System.Collections.IEnumerator GpuRenderPump()
        {
            var wait = new WaitForEndOfFrame();
            while (!disposed || gpuRetirements.Count != 0)
            {
                yield return wait;
                if (!gpuLoaded || (paintIdle && gpuRetirements.Count == 0)) continue; // By Claude (0.50.228): idle, nothing left to release
                // Native commands, including destruction, run on Unity's render
                // thread. Anchors outlive the queued release of their context.
                GL.IssuePluginEvent(gpuRenderCallback, 1);
                for (int i = gpuRetirements.Count - 1; i >= 0; i--)
                {
                    GpuRetirement entry = gpuRetirements[i];
                    if (!TexturePaintGpuNative.TryFinishRelease(entry.Target.Id, entry.Sequence)) continue;
                    if (entry.Target.Anchor) { entry.Target.Anchor.Release(); UnityEngine.Object.Destroy(entry.Target.Anchor); }
                    gpuRetirements.RemoveAt(i);
                }
            }
        }

        private string BrushHistoryLabel
        {
            get
            {
                switch (tool)
                {
                    case 1: return "Erase stroke";
                    case 4: return "Smear stroke";
                    case 5: return "Blur stroke";
                    default: return "Paint stroke";
                }
            }
        }

        private void BeginModelPaintStroke(string actionName = null)
        {
            var pairs = DirectSkinStrokeSeams(document);
            BeginPaintStroke(actionName);
            document.SetSkinStrokeSeams(pairs);
        }

        private void BeginPaintStroke(string actionName = null)
        {
            NotePaintForPathUndo(); // By Claude (0.43.65)
            NoteToolbarColor(); // By Claude (0.43.30)
            SyncFaceRestriction();
            document.BeginNamedStroke(actionName ?? BrushHistoryLabel);
            ResetWrapStrokeMode();
            BeginStampFitStroke();
            gpuDecided = false; gpuStroke = false; gpuCommitting = false;gpuSubmitted=false;
        }

        private void RetireGpuTarget(ref GpuPaintTarget value)
        {
            GpuPaintTarget previous = value; value = null;
            if (previous == null) return;
            // Never leave a material pointing at a resource awaiting deletion.
            if (previewMaterial)
            {
                if(cpuBackingNeedsSync && document==previous.Document) PresentDeferredCpuImage();
                if (mode==ClothingMaskMode) DirtyClothingMaskPreview();
                else if (paintedTexture && document != null && previewMaterial.HasProperty(document.Property))
                {
                    // By Claude (0.50.122): keep the edge-padded picture when it is ready (no plain-texture flash).
                    bool padded = cpuPaddedPreview && cpuPaddedDocument == document && cpuPaddedRevision == document.GpuRevision;
                    BindLiveTexture(document.Property, padded ? (Texture)cpuPaddedPreview : paintedTexture);
                    cpuPaddedBound = padded;
                }
                if (companionTexture && document != null && document.Companion != null && previewMaterial.HasProperty(document.Companion.Property)) BindLiveTexture(document.Companion.Property,companionTexture);
            }
            if (previous.Preview) UnityEngine.Object.Destroy(previous.Preview);
            if (previous.SelectionPicture) // By Claude (0.48.1)
            {
                if (colorSelectionMaterial) colorSelectionMaterial.SetTexture("_MainTex", null);
                if (shownGpuPicture == previous.SelectionPicture) shownGpuPicture = null;
                UnityEngine.Object.Destroy(previous.SelectionPicture); colorDisplayDirty = true;
            }
            if (previous.Inspector) UnityEngine.Object.Destroy(previous.Inspector);
            if (previous.GuideMask) UnityEngine.Object.Destroy(previous.GuideMask);
            int sequence = TexturePaintGpuNative.Check(previous.Id, TexturePaintGpuNative.Release(previous.Id));
            gpuRetirements.Add(new GpuRetirement { Target = previous, Sequence = sequence });
            GL.IssuePluginEvent(gpuRenderCallback, 1);
        }

        private void ReleaseGpuTargets()
        {
            if (MultiMeshPainting && (gpuMain != null || multiGpuExtras.Count != 0))
            {
                ReleaseMultiPreviews();
                RestorePreview();
            }
            ReleaseMultiGpuExtras();
            gpuStroke = gpuCommitting = false; gpuDecided = false;
            RetireGpuTarget(ref gpuMain); RetireGpuTarget(ref gpuLinked);
        }

        private void CancelGpuPaint()
        {
            // CPU tiles are unchanged until the final paired import. Dropping
            // both contexts prevents any late native command reviving a stroke.
            ReleaseGpuTargets();
        }

        private bool TryPrepareGpu(bool linked, TexturePaintSurface primary = null, TexturePaintSurface companion = null, bool requireSurfaceWrap = false, bool requireStableRound = false, bool requireLining = false)
        {
            // A flat-canvas stroke works on the displayed image alone, even
            // while multiple surfaces are checked in the target list.
            if (multiHistory.IsOpen) return false;
            if (gpuDecided) return gpuStroke;
            primary = primary ?? surface;
            companion = companion ?? companionSurface;
            gpuDecided = true;
            if (!preferGpu) { gpuFallback = "CPU selected"; return false; }
            if (gpuFailed) return false;
            try
            {
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
                    throw new NotSupportedException("This graphics mode uses CPU painting. GPU painting needs Direct3D 11.");
                // Reserve room for the game and both linked maps. Large targets
                // keep their original resolution through the compatibility path.
                long pixels = (long)document.Width * document.Height;
                if (linked) pixels += (long)document.Companion.Width * document.Companion.Height;
                long available = PaintMemoryPreferences.Bytes;
                long required = pixels * (document.IsNormalMap?76:72) + GuideAndChannelGpuBytes(document);
                if (runningClone != null) required += CloneScratchBytes + (runningClone.Canvas ? 0 : (long)primary.Triangles.Length / 3 * 32);
                if (required > available)
                    throw new NotSupportedException("These textures need approximately "+Math.Ceiling(required/1048576d)+" MiB; the GPU painting allowance is "+PaintMemoryPreferences.MiB+" MiB. CPU painting keeps their full resolution.");
                // The fill packet covers all material UVs and detects repeated
                // mappings requiring ordered writes before any GPU paint starts.
                string unsupported;
                if(!primary.CheckGpuSupport(document.Width,document.Height,out unsupported))throw new NotSupportedException(unsupported);
                if (linked && !companion.CheckGpuSupport(document.Companion.Width,document.Companion.Height,out unsupported))throw new NotSupportedException(unsupported);
                LoadGpuApi();
                if(requireLining && !TexturePaintGpuNative.SupportsLining) throw new NotSupportedException("The installed GPU helper predates lining painting. Using CPU painting for this stroke.");
                CheckCloneGpuSupport();
                if (requireStableRound && !TexturePaintGpuNative.SupportsStableRound)
                    throw new NotSupportedException("The GPU helper needs updating for fine round strokes. CPU painting keeps the brush width.");
                if(requireSurfaceWrap && !TexturePaintGpuNative.SupportsCoverageWrap)
                    throw new NotSupportedException("The installed GPU helper needs updating for surface-distance wrapping. The CPU keeps the same wrapped stroke.");
                PrepareGpuTarget(ref gpuMain, document, primary, ref required);
                if (linked) PrepareGpuTarget(ref gpuLinked, document.Companion, companion, ref required);
                else RetireGpuTarget(ref gpuLinked);
                gpuMain.Stroke = 0; gpuMain.Commit = 0;
                if (linked) { gpuLinked.Stroke = 0; gpuLinked.Commit = 0; }
                gpuStroke = true; gpuFallback = "";
                // Queue the render-thread wakeup with preparation instead of
                // waiting for the next end-of-frame pump to discover it. This
                // does not wait for the GPU or bypass the readiness barrier.
                GL.IssuePluginEvent(gpuRenderCallback, 1);
                return true;
            }
            catch (Exception ex)
            {
                ReleaseGpuTargets(); gpuDecided = true;
                gpuFallback = GpuFallbackText(ex, false); // By Claude (0.50.220)
                // Hardware/interop failures are not retried on every click.
                gpuFailed = !(ex is NotSupportedException);
                Message("Using CPU painting: " + gpuFallback + " Your layers and tools are kept.");
                return false;
            }
        }

        private void PrepareGpuTarget(ref GpuPaintTarget value, TexturePaintDocument working, TexturePaintSurface geometry, ref long required)
        {
            TexturePaintSurface displaySurface = ReferenceEquals(working, document) ? surface : companionSurface;
            bool blocking; PaintGpuScene scene = SingleGpuScene(geometry, out blocking); // By Claude (0.43.36)
            required += scene.ExtraBytes;
            if (required > PaintMemoryPreferences.Bytes)
                throw new NotSupportedException("The textures and transparency masks need approximately " + Math.Ceiling(required / 1048576d) +
                    " MiB. Adjust GPU painting memory allowance in Painting engine.");
            pendingSceneLayout = singleSceneLayout; pendingSceneVersion = singleSceneVersion; // By Claude (0.43.42)
            try { PrepareGpuTarget(ref value,working,scene,displaySurface != null ? displaySurface.Repeat : geometry.Repeat); }
            finally { pendingSceneLayout = null; }
            value.ForeignBlockers = blocking;
        }
        // By Claude (0.43.42): which blocker-scene layout the next upload belongs to. When a
        // target already holds that layout, only positions changed and the helper refits.
        private object pendingSceneLayout; private int pendingSceneVersion;

        private void LoadGpuApi()
        {
            if (gpuLoaded) return;
            TexturePaintGpuNative.Load(); gpuRenderCallback = TexturePaintGpuNative.EventFunction();
            gpuLoaded = true;
        }

        private void PrepareGpuTarget(ref GpuPaintTarget value, TexturePaintDocument working, PaintGpuScene scene, bool repeat)
        {
            // A cached scene may have been built with a higher mask limit.
            if (scene.HasAlpha) GpuMaskLimitException.Check(scene.Coverage.LongLength);
            if (working.HasSkinStrokeSeams && !TexturePaintGpuNative.SupportsSkinStrokeSeams)
                throw new NotSupportedException("The installed GPU helper predates direct skin-layer padding. Using CPU painting for this stroke.");
            if (value != null && value.Document != working) RetireGpuTarget(ref value);
            if (value != null) value.PendingPreviewSnapshot = null;
            if (value == null)
            {
                var next = new GpuPaintTarget { Document = working };
                next.Anchor = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                next.Anchor.hideFlags = HideFlags.HideAndDontSave; next.Anchor.Create();
                try { next.Id = TexturePaintGpuNative.Check(0, TexturePaintGpuNative.Create(next.Anchor.GetNativeTexturePtr(), working.Width, working.Height, QualitySettings.activeColorSpace == ColorSpace.Linear)); }
                catch { next.Anchor.Release(); UnityEngine.Object.Destroy(next.Anchor); throw; }
                value = next;
            }
            if (value.Revision != working.GpuRevision)
            {
                TexturePaintDocument.GpuSnapshot snapshot = working.CreateGpuSnapshot();
                value.ReadySequence = TexturePaintGpuNative.Check(value.Id, TexturePaintGpuNative.Reset(value.Id, snapshot));
                value.Ready=false;
                value.Revision = snapshot.Revision;
            }
            value.Repeat = repeat;
            if (value.Preview) value.Preview.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            // Sparse Smear maps on the CPU; its GPU targets only need the current layers and preview.
            if (scene.Triangles != null && (!object.ReferenceEquals(value.Geometry, scene.Triangles) || value.AlphaStamp != scene.AlphaStamp))
            {
                bool refit = pendingSceneLayout != null && TexturePaintGpuNative.SupportsRefit && value.Geometry != null &&
                    object.ReferenceEquals(value.SceneLayout, pendingSceneLayout) && value.SceneVersion == pendingSceneVersion &&
                    value.Geometry.Length == scene.Triangles.Length;
                // By Claude (0.43.45): same faces with moved alpha masks: refit and swap the
                // alpha data only, instead of a full rebuild of the GPU search tree.
                int sequence;
                if (refit && value.AlphaStamp == scene.AlphaStamp) sequence = TexturePaintGpuNative.RefitGeometry(value.Id, scene.Triangles);
                else if (refit && scene.HasAlpha && value.AlphaStamp != 0 && TexturePaintGpuNative.SupportsAlphaRefit) sequence = scene.RefitAlpha(value.Id, value.AlphaCoverage);
                else sequence = scene.Upload(value.Id);
                value.ReadySequence = TexturePaintGpuNative.Check(value.Id, sequence);
                value.Ready=false;
                value.Geometry = scene.Triangles;
                value.SceneLayout = pendingSceneLayout; value.SceneVersion = pendingSceneVersion;
                value.AlphaStamp = scene.AlphaStamp; value.AlphaCoverage = scene.Coverage;
            }
            byte[] selection=working.PaintPixelMask;
            if(!preparingSelection && !object.ReferenceEquals(value.PixelSelection,selection)) // By Claude (0.48.0): a brush selection stroke keeps the painting limit as it is
            {
                value.ReadySequence=TexturePaintGpuNative.Check(value.Id,TexturePaintGpuNative.SetPixelSelection(value.Id,selection));
                value.Ready=false;value.PixelSelection=selection;
            }
            value.StrokeRevision = working.GpuRevision;
            PrepareGpuSeamMap(value);
        }

        private void PrepareGpuSeamMap(GpuPaintTarget value)
        {
            if (value != gpuMain && PaintAcrossCheckedMeshes && value != gpuLinked)
                PrepareExtraGpuSeams(value);
            else if(value==gpuMain)
            {
                EnsureGpuSeams();
                bool layerPriority = value.Document.UsesLayerPriorityPadding;
                if(value.SeamRevision!=gpuSeamRevision || value.LayerPriorityPadding!=layerPriority)
                {
                    value.ReadySequence=TexturePaintGpuNative.Check(value.Id,TexturePaintGpuNative.SetSeams(value.Id,exportPadding?gpuSeamPairs:null,layerPriority));
                    value.Ready=false;
                    value.SeamRevision=gpuSeamRevision;
                    value.LayerPriorityPadding=layerPriority;
                }
            }
        }

        private IEnumerable<int> WaitGpuReady()
        {
            while (true)
            {
                bool ready=false,failed=false;
                try
                {
                    ready = GpuTargetReady(gpuMain) && (gpuLinked == null || GpuTargetReady(gpuLinked));
                    if(ready)
                    {
                        if(gpuMain.Stroke==0)
                        {int begin=BeginGpuTargetStroke(gpuMain);if(begin==-2)ready=false;else gpuMain.Stroke=TexturePaintGpuNative.Check(gpuMain.Id,begin);}
                        if(ready&&gpuLinked!=null&&gpuLinked.Stroke==0)
                        {int begin=BeginGpuTargetStroke(gpuLinked);if(begin==-2)ready=false;else gpuLinked.Stroke=TexturePaintGpuNative.Check(gpuLinked.Id,begin);}
                    }
                }
                catch(Exception ex)
                {
                    if(gpuSubmitted)throw; // later job: cancel the whole stroke, never lose earlier GPU segments
                    // No dab was sent yet: the queued input can safely continue
                    // on CPU within the same open document stroke.
                    ReleaseGpuTargets();gpuDecided=true;gpuFailed=true;gpuFallback=GpuFallbackText(ex,false); /* By Claude (0.50.220) */
                    Message("Using CPU painting: "+gpuFallback+" Your stroke and layers are kept.");failed=true;
                }
                if(failed||ready)yield break;
                yield return 0;
            }
        }
        private static bool GpuTargetReady(GpuPaintTarget item)
        {
            if (item == null) return false;
            TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(item.Id);
            if (state.Failed != 0) throw new InvalidOperationException(TexturePaintGpuNative.Error(item.Id));
            return state.Ready != 0 && state.CompletedSequence >= item.ReadySequence;
        }

        private IEnumerable<int> SubmitGpuSample(GpuPaintTarget item, TexturePaintSurface geometry, PaintSample sample,
            Color color, int bits, float brushFlow, float brushOpacity, float brushSoftness, bool erase, bool smear, TextureBrushShape shape, bool wrap, float wrapMaximumBend, bool useOriginalColors, int blur = 0, TexturePaintWrapPatch fittedPatch = null, bool sharesPrimary = false)
        {
            ITexturePaintWrapMap patch=fittedPatch ?? (wrap?TexturePaintWrapPatch.Create(geometry,sample.Hit,sample.Radius,sample.Right,sample.Up,
                wrapMaximumBend,null,ResolveWrapModeRequest(shape),delegate(int face,Vector3 bary){return WrapReceiverVisible(geometry,face,bary);}):null);
            // The new map uses ordinary linear coordinates. Do not let its
            // Legacy mode lock the old AutoImage fallback policy for this stroke.
            if(fittedPatch==null && patch!=null)RememberWrapMode((TexturePaintWrapPatch)patch);
            TexturePaintGpuNative.Triangle[] triangles = geometry.PrepareGpuDab(sample.Hit, sample.Radius, sample.Right, sample.Up,
                item.Document.Width, item.Document.Height, shape, wrap, wrapMaximumBend,patch);
            // canvasPage is the plain 2D image. UV islands, linked overlays and
            // posed meshes use separate surfaces and retain normal visibility checks.
            uint flags = ReferenceEquals(geometry,canvasPage) && !geometry.Restrict && !wrap && !smear && blur == 0
                ? TexturePaintGpuNative.FlatCanvasFlag : 0u;
            // By Claude (0.43.36): other meshes block texels, as in multi-mesh painting.
            if (item.ForeignBlockers && (geometry == surface || geometry == companionSurface)) flags |= TexturePaintGpuNative.ForeignBlockersFlag;
            if(sharesPrimary) flags |= TexturePaintGpuNative.LiningSharesPrimaryFlag;
            return SubmitGpuPacket(item,triangles,sample,color,bits,brushFlow,brushOpacity,brushSoftness,erase,smear,shape,
                wrap,geometry.Repeat,useOriginalColors,flags,patch,blur,blur>0?geometry.PaintedTexelMask(item.Document.Width,item.Document.Height):null);
        }

        private IEnumerable<int> PrepareGpuShape(GpuPaintTarget item, TextureBrushShape shape)
        {
            if (!item.ShapeReady || item.Shape != shape)
            {
                int upload;
                do
                {
                    upload=shape!=null && shape.HasColors
                        ? TexturePaintGpuNative.SetColorShape(item.Id,shape.SquareColorRgba(),shape.Side,shape.Side) // By Claude (0.43.74): square, proportions kept
                        : TexturePaintGpuNative.SetShape(item.Id,shape==null?null:shape.SquareCoverage(),shape==null?0:shape.Side,shape==null?0:shape.Side);
                    if(upload==-2)yield return 0;
                } while(upload==-2);
                TexturePaintGpuNative.Check(item.Id,upload);
                item.Shape = shape; item.ShapeReady = true;
            }
        }

        private TexturePaintGpuNative.Parameters GpuBrushParameters(GpuPaintTarget item, int triangleCount,
            PaintSample sample, Color color, int bits, float brushFlow, float brushOpacity, float brushSoftness,
            bool erase, bool smear, TextureBrushShape shape, bool wrap, bool repeat, bool useOriginalColors,
            uint extraFlags, ITexturePaintWrapMap patch, Vector3 strokeDelta)
        {
            brushOpacity = DabOpacity(sample, brushOpacity); brushSoftness = DabSoftness(sample, brushSoftness); // By Claude (0.41.15)
            brushFlow = DabFlow(sample, brushFlow); // By Claude (0.43.22): pen pressure
            Color32 rgba = color;
            if(wrap)extraFlags|=TexturePaintGpuNative.SurfaceDistanceFlag;
            if(patch!=null && patch.Mode==TexturePaintWrapMode.DistanceRound)extraFlags|=TexturePaintGpuNative.DistanceRoundFlag;
            if(patch!=null && patch.Mode==TexturePaintWrapMode.FlexibleImage)extraFlags|=TexturePaintGpuNative.FlexibleImageFlag;
            // By Claude (0.43.34): same stroke rules as the CPU path (TexturePaintSurface.Stamp).
            if(TexturePaintGpuNative.SupportsStrokeQuality)
            {
                if(shape==null && PaintEdgePreferences.Smooth)extraFlags|=TexturePaintGpuNative.SmoothEdgeFlag;
                if(item.Document.IsNormalMap)extraFlags|=TexturePaintGpuNative.HighestBumpFlag;
            }
            if (sample.StableRound && shape == null && !item.Document.IsNormalMap && TexturePaintGpuNative.SupportsStableRound)
                extraFlags |= TexturePaintGpuNative.StableRoundFlag;
            // By Claude (0.50.77): Lock transparency on the layer being painted.
            if (item.Document.Active != null && item.Document.Active.LockTransparency)
            {
                if (!TexturePaintGpuNative.SupportsLayerHue)
                    throw new InvalidOperationException("Lock transparency needs the TexturePaintingGpu.dll that came with this version. Install both files together, or switch the painting engine to CPU.");
                extraFlags |= TexturePaintGpuNative.LockTransparencyFlag;
            }
            var p = new TexturePaintGpuNative.Parameters {
                Width = (uint)item.Document.Width, Height = (uint)item.Document.Height, TriangleCount = (uint)triangleCount,
                Channels = (uint)bits, Radius = sample.Radius, Flow = brushFlow, Opacity = brushOpacity, Softness = brushSoftness,
                PackedColor = (uint)(rgba.r | rgba.g << 8 | rgba.b << 16 | rgba.a << 24), Mode = smear ? 2u : erase ? 1u : 0u,
                Flags = extraFlags | (item.Document.IsNormalMap ? 512u : 0u) | (item.Document.IsNormalMap&&item.Document.NormalLinear?1024u:0u) | (wrap ? 1u : 0u) | (shape != null ? 2u : 0u) | (repeat ? 4u : 0u) | (item.Document.PaintPixelMask != null ? 16u : 0u) | (useOriginalColors || item.Document.IsNormalMap&&item.Document.ImageRelief&&shape!=null&&shape.HasColors ? 64u : 0u),
                Hit = sample.Hit.Point, Normal = sample.Hit.Normal, View = sample.View, SmearDelta = strokeDelta,
                BrushRight = sample.Right, BrushUp = sample.Up, Reserved=item.Document.Relief,Reserved2=item.Document.NormalAction,Reserved3=(item.Document.RoundedRelief?1:0)+(item.Document.ImageRelief?2:0)+(item.Document.ImageRelief&&shape!=null&&shape.SignedRelief?4:0), // By Claude (0.43.69): 4 = signed relief (helper 2026-11-16a)
                VisibilityTolerance = Mathf.Max(.000015f, sample.Radius * .001f), DepthLimit = sample.Radius * .45f,
                SmearTolerance = Mathf.Max(.0005f, sample.Radius * .5f)
            };
            if(patch!=null && patch.Mode==TexturePaintWrapMode.FlexibleImage)
            {
                p.BrushRight=new Vector3(patch.DiskCenter.x,patch.DiskCenter.y,0);
                p.BrushUp=new Vector3(patch.DiskRotation.x,patch.DiskRotation.y,0);
            }
            return p;
        }

        private IEnumerable<int> SubmitGpuPacket(GpuPaintTarget item, TexturePaintGpuNative.Triangle[] triangles, PaintSample sample,
            Color color,int bits,float brushFlow,float brushOpacity,float brushSoftness,bool erase,bool smear,TextureBrushShape shape,
            bool wrap,bool repeat,bool useOriginalColors,uint extraFlags,ITexturePaintWrapMap patch=null,int blur=0,uint[] blurMask=null)
        {
            if (triangles.Length == 0) yield break;
            Vector3 strokeDelta = sample.Delta;
            if (runningClone != null && runningClone.Heal != null)
            {
                if (!runningClone.SampleTone(item.Document, sample.Hit.Point, sample.Radius, out strokeDelta)) yield break;
                extraFlags |= TexturePaintGpuNative.HealFlag | ((uint)runningClone.Heal.Blend << 25);
            }
            if (runningClone != null)
            {
                foreach (int wait in ConfigureCloneGpu(runningClone, item)) yield return wait;
                extraFlags |= TexturePaintGpuNative.CloneFlag;
            }
            // By Claude (0.43.56): Blur on the GPU (mode 4) reads only the surface's own texels.
            if (blur > 0 && blurMask != null && !ReferenceEquals(item.TexelMask, blurMask))
            {
                int upload;
                do { upload = TexturePaintGpuNative.SetTexelMask(item.Id, blurMask); if (upload == -2) yield return 0; } while (upload == -2);
                TexturePaintGpuNative.Check(item.Id, upload);
                item.TexelMask = blurMask;
            }
            foreach (int wait in PrepareGpuShape(item,shape)) yield return wait;
            var p = GpuBrushParameters(item,triangles.Length,sample,color,bits,brushFlow,brushOpacity,brushSoftness,
                erase,smear,shape,wrap,repeat,useOriginalColors,extraFlags,patch,strokeDelta);
            if (blur > 0)
            {
                p.Mode = 4u; p.Reserved = blur;
                if (blurMask != null) p.Flags |= TexturePaintGpuNative.BlurMaskFlag;
            }
            if (sample.Lining != null)
                SetDrawingLining(ref p, sample.Lining, (p.Flags & 128u) != 0, false);
            int result;
            // Keep a bounded native queue. Yielding lets the UI remain responsive
            // and does not drop input or change stroke spacing.
            do
            {
                result = TexturePaintGpuNative.Dab(item.Id, triangles, triangles.Length, ref p);
                if (result == -2) yield return 0;
            } while (result == -2);
            TexturePaintGpuNative.Check(item.Id, result);
            gpuSubmitted=true;
            yield return 1;
        }

        private IEnumerable<int> SubmitGpuFill(GpuPaintTarget item, TexturePaintSurface geometry)
        {
            TexturePaintGpuNative.Triangle[] triangles = geometry.PrepareGpuFill(item.Document.Width, item.Document.Height);
            if (triangles.Length == 0) yield break;
            Color32 rgba = paintColor;
            var p = new TexturePaintGpuNative.Parameters { Width = (uint)item.Document.Width, Height = (uint)item.Document.Height,
                TriangleCount = (uint)triangles.Length, Channels = (uint)(item == gpuMain ? ChannelBits : 7), Flow = 1, Opacity = opacity,
                PackedColor = (uint)(rgba.r | rgba.g << 8 | rgba.b << 16 | rgba.a << 24), Mode = 3, Reserved = FillDetailStrength, Flags = (geometry.Repeat ? 4u : 0u) | (item.Document.PaintPixelMask != null ? 16u : 0u) | (FillDetailStrength>0?32u:0u) };
            // By Claude (0.50.77): Fill recolors only existing paint on a layer with Lock transparency.
            if (item.Document.Active != null && item.Document.Active.LockTransparency)
            {
                if (!TexturePaintGpuNative.SupportsLayerHue)
                    throw new InvalidOperationException("Lock transparency needs the TexturePaintingGpu.dll that came with this version. Install both files together, or switch the painting engine to CPU.");
                p.Flags |= TexturePaintGpuNative.LockTransparencyFlag;
            }
            int result;
            do { result = TexturePaintGpuNative.Dab(item.Id, triangles, triangles.Length, ref p); if (result == -2) yield return 0; } while (result == -2);
            TexturePaintGpuNative.Check(item.Id, result);
            gpuSubmitted=true;
            yield return 1;
        }

        private bool FinishGpuStroke()
        {
            if (!gpuStroke) return true;
            if (!gpuCommitting)
            {
                if(gpuMain.Commit==0)
                {int commit=TexturePaintGpuNative.Commit(gpuMain.Id,gpuMain.Stroke);if(commit==-2)return false;gpuMain.Commit=TexturePaintGpuNative.Check(gpuMain.Id,commit);}
                if (gpuLinked != null&&gpuLinked.Commit==0)
                {int commit=TexturePaintGpuNative.Commit(gpuLinked.Id,gpuLinked.Stroke);if(commit==-2)return false;gpuLinked.Commit=TexturePaintGpuNative.Check(gpuLinked.Id,commit);}
                gpuCommitting = true;
            }
            if (!GpuReadbackReady(gpuMain) || (gpuLinked != null && !GpuReadbackReady(gpuLinked))) return false;
            // Import as a pair. Any validation/budget failure rolls both back via
            // the parent's existing open stroke; no half-updated overtex1 result.
            ImportGpuResult(gpuMain);
            if (gpuLinked != null) ImportGpuResult(gpuLinked);
            document.EndStroke();
            gpuMain.Revision = document.GpuRevision;
            if (gpuLinked != null) gpuLinked.Revision = document.Companion.GpuRevision;
            gpuStroke = gpuCommitting = false; gpuDecided = false;
            lastInspect = -1; nextUpload = 0;
            return true;
        }
        private static bool GpuReadbackReady(GpuPaintTarget item)
        {
            TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(item.Id);
            if (state.Failed != 0) throw new InvalidOperationException(TexturePaintGpuNative.Error(item.Id));
            return state.ReadbackSequence >= item.Commit;
        }
        private static void ImportGpuResult(GpuPaintTarget item)
        {
            TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(item.Id);
            if (state.ChangedTiles == 0) return;
            int[] keys = new int[state.ChangedTiles]; byte[] bytes = new byte[checked(state.ChangedTiles * TexturePaintDocument.TileBytes)];
            int copied = TexturePaintGpuNative.CopyChangedTiles(item.Id, keys, bytes);
            if (copied != keys.Length) throw new InvalidOperationException("The GPU did not return the complete paint stroke. Its changes were cancelled.");
            item.Document.ImportGpuTiles(keys, bytes, item.StrokeRevision);
        }

        private void TickGpuPreview()
        {
            // Selection does not modify the paint preview. Its own job handles native failure
            // and replays its pending samples before the ordinary preview resumes.
            if (!gpuLoaded || selectionTargets != null) return;
            if (!Busy && !gesture && document != null && !document.InStroke)
            {
                try
                {
                    SynchronizeGpuDocumentPreview(gpuMain);
                    SynchronizeGpuDocumentPreview(gpuLinked);
                    foreach (var extra in multiGpuExtras.Values) SynchronizeGpuDocumentPreview(extra);
                }
                catch (NotSupportedException ex)
                {
                    // A previously resident ordinary stack can gain a layer an older
                    // GPU helper cannot display. Let the CPU keep editing and repaint it.
                    ReleaseGpuTargets();
                    gpuFallback = ex.Message;
                    document.DirtyAll();
                    nextUpload = 0;
                    return;
                }
            }
            UpdateGpuPreview(gpuMain); UpdateGpuPreview(gpuLinked);
            foreach (var extra in multiGpuExtras.Values) UpdateGpuPreview(extra);
            if (enabled && active && previewEnabled && !originalShown) ApplyGpuPreview();
        }
        private void SynchronizeGpuDocumentPreview(GpuPaintTarget item)
        {
            if (item == null || (item == gpuMain && item.Document != document) || (item == gpuLinked && item.Document != document.Companion) ||
                item.Revision == item.Document.GpuRevision) return;
            // Slider drags already have a live CPU preview; snapshot once when
            // their history gesture finishes rather than copying every layer
            // on every slider frame. Coalesce rapid Undo/Redo while a previous
            // refresh is queued, keeping the final document state authoritative.
            if (SendGpuLayerSettings(item)) return; // By Claude (0.50.237)
            if (item.Document.HasPendingOpacity) return;
            TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(item.Id);
            if (state.Failed != 0) throw new InvalidOperationException(TexturePaintGpuNative.Error(item.Id));
            if (state.PendingCount != 0 || state.CompletedSequence < item.ReadySequence) return;
            // Reset retains the native seam policy along with its map. Refresh the
            // policy when skin layers are added, hidden or restored between strokes.
            if (item != gpuLinked && item.LayerPriorityPadding != item.Document.UsesLayerPriorityPadding)
                PrepareGpuSeamMap(item);
            // Gutter pixels are derived preview data, deliberately absent from
            // editable layers. Undo/Redo and layer changes must recompose the
            // retained GPU preview too, otherwise only the unpadded CPU image
            // is visible until the next paint stroke. Reset retains its seam
            // map and reapplies it from the new layer state on the render thread.
            TexturePaintDocument.GpuSnapshot snapshot = item.PendingPreviewSnapshot;
            if (snapshot == null || snapshot.Revision != item.Document.GpuRevision)
                snapshot = item.PendingPreviewSnapshot = item.Document.CreateGpuSnapshot();
            int sequence = TexturePaintGpuNative.Reset(item.Id, snapshot);
            if (sequence == -2) return; // retry later; never block on a full queue
            item.ReadySequence = TexturePaintGpuNative.Check(item.Id, sequence);
            item.PendingPreviewSnapshot = null;
            item.Revision = snapshot.Revision;
            item.Ready = false;
            GL.IssuePluginEvent(gpuRenderCallback, 1);
        }
        // By Claude (0.50.237): user report "wave like update.mp4". While a layer slider (opacity, hue,
        // saturation, brightness, contrast) moves, only the layer settings changed since the GPU preview was
        // last made. The helper takes the new settings alone and recomposes the whole preview at once, so the
        // model no longer shows the CPU redraw filling in, slice by slice. Older helpers keep the old update.
        private bool SendGpuLayerSettings(GpuPaintTarget item)
        {
            if (!TexturePaintGpuNative.SupportsLayerSettings || item.PendingPreviewSnapshot != null ||
                !item.Document.OnlyLayerSettingsChangedSince(item.Revision))
                return false;
            TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(item.Id);
            if (state.Failed != 0) throw new InvalidOperationException(TexturePaintGpuNative.Error(item.Id));
            if (state.StrokeOpen != 0) return false;
            int sequence = TexturePaintGpuNative.SetLayerSettings(item.Id, item.Document.GpuLayerSettings());
            if (sequence == -2) return true; // the helper's queue is full: send the newest settings next frame
            if (sequence < 0) return false;
            item.Revision = item.Document.GpuRevision;
            GL.IssuePluginEvent(gpuRenderCallback, 1);
            return true;
        }
        private void UpdateGpuPreview(GpuPaintTarget item)
        {
            if (item == null) return;
            TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(item.Id);
            if (state.Failed != 0) throw new InvalidOperationException(TexturePaintGpuNative.Error(item.Id));
            if (state.Ready == 0) return;
            item.Ready=state.CompletedSequence>=item.ReadySequence;
            UpdateGpuGuideVisibility(item, state);
            if(item.Document.Property==ClothingMaskProperty && item.ColorMaskPresentedSequence!=state.CompletedSequence)
            {
                item.ColorMaskPresentedSequence=state.CompletedSequence;
                if(item==gpuMain) DirtyClothingMaskPreview();
                else DirtyMultiClothingMask(item.Document);
            }
            if (!item.Preview)
            {
                IntPtr pointer = TexturePaintGpuNative.Preview(item.Id);
                if (pointer != IntPtr.Zero)
                {
                    item.Preview = Texture2D.CreateExternalTexture(item.Document.Width, item.Document.Height, TextureFormat.RGBA32, false, false, pointer);
                    item.Preview.hideFlags = HideFlags.HideAndDontSave; item.Preview.name = "CF GPU paint preview";
                    item.Preview.wrapMode = item.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                    item.Preview.filterMode = FilterMode.Bilinear;
                }
            }
            bool modelChannel = ModelChannelVisible && Time.frameCount - item.RawInspectFrame <= 1 &&
                TexturePaintGpuNative.SupportsModelInspection;
            bool canvasChannel = item == gpuMain && InspectorOnScreen;
            int requested = (modelChannel || canvasChannel) && inspect >= 1 && inspect <= 4
                ? (modelChannel ? TexturePaintGpuNative.ModelInspectionFlag + inspect : inspect) : -1;
            if (requested != item.InspectMode)
            {
                int update = TexturePaintGpuNative.SetInspectionMode(item.Id, requested);
                if (update != -2)
                {
                    item.InspectSequence = TexturePaintGpuNative.Check(item.Id, update);
                    if (item.Inspector && (item.InspectMode > TexturePaintGpuNative.ModelInspectionFlag) !=
                        (requested > TexturePaintGpuNative.ModelInspectionFlag))
                    {
                        UnityEngine.Object.Destroy(item.Inspector);
                        item.Inspector = null;
                    }
                    item.InspectMode = requested;
                }
            }
            item.InspectorReady = requested >= 1 && item.InspectMode == requested && state.CompletedSequence >= item.InspectSequence;
            if (!item.InspectorReady || item.Inspector) return;
            IntPtr inspection = modelChannel ? TexturePaintGpuNative.ModelInspectionPreview(item.Id) : TexturePaintGpuNative.InspectionPreview(item.Id);
            if (inspection == IntPtr.Zero) return;
            item.Inspector = Texture2D.CreateExternalTexture(modelChannel ? item.Document.Width : 256,
                modelChannel ? item.Document.Height : 256, TextureFormat.RGBA32, false, true, inspection);
            item.Inspector.hideFlags = HideFlags.HideAndDontSave;
            item.Inspector.filterMode = FilterMode.Bilinear;
            item.Inspector.wrapMode = item.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
        }
        private Texture LiveRawInspection(TexturePaintDocument working)
        {
            if (working == null || inspect < 1 || inspect > 4) return null;
            GpuPaintTarget item;
            if (working == document) item = gpuMain;
            else if (!multiGpuExtras.TryGetValue(working, out item)) return null;
            if (item == null || item.Document != working) return null;
            item.RawInspectFrame = Time.frameCount;
            if (!item.Ready || !item.InspectorReady || item.InspectMode != TexturePaintGpuNative.ModelInspectionFlag + inspect ||
                !item.Inspector) return null;
            bool liveStroke = gpuStroke && (item == gpuMain || multiGpuStrokeTargets.Contains(item));
            return liveStroke || item.Revision == working.GpuRevision ? item.Inspector : null;
        }
        private bool GpuPreviewCurrent(GpuPaintTarget item)
        { return item != null && item.Ready && item.Preview && item.Document == (item == gpuMain ? document : document == null ? null : document.Companion) && (gpuStroke || item.Revision == item.Document.GpuRevision); }
        private void ApplyGpuPreview()
        {
            if (mode==ClothingMaskMode)
            {
                if(previewMaterial)
                {
                    if(ClothingMaskCanPreviewOnMesh) RenderClothingMaskPreview(GpuPreviewCurrent(gpuMain)?(Texture)gpuMain.Preview:paintedTexture);
                    else RestorePreview();
                }
                return;
            }
            // By Claude (0.50.121): without the GPU copy, show the edge-padded CPU picture when it is ready.
            if (previewMaterial && !GpuPreviewCurrent(gpuMain))
            {
                var padded = CpuPaddedPreview();
                if (padded) { BindLiveTexture(document.Property, padded); cpuPaddedBound = true; }
                // By Claude (0.50.122): not ready yet but the paint is unchanged (only the padding map changed):
                // the last complete padded picture stays. After new paint, the plain picture shows the stroke.
                else if (cpuPaddedPreview && cpuPaddedDocument == document && cpuPaddedRevision == document.GpuRevision)
                { BindLiveTexture(document.Property, cpuPaddedPreview); cpuPaddedBound = true; }
                else cpuPaddedBound = false;
                return;
            }
            if (cpuPaddedPreview) { cpuPaddedBound = false; ReleaseCpuPaddedPreview(); }
            if (!previewMaterial) return;
            BindLiveTexture(document.Property, gpuMain.Preview);
            if (GpuPreviewCurrent(gpuLinked)) BindLiveTexture(document.Companion.Property, gpuLinked.Preview);
        }
        private void BindLiveTexture(string property, Texture texture)
        {
            // The native brush updates this same texture in place.
            // While an image is being placed, the model shows the placement preview.
            if (document != null && property == document.Property) texture = PlacementSource(texture);
            BindDisplayTexture(previewMaterial,property,texture);
        }

        private static string CardMemoryText(int mib) // By Claude (0.50.225)
        {
            return mib >= 1024 ? PaintMemoryPreferences.NominalMiB(mib) / 1024 + " GB" : mib + " MB";
        }
        private void DrawGpuOptions(UiTheme theme)
        {
            string current = preferGpu && !gpuFailed && string.IsNullOrEmpty(gpuFallback) ? "GPU" : "CPU";
            if (GUILayout.Button(new GUIContent((showGpuOptions ? "▼  " : "▶  ") + "Painting engine: " + current,
                PaintAcrossCheckedMeshes ? "Choose how to paint across the checked meshes. GPU uses your graphics card for Paint and Eraser. The first stroke may pause while it prepares the textures. A 3D stroke has one Undo across all affected textures." :
                "GPU painting uses the graphics card for paint, erasing, Smear, fills and Brush selection. Layers, saved edits and Undo stay the same. The first GPU stroke may pause briefly while it prepares; later targets reuse that preparation. CPU is available for compatibility or comparison."),
                current == "GPU" ? theme.EngineGpuButton : GUI.skin.button)) showGpuOptions = !showGpuOptions; // By Claude (0.43.60): GPU in marine blue, CPU plain
            if (!showGpuOptions) return;
            GUILayout.Label(new GUIContent("GPU painting memory allowance: "+PaintMemoryPreferences.MiB+" MiB","Memory painting may use, shared with the game and other mods. A larger allowance can prevent CPU fallback but does not guarantee free memory. Saved between sessions; changes apply on the next stroke."));
            int memory=(int)PaintSliderTrack(PaintMemoryPreferences.MiB,64,Math.Max(4096,SystemInfo.graphicsMemorySize),theme);
            if(memory!=PaintMemoryPreferences.MiB)PaintMemoryPreferences.Set(memory);
            if(GUILayout.Button(new GUIContent("Automatic allowance", "Use 25% of reported graphics memory, capped at 4096 MiB; 512 MiB when unknown.")))PaintMemoryPreferences.Set(0);
            // By Claude (0.50.225): the size recommended for this graphics card is marked, and users start
            // there; sizes the card cannot hold in one DirectX 11 buffer are greyed out (user request).
            int cardMemory = PaintMemoryPreferences.GraphicsMemoryMiB;
            int recommendedMask = PaintMemoryPreferences.RecommendedMaskMiB(cardMemory), maskNow = PaintMemoryPreferences.MaskLimitMiB;
            string card = cardMemory > 0 ? SystemInfo.graphicsDeviceName + ", " + CardMemoryText(cardMemory) : "your graphics card (its memory was not reported, so 128 MB is the safe choice)";
            GUILayout.Label(new GUIContent("GPU mask limit", "Space on the graphics card for the see-through masks the brush uses (alpha masks and textures with transparent parts) " +
                "of the meshes painted and the shown meshes that block the brush. More space keeps GPU painting working with more of them shown, but uses more graphics memory, shared with the game and other mods. " +
                "Only the space needed is allocated. Applies on the next stroke. \"(recommended)\" is chosen for " + card + ": about 1/16 of its memory, at least 128 MB."));
            GUILayout.BeginHorizontal();
            int chosenMask = 0;
            bool masksEnabled = GUI.enabled;
            foreach (int preset in PaintMemoryPreferences.MaskPresets)
            {
                bool safe = PaintMemoryPreferences.MaskPresetSafe(preset, cardMemory), recommended = preset == recommendedMask;
                string tip = !safe ? "Not available on this graphics card: DirectX 11 lets a card with " + CardMemoryText(cardMemory) + " use at most " + PaintMemoryPreferences.SafeMaskMiB(cardMemory) + " MB for this space."
                    : recommended ? "Recommended for " + card + ". New users start here, and it follows the graphics card if the game moves to another PC."
                    : preset > recommendedMask ? "More than recommended for " + card + ". Keeps GPU painting with more see-through masks shown, but uses more graphics memory."
                    : "Less than recommended for " + card + ". Painting switches to the CPU sooner when many see-through masks are shown.";
                GUI.enabled = masksEnabled && safe;
                if (GUILayout.Toggle(maskNow == preset, new GUIContent(preset + " MB" + (recommended ? " (recommended)" : ""), tip), GUI.skin.button) && maskNow != preset) chosenMask = preset;
            }
            GUI.enabled = masksEnabled;
            GUILayout.EndHorizontal();
            if (chosenMask > 0)
            {
                PaintMemoryPreferences.SetMaskLimit(chosenMask == recommendedMask ? 0 : chosenMask); // the recommended button keeps following the card
                gpuWarmDocument = null;
                gpuSelectionBroken = false;
            }
            int selected = GUILayout.Toolbar(preferGpu ? 0 : 1, new[] { new GUIContent("GPU", "Use the graphics card for texture painting. Selected by default at the start of each game session. Unsupported hardware or unusual repeated UVs use CPU painting at the same texture resolution."), new GUIContent("CPU", "Use the previous CPU painting engine. All tools, layers and saved edits remain available.") });
            if (SelectingBrushBox)
            {
                if (selected == 0)
                    forceGpuBrushBoxes = GUILayout.Toggle(forceGpuBrushBoxes, new GUIContent("Use GPU even for simple boxes",
                        "Use the graphics card for 2D rectangles and small 3D boxes too. By default the plugin handles simple boxes on the CPU to avoid waiting for a GPU result."));
                if (!string.IsNullOrEmpty(lastBrushBoxEngine))
                    GUILayout.Label("Last drag selection · " + lastBrushBoxEngine, theme.MeshDetail);
            }
            if (DragPainting && !string.IsNullOrEmpty(lastDragPaintEngine))
                GUILayout.Label("Last 3D drag fill · " + lastDragPaintEngine, theme.MeshDetail);
            if ((selected == 0) != preferGpu)
            {
                ReleaseGpuTargets(); preferGpu = selected == 0; gpuFailed = false; gpuFallback = ""; gpuSelectionBroken = false; // By Claude (0.48.0)
            }
            if (!string.IsNullOrEmpty(gpuFallback)) GUILayout.Label(gpuFallback, theme.MeshDetail);
            if (gpuFailed && GUILayout.Button(new GUIContent("Retry GPU", "Try preparing the graphics card again on the next stroke. Your current layers are kept.")))
            { ReleaseGpuTargets(); gpuFailed = false; gpuFallback = ""; gpuSelectionBroken = false; /* By Claude (0.48.0) */ }
        }

        private int referencePadVersion; // By Claude (0.44.3): padding settings changed; other textures' live view re-pads
        // By Claude (0.50.12): layoutChanged=false when only the brush's own map must be rebuilt (the
        // surface is captured again); the live view of other meshes then keeps its padding maps.
        private void InvalidateGpuSeams(bool layoutChanged=true)
        {gpuSeamPairs=null;gpuSeamNote="";gpuSeamFingerprintValid=false;gpuSeamRevision++;if(layoutChanged)referencePadVersion++;}
        private void EnsureGpuSeams(bool force=false)
        {
            if(gpuSeamEnabled!=exportPadding){gpuSeamEnabled=exportPadding;gpuSeamRevision++;}
            if(!exportPadding||document==null||surface==null)return;
            if(mode==ClothingMaskMode)
            {
                if(gpuSeamPairs==null)gpuSeamPairs=new uint[0];
                gpuSeamNote="Edge padding is skipped for color masks because other garment pieces can share the same texture space.";
                return;
            }
            if (!PaintAcrossCheckedMeshes && UvGroupActive) // By Claude (0.50.122): the paused group's shared padding
            {
                Material groupMaterial = SourceMaterial();
                Texture groupTexture = groupMaterial && groupMaterial.HasProperty(document.Property) ? groupMaterial.GetTexture(document.Property) : null;
                long groupFingerprint = UvGroupFingerprint(TexturePaintGpuSeams.Fingerprint(surface, groupTexture, document.Width, document.Height, SeamOptions));
                if (!force && gpuSeamPairs != null && gpuSeamFingerprintValid && gpuSeamFingerprint == groupFingerprint) return;
                gpuSeamPairs = BuildUvGroupSeams(out gpuSeamNote);
                gpuSeamFingerprint = groupFingerprint; gpuSeamFingerprintValid = true;
                gpuSeamRevision++;
                return;
            }
            var member = PaintAcrossCheckedMeshes ? FindSeamAnchor(document) : null;
            var renderer=member!=null?member.Renderer:target;
            int seamSlot=member!=null?member.Slot:slot;
            var geometry=member!=null?member.Surface:surface;
            Material material=member!=null?member.Original:SourceMaterial();
            Texture texture=material.HasProperty(document.Property)?material.GetTexture(document.Property):null;
            long fingerprint=member!=null?MultiSeamFingerprint(document,member):
                TexturePaintGpuSeams.Fingerprint(geometry,texture,document.Width,document.Height,SeamOptions);
            if(!force&&gpuSeamPairs!=null&&gpuSeamFingerprintValid&&gpuSeamFingerprint==fingerprint)return;
            gpuSeamPairs=member!=null ? BuildMultiDocumentSeams(document,member,out gpuSeamNote) :
                TexturePaintGpuSeams.BuildWithMaterials(renderer,seamSlot,material,document.Property,document.Width,document.Height,
                    geometry,SeamOptions,out gpuSeamNote,null,MultiOriginalMaterial);
            gpuSeamFingerprint=fingerprint;gpuSeamFingerprintValid=true;
            gpuSeamRevision++;
        }
    }
}
