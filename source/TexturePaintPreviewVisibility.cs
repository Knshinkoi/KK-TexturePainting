using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Rect inspectionScrollBounds;
        private bool haveInspectionScrollBounds;
        private int inspectionVisibleFrame = -10;
        private Texture2D inspectionChecker;

        private void DrawInspectionChecker(Rect image,Rect viewport)
        {
            float left=Mathf.Max(0,image.xMin),top=Mathf.Max(0,image.yMin);
            float right=Mathf.Min(viewport.width,image.xMax),bottom=Mathf.Min(viewport.height,image.yMax);
            if(right<=left || bottom<=top)return;
            if(!inspectionChecker)
            {
                inspectionChecker=new Texture2D(2,2,TextureFormat.RGBA32,false,false);
                inspectionChecker.hideFlags=HideFlags.HideAndDontSave;
                inspectionChecker.name="CF transparency checker";
                inspectionChecker.wrapMode=TextureWrapMode.Repeat;
                inspectionChecker.filterMode=FilterMode.Point;
                var light=new Color32(190,190,190,255);
                var dark=new Color32(105,105,105,255);
                inspectionChecker.SetPixels32(new[]{dark,light,light,dark});
                inspectionChecker.Apply(false,true);
            }
            // The cells stay 16 GUI pixels across and anchored at the viewport
            // origin, even when zooming and panning across letterboxed images.
            Rect shown=Rect.MinMaxRect(left,top,right,bottom);
            GUI.DrawTextureWithTexCoords(shown,inspectionChecker,
                new Rect(left/32f,-bottom/32f,shown.width/32f,shown.height/32f),false);
        }

        internal void SetInspectionScrollBounds(Rect scrollView,ref Vector2 scroll)
        {
            if(scrollView.width <= 0 || scrollView.height <= 0) return;
            inspectionScrollBounds = InspectionScreenRect(scrollView);
            if(inspectionScrollBounds.width <= 0 || inspectionScrollBounds.height <= 0) return;
            haveInspectionScrollBounds = true;
            FinishInspectionAnchor(inspectionScrollBounds, inspectionScrollBounds.height / scrollView.height, ref scroll);
            if (draggingProjects)
            {
                Vector2 mouse=InspectionScreenPoint(Event.current.mousePosition); // By Claude (0.50.198)
                if (inspectionScrollBounds.Contains(mouse))
                {
                    float top=mouse.y-inspectionScrollBounds.yMin, bottom=inspectionScrollBounds.yMax-mouse.y;
                    float direction=Mathf.Clamp01(1f-bottom/36f)-Mathf.Clamp01(1f-top/36f);
                    scroll.y=Mathf.Max(0f,scroll.y+direction*480f*Mathf.Min(Time.unscaledDeltaTime,.05f));
                }
            }
        }

        private static Rect InspectionScreenRect(Rect local)
        {
            Vector2 top = InspectionScreenPoint(new Vector2(local.xMin, local.yMin));
            Vector2 bottom = InspectionScreenPoint(new Vector2(local.xMax, local.yMax));
            return Rect.MinMaxRect(top.x, top.y, bottom.x, bottom.y);
        }

        // By Claude (0.50.198): where a point of the main window really is on screen. Unity 5.6's
        // GUIToScreenPoint adds the window and scroll offsets after the window's scale, so with the
        // window at, say, 92% every hover rectangle sat a little below and right of its row, and a
        // row lit the model only where the two overlapped. Convert without the scale, then apply it.
        private static Vector2 InspectionScreenPoint(Vector2 local)
        {
            Matrix4x4 scale = GUI.matrix;
            if (scale.isIdentity) return GUIUtility.GUIToScreenPoint(local);
            try
            {
                GUI.matrix = Matrix4x4.identity;
                return scale.MultiplyPoint3x4(GUIUtility.GUIToScreenPoint(local));
            }
            finally { GUI.matrix = scale; }
        }

        // Layout rectangles may be placeholders. Observe the actual image on
        // Repaint and allow for Update running before the next OnGUI repaint.
        private bool ObserveInspectionImage(Rect viewport)
        {
            Rect screen = InspectionScreenRect(viewport);
            bool visible = screen.Overlaps(new Rect(0, 0, Screen.width, Screen.height))
                && (!haveInspectionScrollBounds || screen.Overlaps(inspectionScrollBounds));
            inspectionVisibleFrame = visible ? Time.frameCount : -10;
            return visible;
        }

        private bool InspectorOnScreen
        {
            get { return active && targetSection && showInspect && Time.frameCount-inspectionVisibleFrame<=1; }
        }

        private bool CanDeferCpuImage
        {
            get
            {
                // Linked/multi and special transparency/recolour previews have
                // other texture consumers. Keep their existing update path.
                if(!paintedTexture || document == null || MultiMeshPainting ||
                   document.Companion != null || mainTransparency || mode == 1 || mode == ClothingMaskMode)
                    return false;
                if(GpuPreviewCurrent(gpuMain))return true;
                if(InspectorOnScreen)return false;
                if(!active || !enabled || !previewEnabled || originalShown) return true;
                return false;
            }
        }

        private bool CpuPresentationDue
        {
            get { return (cpuBackingNeedsSync || textureUploadPending) && !CanDeferCpuImage; }
        }
    }
}
