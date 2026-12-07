using System;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool exportPadding=true;
        private static string OutputFolder { get { return PluginOutputPaths.TexturePainting; } }
        private bool SaveDocumentProject(TexturePaintDocument saving)
        {
            if(saving==null||Busy)return false;
            saving.EndStroke();
            Directory.CreateDirectory(OutputFolder);
            string path = TexturePaintFileDialog.Choose(true, OutputFolder, ProjectName(saving) + ".cfpaint", "Clothing Fit texture edits\0*.cfpaint\0\0", "cfpaint");
            if (string.IsNullOrEmpty(path)) return false;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool wasModified=saving.Modified,linkedWasModified=saving.Companion!=null&&saving.Companion.Modified,committed=false;
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)) saving.Save(stream);
                // Save dialog confirmed an explicit overwrite if needed. The
                // completed temporary file replaces it only after serialization.
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                committed=true;saving.Modified=false;
                if(saving==document)projectPath=path;
                Message("Texture edits saved, including all layers and the base texture."+(saving.Companion!=null?" Linked overtex1 edits are included in the same file.":""));
                return true;
            }
            finally { if(ProjectOpen||!committed){saving.Modified=wasModified;if(saving.Companion!=null)saving.Companion.Modified=linkedWasModified;} if (File.Exists(temporary)) File.Delete(temporary); }
        }
        private static string ProjectName(TexturePaintDocument saving)
        {
            string identity=saving.Identity??"Texture";int divider=identity.IndexOf('|');if(divider>=0)identity=identity.Substring(0,divider);
            int slash=identity.LastIndexOf('/');if(slash>=0)identity=identity.Substring(slash+1);
            foreach(char invalid in Path.GetInvalidFileNameChars())identity=identity.Replace(invalid,'_');
            if(identity.Length>60)identity=identity.Substring(0,60);
            return identity+"_"+saving.Property.TrimStart('_')+"_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        }
        private void OpenProject()
        {
            if (!target || document == null || Busy) return;
            string folder = Directory.Exists(OutputFolder) ? OutputFolder : BepInEx.Paths.GameRootPath;
            string path = TexturePaintFileDialog.Choose(false, folder, "", "Clothing Fit texture edits\0*.cfpaint\0\0", "cfpaint");
            if (string.IsNullOrEmpty(path)) return;
            document.EndStroke();
            LoadTextureEdits(path);
        }
        private void LoadTextureEdits(string path)
        {
            TexturePaintDocument loaded;
            long incomingPixels=0,incomingPaint=0;
            using (FileStream stream = File.OpenRead(path)) loaded = TexturePaintDocument.Load(stream, document.Identity, document.Property,
                delegate(int width,int height)
                {
                    EnsureDocumentBudget(width,height,false);incomingPixels+=(long)width*height*12;
                    if(WorkspaceBytes(true)+incomingPixels/12*8>WorkspacePixelBudget)throw new IOException("The linked saved textures exceed the painting memory limit. Save and close other texture edits before loading them.");
                    EnsureWorkspaceGrowth(incomingPixels+incomingPaint);
                },
                delegate(long paintBytes){incomingPaint=paintBytes;EnsureWorkspaceGrowth(incomingPixels+incomingPaint);});
            if (loaded.Width != document.Width || loaded.Height != document.Height) throw new IOException("The saved image size differs from the selected source texture.");
            TexturePaintSurface loadedOverlay=null;
            TexturePaintDocument preparedCompanion=null;
            Material material=null;
            if(loaded.Companion!=null || document.Companion!=null)
            {
                material=SourceMaterial();
                Texture overlay=material && material.HasProperty("_overtex1")?material.GetTexture("_overtex1"):null;
                TexturePaintDocument expected=loaded.Companion??document.Companion;
                if(!overlay||overlay.width!=expected.Width||overlay.height!=expected.Height)
                    throw new IOException("These layers use overtex1. Assign its matching texture and image size before adding them; your current edits have been kept.");
                if(document.Companion!=null && (overlay.width!=document.Companion.Width||overlay.height!=document.Companion.Height))
                    throw new IOException("The current overtex1 texture size has changed. Your current edits have been kept.");
                loadedOverlay=TexturePaintMaterialMapping.CreateOverlaySurface(target,slot,material,overlay.width,overlay.height);
                if(loadedOverlay==null)throw new IOException("The linked overtex1 mapping is unavailable. The current texture edits have been kept.");
                if(document.Companion==null)
                {
                    long overlayPixels=(long)overlay.width*overlay.height;
                    if(WorkspaceBytes(true)+(incomingPixels/12+overlayPixels)*8>WorkspacePixelBudget)
                        throw new IOException("These linked layers exceed the painting memory limit. Save and close another texture edit before adding them.");
                    EnsureWorkspaceGrowth(incomingPixels+incomingPaint+overlayPixels*12);
                    // Keep the currently assigned base; a saved file contributes
                    // layers only. Existing main layers receive empty partners.
                    preparedCompanion=new TexturePaintDocument(overlay.width,overlay.height,ReadPaintPixels(overlay),document.Identity,"_overtex1",true);
                    preparedCompanion.Layers.Clear();
                    foreach(var layer in document.Layers)
                        preparedCompanion.Layers.Add(layer.EmptyCompanion());
                    preparedCompanion.FillOriginalPartners();
                    preparedCompanion.ActiveLayer=document.ActiveLayer;
                }
            }
            int added=document.AddSavedLayers(loaded,preparedCompanion);
            RegisterDocumentBudget(document);rename=document.Active.Name;
            if(loadedOverlay!=null)
            {
                companionSurface=loadedOverlay;companionCache=null;
                companionStatus="Saved overtex1 layers are included. Paint overtex1 too controls new color strokes; saving and PNG export keep existing edits to both textures.";
            }
            // Invalidate private GPU/CPU previews, never the current document or
            // editing toggle. Undo can recover the import even if upload fails.
            DestroyTextures();document.DirtyAll();Upload();
            Message("Added "+added+" saved layer(s) above your current layers. Your base texture and existing work were kept."+
                (document.Companion!=null?" Linked overtex1 layers were added together.":"")+" Undo removes the added layers. Save texture edits to keep the combined result.");
        }
        private void FinishPngExport(string path, string summary, bool clean)
        {
            lastExport = path;
            browserNote = summary;
            // The PNGs are already on disk even if Windows cannot open the folder.
            try { OpenExportFolder(); }
            catch (Exception ex) { clean = false; browserNote += " File Explorer couldn't open the export folder. " + ex.Message; }
            Message(browserNote);
            if (clean) ShowSuccessToast("PNG export complete");
            else ClearSuccessToast();
        }

        private void OpenExportFolder()
        {
            string folder = Path.GetDirectoryName(lastExport);
            if (!Directory.Exists(folder)) throw new IOException("The export folder is no longer available.");
            OpenFolderInExplorer(folder);
        }

        private static void OpenFolderInExplorer(string folder)
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists) throw new DirectoryNotFoundException("Folder unavailable: " + directory.FullName);
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                { FileName = directory.FullName, UseShellExecute = true, Verb = "open" })) { }
        }
    }
}
