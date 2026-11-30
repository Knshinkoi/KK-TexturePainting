using UnityEngine;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private struct WorkHoverHit
        {
            internal Renderer Renderer;
            internal WorkGarment Item;
            internal int Slot;
            internal Rect Bounds;
        }

        private WorkHoverHit workHover, nestedWorkHover;
        private bool insideWorkHoverList;
        private int workHoverFrame=-10;

        internal void BeginWorkHoverRepaint()
        {
            if(Event.current.type!=EventType.Repaint)return;
            workHover=nestedWorkHover=new WorkHoverHit();
            insideWorkHoverList=false;
            workHoverFrame=Time.frameCount;
        }

        private void WorkHoverBeginList()
        {
            if(Event.current.type!=EventType.Repaint)return;
            insideWorkHoverList=true;
            nestedWorkHover=new WorkHoverHit();
        }

        private void WorkHoverRow(Rect local,Renderer renderer,int materialSlot)
        {
            if(Event.current.type!=EventType.Repaint || projectHighlightUnavailable ||
               !local.Contains(Event.current.mousePosition) || !WorkMeshVisible(renderer))return;
            var hit=new WorkHoverHit{ Renderer=renderer,Slot=materialSlot,Bounds=InspectionScreenRect(local) };
            if(insideWorkHoverList)nestedWorkHover=hit;
            else workHover=hit;
        }

        private void WorkHoverItem(Rect local,WorkGarment item)
        {
            if(Event.current.type!=EventType.Repaint || projectHighlightUnavailable ||
               !local.Contains(Event.current.mousePosition))return;
            var hit=new WorkHoverHit{Item=item,Slot=-1,Bounds=InspectionScreenRect(local)};
            if(insideWorkHoverList)nestedWorkHover=hit;
            else workHover=hit;
        }

        // Finish a nested scroll list before drawing the next one. Rows scrolled
        // behind its header must never replace a genuine hit in another list.
        private void WorkHoverListClip(Rect viewport,bool meshList)
        {
            if(Event.current.type!=EventType.Repaint)return;
            insideWorkHoverList=false;
            if((!nestedWorkHover.Renderer && nestedWorkHover.Item==null) || (nestedWorkHover.Slot<0)!=meshList || !viewport.Contains(Event.current.mousePosition))return;
            var clip=InspectionScreenRect(viewport);
            var row=nestedWorkHover.Bounds;
            nestedWorkHover.Bounds=Rect.MinMaxRect(Mathf.Max(row.xMin,clip.xMin),Mathf.Max(row.yMin,clip.yMin),
                Mathf.Min(row.xMax,clip.xMax),Mathf.Min(row.yMax,clip.yMax));
            workHover=nestedWorkHover;
        }

        // By Claude (0.50.150): true when the last CollectWorkHover found a whole item (garment tile, Body,
        // Hair or Accessories row), which keeps the green light; a mesh or material row has its own color.
        internal bool WorkHoverWholeItem { get; private set; }

        internal void CollectWorkHover(Vector2 mouse,List<Renderer> result,out int slotIndex)
        {
            slotIndex=-1;
            WorkHoverWholeItem=false;
            if(!active || !InProjectWork || projectHighlightUnavailable || HasPendingConfirmation ||
                Time.frameCount-workHoverFrame>1 || !PaintRoot || !haveInspectionScrollBounds ||
                !inspectionScrollBounds.Contains(mouse) || !workHover.Bounds.Contains(mouse))return;
            if(workHover.Item!=null)
            {
                WorkHoverWholeItem=true;
                Renderer previous=null;
                foreach(var part in workHover.Item.Targets)
                {
                    var r=part.Renderer;
                    if(r!=previous && WorkMeshVisible(r) && OwnsPaintTransform(r.transform))result.Add(r);
                    previous=r;
                }
            }
            else
            {
                var r=workHover.Renderer;
                if(WorkMeshVisible(r) && OwnsPaintTransform(r.transform)){slotIndex=workHover.Slot;result.Add(r);}
            }
        }
    }
}
