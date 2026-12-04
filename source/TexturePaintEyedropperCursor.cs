using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void DrawTextureToolCursor(Rect window, bool surfaceHit)
        {
            Event e = Event.current;
            if (disposed || !active || e == null || e.type != EventType.Repaint ||
                pickingScreenColor || picker.IsOpen || HasPendingConfirmation || inputSuspended ||
                TextureTextFocused() || (GUIUtility.hotControl != 0 && GUIUtility.hotControl != paintHotControl)) return;
            inputWindow = window;
            if (PointerOverPaintUi(e.mousePosition)) return;
            if (AltKey.Held)
            {
                ToolCursorBadge.Draw(e.mousePosition, ToolCursorKind.Camera, !Camera.main);
                return;
            }
            // Before a target is chosen there is no editing context to advertise.
            if (document == null || !target) return;
            bool blocked = !enabled || !CanEditTarget || surface == null ||
                !textureGeometryReady || (Busy && !gesture) || !Camera.main;
            int percentage = -1;
            ToolCursorKind kind;
            if (tool == 3)
            {
                kind = ToolCursorKind.Eyedropper;
                blocked |= startRoutine == null && eyedropperScreenColorOnly;
            }
            else if (tool == 2)
            {
                // A held rectangle keeps the modifiers captured at mouse-down.
                bool remove = brushBoxPress != null ? brushBoxPress.Remove : selectionBoxActive ? selectionRemove : e.shift;
                bool add = brushBoxPress != null ? brushBoxPress.Add : selectionBoxActive ? selectionAdd : e.control;
                kind = remove ? ToolCursorKind.SelectRemove : add ? ToolCursorKind.SelectAdd : ToolCursorKind.Select;
                // By Claude (0.43.18): Brush selection shows plus while painting the area, minus while erasing it.
                if (selectionMethod == 0 && !SelectingBrushBox)
                    kind = (brushBoxPress != null ? remove : BrushSelectionErases(e.shift)) ? ToolCursorKind.SelectRemove : ToolCursorKind.SelectAdd;
                else if (PickingSelectionColor)
                {
                    // By Claude (0.50.56, audit #16): in multi-mesh painting the click acts on the checked
                    // mesh under the pointer (PickMultiSelectionColor), so the +/- reads that mesh's texture
                    // and UV mapping too, not the texture shown in 2D.
                    TexturePaintSurface owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
                    TexturePaintDocument ownerDoc = PaintAcrossCheckedMeshes ? (owner == null ? null : MultiDocumentFor(owner)) : document;
                    bool havePoint = surfaceHit && owner != null && ownerDoc != null;
                    Vector2 uv = havePoint ? Vector2.Scale(hover.UV, owner.Scale) + owner.Offset : Vector2.zero;
                    kind = ColorSelectionCursor(ownerDoc, uv, havePoint, owner != null && owner.Repeat, add, remove);
                }
                // Face and UV island selection can start a rectangle over empty space.
                blocked |= !SelectingFacesOrIslands && !SelectingBrushBox && !UsingFreehandBrushXray && !surfaceHit && !gesture;
            }
            else if (tool == NormalsTool) // By Claude (0.46.0)
            {
                kind = normalsPickArmed ? ToolCursorKind.Eyedropper : ToolCursorKind.Smooth; // By Claude (0.47.0): picking a direction
                blocked |= !surfaceHit && !normalsStroke && !normalsGizmoDrag;
                // By Claude (0.49.1): a move icon over the sphere's centre dot or the arrow tip; held while dragging.
                if (normalsGizmoDrag) { kind = spherizeRotateRing >= 0 ? ToolCursorKind.Rotate : ToolCursorKind.DragHeld; blocked = false; }
                else if (!normalsStroke && !normalsPickArmed)
                {
                    int handle = NormalsHandleUnder(Camera.main, e.mousePosition); // By Claude (0.50.0): rotate icon over the rings
                    if (handle != 0) { kind = handle == 2 ? ToolCursorKind.Rotate : ToolCursorKind.Move; blocked = false; }
                }
            }
            else
            {
                kind = PaintActionCursor(out percentage);
                blocked |= (!surfaceHit && !gesture && !DragPainting) || (!PaintAcrossCheckedMeshes && (document.Active.Locked || !document.Active.Visible));
                // By Claude (0.43.14): 3D painting is off on a stretched texture (single-mesh input stops there too).
                blocked |= !PaintAcrossCheckedMeshes && !gesture && TiledPaintTarget;
            }
            ToolCursorKind? reason = null;
            if (enabled && CanEditTarget && !gesture)
            {
                if (Busy) reason = ToolCursorKind.Processing;
                else if (tool == 0 || tool == 1 || tool == 4 || tool == 5)
                {
                    if ((!PaintAcrossCheckedMeshes && TiledPaintTarget) || (PaintAcrossCheckedMeshes && paintRayTiledBlocked))
                        reason = ToolCursorKind.TiledBlocked;
                    else reason = PaintLayerBlocker(PaintAcrossCheckedMeshes);
                }
            }
            if (reason.HasValue) { kind = reason.Value; blocked = false; percentage = -1; }
            else if (BakeDecisionPending && tool != 3 && tool != PathTool && !PickingReliefColor) blocked = true;
            ToolCursorBadge.Draw(e.mousePosition, kind, blocked, reason.HasValue || blocked ? null : ExtraStretchCursor(surfaceHit), percentage);
        }

        private void DrawCanvasToolBadge(Rect viewport,Rect image,Event e,int control)
        {
            if(e.type!=EventType.Repaint || picker.IsOpen ||
                HasPendingConfirmation || pickingScreenColor)return;
            Vector2 pointer = e.mousePosition;
            if (!viewport.Contains(pointer)) return;
            bool pan=inspectionPanControl==control && GUIUtility.hotControl==control;
            ToolCursorKind kind;
            bool blocked=false;
            int percentage=-1;
            if(pan)kind=ToolCursorKind.DragHeld;
            else if(MirrorPositioning)
            {
                if(GUIUtility.hotControl!=0 && GUIUtility.hotControl!=mirrorLineControl)return;
                kind=ToolCursorKind.MirrorPosition;blocked=!GUI.enabled;
            }
            else if(UvEditing)
            {
                if(!TryGetUvCursor(viewport,image,e,out kind))return;
            }
            else
            {
                if(makerFraming || !image.Contains(pointer) ||
                    (GUIUtility.hotControl!=0 && !canvasStroke))return;
                bool selecting=tool==2;
                if(selecting && selectionMethod==0 && !SelectingBrushBox)kind=BrushSelectionErases(e.shift)?ToolCursorKind.SelectRemove:ToolCursorKind.SelectAdd;
                else if(PickingSelectionColor)kind=ColorSelectionCursor(InspectionUv(pointer,image),true,false,e.control,e.shift);
                else if(selecting)
                {
                    bool remove=brushBoxPress!=null?brushBoxPress.Remove:canvasStroke&&canvasBox?canvasRemove:e.shift;
                    bool add=brushBoxPress!=null?brushBoxPress.Add:canvasStroke&&canvasBox?canvasCursorAdd:e.control;
                    kind=remove?ToolCursorKind.SelectRemove:add?ToolCursorKind.SelectAdd:ToolCursorKind.Select;
                }
                else kind=PaintActionCursor(out percentage);
                blocked=!canvasStroke && (!GUI.enabled || !enabled || !CanEditTarget || Busy || gesture ||
                    (tool==3 && (composing || document.HasDirty)) ||
                    (!selecting && tool!=3 && (document.Active.Locked || !document.Active.Visible)));
                ToolCursorKind? reason=null;
                if(!canvasStroke && enabled && CanEditTarget)
                {
                    if(Busy || (tool==3 && (composing || document.HasDirty)))reason=ToolCursorKind.Processing;
                    else if(!selecting && tool!=3)reason=PaintLayerBlocker(false);
                }
                if(reason.HasValue){kind=reason.Value;blocked=false;percentage=-1;}
                else if(BakeDecisionPending && tool!=3 && !PickingReliefColor)blocked=true;
            }
            Vector2 local=pointer-viewport.position;
            GUI.BeginGroup(viewport);
            try { ToolCursorBadge.Draw(local,kind,blocked,kind==ToolCursorKind.MirrorPosition?(ToolCursorKind?)ToolCursorKind.PaintDisabled:null,percentage); }
            finally { GUI.EndGroup(); }
        }
    }
}
