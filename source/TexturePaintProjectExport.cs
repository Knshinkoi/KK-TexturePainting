using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // A checklist or pending confirmation must never keep a discarded document alive.
        private sealed class ProjectExportItem
        {
            internal string Key, Garment, Material, Label;
            internal bool Current;
            internal TextureProject Project;
        }
        private int loadedPngCount;
        private bool currentPngAvailable;
        private float nextExportCount, recheckEquippedAt;
        private long exportCountState;
        private TextureProject countedProject;
        private int LoadedExportCount { get { RefreshExportCount();return loadedPngCount; } }
        private bool HasCurrentExport { get { if(Empty2DViewMessage!=null)return false;RefreshExportCount();return currentPngAvailable; } }

        private void RefreshExportCount()
        {
            float now=Time.realtimeSinceStartup;
            if(countedProject==activeProject && now<nextExportCount)return;
            nextExportCount=now+.5f;
            // The Work UI repaints many times while painting. Rebuild inventory only
            // after meaningful changes; an occasional refresh catches external material swaps.
            long state=wardrobeFingerprint;
            unchecked
            {
                state=state*31+(target?target.GetInstanceID():0);
                state=state*31+slot;state=state*31+(document==null?0:document.GetHashCode());
                foreach(var item in namedTextures.Values)
                {
                    state=state*31+(item.Edit.Renderer?item.Edit.Renderer.GetInstanceID():0);
                    state=state*31+(item.Info.Payload!=Guid.Empty||NeedsNamedSave(item)?1:0);
                    state=state*31+(item.Edit.Document.Companion!=null?1:0);
                    state=state*31+(HasMeaningfulTextureEdit(item)?1:0);
                    state=state*31+(item.CleanupHidden?1:0);
                }
            }
            state^=TexturePaintDocument.ResolutionRevision;
            if(countedProject==activeProject && state==exportCountState && now<recheckEquippedAt)return;
            countedProject=activeProject;exportCountState=state;recheckEquippedAt=now+4f;
            loadedPngCount=0;currentPngAvailable=false;
            var rows=ProjectExportRows();
            projectSizes=PlanProjectSizes(rows,null);
            foreach(var row in rows)
            {
                if(row.Edited)loadedPngCount++;
                if(row.Current)currentPngAvailable=true;
            }
        }

        private List<ProjectExportInventory.Row> ProjectExportRows()
        {
            var entries=new List<ProjectExportInventory.Input>();
            if(ProjectOpen && PaintRoot && (studioItem != null || character.fileStatus.coordinateType==projectUniform))
                foreach(var record in namedTextures.Values)
                {
                    if(record.CleanupHidden || !EquippedForProjectExport(record.Edit.Renderer,record.Edit.Slot,record.Info.ItemKey,record.Info.Material))continue;
                    var info=record.Info;
                    var doc=record.Edit.Document;
                    entries.Add(new ProjectExportInventory.Input{Key=info.Key,Garment=info.Garment,
                        Material=info.Material+" · Slot "+(info.Slot+1),Label=info.TextureLabel,Document=doc,
                        Companion=doc.Companion,Equipped=true,Edited=info.Payload!=Guid.Empty || NeedsNamedSave(record),
                        Current=doc==document && record.Edit.Renderer==target && record.Edit.Slot==slot});
                }
            return ProjectExportInventory.Build(entries);
        }

        private List<ProjectExportItem> ExportItems(bool currentOnly)
        {
            var result=new List<ProjectExportItem>();
            foreach(var row in ProjectExportRows())
                if(currentOnly?row.Current:row.Edited)
                    result.Add(new ProjectExportItem{Key=row.Key,Garment=row.Garment,Material=row.Material,
                        Label=row.Label,Current=row.Current,Project=activeProject});
            return result;
        }
        private List<ProjectExportItem> ListCurrentExports() {return Empty2DViewMessage==null?ExportItems(true):new List<ProjectExportItem>();}
        private List<ProjectExportItem> ListLoadedExports() {return ExportItems(false);}

        private List<ProjectExportInventory.Row> ResolveProjectExports(IList<ProjectExportItem> selection)
        {
            CheckProjectIdle();
            if(selection==null || selection.Count==0)throw new IOException("Choose at least one texture to export.");
            var byKey=new Dictionary<string,ProjectExportInventory.Row>();
            foreach(var row in ProjectExportRows())byKey.Add(row.Key,row);
            var rows=new List<ProjectExportInventory.Row>();
            foreach(var item in selection)
            {
                ProjectExportInventory.Row row;
                if(!ProjectOpen || item.Project!=activeProject || !byKey.TryGetValue(item.Key,out row))
                    throw new IOException("The equipped painting targets changed. Choose the textures to export again.");
                rows.Add(row);
                byKey.Remove(item.Key);
            }
            return rows;
        }

        private Dictionary<string,string> ProjectExportNames()
        {
            // Include missing garments' metadata so exporting a subset (or a partial
            // project) doesn't accidentally write to another texture's usual filename.
            var entries=new Dictionary<string,TextureProjectEntry>();
            foreach(var entry in activeProject.Entries)entries[entry.Key]=entry;
            foreach(var record in namedTextures.Values)entries[record.Info.Key]=record.Info;
            return ProjectExportFileNames.Build(entries.Values);
        }
        private void RequestProjectExport(IList<ProjectExportItem> chosen)
        {
            var selection=new List<ProjectExportItem>(chosen);
            var rows=ResolveProjectExports(selection);
            var projectNames=ProjectExportNames();var names=new List<string>();
            foreach(var row in rows)names.Add(projectNames[row.Key]);
            var plan=TextureProjectPngFiles.Plan(TextureProjectStore.EnsureExportFolder(activeProject),names);
            if(plan.CollisionCount==0){WriteProjectExports(selection,plan,false);return;}
            string files=plan.CollisionCount==1?"1 PNG already exists":plan.CollisionCount+" PNGs already exist";
            AskProject("Choose what to do with existing PNGs",files+" in this project's exports folder. Keep both adds (1), (2), and so on to the new copies.",
                "Keep both",delegate{WriteProjectExports(selection,plan,true);},
                "Replace existing PNGs",delegate{WriteProjectExports(selection,plan,false);});
        }
        private void WriteProjectExports(List<ProjectExportItem> selection,TextureProjectPngPlan plan,bool keepBoth)
        {
            var rows=ResolveProjectExports(selection);
            var notes=new List<string>();
            Texture2D scratch=null;
            string[] paths;
            try
            {
                paths=TextureProjectPngFiles.Write(plan,keepBoth,delegate(int i){
                    string note;
                    var png=EncodeProjectPng(rows[i],ref scratch,out note);
                    if(!string.IsNullOrEmpty(note))notes.Add(rows[i].Garment+" / "+rows[i].Label+" — "+note);
                    return png;
                });
            }
            finally {if(scratch)UnityEngine.Object.Destroy(scratch);}
            string summary="Exported "+paths.Length+(paths.Length==1?" PNG":" PNGs")+" to "+plan.Folder+".";
            if(notes.Count>0)summary+=" Edge padding skipped for "+notes.Count+(notes.Count==1?" image. ":" images. ")+notes[0];
            FinishPngExport(paths[0],summary,notes.Count==0);
        }

        private byte[] EncodeProjectPng(ProjectExportInventory.Row row,ref Texture2D scratch,out string note)
        {
            int width,height;
            var pixels=ProjectExportPixels(row,out width,out height,out note);
            return EncodeProjectPixels(pixels,width,height,row.Label,ref scratch);
        }

        private byte[] ProjectExportPixels(ProjectExportInventory.Row row,out int width,out int height,out string note)
        {
            note="";
            var record=namedTextures[row.Sources[0].Key];
            var exporting=row.Linked?record.Edit.Document.Companion:record.Edit.Document;
            if(exporting==null || exporting.InStroke)throw new IOException("Finish the current stroke before exporting.");
            EnsureWorkspaceGrowth((long)exporting.Width*exporting.Height*(exportPadding?18:12));
            // A non-current document may have pending composite work from before a target switch.
            // Compose without selecting it, changing its dirty flag or refreshing any mesh preview.
            exporting.RecomposeRegion(0,0,exporting.Width,exporting.Height);
            byte[] pixels=exporting.Composite;
            if(exportPadding)
            {
                if(row.Linked)note="overtex1 uses its own UV mapping.";
                else if(exporting.Property==ClothingMaskProperty && !exporting.Identity.StartsWith("Material Color mask|",StringComparison.Ordinal))note="Other clothing pieces can use the same color mask space.";
                else if(IsOverlayProperty(exporting.Property))
                {
                    // By Claude (0.41.6): skin overlays reuse the seam data prepared for their preview.
                    var seams=StoredOverlaySeams(exporting);
                    if(seams!=null)pixels=exporting.PaddedPixels(seams);
                    else note="Show this overlay in 2D view once to prepare its edge padding.";
                }
                else pixels=ProjectPaddedPixels(row,record,exporting,out note);
            }
            width=exporting.Width;height=exporting.Height;
            return pixels;
        }

        private static byte[] EncodeProjectPixels(byte[] pixels,int width,int height,string label,ref Texture2D scratch)
        {
            if(!scratch)
            {
                scratch=new Texture2D(width,height,TextureFormat.RGBA32,false,false);
                scratch.hideFlags=HideFlags.HideAndDontSave;
            }
            else if((scratch.width!=width||scratch.height!=height) && !scratch.Resize(width,height))
                throw new IOException("Could not resize the PNG export buffer.");
            scratch.LoadRawTextureData(pixels);scratch.Apply(false,false);
            byte[] png=scratch.EncodeToPNG();
            if(png==null || png.Length==0)throw new IOException("Unity could not encode "+label+".");
            return png;
        }
        private byte[] ProjectPaddedPixels(ProjectExportInventory.Row row,NamedTexture record,TexturePaintDocument doc,out string warning)
        {
            var users=new Dictionary<Renderer,Dictionary<int,Material>>();
            foreach(var member in row.Sources)
            {
                var user = namedTextures[member.Key];
                // For the current texture, use the same seam priority as its live preview.
                // The shared row's stable key and file name still come from its representative.
                if (!protectSameGarmentUvs && member.Current) record = user;
                var other = user.Edit;
                Dictionary<int,Material> slots;
                if(!users.TryGetValue(other.Renderer,out slots)){slots=new Dictionary<int,Material>();users.Add(other.Renderer,slots);}
                slots[other.Slot]=MultiOriginalMaterial(other.Renderer,other.Slot);
            }
            uint[] pairs=ProjectSeamPairs(record,doc,users.Count==1 && row.Sources.Count==1 ? null : users,out warning);
            return pairs.Length==0?doc.Composite:doc.PaddedPixels(pairs);
        }

        // By Claude (0.44.3): the padding map of a painted texture (export, Material Editor
        // sends and the live view of painted textures that aren't selected). Empty when it
        // can't be made; 'warning' then says why.
        private uint[] ProjectSeamPairs(NamedTexture record,TexturePaintDocument doc,Dictionary<Renderer,Dictionary<int,Material>> users,out string warning)
        {
            var edit = record.Edit;
            var material = MultiOriginalMaterial(edit.Renderer, edit.Slot);
            var layout = ProjectSeamLayout(edit.Renderer, edit.Slot, material, doc.Property, out warning);
            if (layout == null) return new uint[0];
            Func<Renderer,int,TexturePaintSurface> sharedLayout = null;
            if (users != null)
                sharedLayout = (renderer, materialSlot) =>
                {
                    string ignored;
                    return ProjectSeamLayout(renderer, materialSlot, users[renderer][materialSlot], doc.Property, out ignored);
                };
            string note;
            var options = SeamOptions;
            if (doc.Property == ClothingMaskProperty)
            {
                // A directly assigned mask uses its own material tiling and primary UVs.
                // Reserve the footprints of other users, including sibling clothing pieces.
                options.ProtectSameGarment = true;
                options.PadAll = false;
                options.OtherUvSets = true;
            }
            uint[] pairs = TexturePaintGpuSeams.BuildWithSharedLayouts(edit.Renderer, edit.Slot, material, doc.Property,
                doc.Width, doc.Height, layout, options, out note, users, MultiOriginalMaterial, sharedLayout);
            // By Claude (0.44.3): the note's wording changed in 0.44.2; the export warning checked the old words.
            if(note.StartsWith("Padding skipped",StringComparison.Ordinal))warning=note;
            return pairs;
        }

        private TexturePaintSurface ProjectSeamLayout(Renderer renderer, int materialSlot, Material material, string property,
            out string warning)
        {
            warning = "";
            var mesh = ClothingUvController.MeshForRenderer(renderer);
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, materialSlot);
            if (submesh < 0)
            { warning = "Material slot has no matching mesh faces."; return null; }
            if (!material || !material.HasProperty(property))
            { warning = "The material no longer has this texture property."; return null; }
            // The preview and export share the active UV mapping without needing a pose or hit test.
            int channel = PaintUvChannel(material, property, uvChannel);
            var uv = channel == 1 ? mesh.uv2 : mesh.uv;
            if (uv.Length != mesh.vertexCount || mesh.GetTopology(submesh) != MeshTopology.Triangles)
            { warning = "The selected UV set or triangle data is unavailable."; return null; }
            Texture texture = material.GetTexture(property);
            return new TexturePaintSurface { UV = uv, Triangles = mesh.GetTriangles(submesh), UvChannel = channel,
                Scale = material.GetTextureScale(property), Offset = material.GetTextureOffset(property),
                Repeat = !texture || texture.wrapMode == TextureWrapMode.Repeat };
        }
    }
}
