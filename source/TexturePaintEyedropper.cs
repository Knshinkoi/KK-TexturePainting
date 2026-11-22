using System;
using System.Collections;
using UnityEngine;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool pickingScreenColor;
        private Texture2D screenColorPixel;
        private int screenPickGeneration;
        private void RequestScreenColor(Vector2 point)
        {
            if(inputWindow.Contains(point)||ToolbarContains(point)||pickingScreenColor)return;
            if(startRoutine==null){Message("Screen color sampling is unavailable in this host.");return;}
            pickingScreenColor=true;startRoutine(ReadScreenColor(point,++screenPickGeneration));
        }
        private IEnumerator ReadScreenColor(Vector2 point,int generation)
        {
            // Wait one whole frame so the cursor/brush overlay has disappeared,
            // then read the finished game image rather than the source texture.
            yield return null;yield return new WaitForEndOfFrame();
            // A queued screen pick must not survive a tab/tool change and read
            // another tool's badge or assign a color into a different context.
            if(disposed||generation!=screenPickGeneration||!active||!enabled||tool!=3||!CanEditTarget)
            {pickingScreenColor=false;yield break;}
            RenderTexture previous=RenderTexture.active;
            try
            {
                if(!screenColorPixel){screenColorPixel=new Texture2D(1,1,TextureFormat.RGBA32,false,false);screenColorPixel.hideFlags=HideFlags.HideAndDontSave;}
                RenderTexture.active=null;
                int x=Mathf.Clamp(Mathf.FloorToInt(point.x),0,Screen.width-1),y=Mathf.Clamp(Screen.height-1-Mathf.FloorToInt(point.y),0,Screen.height-1);
                screenColorPixel.ReadPixels(new Rect(x,y,1,1),0,0,false);screenColorPixel.Apply(false,false);
                Color selected=screenColorPixel.GetPixel(0,0);selected.a=1;
                if(mode==1&&!unlockAlphaColors){float gray=selected.grayscale;selected=new Color(gray,gray,gray,gray);}
                else if(mode==0&&mainTransparency)selected.a=selected.grayscale;
                UsePickedColor(selected);
                Message("Picked the visible color from the game view, including its lighting.");
            }
            catch(Exception ex){Message("Screen color could not be sampled: "+ex.Message);}
            finally{RenderTexture.active=previous;pickingScreenColor=false;}
        }
        // By Claude (0.43.49): multi-mesh main-color strokes read the shared paint color
        // preference, not paintColor, so a picked color is stored there as well.
        private void UsePickedColor(Color selected)
        {
            paintColor=selected;
            ColorPreferences.Set(PaintColorPreferenceId,selected);
            if(PaintAcrossCheckedMeshes&&MultiPaintsMainColor)ColorPreferences.Set(SharedInkPreference,selected);
            UseBakeColor(selected); // By Claude (0.43.79): Bake effects color follows the Eyedropper
        }
        private void DisposeEyedropper()
        {
            screenPickGeneration++;pickingScreenColor=false;
            if(screenColorPixel)UnityEngine.Object.Destroy(screenColorPixel);screenColorPixel=null;
        }
    }
}
