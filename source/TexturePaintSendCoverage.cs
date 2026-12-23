using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class UntouchedSendSlot
        {
            internal Renderer Renderer;
            internal Material Material;
            internal int Slot;
        }

        private void PreserveOtherSendSlots(SendSlot group,SharedSendImage merged)
        {
            // ME updates every same-name material in its item root. Another
            // renderer (even an inactive outfit variant) can have its own base.
            // Collect references first, so we read each extra texture only once.
            var others=new Dictionary<Texture,List<UntouchedSendSlot>>();
            foreach(var renderer in group.Root.GetComponentsInChildren<Renderer>(true))
            {
                var materials=renderer.sharedMaterials;
                for(int slotIndex=0;slotIndex<materials.Length;slotIndex++)
                {
                    var mat=MultiOriginalMaterial(renderer,slotIndex);
                    if(!mat || !mat.HasProperty(group.Property) || FormattedSendMaterial(mat.name)!=group.Name)continue;
                    bool represented=false;
                    foreach(var member in group.Members)
                        if(member.Texture.Edit.Renderer==renderer && member.Texture.Edit.Slot==slotIndex){represented=true;break;}
                    if(represented)continue;
                    Texture image=AssignedPaintTexture(mat,group.Property);
                    if(image==group.Existing)continue;
                    if(!image)
                        throw new IOException(renderer.name+" (slot "+(slotIndex+1)+") also receives "+group.Name+" / "+group.Property+
                            " but has no image. Its shader's empty-slot appearance cannot be included in a shared image.");
                    List<UntouchedSendSlot> slots;
                    if(!others.TryGetValue(image,out slots))others.Add(image,slots=new List<UntouchedSendSlot>());
                    slots.Add(new UntouchedSendSlot{Renderer=renderer,Material=mat,Slot=slotIndex});
                }
            }

            foreach(var pair in others)
            {
                var image=pair.Key;
                int imageWidth,imageHeight;WorkingSize(image,out imageWidth,out imageHeight); // By Claude (0.50.276)
                var pixels=SharedSendImage.Resize(ReadPaintPixels(image,imageWidth,imageHeight),imageWidth,imageHeight,group.Width,group.Height,
                    image.filterMode==FilterMode.Point,image.wrapMode==TextureWrapMode.Repeat);
                foreach(var other in pair.Value)
                {
                    string label=other.Renderer.name+" (slot "+(other.Slot+1)+", unedited)";
                    try
                    {
                        BitArray centers;
                        var coverage=SendSlotCoverage(other.Renderer,other.Slot,other.Material,group.Property,group.Width,group.Height,out centers);
                        merged.Add(pixels,coverage,label,centers);
                    }
                    catch(Exception ex)
                    {
                        throw new IOException("Could not preserve "+label+" in "+group.Name+" / "+group.Property+". "+ex.Message,ex);
                    }
                }
            }
        }

        private BitArray SendCoverage(SendMember member,string property,int width,int height)
        {
            BitArray unused;
            return SendCoverage(member,property,width,height,out unused);
        }

        private BitArray SendCoverage(SendMember member,string property,int width,int height,out BitArray centers)
        {
            var edit=member.Texture.Edit;
            var renderer=edit.Renderer;
            var material=renderer?MultiOriginalMaterial(renderer,edit.Slot):null;
            try
            {
                return SendSlotCoverage(renderer,edit.Slot,material,property,width,height,out centers);
            }
            catch(Exception ex)
            {
                throw new IOException("Could not map "+member.Texture.Info.Mesh+" (slot "+(edit.Slot+1)+
                    ", "+property+") onto the shared texture. "+ex.Message,ex);
            }
        }

        private static BitArray SendSlotCoverage(Renderer renderer,int slot,Material material,string property,int width,int height,out BitArray centers)
        {
            if(!renderer || !material || !material.HasProperty(property))
                throw new IOException("The mesh or material property is no longer available.");
            // Read the live mesh, including the character's saved UV edits. Hidden
            // variants use the same data and do not need to be activated or posed.
            var mesh=ClothingUvController.MeshForRenderer(renderer);
            int submesh=PaintingMeshIdentity.SubmeshForMaterial(mesh,slot);
            if(submesh<0 || !mesh.isReadable || mesh.GetTopology(submesh)!=MeshTopology.Triangles)
                throw new IOException("This material slot needs readable triangle faces.");

            var texture=AssignedPaintTexture(material,property);
            var scale=material.GetTextureScale(property);
            var offset=material.GetTextureOffset(property);
            var indices=mesh.GetTriangles(submesh);
            Vector2[] uv;
            if(property=="_overtex1")
            {
                if(!texture || !material.HasProperty("_nip") || !material.HasProperty("_nipsize"))
                    throw new IOException("The mapping for this linked overlay is unavailable.");
                // Reuse the brush's subdivided UV1 mapping. Geometry positions
                // do not affect its warp, so this requires no BakeMesh or BVH.
                var recipe=TexturePaintMaterialMapping.MappingRecipe.Build(mesh.vertices,mesh.uv2,mesh.colors,indices,
                    material.GetFloat("_nip"),material.GetFloat("_nipsize"),
                    new Vector2(Math.Abs(scale.x)*width,Math.Abs(scale.y)*height));
                uv=recipe.UV;
                indices=recipe.Triangles;
            }
            else
            {
                // Direct material properties use mesh UV0. The 2D inspector's
                // current brush UV selector does not change the garment's shader.
                uv=mesh.uv;
                if(uv==null || uv.Length!=mesh.vertexCount)throw new IOException("Primary UVs are missing.");
            }
            if(indices.Length==0)throw new IOException("This material slot has no faces.");
            return SendUvCoverage.Build(width,height,uv,indices,scale,offset,
                texture?texture.wrapMode:TextureWrapMode.Repeat,texture?texture.filterMode:FilterMode.Bilinear,property=="_MainTex",out centers);
        }
    }
}
