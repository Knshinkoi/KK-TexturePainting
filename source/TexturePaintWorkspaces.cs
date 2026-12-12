using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Bounds the retained CPU textures/layers/history across all characters.
        // A separate allowance for readback/export is checked before allocation.
        private const long WorkspacePixelBudget=512L*1024*1024;
        private const long WorkspaceBudget=768L*1024*1024;
        private const int MaximumWorkingProjects=16;
        private GUIStyle currentTextureLabel;
        private GUISkin currentTextureSkin;

        private long WorkspaceBytes(bool pixelsOnly)
        {
            long bytes=0;var seen=new HashSet<TexturePaintDocument>();
            foreach(DocumentEntry entry in documents.Values)
                if(entry.Document!=null&&seen.Add(entry.Document))
                    bytes+=pixelsOnly?entry.Document.PixelBytes:entry.Document.EstimatedBytes;
            return bytes + (pixelsOnly ? 0 : referenceBytes+RawChannelBytes()+SkinPlacementBytes()+NormalPlacementBytes()+SavedSelectionBytes()+SelectionMasterBytes()+MultiPreviewBytes()+ColorSelectionWorkspaceBytes()+BakeWorkspaceBytes()+InspectionUvCpuBytes()+PathLayerBrushBytes()+primaryCanvasLayout.Bytes+linkedCanvasLayout.Bytes+(canvasLimitCache==null?0:canvasLimitCache.Mask.LongLength));
        }
        private void EnsureDocumentBudget(int width,int height)
        {EnsureDocumentBudget(width,height,true);}
        private void EnsureDocumentBudget(int width,int height,bool addingProject)
        {
            if(width<1||height<1||width>4096||height>4096)throw new InvalidOperationException("Texture painting supports images up to 4096 × 4096 pixels.");
            long pixels=(long)width*height;
            if((addingProject&&DistinctDocumentCount()>=MaximumWorkingProjects)||WorkspaceBytes(true)+pixels*8>WorkspacePixelBudget)
                throw new InvalidOperationException("The texture-edit limit is reached. Open Texture edits, save unfinished work, then close an item before opening another.");
            EnsureWorkspaceGrowth(pixels*12); // Source readback + immutable base + composite.
        }
        private bool AllowWorkspaceGrowth(long additional)
        {
            if (additional < 0 || additional > WorkspaceBudget) return false;
            long available = WorkspaceBudget - WorkspaceBytes(false);
            if (additional <= available) return true;

            // Optional model previews never have priority over edits or the resources
            // that prepare and commit a stroke. Preview updates only use spare space.
            if (cpuPaddedPreview) // By Claude (0.50.121): the padded preview gives way to edits too
            {
                ReleaseCpuPaddedPreview();
                available = WorkspaceBudget - WorkspaceBytes(false);
                if (additional <= available) return true;
            }
            if (sharedPaddedPreviews.Count != 0)
            {
                ReleaseSharedPaddedPreviews();
                available = WorkspaceBudget - WorkspaceBytes(false);
                if (additional <= available) return true;
            }
            return ReclaimReferencePreviewMemory(additional - available) &&
                additional <= WorkspaceBudget - WorkspaceBytes(false);
        }
        private void EnsureWorkspaceGrowth(long additional)
        {
            if (!AllowWorkspaceGrowth(additional))
                throw new InvalidOperationException("The painting memory limit is reached. Save and close another texture edit before continuing.");
        }
        private void RegisterDocumentBudget(TexturePaintDocument working)
        {
            if (working == null) return;
            if (working.MemoryAllowance == null) working.MemoryAllowance = AllowWorkspaceGrowth;
            if (working.Companion != null) working.Companion.MemoryAllowance = working.MemoryAllowance;
        }
        private ulong GpuWorkspaceBytes()
        {
            ulong bytes=InspectionUvGpuBytes();
            if(!gpuLoaded)return bytes;
            if(gpuMain!=null)bytes+=TexturePaintGpuNative.Status(gpuMain.Id).GpuBytes;
            if(gpuLinked!=null)bytes+=TexturePaintGpuNative.Status(gpuLinked.Id).GpuBytes;
            foreach(var extra in multiGpuExtras.Values)bytes+=TexturePaintGpuNative.Status(extra.Id).GpuBytes;
            // Removed contexts still own their buffers until the render thread
            // processes Release. Count them during that short handoff too.
            foreach(GpuRetirement entry in gpuRetirements)
                bytes+=TexturePaintGpuNative.Status(entry.Target.Id).GpuBytes;
            return bytes;
        }
        private void DrawGarmentMemoryUsage(UiTheme theme)
        {
            long workingBytes=WorkspaceBytes(false);
            if(surface!=null)workingBytes+=surface.VisibilityCacheBytes;
            if(companionSurface!=null&&companionSurface!=surface)workingBytes+=companionSurface.VisibilityCacheBytes;
            if(companionCache!=null)workingBytes+=companionCache.RetainedArrayBytes;
            if(inspectionTexture)workingBytes+=(long)inspectionTexture.width*inspectionTexture.height*4;
            GUILayout.Label(new GUIContent("Working data (RAM estimate): "+Math.Ceiling(workingBytes/(1024.0*1024.0))+" MB","Memory kept for open texture edits, layers, Undo history, bake previews and the current painting surface cache. It also reserves space for a bake in progress. Close unused texture edits to free space. This estimate excludes other short-lived processing copies and the rest of the game."),theme.MeshDetail);
            ulong inspectionGpuBytes=inspectionTexture?(ulong)inspectionTexture.width*(ulong)inspectionTexture.height*4:0;
            GUILayout.Label(new GUIContent("GPU painting (estimate): "+Math.Ceiling((GpuWorkspaceBytes()+inspectionGpuBytes)/(1024.0*1024.0))+" MB","Temporary graphics-card memory for painting and live previews, including a linked overtex1 texture and the channel inspection image. Data waiting to be released still counts until cleanup finishes. This is separate from the RAM estimate and does not include the rest of the game's graphics."),theme.MeshDetail);
        }
        private void DrawCurrentTextureBadge(UiTheme theme)
        {
            string label=PaintAcrossCheckedMeshes?"Shown in 2D":"Current";
            GUILayout.Button(new GUIContent(label,PaintAcrossCheckedMeshes?"This image is open in 2D view. On the character, all checked surfaces can receive paint.":"This is the texture you are currently editing. Each texture edit contains all of its layers."));
            if(Event.current.type!=EventType.Repaint)return;
            Rect bounds=GUILayoutUtility.GetLastRect();bool previousEnabled=GUI.enabled;Color previousColor=GUI.color;
            try
            {
                // The underlying button stays disabled. Draw the subdued green
                // status without Unity washing it into the generic gray state.
                GUI.enabled=true;
                GUI.color=new Color(.18f,.38f,.27f,1);GUI.DrawTexture(bounds,Texture2D.whiteTexture);
                GUI.color=new Color(.075f,.19f,.13f,1);GUI.DrawTexture(new Rect(bounds.x+1,bounds.y+1,bounds.width-2,bounds.height-2),Texture2D.whiteTexture);
                if(currentTextureLabel==null||currentTextureSkin!=theme.Skin)
                {currentTextureSkin=theme.Skin;currentTextureLabel=new GUIStyle(theme.Skin.label);currentTextureLabel.alignment=TextAnchor.MiddleCenter;currentTextureLabel.normal.textColor=new Color(.62f,.79f,.68f,1);}
                GUI.color=Color.white;ScaledWindowControls.Label(bounds,label,currentTextureLabel);
            }
            finally{GUI.color=previousColor;GUI.enabled=previousEnabled;}
        }
        private void CloseWorkingDocument(string key)
        {
            DocumentEntry entry;if(Busy||!documents.TryGetValue(key,out entry))return;
            entry.Document.EndStroke();
            if (ChangedLayers(entry.Document))
            {
                RequestConfirmation("This texture has unsaved changes. Closing its edits will discard those changes, including unsaved layers.",
                    delegate { CloseWorkingDocumentConfirmed(key, entry.Document); });
                return;
            }
            CloseWorkingDocumentConfirmed(key, entry.Document);
        }
        private void CloseWorkingDocumentConfirmed(string key, TexturePaintDocument expected)
        {
            DocumentEntry entry;
            if (Busy || !documents.TryGetValue(key, out entry) || entry.Document != expected) return;
            ForgetMultiDocument(entry.Document);
            Renderer viewedMesh=null;int viewedSlot=-1;
            if(entry.Document==document)
            {
                if(target==browsedWorkMesh && slot==browsedWorkSlot){viewedMesh=target;viewedSlot=slot;}
                StopEditing();CancelJobs();RestorePreview();DestroyTextures();document=null;surface=null;target=null;slot=0;projectPath="";
                activeMaskBinding=null;maskProbeRenderer=null;maskProbeUntil=0;
            }
            ForgetProjectTexture(entry.Document);
            entry.Document.MemoryAllowance=null;
            var keys=new List<string>();
            foreach(var pair in documents)if(pair.Value.Document==entry.Document)keys.Add(pair.Key);
            foreach(string name in keys)documents.Remove(name);
            // By Claude (0.36.0): stay on this material. Show the slot's most recently
            // viewed remaining texture edit instead of leaving its texture list.
            if(viewedMesh)
            {
                NamedTexture fallback=null;
                foreach(var record in namedTextures.Values)
                    if(!record.CleanupHidden && record.Edit.Renderer==viewedMesh && record.Edit.Slot==viewedSlot &&
                        (fallback==null || record.LastViewed>fallback.LastViewed))fallback=record;
                int next=fallback==null?-1:Properties.IndexOf(fallback.Info.Property);
                if(fallback!=null && IsOverlayProperty(fallback.Info.Property)){overlayType=OverlayTypeOf(fallback.Info.Property);next=OverlayMode;}
                if(next<0 && fallback!=null && String.Equals(fallback.Info.Property,"_AlphaMask",StringComparison.OrdinalIgnoreCase))next=1;
                if(next<0)ClearBrowsedWorkSlot();
                else
                {
                    try { ChangeViewedTexture(viewedMesh,viewedSlot,next); }
                    catch { ClearBrowsedWorkSlot(); throw; }
                    if(document==null)ClearBrowsedWorkSlot();
                }
            }
            Message("Texture edits closed. Saved files were kept."+(viewedMesh && document!=null?" Now showing "+(mode==OverlayMode?OverlayLabel(overlayType):Modes[mode])+" on this material.":""));
        }
    }
}
