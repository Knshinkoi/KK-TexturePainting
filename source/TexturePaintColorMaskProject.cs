using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static bool SameSavedMaskPayload(TextureProjectEntry first,TextureProjectEntry second)
        {
            return first.Property==ClothingMaskProperty && second.Property==ClothingMaskProperty &&
                first.Payload!=Guid.Empty && first.Payload==second.Payload &&
                !string.IsNullOrEmpty(first.SharedGroup) && first.SharedGroup==second.SharedGroup;
        }

        private bool SavedMaskAlias(TextureProjectEntry info,Renderer piece,Material material,ClothingColorMaskBinding mask,NamedTexture other)
        {
            if (!SameSavedMaskPayload(info,other.Info) || !other.Edit.Renderer ||
                (piece==other.Edit.Renderer && info.Slot==other.Info.Slot)) return false;
            var sibling=other.Edit.Renderer;
            var siblingMaterial=MultiOriginalMaterial(sibling,other.Info.Slot);
            var siblingMask=MultiMaskBinding(sibling,other.Info.Slot,siblingMaterial);
            return RecordMatchesMask(other,siblingMask) && SameMultiMaskOwner(mask,piece,material,siblingMask,sibling,siblingMaterial);
        }

        private static bool RecordMatchesMask(NamedTexture record,ClothingColorMaskBinding mask)
        {
            return mask!=null && mask.CanEdit && record.Info.Property==ClothingMaskProperty &&
                mask.EditIdentity==(record.MaskEditIdentity ?? record.Edit.Document.Identity);
        }

        private bool CurrentMaskForDocument(TexturePaintDocument doc,Renderer piece,int index,ClothingColorMaskBinding mask)
        {
            if(mask==null || !mask.CanEdit) return false;
            foreach(var record in namedTextures.Values)
                if(record.Edit.Document==doc && record.Edit.Renderer==piece && record.Info.Slot==index)
                    return RecordMatchesMask(record,mask);
            return mask.EditIdentity==doc.Identity;
        }

        private bool OtherEquippedMaskSlot(NamedTexture other,TexturePaintDocument doc,Renderer piece,int index)
        {
            var sibling=other.Edit.Renderer;
            return other.Info.Property==ClothingMaskProperty && other.Edit.Document==doc && sibling &&
                (sibling!=piece || other.Info.Slot!=index) && OwnsPaintTransform(sibling.transform);
        }

        private bool HasOtherLiveMaskSlot(TexturePaintDocument doc,Renderer piece,int index)
        {
            foreach(var other in namedTextures.Values) if(OtherEquippedMaskSlot(other,doc,piece,index)) return true;
            return false;
        }

        private bool MaskAliasesDiverged(TexturePaintDocument doc,Renderer piece,int index,Material material,ClothingColorMaskBinding mask)
        {
            foreach(var other in namedTextures.Values)
            {
                if(!OtherEquippedMaskSlot(other,doc,piece,index)) continue;
                var sibling=other.Edit.Renderer;
                var siblingMaterial=MultiOriginalMaterial(sibling,other.Info.Slot);
                var siblingMask=MultiMaskBinding(sibling,other.Info.Slot,siblingMaterial);
                if(!RecordMatchesMask(other,siblingMask) ||
                    !SameMultiMaskOwner(mask,piece,material,siblingMask,sibling,siblingMaterial)) return true;
            }
            return false;
        }
    }
}
