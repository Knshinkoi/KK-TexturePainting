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
                ToolCursorBadge.Draw(e.mousePosition, PointerSpace.ScreenBounds, ToolCursorKind.Camera, !Camera.main);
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
                kind = SelectAreaCursor(add, remove); // By Claude (0.50.287)
                // By Claude (0.43.18): Brush selection shows plus while painting the area, minus while erasing it.
                if (selectionMethod == 0 && !SelectingBrushBox)
                    kind = SelectAreaCursor(true, brushBoxPress != null ? remove : BrushSelectionErases(e.shift));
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
                kind = normalsPickArmed ? ToolCursorKind.Eyedropper : ToolCursorKind.NormalsBrush; // By Claude (0.47.0): picking a direction; 0.50.287: its own icon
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
                kind = PaintActionCursor(e.control, out percentage);
                blocked |= (!surfaceHit && !gesture && !DragPainting) || (!PaintAcrossCheckedMeshes && (document.Active.Locked || !document.Active.Visible));
                // By Claude (0.43.14): 3D painting is off on a stretched texture (single-mesh input stops there too).
                blocked |= !PaintAcrossCheckedMeshes && !gesture && TiledPaintTarget;
            }
            ToolCursorKind? reason = null;
            if (enabled && CanEditTarget && !gesture)
            {
                if (Busy) reason = ToolCursorKind.Processing;
                else if (StrokeTool && !SettingCloneSource(e)) // By Claude (0.50.278): Clone too
                {
                    if ((!PaintAcrossCheckedMeshes && TiledPaintTarget) || (PaintAcrossCheckedMeshes && paintRayTiledBlocked))
                        reason = ToolCursorKind.TiledBlocked;
                    else reason = PaintLayerBlocker(PaintAcrossCheckedMeshes);
                }
            }
            // By Claude (0.50.278): the click would be refused, so the icon says so.
            // By Claude (0.50.279): every other quiet refusal, and paint that would not be seen.
            PaintBlock quiet = default(PaintBlock);
            if (!reason.HasValue && !gesture && enabled && CanEditTarget && surface != null && textureGeometryReady && Camera.main && !normalsGizmoDrag &&
                (!BakeDecisionPending || tool == PathTool)) quiet = QuietRefusal(false, e.mousePosition, new Rect(), surfaceHit, e);
            if (quiet.Found && !quiet.Warning) { if (quiet.Outside) reason = ToolCursorKind.OutsideSelection; else blocked = true; }
            if (reason.HasValue) { kind = reason.Value; blocked = false; percentage = -1; }
            else if (BakeDecisionPending && tool != 3 && tool != PathTool && !PickingReliefColor) blocked = true;
            bool warn = quiet.Warning && !blocked && !reason.HasValue;
            ToolCursorKind? marker = reason.HasValue || blocked ? null : warn ? ToolCursorKind.Warning : ExtraStretchCursor(surfaceHit);
            ToolCursorBadge.Draw(e.mousePosition, PointerSpace.ScreenBounds, kind, blocked, marker, percentage);
            ShowBlockReason(modelBlock, e.mousePosition, new Rect(0, 0, Screen.width, Screen.height), (blocked || reason.HasValue || warn) && !gesture,
                false, surfaceHit, (int)kind | (blocked ? 128 : 0), quiet); // By Claude (0.50.278)
            if (!blocked && !reason.HasValue && !modelBlock.Shown && (surfaceHit || gesture) && ShowStrokeSide)
                DrawSideLabel(e.mousePosition,marker.HasValue,kind==ToolCursorKind.TargetVisibility && percentage>=0);
        }

        private void DrawCanvasToolBadge(Rect viewport,Rect image,Event e,int control)
        {
            if(e.type!=EventType.Repaint || picker.IsOpen ||
                HasPendingConfirmation || pickingScreenColor)return;
            Vector2 pointer = e.mousePosition;
            if (!viewport.Contains(pointer)) return;
            bool pan=inspectionPanControl==control && GUIUtility.hotControl==control;
            ToolCursorKind kind;
            bool blocked=false, explain=false;
            PaintBlock quiet=default(PaintBlock); // By Claude (0.50.279)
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
                if(selecting && selectionMethod==0 && !SelectingBrushBox)kind=SelectAreaCursor(true,BrushSelectionErases(e.shift)); // By Claude (0.50.287)
                else if(PickingSelectionColor)kind=ColorSelectionCursor(InspectionUv(pointer,image),true,false,e.control,e.shift);
                else if(selecting)
                {
                    bool remove=brushBoxPress!=null?brushBoxPress.Remove:canvasStroke&&canvasBox?canvasRemove:e.shift;
                    bool add=brushBoxPress!=null?brushBoxPress.Add:canvasStroke&&canvasBox?canvasCursorAdd:e.control;
                    kind=SelectAreaCursor(add,remove);
                }
                else kind=PaintActionCursor(e.control,out percentage);
                blocked=!canvasStroke && (!GUI.enabled || !enabled || !CanEditTarget || Busy || gesture ||
                    (tool==3 && (composing || document.HasDirty)) ||
                    (!selecting && tool!=3 && (LayerLocked(document) || !document.Active.Visible)) ||
                    TargetHidden); // By Claude (0.50.278): the last one
                ToolCursorKind? reason=null;
                if(!canvasStroke && enabled && CanEditTarget)
                {
                    if(Busy || (tool==3 && (composing || document.HasDirty)))reason=ToolCursorKind.Processing;
                    else if(!selecting && tool!=3)reason=PaintLayerBlocker(false);
                }
                if(!reason.HasValue && !canvasStroke && !gesture && GUI.enabled && enabled && CanEditTarget && surface!=null && textureGeometryReady && !BakeDecisionPending)
                    quiet=QuietRefusal(true,pointer,image,true,e);
                if(quiet.Found && !quiet.Warning){if(quiet.Outside)reason=ToolCursorKind.OutsideSelection;else blocked=true;}
                if(reason.HasValue){kind=reason.Value;blocked=false;percentage=-1;}
                else if(BakeDecisionPending && tool!=3 && !PickingReliefColor)blocked=true;
                explain=GUI.enabled && !canvasStroke && (blocked || reason.HasValue || quiet.Warning);
            }
            Vector2 local=pointer-viewport.position;
            GUI.BeginGroup(viewport);
            try
            {
                ToolCursorBadge.Draw(local,new Rect(0,0,viewport.width,viewport.height),kind,blocked,kind==ToolCursorKind.MirrorPosition?(ToolCursorKind?)ToolCursorKind.PaintDisabled:quiet.Warning && !blocked?(ToolCursorKind?)ToolCursorKind.Warning:null,percentage);
                ShowBlockReason(canvasBlock,local,new Rect(0,0,viewport.width,viewport.height),explain,true,true,(int)kind|(blocked?128:0),quiet); // By Claude (0.50.278)
            }
            finally { GUI.EndGroup(); }
        }
    }
}
