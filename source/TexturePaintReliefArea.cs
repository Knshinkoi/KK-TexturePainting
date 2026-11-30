using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool reliefColor, reliefConnected = true, reliefPicking, reliefShowArea, reliefSourceChosen;
        private int reliefSeed = -1, reliefTolerance = 10;
        private TexturePaintDocument reliefAreaDoc;
        private TexturePaintLayer reliefAreaLayer;
        private Texture2D reliefOverlay;
        private ulong reliefOverlayKey;
        private bool reliefOverlayCached;
        private float reliefOverlayDue;

        private bool ReliefPanelActive { get { return active && InProjectWork && bakeOpen && bakeEffect == BakeReliefTile; } }
        private bool PickingReliefColor { get { return reliefPicking && ReliefPanelActive && !IsNormalTarget && !reliefSelection && reliefColor &&
            document == reliefAreaDoc && document != null && document.Active == reliefAreaLayer; } }

        private void BeginReliefEffect()
        {
            reliefAreaDoc=null; reliefAreaLayer=null; reliefSeed=-1; reliefPicking=false;
            SetReliefAreaContext();
            ResetReliefOverlay();
        }

        private void EndReliefEffect()
        {
            reliefWaitingForTarget=null;
            reliefPicking=false; reliefSeed=-1; reliefAreaDoc=null; reliefAreaLayer=null;
            ResetReliefOverlay();
        }

        private void SetReliefAreaContext()
        {
            if(document==null || (reliefAreaDoc==document && reliefAreaLayer==document.Active))return;
            bool newTexture=reliefAreaDoc!=document;
            reliefAreaDoc=document; reliefAreaLayer=document.Active; reliefSeed=-1; reliefPicking=false;
            if(newTexture){reliefSourceChosen=false; reliefSelection=IsNormalTarget || (UseCheckedRelief() ? AnyGroupedReliefSelection() : HasViewedEffectSelection());}
            ResetReliefOverlay();
        }

        private void DrawReliefOverlayToggle()
        {
            reliefShowArea=GUILayout.Toggle(reliefShowArea,new GUIContent("Show affected area","Highlight the shape on the displayed texture and on meshes that share it. Preview relief to see the bevel on every included normal map."));
        }

        private void DrawReliefSourceOptions(UiTheme theme)
        {
            SetReliefAreaContext();
            if(!reliefSourceChosen)reliefSelection=IsNormalTarget || (UseCheckedRelief() ? AnyGroupedReliefSelection() : HasViewedEffectSelection());
            bool before=GUI.enabled;
            GUILayout.BeginHorizontal();
            if(GUILayout.Button(new GUIContent("Current selection","Raise or sink the edge of your selection. You can use this on an empty layer."),
                reliefSelection?theme.BakeSettingOn:theme.BakeSetting)){reliefSelection=true;reliefSourceChosen=true;} // By Claude (0.50.94): Bake effects setting style
            GUI.enabled=before && !IsNormalTarget;
            if(GUILayout.Button(new GUIContent("Painted colors on layer",IsNormalTarget?"Open the texture with your painted artwork first. You can send its relief to this normal map.":"Use paint on this layer as the shape. Choose all the paint or sample one of its colors."),
                !reliefSelection?theme.BakeSettingOn:theme.BakeSetting)){reliefSelection=false;reliefSourceChosen=true;}
            GUI.enabled=before; GUILayout.EndHorizontal();
            if(reliefSelection){reliefPicking=false;return;}
            bool pickColor=GUILayout.Toolbar(reliefColor?1:0,new[]{
                new GUIContent("All painted pixels","Use every painted color on this layer as one shape. Empty areas stay flat."),
                new GUIContent("Match a painted color","Click a color already on this layer to choose where relief goes. For example, raise a green emblem and leave white lettering flat.") },theme.BakeSetting)==1;
            if(pickColor && !reliefColor && reliefSeed<0)reliefPicking=true;
            reliefColor=pickColor;
            if(!reliefColor){reliefPicking=false;return;}
            if(GUILayout.Button(new GUIContent(reliefPicking?"Cancel color pick":reliefSeed>=0?"Pick another color…":"Pick color on model or in 2D…",
                reliefPicking?"Stop waiting for a color pick.":"Click here, then click the paint you want to match on the model or in the 2D view."),reliefPicking?theme.BakeSettingOn:theme.BakeSettingAction))reliefPicking=!reliefPicking; // By Claude (0.50.94): Bake effects setting style
            if(reliefPicking)GUILayout.Label("Click a painted pixel in the 2D view or on the model.",theme.MeshDetail);
            else if(reliefSeed>=0)
            {
                int color;
                if(LayerReliefBake.PaintedColor(document.Active,document.Width,reliefSeed,out color))
                    GUILayout.Label("Picked color  #"+color.ToString("X6"),theme.MeshDetail);
            }
            reliefTolerance=Mathf.RoundToInt(PaintSlider("Tolerance",reliefTolerance,0,100,"%","At zero, only the exact color matches. Increase this to include nearby shades.",theme,false));
            reliefConnected=GUILayout.Toolbar(reliefConnected?0:1,new[]{
                new GUIContent("Connected area","Use the patch of matching paint that touches the spot you clicked."),
                new GUIContent("All matching colors","Use every matching patch on this layer, even where the patches are separate.") },theme.BakeSetting)==0;
            if (UseCheckedRelief()) GUILayout.Label(reliefConnected ? "Connected area uses the patch you clicked on the displayed texture. Choose All matching colors to match the color across checked textures." : "Matches the picked color on each checked texture’s active layer.", theme.MeshDetail);
        }

        private void PickReliefColor(Vector2 uv, bool repeat)
        {
            float u=repeat?Mathf.Repeat(uv.x,1):Mathf.Clamp01(uv.x),v=repeat?Mathf.Repeat(uv.y,1):Mathf.Clamp01(uv.y);
            int x=Math.Min(document.Width-1,(int)(u*document.Width)), y=Math.Min(document.Height-1,(int)(v*document.Height));
            int pixel=y*document.Width+x,color;
            if(!LayerReliefBake.PaintedColor(document.Active,document.Width,pixel,out color))
            { Message("This pixel has no paint on the active layer. Click its painted artwork.");return; }
            reliefSeed=pixel;reliefPicking=false;ResetReliefOverlay();
        }

        private byte[] CaptureViewedEffectSelection()
        {
            if(!HasViewedEffectSelection()) throw new InvalidOperationException("Select an area on the texture shown in 2D first.");
            var mask=CaptureMask(document,MultiMeshPainting);
            return mask!=null && mask==document.ColorSelectionMask?(byte[])mask.Clone():mask;
        }

        private byte[] ReadReliefArea()
        {
            if(reliefSelection)return CaptureViewedEffectSelection();
            long size=(long)document.Width*document.Height;
            EnsureWorkspaceGrowth(size*(reliefColor && reliefConnected?6:1));
            return reliefColor?LayerReliefBake.ColorArea(document.Active,document.Width,document.Height,reliefSeed,reliefTolerance,reliefConnected)
                : LayerReliefBake.Coverage(document.Active,document.Width,document.Height);
        }

        private void ResetReliefOverlay()
        {
            if(reliefOverlay)UnityEngine.Object.Destroy(reliefOverlay);
            reliefOverlay=null;reliefOverlayCached=false;reliefOverlayDue=0;
        }

        private void TickReliefArea()
        {
            bool result=ReliefPreview && reliefSource!=null;
            if(!ReliefPanelActive || !reliefShowArea || document==null || (result && reliefSource.Mask==null))
            { if(reliefOverlayCached || reliefOverlay)ResetReliefOverlay(); return; }
            if(Busy || gesture || Time.realtimeSinceStartup<reliefOverlayDue)return;
            if(!result)SetReliefAreaContext();
            reliefOverlayDue=Time.realtimeSinceStartup+.18f;
            ulong key;
            int w,h;
            if(result)
            {
                key=unchecked((ulong)reliefSource.Mask.GetHashCode());w=reliefSource.Width;h=reliefSource.Height;
            }
            else
            {
                w=document.Width;h=document.Height;
                unchecked
                {
                    key=(ulong)document.GpuRevision*397UL+(uint)document.Active.GetHashCode();
                    key=key*397+(reliefSelection?1UL:0);
                    if(reliefSelection)
                    {
                        key=key*397+(uint)document.SelectionRevision;
                        key=key*397+(uint)document.ColorSelectionCount;
                        if(document.ColorSelectionMask!=null)key=key*397+(uint)document.ColorSelectionMask.GetHashCode();
                        if(PaintAcrossCheckedMeshes)
                        {
                            foreach(var item in multiTargets)if(item.Document==document && item.Surface!=null)
                                key=key*397+ReliefFacesKey(item.Surface);
                        }
                        else if(surface!=null)key=key*397+ReliefFacesKey(surface);
                    }
                    else if(reliefColor)key=(((key*397+(uint)reliefSeed)*397+(uint)reliefTolerance)*397+(reliefConnected?1UL:0))*397+1;
                }
            }
            if(reliefOverlayCached && key==reliefOverlayKey)return;
            ResetReliefOverlay();reliefOverlayDue=Time.realtimeSinceStartup+.18f;reliefOverlayKey=key;reliefOverlayCached=true;
            if(!result && (reliefSelection?!HasViewedEffectSelection():reliefColor && reliefSeed<0))return;
            try
            {
                EnsureWorkspaceGrowth((long)w*h*(result?8:reliefColor && reliefConnected?14:10));
                var mask=result?reliefSource.Mask:ReadReliefArea();
                if(mask==null)return;
                var pixels=ReliefOverlayPixels(mask);
                reliefOverlay=new Texture2D(w,h,TextureFormat.RGBA32,false) {hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Point,
                    wrapMode=surface!=null && surface.Repeat?TextureWrapMode.Repeat:TextureWrapMode.Clamp};
                reliefOverlay.SetPixels32(pixels);reliefOverlay.Apply(false,true);
            }
            catch(Exception error)
            {
                if(reliefOverlay)UnityEngine.Object.Destroy(reliefOverlay);
                reliefOverlay=null;Message("Affected area: "+error.Message);
            }
        }

        private static Color32[] ReliefOverlayPixels(byte[] mask)
        {
            var pixels=new Color32[mask.Length];
            for(int i=0;i<mask.Length;i++)
                if(mask[i]!=0) pixels[i]=new Color32(255,165,50,(byte)((mask[i]*125+127)/255));
            return pixels;
        }

        private ulong ReliefFacesKey(TexturePaintSurface s)
        {
            unchecked {return (((FormSelectionKey(s,document)*397+(uint)(s.UV==null?0:s.UV.GetHashCode()))*397+
                (uint)s.Scale.GetHashCode())*397+(uint)s.Offset.GetHashCode())*397+(s.Repeat?1UL:0); }
        }
    }
}
