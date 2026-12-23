using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Presentation reads current tool/selection data only; never composes or
        // reads a GPU texture to decide what a cursor should display.
        // By Claude (0.50.287): Line, Curve, Spray, the shapes, Bucket and Clone have their own icons. 'control' is Ctrl held.
        private ToolCursorKind PaintActionCursor(bool control, out int percentage)
        {
            percentage = -1;
            if (tool == CloneTool) return WantsCloneSource(control) ? ToolCursorKind.CloneSource : ToolCursorKind.CloneStamp;
            if (tool == 1) return DrawModeCursor(drawMode, true);
            if (tool == 4) return ToolCursorKind.Smear;
            if (tool == 5) return ToolCursorKind.Blur; // By Claude (0.43.55)
            if (tool == PathTool) return ToolCursorKind.Path; // By Claude (0.43.62)
            if (tool == 3) return ToolCursorKind.Eyedropper;
            if (IsNormalTarget)
                return normalAction == 0 ? ToolCursorKind.RaiseRelief :
                    normalAction == 1 ? ToolCursorKind.RecessRelief :
                    normalAction == 2 ? ToolCursorKind.StrengthenDetail : ToolCursorKind.WeakenDetail;
            if (!UsesOriginalBrushColors && ((mode == 0 && mainTransparency) || (mode == 1 && !unlockAlphaColors)))
            {
                percentage = Mathf.RoundToInt(Mathf.Clamp01(mode == 0 ? paintColor.a : paintColor.r) * 100);
                return ToolCursorKind.TargetVisibility;
            }
            return tool == 0 ? DrawModeCursor(drawMode, false) : ToolCursorKind.Paint;
        }

        private static ToolCursorKind DrawModeCursor(DrawMode way, bool erase)
        {
            ToolCursorKind kind;
            switch (way)
            {
                case DrawMode.Line: kind = ToolCursorKind.PaintLine; break;
                case DrawMode.Curve: kind = ToolCursorKind.PaintCurve; break;
                case DrawMode.Spray: kind = ToolCursorKind.PaintSpray; break;
                case DrawMode.Rectangle: kind = ToolCursorKind.PaintRectangle; break;
                case DrawMode.Ellipse: kind = ToolCursorKind.PaintEllipse; break;
                case DrawMode.BrushShape: kind = ToolCursorKind.PaintBrushShape; break;
                case DrawMode.Bucket: kind = ToolCursorKind.PaintBucket; break;
                default: return erase ? ToolCursorKind.Eraser : ToolCursorKind.Paint;
            }
            return erase ? kind + (ToolCursorKind.EraseLine - ToolCursorKind.PaintLine) : kind;
        }

        // The icon of the way of selecting, with a plus or minus. Select by color has its own (ColorSelectionCursor).
        private ToolCursorKind SelectAreaCursor(bool add, bool remove)
        {
            ToolCursorKind kind = SelectingBrushBox ? ToolCursorKind.SelectBox : selectionMethod == 0 ? ToolCursorKind.SelectBrush :
                SelectingUvIslands ? ToolCursorKind.SelectIsland : ToolCursorKind.SelectFace;
            return remove ? kind + 2 : add ? kind + 1 : kind;
        }

        private ToolCursorKind ColorSelectionCursor(Vector2 uv, bool havePoint, bool repeat, bool add, bool remove)
        { return ColorSelectionCursor(document, uv, havePoint, repeat, add, remove); }

        // By Claude (0.50.56): 'doc' is the texture the click would change (multi-mesh: the mesh under the pointer).
        private static ToolCursorKind ColorSelectionCursor(TexturePaintDocument doc, Vector2 uv, bool havePoint, bool repeat, bool add, bool remove)
        {
            byte[] mask = doc == null ? null : doc.ColorSelectionMask;
            if (havePoint && mask != null && doc.Width > 0 && doc.Height > 0)
            {
                int at = ColorUvPixel(uv.y, doc.Height, repeat) * doc.Width + ColorUvPixel(uv.x, doc.Width, repeat);
                remove |= at >= 0 && at < mask.Length && mask[at] != 0;
            }
            return remove ? ToolCursorKind.SelectColorRemove : add ? ToolCursorKind.SelectColorAdd : ToolCursorKind.SelectColor;
        }

        private ToolCursorKind? PaintLayerBlocker(bool multiple)
        {
            if (multiple)
            {
                // BeginMultiStroke validates every visible checked layer, not
                // only the layer whose texture happens to be shown in 2D.
                foreach (var part in multiTargets)
                    if (part.Visible && part.Document != null && LayerLocked(part.Document))
                        return ToolCursorKind.LayerLocked;
                foreach (var part in multiTargets)
                    if (part.Visible && part.Document != null && !part.Document.Active.Visible)
                        return ToolCursorKind.LayerHidden;
                return null;
            }
            if (LayerLocked(document)) return ToolCursorKind.LayerLocked; // By Claude (0.50.278): or the layer of the mask being painted
            if (!document.Active.Visible) return ToolCursorKind.LayerHidden;
            return null;
        }

        private bool cursorUsesExtraStretching;
        private ToolCursorKind? ExtraStretchCursor(bool surfaceHit)
        {
            if (!surfaceHit || !wrapSurface || tool == 2 || tool == 3) return null;
            bool flexible = gesture || Busy
                ? imageWrapStrokeMode == TexturePaintWrapMode.FlexibleImage
                : cursorUsesExtraStretching;
            return flexible ? (ToolCursorKind?)ToolCursorKind.ExtraStretching : null;
        }
    }
}
