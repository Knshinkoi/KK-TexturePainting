using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Vector2[] uvCursorPositions;
        private TextureUvIslands uvCursorIslands;
        private Vector2 uvCursorPointer, uvCursorScale, uvCursorOffset;
        private Rect uvCursorImage;
        private int uvCursorIsland, uvCursorVertex;
        private bool uvCursorLimited, uvCursorRepeat;

        // Presentation only: selection, mirror placement and navigation keep
        // their existing input owners and take priority over these transforms.
        private bool TryGetUvCursor(Rect viewport, Rect image, Event e, out ToolCursorKind kind)
        {
            kind = uvHandleTool == UvHandleTool.Rotate ? ToolCursorKind.Rotate :
                uvHandleTool == UvHandleTool.Scale ? ToolCursorKind.Scale : ToolCursorKind.Move;
            if (!UvEditing || !UvTargetCurrent() || e.type != EventType.Repaint ||
                !viewport.Contains(e.mousePosition) || picker.IsOpen || HasPendingConfirmation ||
                UvSpreadActive || (uvMirrorEnabled && uvPickPair))
                return false;
            if (uvMouseId != 0 && GUIUtility.hotControl == uvMouseId)
                return !uvBoxHeld;
            if (!GUI.enabled || e.alt || GUIUtility.hotControl != 0 || UvCornerContains(viewport,e.mousePosition))
                return false;
            if (uvSelected.Count != 0 && HitUvHandle(image,e.mousePosition))
                return true;
            if (e.control || e.shift || uvSelected.Count == 0 || !image.Contains(e.mousePosition) ||
                (uvHandleTool != UvHandleTool.Move && uvSelected.Count < 2))
                return false;
            // Never label blank-space or unselected-vertex selection as Move.
            // The hover picker must not change stacked-corner cycling state.
            int vertex = UvCursorVertex(e.mousePosition,image);
            return vertex >= 0 && uvSelected.Contains(vertex);
        }

        private int UvCursorVertex(Vector2 pointer, Rect image)
        {
            bool limited = uvIsland >= 0 && (uvFocus || uvSolo);
            if (uvCursorPositions != uvPositions || uvCursorIslands != uvIslands ||
                uvCursorPointer != pointer || uvCursorImage != image || uvCursorIsland != uvIsland ||
                uvCursorLimited != limited || uvCursorScale != uvScale || uvCursorOffset != uvOffset || uvCursorRepeat != uvRepeat)
            {
                // Stationary hover must not scan every UV on each repaint.
                // Edits replace uvPositions; changing the layout, view or active
                // island invalidates the cached nearest vertex automatically.
                uvCursorVertex = FindUvVertex(pointer,image,null);
                uvCursorPositions = uvPositions; uvCursorIslands = uvIslands;
                uvCursorPointer = pointer; uvCursorImage = image; uvCursorIsland = uvIsland;
                uvCursorLimited = limited; uvCursorScale = uvScale; uvCursorOffset = uvOffset; uvCursorRepeat = uvRepeat;
            }
            return uvCursorVertex;
        }
    }
}
