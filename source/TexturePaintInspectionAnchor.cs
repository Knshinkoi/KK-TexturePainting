using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Keep the toolbar and canvas under the user's pointer after a target
        // switch. Heights come from IMGUI's real layout, including wrapped labels.
        private float inspectionTopSlack, inspectionBottomSlack, anchorY, anchorWidth, anchorScale;
        private int anchorFrame=-10, lastAnchorLayout=-10, settleRepaints;
        private bool previousAnchorVisible, previousAnchorMulti,previousPaintTransparency;
        private Rect anchorRect;
        private readonly System.WeakReference anchorProject=new System.WeakReference(null);
        private readonly System.WeakReference anchorDocument=new System.WeakReference(null);
        private Renderer anchorRenderer, anchorBrowsedMesh;
        private int anchorSlot;
        private string anchorEmpty, observedEmpty;

        private void ObserveInspectionAnchor(Rect heading,string empty)
        {
            if(heading.height<=0)return;
            anchorFrame=Time.frameCount;
            anchorRect=InspectionScreenRect(heading);
            observedEmpty=empty;
        }

        internal void DrawInspectionScrollEnd()
        {
            if(!InProjectWork)return;
            GUILayout.Space(inspectionBottomSlack+1);
            if(Event.current.type==EventType.Repaint)
                inspectionContentBottom=InspectionScreenRect(GUILayoutUtility.GetLastRect()).yMax;
        }
        private float inspectionContentBottom;

        internal void CancelInspectionAnchorForScroll()
        {
            var e=Event.current;
            if(e!=null && (e.rawType==EventType.ScrollWheel || e.rawType==EventType.MouseDrag))
                settleRepaints=0;
        }

        private void FinishInspectionAnchor(Rect viewport, float scale, ref Vector2 scroll)
        {
            // The rectangles are measured in screen pixels. Scroll and
            // GUILayout spacer heights are in the window's layout units.
            float width = viewport.width / scale, height = viewport.height / scale;
            bool sameWork=Time.frameCount-lastAnchorLayout<=1 && activeProject!=null && activeProject==anchorProject.Target &&
                Mathf.Abs(width-anchorWidth)<1f && Mathf.Abs(scale-anchorScale)<.001f;
            lastAnchorLayout=Time.frameCount;
            if(!InProjectWork || anchorFrame!=Time.frameCount || !showInspect || !targetSection)
            {
                previousAnchorVisible=false;
                settleRepaints=0;
                inspectionTopSlack=inspectionBottomSlack=0;
                return;
            }
            float relativeY=(anchorRect.yMin-viewport.yMin)/scale;
            bool changed=anchorDocument.Target!=document || anchorRenderer!=target || anchorSlot!=slot || previousPaintTransparency!=mainTransparency ||
                anchorBrowsedMesh!=browsedWorkMesh || previousAnchorMulti!=MultiMeshPainting || anchorEmpty!=observedEmpty;
            if(!sameWork)
            {
                settleRepaints=0;
                inspectionTopSlack=inspectionBottomSlack=0;
            }
            else if(previousAnchorVisible && changed)settleRepaints=3;
            if(settleRepaints>0)
            {
                float oldTop=inspectionTopSlack,oldScroll=scroll.y;
                KeepInspectionPosition(relativeY-anchorY,ref scroll.y,ref inspectionTopSlack);
                float contentEnd=(inspectionContentBottom-viewport.yMin)/scale-inspectionBottomSlack+
                    inspectionTopSlack-oldTop-(scroll.y-oldScroll);
                inspectionBottomSlack=Mathf.Max(0,height-contentEnd);
                settleRepaints--;
            }
            else anchorY=relativeY;
            anchorWidth=width;
            anchorScale=scale;
            if(anchorProject.Target!=activeProject)anchorProject.Target=activeProject;
            if(anchorDocument.Target!=document)anchorDocument.Target=document;
            anchorRenderer=target;anchorSlot=slot;previousPaintTransparency=mainTransparency;
            anchorBrowsedMesh=browsedWorkMesh;previousAnchorMulti=MultiMeshPainting;anchorEmpty=observedEmpty;
            previousAnchorVisible=relativeY<height && relativeY+(inspectionTall?512:256)+150>0;
        }

        internal static void KeepInspectionPosition(float delta,ref float scroll,ref float topSlack)
        {
            if(Mathf.Abs(delta)<.5f)return;
            // Use ordinary scrolling first when the content shrinks. At the top
            // edge, reserve the missing height. Consume that space on the way back.
            float previousSlack=topSlack;
            topSlack=Mathf.Max(0,topSlack-Mathf.Max(0,delta));
            float wanted=scroll+delta+(topSlack-previousSlack);
            scroll=Mathf.Max(0,wanted);
            topSlack+=Mathf.Max(0,-wanted);
        }
    }
}
