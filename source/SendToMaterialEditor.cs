using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static class MaterialEditorApi
        {
            internal static readonly Type SceneType = Type.GetType("KK_Plugins.MaterialEditor.SceneController, "+PaintGameTarget.ModPrefix+"MaterialEditor", false);
            internal static readonly MethodInfo ItemSet = SceneType == null ? null : SceneType.GetMethod("SetMaterialTexture", new[] { typeof(int), typeof(Material), typeof(string), typeof(byte[]) });
            internal static readonly MethodInfo ItemGet = SceneType == null ? null : SceneType.GetMethod("GetMaterialTexture", new[] { typeof(int), typeof(Material), typeof(string) });
            internal static readonly Type Controller=Type.GetType("KK_Plugins.MaterialEditor.MaterialEditorCharaController, "+PaintGameTarget.ModPrefix+"MaterialEditor",false);
            internal static readonly Type Kind=Controller==null?null:Controller.GetNestedType("ObjectType");
            internal static readonly MethodInfo Set=Kind==null?null:Controller.GetMethod("SetMaterialTexture",new[]{typeof(int),Kind,typeof(Material),typeof(string),typeof(byte[]),typeof(GameObject)});
            internal static readonly MethodInfo Get=Kind==null?null:Controller.GetMethod("GetMaterialTexture",new[]{typeof(int),Kind,typeof(Material),typeof(string),typeof(GameObject)});
            internal static readonly MethodInfo Rename=Kind==null?null:Controller.GetMethod("SetMaterialNameProperty",
                new[]{typeof(int),Kind,typeof(Renderer),typeof(Material),typeof(string),typeof(GameObject),typeof(bool)});
        }

        private sealed class SendMember
        {
            internal ProjectExportInventory.Row Image;
            internal NamedTexture Texture;
            internal string ReceiptKey;
            internal Texture DestinationTexture;
            internal TexturePaintDocument Document { get { return Image.Linked?Texture.Edit.Document.Companion:Texture.Edit.Document; } }
            internal long Revision;
        }

        private sealed class SendSlot
        {
            internal readonly List<SendMember> Members=new List<SendMember>();
            internal string Key,Property,Name;
            internal string OriginalName;
            internal Renderer RenameRenderer;
            internal int RenameSlot;
            internal int Slot;
            internal object Kind;
            internal GameObject Root;
            internal Material Material;
            internal Texture Existing;
            internal bool Applied;
            internal bool BodyMask; // By Claude (0.50.281): goes to Overlay Mods
            internal int Width,Height;
            internal byte[] MergedPixels;
        }

        private sealed class SendPlan
        {
            internal readonly SortedDictionary<string,SendSlot> Slots=new SortedDictionary<string,SendSlot>(StringComparer.Ordinal);
            internal int Replaced,Missing,Maker;
            internal int BodyMasksSkipped; // By Claude (0.50.281)
            internal bool WarnedAboutSkinLayers;
            internal string PaddingWarning;
            internal int Scope=2; // By Claude (0.44.0): 0 selected meshes / this mesh, 1 changed since sent, 2 all edited
            internal TextureProject Project;
            internal int Coordinate;
        }


        private bool HasMaterialEditorApi
        {
            get { return studioItem != null ? MaterialEditorApi.ItemSet != null && MaterialEditorApi.ItemGet != null :
                MaterialEditorApi.Set != null && MaterialEditorApi.Get != null; }
        }

        private Component sceneMaterialController;
        private Component SendController()
        {
            if (!HasMaterialEditorApi) return null;
            if (studioItem == null) return character ? character.GetComponent(MaterialEditorApi.Controller) : null;
            if (!sceneMaterialController) sceneMaterialController = UnityEngine.Object.FindObjectOfType(MaterialEditorApi.SceneType) as Component;
            return sceneMaterialController;
        }

        private SendPlan pendingMaterialEditorSend;

        // Unity can continue drawing the plugin after a modal button callback.
        // Do GPU texture imports between frames, after checking the project still owns the targets.
        private void TickMaterialEditorSend()
        {
            var requested=pendingMaterialEditorSend;
            if(requested==null)return;
            pendingMaterialEditorSend=null;
            if(active && ProjectOpen && requested.Project==activeProject && requested.Coordinate==projectUniform)
                RunProjectCommand(delegate { ApplyMaterialEditorSend(requested); });
        }

        private void ReviewMaterialEditorSend(int scope)
        {
            ClearSuccessToast();
            CheckProjectIdle();
            SyncPreviewEditsBeforeHandoff();
            var plan=PlanMaterialEditorSend(scope); // By Claude (0.44.0): the chosen textures only
            string skipped=SendSkipped(plan);
            if(plan.Slots.Count==0)throw new InvalidOperationException(scope==1?"No texture changed since it was last sent.":
                scope==3?"This garment has no painted textures to send.":
                scope==0?"The selected meshes have no painted textures to send.":"No painted textures on equipped items can be sent."+skipped);
            bool separateNames=false;
            foreach(var group in plan.Slots.Values)if(group.RenameRenderer){separateNames=true;break;}
            bool mainOnly;
            bool skinArtwork=SendUsesSkinLayers(plan,out mainOnly);
            plan.WarnedAboutSkinLayers=skinArtwork;
            string warning=skinArtwork
                ? "if this texture edit was done with the purpose of producing an Overlay or underlay texture, it is highly recommended that you Export these layers as a PNG instead, otherwise these changes will become bounded to the main texture\n\n"+
                    "Choose Export PNG → Layers only with just the layers you want visible.\n\n"+
                    (mainOnly?"":"For other material slots, the artwork becomes part of the destination texture for that slot.\n\n")
                : "";
            AskProject(skinArtwork?"Overlay and Underlay layers detected":"Send textures to Material Editor?",
                warning+"Send "+plan.Slots.Count+" material properties on equipped items. "+plan.Replaced+" already have a texture."+skipped+
                (SendsBodyMask(plan)?"\nThe body alpha mask goes to Overlay Mods, as this outfit's body mask, because Material Editor does not save it. It replaces a body mask already there.":"")+
                (separateNames?"\nMaterial Editor will save distinct names for the affected character meshes so their textures can be sent separately.":"")+
                "\nEditing will turn off. Save your card, outfit or Studio scene to keep the result.",
                skinArtwork?"Continue anyway":"Send textures",delegate{pendingMaterialEditorSend=plan;},null,null);
        }

        private static bool SendUsesSkinLayers(SendPlan plan, out bool mainOnly)
        {
            mainOnly = true;
            bool found = false;
            var documents = new Dictionary<TexturePaintDocument, bool>();
            foreach (var slot in plan.Slots.Values)
            foreach (var member in slot.Members)
            {
                var doc = member.Document;
                bool usesSkin;
                if (!documents.TryGetValue(doc, out usesSkin))
                {
                    usesSkin = doc.HasVisibleSkinArtwork();
                    documents.Add(doc, usesSkin);
                }
                if (!usesSkin) continue;
                found = true;
                if (slot.Property != "_MainTex") { mainOnly = false; return true; }
                break;
            }
            return found;
        }

        private static string SendSkipped(SendPlan plan)
        {
            return (plan.BodyMasksSkipped==0?"":" Skipping the body alpha mask: Material Editor does not save it, and Overlay Mods can't take it here. Export it as a PNG instead.")
                +(plan.Maker==0?"":" Skipping "+plan.Maker+" Maker clothing mask(s) without a matching editable material slot.")
                +(plan.Missing==0?"":" Skipping "+plan.Missing+" unavailable material slot(s).");
        }

        private bool IsMaterialEditorHandoff(TexturePaintDocument doc,Texture input,byte[] freshPixels)
        {
            if(!ProjectOpen || !input)return false;
            foreach(var record in namedTextures.Values)
            {
                var main=record.Edit.Document;
                if(main!=doc && main.Companion!=doc)continue;
                string receipt=TextureProjectStore.SentImage(activeProject,record.Info.Key+(main==doc?"":"/overtex1"));
                if(MatchesSentImage(receipt,doc,input,freshPixels))return true;
            }
            return false;
        }

        private SendPlan PlanAllMaterialEditorSends()
        {
            if(!ProjectOpen || !PaintRoot || (character && projectUniform!=character.fileStatus.coordinateType) || !SendController())
                throw new InvalidOperationException("Material Editor or the painting target is unavailable.");
            var plan=new SendPlan{Project=activeProject,Coordinate=projectUniform};
            Dictionary<string,List<CharacterSendMaterial>> characterMaterials=null;
            foreach(var image in ProjectExportRows())
            foreach(var source in image.Sources)
            {
                var record=namedTextures[source.Key];
                if(IsOverlayProperty(record.Info.Property))continue; // skin overlays go back with Send back, not Material Editor
                var doc=image.Linked?record.Edit.Document.Companion:record.Edit.Document;
                string receiptKey=source.Key+(image.Linked?"/overtex1":"");
                var piece=record.Edit.Renderer;
                var material=MultiOriginalMaterial(piece,record.Edit.Slot);
                string property=image.Linked?"_overtex1":record.Info.Property;
                bool assigned=material && material.HasProperty(property);
                Texture existing=assigned?AssignedPaintTexture(material,property):null;
                var watched=WatchedEntry(piece,record.Edit.Slot,record.Edit.Document);
                // Empty placeholder edits aren't images to send. A fully erased earlier
                // send still has to be eligible so it can put the base back.
                // By Claude (0.50.276): a reduced copy with nothing painted must not replace the large image.
                int existingWidth=0,existingHeight=0;
                if(existing)WorkingSize(existing,out existingWidth,out existingHeight);
                if(!doc.HasOwnLayerPaint && TextureProjectStore.SentImage(activeProject,receiptKey)==null &&
                    !(image.Edited && existing && (doc.Width!=existingWidth||doc.Height!=existingHeight)))continue;
                if(property==ClothingMaskProperty && !doc.Identity.StartsWith("Material Color mask|",StringComparison.Ordinal))
                {plan.Maker++;continue;}
                if(!assigned || (watched!=null && watched.SourceError!=null) || material.name.IndexOf("[CF temporary paint preview]",StringComparison.OrdinalIgnoreCase)>=0)
                {plan.Missing++;continue;}
                var owner=ProjectOwner(piece);
                if(owner==null || owner.Slot!=record.Info.ItemSlot){plan.Missing++;continue;}
                string kind;
                int itemSlot=owner.Slot;
                GameObject root=owner.Root.gameObject;
                if(studioItem != null){kind="Studio item";itemSlot=studioItem.itemInfo.dicKey;}
                else if(owner.Accessory)kind="Accessory";
                else if(owner.Character && itemSlot>=0)kind="Hair";
                else if(owner.Character){kind="Character";itemSlot=0;root=character.gameObject;}
                else
                {
                    kind="Clothing";itemSlot=EquippedClothingSlot(piece);
                    root=itemSlot>=0 && itemSlot<character.objClothes.Length?character.objClothes[itemSlot]:null;
                }
                if(!root || !piece.transform.IsChildOf(root.transform)){plan.Missing++;continue;}
                // Material Editor uses its formatted name (not a renderer or a submesh index).
                string name=FormattedSendMaterial(material.name);
                string originalName=null;
                // By Claude (0.50.281): user report "o_body_a slot 1 shows a different texture".
                bool bodyMask=kind=="Character" && piece==character.rendBody && BodyMaskOverlay.KeptOutOfMaterialEditor(property,name);
                if(bodyMask && !BodyMaskOverlay.Accepts(name)){plan.BodyMasksSkipped++;continue;}
                if(kind=="Character" && !bodyMask)
                {
                    if(characterMaterials==null)characterMaterials=CharacterSendMaterials(root);
                    if(NeedsCharacterSendName(characterMaterials,name,material))
                    {
                        originalName=name;
                        name=CharacterSendName(root,piece,record.Edit.Slot,name);
                    }
                }
                string key=SendSlotKey(bodyMask?"Body mask":kind,itemSlot,property,name);
                SendSlot destination;
                if(!plan.Slots.TryGetValue(key,out destination))
                {
                    destination=new SendSlot{Key=key,Property=property,Name=name,Slot=itemSlot,Kind=studioItem != null ? null : Enum.Parse(MaterialEditorApi.Kind,kind),
                        Root=root,Material=material,Existing=existing,OriginalName=originalName,BodyMask=bodyMask,
                        RenameRenderer=originalName==null?null:piece,RenameSlot=record.Edit.Slot};
                    plan.Slots.Add(key,destination);
                    if(existing)plan.Replaced++;
                }
                destination.Members.Add(new SendMember{Image=image,Texture=record,ReceiptKey=receiptKey,Revision=doc.GpuRevision,DestinationTexture=existing});
            }
            return plan;
        }

        private static string FormattedSendMaterial(string material)
        { return material.Replace("(Instance)","").Replace(" Instance","").Trim(); }

        private static string SendSlotKey(string kind,int itemSlot,string property,string formattedMaterial)
        { return kind+"|"+itemSlot+"|"+property+"|"+formattedMaterial; }

        private void CheckSendScopes(SendPlan plan)
        {
            Dictionary<string,List<CharacterSendMaterial>> characterMaterials=null;
            foreach(var group in plan.Slots.Values)
            {
                // A Character record is applied to the whole character hierarchy, including
                // garments. Refuse an ambiguous body material rather than writing into an item.
                if (studioItem != null)
                {
                    foreach (var r in group.Root.GetComponentsInChildren<Renderer>(true))
                        if (!OwnsPaintTransform(r.transform))
                            foreach (var m in r.sharedMaterials)
                                if (m && m.HasProperty(group.Property) && FormattedSendMaterial(m.name) == group.Name)
                                    throw new InvalidOperationException("A child Studio object also uses " + group.Name + ". Unparent it before sending, or export this texture.");
                    continue;
                }
                if(group.Root!=character.gameObject || group.BodyMask)continue; // Overlay Mods fills only the body's own material
                if(group.RenameRenderer)
                {
                    if(characterMaterials==null)characterMaterials=CharacterSendMaterials(group.Root);
                    CheckCharacterSendName(group,characterMaterials);
                    continue;
                }
                foreach(var renderer in group.Root.GetComponentsInChildren<Renderer>(true))
                {
                    foreach(var material in renderer.sharedMaterials)
                    {
                        if(!material || !material.HasProperty(group.Property) || FormattedSendMaterial(material.name)!=group.Name)continue;
                        var owner=ProjectOwner(renderer);
                        if(owner==null || !owner.Character || owner.Slot>=0)
                            throw new InvalidOperationException("Material Editor also finds the character material "+group.Name+
                                " on another equipped item. Give the materials distinct names or export the textures separately.");
                    }
                }
            }
        }

        private static bool SameSendPlan(SendPlan old,SendPlan next)
        {
            if(old.Project!=next.Project || old.Coordinate!=next.Coordinate || old.Maker!=next.Maker || old.Missing!=next.Missing ||
               old.Slots.Count!=next.Slots.Count || old.Replaced!=next.Replaced)return false;
            foreach(var pair in old.Slots)
            {
                SendSlot changed;
                if(!next.Slots.TryGetValue(pair.Key,out changed) || pair.Value.Root!=changed.Root ||
                   pair.Value.Existing!=changed.Existing || pair.Value.Members.Count!=changed.Members.Count)return false;
                for(int i=0;i<changed.Members.Count;i++)
                    if(pair.Value.Members[i].Texture!=changed.Members[i].Texture || pair.Value.Members[i].Revision!=changed.Members[i].Revision ||
                       pair.Value.Members[i].DestinationTexture!=changed.Members[i].DestinationTexture)return false;
            }
            return true;
        }

        private static bool NeedsUvMerge(SendSlot slot,Func<ProjectExportInventory.Row,string> digest)
        {
            var first=slot.Members[0].Image;
            var seen=new HashSet<ProjectExportInventory.Row>{first};
            string baseline=null;
            foreach(var member in slot.Members)
            {
                if(!seen.Add(member.Image))continue;
                if(baseline==null)baseline=digest(first);
                if(baseline!=digest(member.Image))return true;
            }
            return false;
        }

        private static byte[] AtSendSize(SendMember member,byte[] pixels,int width,int height)
        {
            var doc=member.Document;
            var tex=member.DestinationTexture;
            return SharedSendImage.Resize(pixels,doc.Width,doc.Height,width,height,
                tex && tex.filterMode==FilterMode.Point,!tex || tex.wrapMode==TextureWrapMode.Repeat);
        }

        private void PrepareSharedSends(SendPlan plan)
        {
            long staged=0;
            var digests=new Dictionary<ProjectExportInventory.Row,string>();
            foreach(var group in plan.Slots.Values)
            {
                if(!NeedsUvMerge(group,delegate(ProjectExportInventory.Row row){
                    string hash;
                    if(!digests.TryGetValue(row,out hash))
                    {
                        int w,h;string note;
                        var pixels=ProjectExportPixels(row,out w,out h,out note);
                        if(!string.IsNullOrEmpty(note)) plan.PaddingWarning=note;
                        digests.Add(row,hash=SentFingerprint(w,h,pixels));
                    }
                    return hash;
                }))continue;
                foreach(var member in group.Members)
                {
                    group.Width=Math.Max(group.Width,member.Document.Width);
                    group.Height=Math.Max(group.Height,member.Document.Height);
                }
                // Keep merged pixels only until the batch is applied. Validate every
                // group's UVs before the first Material Editor setter runs.
                EnsureWorkspaceGrowth(staged+26L*group.Width*group.Height);
                var first=group.Members[0];
                var background=first.DestinationTexture
                    ? ReadPaintPixels(first.DestinationTexture,group.Width,group.Height)
                    : AtSendSize(first,first.Document.Original,group.Width,group.Height);
                var merged=new SharedSendImage(group.Width,group.Height,background,group.Property=="_MainTex");
                ProjectExportInventory.Row previous=null;
                byte[] finished=null;
                foreach(var member in group.Members)
                {
                    if(member.Image!=previous)
                    {
                        int w,h;string note;
                        finished=ProjectExportPixels(member.Image,out w,out h,out note);
                        if(!string.IsNullOrEmpty(note)) plan.PaddingWarning=note;
                        previous=member.Image;
                    }
                    var pixels=AtSendSize(member,finished,group.Width,group.Height);
                    System.Collections.BitArray centers;
                    var uv=SendCoverage(member,group.Property,group.Width,group.Height,out centers);
                    string label=member.Texture.Info.Mesh+" (slot "+(member.Texture.Edit.Slot+1)+")";
                    try { merged.Add(pixels,uv,label,centers); }
                    catch(InvalidOperationException ex)
                    {
                        throw new InvalidOperationException("Could not send "+member.Image.Label+" on "+member.Image.Garment+
                            " ("+group.Name+"). "+ex.Message);
                    }
                }
                PreserveOtherSendSlots(group,merged);
                group.MergedPixels=merged.Pixels;
                staged+=group.MergedPixels.LongLength;
            }
        }

        private void ApplyMaterialEditorSend(SendPlan reviewed)
        {
            ClearSuccessToast();
            CheckProjectIdle();
            SyncPreviewEditsBeforeHandoff();
            StopEditing();
            var plan=PlanMaterialEditorSend(reviewed.Scope);
            if(!SameSendPlan(reviewed,plan))throw new InvalidOperationException("The equipped targets or textures changed. Review the send again.");
            var controller=SendController();
            int sent=0;
            bool preflight=true;
            Texture2D scratch=null;
            try
            {
                CheckSendScopes(plan);
                PrepareSharedSends(plan);
                preflight=false;
                foreach(var group in plan.Slots.Values)
                {
                    string note=null;
                    byte[] png=group.MergedPixels==null?EncodeProjectPng(group.Members[0].Image,ref scratch,out note):
                        EncodeProjectPixels(group.MergedPixels,group.Width,group.Height,group.Members[0].Image.Label,ref scratch);
                    if(!string.IsNullOrEmpty(note)) plan.PaddingWarning=note;
                    group.MergedPixels=null;
                    string prop=group.Property.Substring(1);
                    // Fetch the current real material again. Material Editor may instantiate
                    // materials on the renderer when applying an earlier property.
                    var edit=group.Members[0].Texture.Edit;
                    var material=MultiOriginalMaterial(edit.Renderer,edit.Slot);
                    if(!material || !material.HasProperty(group.Property) || material.name.Contains("[CF temporary paint preview]"))
                        throw new IOException("The destination material is no longer available.");
                    material=ApplyCharacterSendName(controller,group,material);
                    var arguments=new object[]{group.Slot,group.Kind,material,prop,group.Root};
                    byte[] readback=MaterialEditorImageTransfer.AssignAndVerify(scratch,delegate {
                        if(group.BodyMask)return SendBodyMask(group,scratch);
                        if (studioItem != null)
                        {
                            MaterialEditorApi.ItemSet.Invoke(controller, new object[] { group.Slot, material, prop, png });
                            return MaterialEditorApi.ItemGet.Invoke(controller, new object[] { group.Slot, material, prop }) as Texture;
                        }
                        MaterialEditorApi.Set.Invoke(controller,new object[]{group.Slot,group.Kind,material,prop,png,group.Root});
                        return MaterialEditorApi.Get.Invoke(controller,arguments) as Texture;
                    },delegate(Texture applied) {
                        foreach(var m in group.Members)
                            CheckSentDestination(m,group,applied,scratch);
                    },ReadPaintPixels);
                    group.Applied=true;
                    string stamp=SentFingerprint(scratch.width,scratch.height,readback);
                    foreach(var m in group.Members){TextureProjectStore.RememberSend(plan.Project,m.ReceiptKey,stamp);NoteMaterialEditorSent(m);} // By Claude (0.44.0): status per texture
                    sent++;
                }
            }
            catch(Exception error)
            {
                if(error is TargetInvocationException && error.InnerException!=null)error=error.InnerException;
                if(preflight)throw new IOException(error.Message+" Nothing was sent.",error);
                throw new IOException("Verified "+sent+" of "+plan.Slots.Count+" material properties. "+error.Message+" The remaining edits are still in your project.",error);
            }
            finally
            {
                if(scratch)UnityEngine.Object.Destroy(scratch);
                try { RebindSentTargets(plan);TextureProjectStore.FlushSends(plan.Project); }
                finally { ResetPaintSourceWatch(); }
            }
            browserNote="Sent "+sent+" material properties to Material Editor."+BodyMaskSentNote(plan)+SendSkipped(plan)+
                (plan.PaddingWarning==null?"":" Edge padding skipped. "+plan.PaddingWarning)+
                " Save your character card, outfit or Studio scene to keep these textures.";
            Message(browserNote);
            if(sent>0 && sent==plan.Slots.Count && plan.Missing==0 && plan.Maker==0 && plan.PaddingWarning==null && !reviewed.WarnedAboutSkinLayers)
                ShowSuccessToast("Sent to Material Editor");
        }

        private void CheckSentDestination(SendMember member,SendSlot send,Texture applied,Texture2D expected)
        {
            var entry=member.Texture.Edit;
            var live=entry.Renderer.sharedMaterials;
            var material=entry.Slot<live.Length ? live[entry.Slot] : null;
            Texture assigned=material && material.HasProperty(send.Property) ? material.GetTexture(send.Property) : null;
            bool packedNormal=send.Property=="_NormalMap" && material && material.shader && material.shader.name=="Shader Forge/main_opaque";
            string place=entry.Renderer.name+" slot "+(entry.Slot+1);
            CheckSentTexture(send,place,assigned,applied,expected,packedNormal);
            if(packedNormal)
            {
                var block=new MaterialPropertyBlock();
                entry.Renderer.GetPropertyBlock(block);
                var overrideTexture=block.isEmpty ? null : block.GetTexture(send.Property);
                if(overrideTexture && overrideTexture!=assigned)
                    CheckSentTexture(send,place+" (renderer override)",overrideTexture,applied,expected,true);
            }
        }

        private static void CheckSentTexture(SendSlot send,string place,Texture shown,Texture applied,Texture2D expected,bool packedNormal)
        {
            if(shown==applied)return;
            if(shown && shown.width==expected.width && shown.height==expected.height &&
                MaterialEditorImageTransfer.RendererPixelsMatch(expected.GetRawTextureData(),ReadPaintPixels(shown),packedNormal))
                return;
            string detail=shown ? "a different texture ("+shown.name+", "+shown.width+" × "+shown.height+")" : "no texture";
            throw new IOException("Material Editor recorded "+send.Name+" / "+send.Property.Substring(1)+" but "+place+" shows "+detail+" instead of the sent texture.");
        }

        private void RebindSentTargets(SendPlan plan)
        {
            foreach(var group in plan.Slots.Values)
            foreach(var member in group.Members)
            {
                bool main = group.Property=="_MainTex";
                if(!group.Applied || (!main && !group.BodyMask && group.Property!=HairGlossProperty))continue;
                var entry=member.Texture.Edit;
                if(!entry.Renderer)continue;
                Material mat=MultiOriginalMaterial(entry.Renderer,entry.Slot);
                var tex=AssignedPaintTexture(mat,group.Property);
                string key=MultiDocumentKey(entry.Renderer,entry.Slot,group.Property);
                MultiPaintAlias alias;
                if(multiAliases.TryGetValue(key,out alias))
                {
                    alias.Source=tex;
                    if(main)alias.Entry.MainSource=tex;
                }
                if(main)
                {
                    entry.MainSource=tex;
                    DocumentEntry open;
                    if(documents.TryGetValue(key,out open))open.MainSource=tex;
                }
                var multi=FindMultiTarget(entry.Renderer,entry.Slot);
                if(multi!=null && multi.Property==group.Property){multi.Original=mat;multi.Source=tex;}
            }
        }
    }
}
