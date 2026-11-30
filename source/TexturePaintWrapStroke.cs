namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool allowExtraBrushStretching = false;
        private TexturePaintWrapMode InitialImageWrapMode
        { get { return allowExtraBrushStretching ? TexturePaintWrapMode.AutoImage : TexturePaintWrapMode.Legacy; } }
        private TexturePaintWrapMode imageWrapStrokeMode=TexturePaintWrapMode.Legacy;
        private bool wrapImpressionWarning;

        private void ResetWrapStrokeMode()
        {
            // Capture the option once: queued CPU/GPU impressions must finish
            // with the same mapping even after the mouse button is released.
            imageWrapStrokeMode=InitialImageWrapMode;
            wrapImpressionWarning=false;
        }
        private TexturePaintWrapMode ResolveWrapModeRequest(TextureBrushShape shape)
        { return shape==null?TexturePaintWrapMode.DistanceRound:imageWrapStrokeMode; }

        private TexturePaintWrapMode ResolveWrapPreviewMode()
        {
            // Pixel work can continue after mouse release. Do not reset the
            // stroke's choice until its next BeginStroke; preview outside a
            // running stroke is free to inspect the hovered surface again.
            if(brushShape==null&&UnityEngine.Mathf.Abs(brushAspect-1f)<.001f)
                return TexturePaintWrapMode.DistanceRound;
            return gesture||Busy?imageWrapStrokeMode:InitialImageWrapMode;
        }
        internal static bool WrapReceiverVisible(TexturePaintSurface geometry,int face,UnityEngine.Vector3 bary)
        {
            if(geometry.Restrict&&!geometry.SelectedFaces.Contains(geometry.SourceFaces==null?face:geometry.SourceFaces[face]))return false;
            PaintCutout cutout=geometry.Surface==null?null:geometry.Surface.Cutout;
            if(cutout==null)return true;
            int at=face*3;
            return cutout.IsVisible(geometry.Triangles[at],geometry.Triangles[at+1],geometry.Triangles[at+2],bary.y,bary.z);
        }
        private void RememberWrapMode(TexturePaintWrapPatch patch)
        {
            if(patch==null)return;
            if(imageWrapStrokeMode==TexturePaintWrapMode.AutoImage&&patch.Mode!=TexturePaintWrapMode.DistanceRound)
                imageWrapStrokeMode=patch.Mode;
            if(patch.FlexibleChartFailed&&!wrapImpressionWarning)
            {
                wrapImpressionWarning=true;
                Message("One or more brush impressions could not keep a continuous image on this surface and were skipped. Earlier paint is kept. Release and start a new stroke, or use a smaller brush.");
            }
        }
    }
}
