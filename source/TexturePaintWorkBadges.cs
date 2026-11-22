using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static bool WorkDocumentHasPaint(TexturePaintDocument doc)
        { return doc!=null && doc.HasLayerPaint; }

        private static bool WorkSavedHasPaint(TextureProjectEntry info)
        { return info.HasPaint==true; }

        private static bool WorkGarmentHasPaint(WorkGarment garment)
        {
            foreach(var row in garment.Textures)if(WorkDocumentHasPaint(row.Document))return true;
            return false;
        }

        private static bool WorkOtherItemHasPaint(OtherProjectItem item)
        {
            foreach(var row in item.Open)if(WorkDocumentHasPaint(row.Document))return true;
            foreach(var saved in item.SavedOnly)if(WorkSavedHasPaint(saved))return true;
            return false;
        }

        // A row can point to shared paint or to any material property. Refresh the
        // membership once per drawn frame, using each layer's coverage counter.
        private readonly HashSet<int> workPaintedMeshes=new HashSet<int>();
        private readonly HashSet<long> workPaintedSlots=new HashSet<long>();
        private int paintBadgeFrame=-1;

        private void RefreshWorkPaintBadges()
        {
            if(paintBadgeFrame==Time.frameCount)return;
            paintBadgeFrame=Time.frameCount;
            workPaintedMeshes.Clear(); workPaintedSlots.Clear();
            foreach(var garment in WorkGarments())CollectWorkPaintBadges(garment.Textures);
            CollectWorkPaintBadges(otherWorkTextures);
        }

        private void CollectWorkPaintBadges(List<WorkTexture> rows)
        {
            foreach(var row in rows)
            {
                if(!row.Equipped || !row.Renderer || !WorkDocumentHasPaint(row.Document))continue;
                int id=row.Renderer.GetInstanceID();
                workPaintedMeshes.Add(id);
                workPaintedSlots.Add(((long)id<<32)|(uint)row.Slot);
            }
        }

        private bool WorkMeshHasPaint(Renderer mesh)
        {
            RefreshWorkPaintBadges();
            return mesh && workPaintedMeshes.Contains(mesh.GetInstanceID());
        }

        private bool WorkSlotHasPaint(Renderer mesh,int slotIndex)
        {
            RefreshWorkPaintBadges();
            return mesh && workPaintedSlots.Contains(((long)mesh.GetInstanceID()<<32)|(uint)slotIndex);
        }

        private void DrawTargetPaintBadge(string property)
        {
            if(Event.current.type!=EventType.Repaint || !WorkSlotHasPaint(target,slot))return;
            foreach(var record in namedTextures.Values)
                if(record.Edit.Renderer==target && record.Edit.Slot==slot &&
                    string.Equals(record.Info.Property,property,System.StringComparison.OrdinalIgnoreCase) &&
                    WorkDocumentHasPaint(record.Edit.Document))
                {
                    DrawWorkPaintBadge(GUILayoutUtility.GetLastRect());
                    break;
                }
        }

        private static void DrawWorkPaintBadge(Rect rowRect)
        {
            if(Event.current.type==EventType.Repaint)
                ToolCursorBadge.DrawPaintIndicator(new Rect(rowRect.xMax-22f,rowRect.y+2f,19f,19f));
        }
    }
}
