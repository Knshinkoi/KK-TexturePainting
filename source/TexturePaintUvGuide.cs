using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // Read-only UV guide, separated from the experimental image-layer branch.
    internal static class TexturePaintUvGuideMath
    {
        private static bool Finite(float value){return !float.IsNaN(value)&&!float.IsInfinity(value);}
        internal struct UvLine {internal Vector2 A,B;internal UvLine(Vector2 a,Vector2 b){A=a;B=b;}}
        private static bool Clip(float p,float q,ref float lo,ref float hi)
        {
            if(Math.Abs(p)<1e-10f)return q>=0;float r=q/p;
            if(p<0){if(r>hi)return false;lo=Math.Max(lo,r);}else{if(r<lo)return false;hi=Math.Min(hi,r);}return true;
        }
        internal static bool ClipLine(Vector2 a,Vector2 b,Rect area,out Vector2 start,out Vector2 end)
        {
            Vector2 d=b-a;float lo=0,hi=1;start=end=Vector2.zero;
            if(!Clip(-d.x,a.x-area.xMin,ref lo,ref hi)||!Clip(d.x,area.xMax-a.x,ref lo,ref hi)||!Clip(-d.y,a.y-area.yMin,ref lo,ref hi)||!Clip(d.y,area.yMax-a.y,ref lo,ref hi))return false;
            start=a+d*lo;end=a+d*hi;return true;
        }
        internal static UvLine[] BuildUvLines(Vector2[] uv,int[] triangles,Vector2 scale,Vector2 offset,bool repeat)
        {
            var lines=new List<UvLine>();var edges=new HashSet<ulong>();Rect tile=new Rect(0,0,1,1);
            for(int i=0;i+2<triangles.Length;i+=3)for(int k=0;k<3;k++)
            {
                int a=triangles[i+k],b=triangles[i+(k+1)%3];
                if(a<0||b<0||a>=uv.Length||b>=uv.Length||a==b)continue;
                ulong key=((ulong)(uint)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);if(!edges.Add(key))continue;
                Vector2 p=Vector2.Scale(uv[a],scale)+offset,q=Vector2.Scale(uv[b],scale)+offset;
                if(!Finite(p.x)||!Finite(p.y)||!Finite(q.x)||!Finite(q.y))continue;
                // Limit only pathological tiling; never silently freeze the UI.
                if(Math.Abs(p.x)>100000||Math.Abs(p.y)>100000||Math.Abs(q.x)>100000||Math.Abs(q.y)>100000)throw new InvalidOperationException("The UV tiling is too large to display.");
                int minX=repeat?(int)Math.Floor(Math.Min(p.x,q.x)):0,maxX=repeat?(int)Math.Floor(Math.Max(p.x,q.x)):0;
                int minY=repeat?(int)Math.Floor(Math.Min(p.y,q.y)):0,maxY=repeat?(int)Math.Floor(Math.Max(p.y,q.y)):0;
                // An edge exactly on a repeat boundary belongs to both sides
                // of the texture. Retain the 1.0 edge as well as its 0.0 copy.
                if(repeat&&Math.Min(p.x,q.x)==minX)minX--;
                if(repeat&&Math.Min(p.y,q.y)==minY)minY--;
                if((long)(maxX-minX+1)*(maxY-minY+1)>4096)throw new InvalidOperationException("The UV tiling is too large to display.");
                for(int y=minY;y<=maxY;y++)for(int x=minX;x<=maxX;x++)
                {
                    Vector2 shift=new Vector2(x,y),from,to;
                    if(ClipLine(p-shift,q-shift,tile,out from,out to)&&(from-to).sqrMagnitude>1e-12f)
                    {lines.Add(new UvLine(from,to));if(lines.Count>400000)throw new InvalidOperationException("This mesh has too many repeated UV edges to display at once.");}
                }
            }
            return lines.ToArray();
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool inspectionShowUvs;
        private bool uvShowChecker;
        private int uvCheckerSize = 64;
        private static readonly GUIContent UvCheckerOption = new GUIContent("UV checker on 3D",
            "Preview a square grid on the model. If the squares look stretched, a painted pattern will stretch there too.");
        private static readonly GUIContent UvCheckerGridSize = new GUIContent("Grid size",
            "Choose the width of one square in texture pixels. Use smaller squares to check fine details and larger ones to check the whole garment.");
        private Mesh inspectionUvMesh;
        private Vector2[] inspectionMappedUvs;
        private int inspectionUvSlot=-1,inspectionUvChannel=-1;
        private Vector2 inspectionUvScale,inspectionUvOffset;
        private bool inspectionUvRepeat,inspectionUvFailed;
        private TexturePaintUvGuideMath.UvLine[] inspectionUvLines;
        private RenderTexture inspectionUvTexture;
        private Material inspectionUvMaterial;
        private Rect inspectionUvLastView;
        private bool inspectionUvDirty=true;
        private string inspectionUvProblem="";

        private readonly HashSet<int> inspectionFaces=new HashSet<int>();
        private TexturePaintUvGuideMath.UvLine[] inspectionSelectedLines;
        private Color inspectionDrawEdges,inspectionDrawSelected,inspectionDrawOther;
        private bool inspectionDrawAll;
        private long InspectionUvCpuBytes()
        {return ((inspectionUvLines==null?0:inspectionUvLines.LongLength)+(inspectionSelectedLines==null?0:inspectionSelectedLines.LongLength)+(inspectionOtherLines==null?0:inspectionOtherLines.LongLength))*16;}
        private ulong InspectionUvGpuBytes()
        {return inspectionUvTexture?(ulong)inspectionUvTexture.width*(ulong)inspectionUvTexture.height*4:0;}
        private void ClearInspectionUvCaches()
        {
            inspectionFaces.Clear();inspectionSelectedLines=null;inspectionUvMesh=null;inspectionMappedUvs=null;inspectionUvLines=null;inspectionUvSlot=-1;inspectionUvChannel=-1;
            inspectionOtherLines=null;inspectionOtherSignature=null;
            inspectionUvFailed=false;inspectionUvProblem="";inspectionUvDirty=true;
            ReleaseInspectionGuide(); // By Claude (0.43.51): the 2D view guide is rebuilt when next shown
            if(inspectionUvTexture){inspectionUvTexture.Release();UnityEngine.Object.Destroy(inspectionUvTexture);inspectionUvTexture=null;}
            if(inspectionUvMaterial){UnityEngine.Object.Destroy(inspectionUvMaterial);inspectionUvMaterial=null;}
        }
        private enum CanvasPaintLimit { Everywhere, Inside, Outside }
        private CanvasPaintLimit canvasPaintLimit = CanvasPaintLimit.Everywhere;
        private bool canvasPaintLimitOpen;
        private Rect canvasPaintLimitMenu;
        private static readonly CanvasPaintLimit[] CanvasLimitOrder = {
            CanvasPaintLimit.Inside, CanvasPaintLimit.Outside, CanvasPaintLimit.Everywhere
        };
        private static readonly GUIContent[] CanvasLimitOptions = {
            new GUIContent("everywhere", "Paint anywhere in the 2D image, including between UV islands."),
            new GUIContent("Inside UV", "Paint inside the active UV islands and those of checked meshes sharing this texture. Selections and seam padding still apply."),
            new GUIContent("Outside UV", "Paint between UV islands. Protects filtered edges, repeated UVs, and pixels sampled at the image edge. Other known meshes sharing this texture are protected too.")
        };
        private static readonly GUIContent CanvasLimitLabel = new GUIContent("Paint limit",
            "Choose where to paint in the 2D view. Works even with Show UVs off. Painting on the model is unchanged.");
        private const float CanvasLimitRowHeight = 28f;

        private Rect CanvasLimitRow(int index)
        {
            return new Rect(canvasPaintLimitMenu.x + 3, canvasPaintLimitMenu.y + 3 + index * CanvasLimitRowHeight,
                canvasPaintLimitMenu.width - 6, CanvasLimitRowHeight - 2);
        }

        private void DrawCanvasPaintLimit(UiTheme theme)
        {
            GUILayout.Label(CanvasLimitLabel, GUILayout.ExpandWidth(false));
            GUILayout.Space(5);
            GUIContent selected = CanvasLimitOptions[(int)canvasPaintLimit];
            var title = new GUIContent(selected.text + (canvasPaintLimitOpen ? "   ▲" : "   ▼"), selected.tooltip);
            Rect button = GUILayoutUtility.GetRect(title, theme.SubTabSelected, GUILayout.Width(workChooserWidth < 620f ? 126f : 148f));
            if (ScaledWindowControls.Button(button, title, theme.SubTabSelected)) canvasPaintLimitOpen = !canvasPaintLimitOpen;
            if (!GUI.enabled) canvasPaintLimitOpen = false;
            if (!canvasPaintLimitOpen) return;

            Event e = Event.current;
            if (e.type == EventType.Layout) return;
            canvasPaintLimitMenu = new Rect(button.x, button.yMax + 2, button.width,
                CanvasLimitOrder.Length * CanvasLimitRowHeight + 4);
            // Handle clicks before the guide, mirror controls and canvas beneath the menu.
            if (e.rawType != EventType.MouseDown || button.Contains(e.mousePosition)) return;
            if (e.type == EventType.MouseDown)
            {
                HandleCanvasPaintLimitClick(e.mousePosition, e.button);
                e.Use();
            }
            else canvasPaintLimitOpen = false;
        }

        private void HandleCanvasPaintLimitClick(Vector2 position, int button)
        {
            canvasPaintLimitOpen = false;
            if (button != 0) return;
            for (int i = 0; i < CanvasLimitOrder.Length; i++)
            {
                if (!CanvasLimitRow(i).Contains(position)) continue;
                if (canvasPaintLimit != CanvasLimitOrder[i]) canvasLimitCache = null;
                canvasPaintLimit = CanvasLimitOrder[i];
                return;
            }
        }

        // Paint above the lower controls without moving the image or changing their control IDs.
        private void DrawCanvasPaintLimitMenu()
        {
            if (!canvasPaintLimitOpen || Event.current.type != EventType.Repaint) return;
            GUI.skin.box.Draw(canvasPaintLimitMenu, GUIContent.none, false, false, false, false);
            GUIStyle style = GUI.skin.button;
            for (int i = 0; i < CanvasLimitOrder.Length; i++)
            {
                CanvasPaintLimit option = CanvasLimitOrder[i];
                GUIContent label = CanvasLimitOptions[(int)option];
                bool selected = option == canvasPaintLimit;
                if (selected) label = new GUIContent("✓  " + label.text, label.tooltip);
                Rect row = CanvasLimitRow(i);
                bool hover = row.Contains(Event.current.mousePosition);
                if (!ScaledWindowText.TryDraw(row, label, style, hover, false, selected, false))
                    style.Draw(row, label, hover, false, selected, false);
                if (hover) UiExplanations.HintRect(row, label.tooltip, true);
            }
        }

        private void DrawInspectionUvOption(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            bool next=GUILayout.Toggle(inspectionShowUvs,new GUIContent("Show UVs",uvEditActive
                ? "Show the UV edges and vertices while editing. Close the UV editor to return to your previous Show UVs setting."
                : "Draw this material's mesh edges over 2D view to see where its faces sit in the image. Uses the active texture's UV layout, tiling and offset. On supported hair shaders it also shows the current Hair gloss shift. The guide follows preview zoom and pan. It does not change the mesh, painted layers or exported image."),GUILayout.ExpandWidth(false));
            if(next!=inspectionShowUvs){inspectionShowUvs=next;ClearInspectionUvCaches();}
            if (uvEditActive)
            {
                GUILayout.Space(12);
                bool previous = GUI.enabled;
                GUI.enabled = previous && uvPickIsland;
                bool overlaps = GUILayout.Toggle(uvShowOverlaps, uvPickIsland ? UvOverlapOption : UvOverlapNeedsIslands, GUILayout.ExpandWidth(false));
                GUI.enabled = previous;
                if (!uvPickIsland)
                    UiExplanations.HintRect(GUILayout.GetLastRect(), UvOverlapNeedsIslands.tooltip, true);
                if (uvPickIsland && uvShowOverlaps != overlaps)
                {
                    uvShowOverlaps = overlaps;
                    uvOverlayDirty = true;
                    if (!overlaps) ClearUvOverlapCheck();
                }
                GUILayout.Space(12);
                uvShowChecker = GUILayout.Toggle(uvShowChecker, UvCheckerOption, GUILayout.ExpandWidth(false));
            }
            bool wrapSharedUvs = workChooserWidth < 620f;
            if (!wrapSharedUvs)
            {
                GUILayout.Space(16);
                DrawOtherUvsOption();
            }
            GUILayout.FlexibleSpace();
            if (!uvEditActive)
            {
                bool previous = GUI.enabled;
                GUI.enabled = previous && !Busy && !gesture;
                DrawCanvasPaintLimit(theme);
                GUI.enabled = previous;
            }
            else canvasPaintLimitOpen = false;
            GUILayout.EndHorizontal();
            if (wrapSharedUvs) DrawOtherUvsOption();
            if (uvEditActive && uvShowChecker)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(UvCheckerGridSize, GUILayout.ExpandWidth(false));
                int step = Mathf.RoundToInt(Mathf.Log(uvCheckerSize, 2f));
                uvCheckerSize = 1 << Mathf.RoundToInt(GUILayout.HorizontalSlider(step, 2f, 9f, GUILayout.MinWidth(50)));
                GUILayout.Label(uvCheckerSize + " px", GUILayout.Width(52));
                GUILayout.EndHorizontal();
            }
        }
        private void EnsureInspectionUvLines()
        {
            if(!target||document==null)return;
            var skin=target as SkinnedMeshRenderer;var filter=target.GetComponent<MeshFilter>();Mesh mesh=skin?skin.sharedMesh:filter?filter.sharedMesh:null;
            Material material=SourceMaterial();if(!material)throw new InvalidOperationException("The selected material is no longer available.");
            Vector2 scale,offset;Texture texture;PaintTextureMapping(material,document.Property,out scale,out offset,out texture);
            bool repeat=!texture||texture.wrapMode==TextureWrapMode.Repeat;
            int guideChannel=PaintUvChannel(material,document.Property,uvChannel);
            Vector2[] mapped = textureGeometryReady && surface != null && surface.UvChannel == guideChannel &&
                UsesHairGlossShaderMapping(material,document.Property) ? surface.UV : null;
            if(mesh==inspectionUvMesh&&slot==inspectionUvSlot&&guideChannel==inspectionUvChannel&&mapped==inspectionMappedUvs&&scale==inspectionUvScale&&offset==inspectionUvOffset&&repeat==inspectionUvRepeat)return;
            inspectionUvMesh=mesh;inspectionUvSlot=slot;inspectionUvChannel=guideChannel;inspectionMappedUvs=mapped;inspectionUvScale=scale;inspectionUvOffset=offset;inspectionUvRepeat=repeat;inspectionUvDirty=true;inspectionUvProblem="";inspectionUvLines=null;
            inspectionSelectedLines=null;
            if(!mesh){inspectionUvProblem="The selected mesh is no longer available.";return;}
            int submesh=PaintingMeshIdentity.SubmeshForMaterial(mesh,slot);
            if(submesh<0){inspectionUvProblem="This material slot has no matching mesh faces for the UV guide.";return;}
            if(mesh.GetTopology(submesh)!=MeshTopology.Triangles){inspectionUvProblem="This material slot does not use triangular faces.";return;}
            Vector2[] uv=mapped ?? (guideChannel==1?mesh.uv2:mesh.uv);
            if(uv==null||uv.Length!=mesh.vertexCount){inspectionUvProblem="This mesh does not have the selected UV set.";return;}
            int[] triangles=mesh.GetTriangles(submesh);
            EnsureWorkspaceGrowth((long)uv.Length*8+(long)triangles.Length*16+32L*1024*1024);
            inspectionUvLines=TexturePaintUvGuideMath.BuildUvLines(uv,triangles,scale,offset,repeat);
        }
        private static void DrawGuideLines(TexturePaintUvGuideMath.UvLine[] lines,Rect view,Color color)
        {
            GL.Color(color);
            foreach(var line in lines)
            {
                Vector2 a,b;if(!TexturePaintUvGuideMath.ClipLine(line.A,line.B,view,out a,out b))continue;
                GL.Vertex3((a.x-view.x)/view.width,(a.y-view.y)/view.height,0);GL.Vertex3((b.x-view.x)/view.width,(b.y-view.y)/view.height,0);
            }
        }
        private void DrawInspectionUvs(Rect viewport,Rect image)
        {
            bool selecting=enabled && tool==2 && selectionMethod!=2 && surface!=null && !surface.MissingHairGlossUvs && !makerFraming;
            bool all=inspectionShowUvs || selecting&&SelectingFacesOrIslands&&alwaysShowEdges;
            bool selected=selecting && surface.SelectedFaces.Count!=0;
            if((!all && (!selected || selectedEdgeColor.a<=0f)) || inspectionUvFailed || Event.current.type!=EventType.Repaint)return;
            try
            {
                EnsureInspectionUvLines();if(inspectionUvLines==null)return;
                bool others=inspectionShowUvs && OtherUvsShown;
                if(others ? EnsureInspectionOtherLines() : inspectionOtherLines!=null){if(!others){inspectionOtherLines=null;inspectionOtherSignature=null;}inspectionUvDirty=true;}
                Color otherColor=ColorPreferences.Get("uv-edit-other-lines",DefaultOtherUvLines);
                if(others && otherColor!=inspectionDrawOther){inspectionDrawOther=otherColor;inspectionUvDirty=true;}
                Color baseColor=inspectionShowUvs ? ColorPreferences.Get("uv-edit-lines",new Color(.08f,.94f,1f,.85f)) : unselectedEdgeColor;
                if(inspectionDrawAll!=all || inspectionDrawEdges!=baseColor || inspectionDrawSelected!=selectedEdgeColor)
                { inspectionUvDirty=true;inspectionDrawAll=all;inspectionDrawEdges=baseColor;inspectionDrawSelected=selectedEdgeColor; }
                if(selected && (inspectionSelectedLines==null || !inspectionFaces.SetEquals(surface.SelectedFaces)))
                {
                    inspectionFaces.Clear();inspectionFaces.UnionWith(surface.SelectedFaces);
                    var indices=new List<int>();
                    foreach(int face in inspectionFaces)
                    {
                        int at=face*3;if(at<0||at+2>=surface.Triangles.Length)continue;
                        indices.Add(surface.Triangles[at]);indices.Add(surface.Triangles[at+1]);indices.Add(surface.Triangles[at+2]);
                    }
                    inspectionSelectedLines=TexturePaintUvGuideMath.BuildUvLines(surface.UV,indices.ToArray(),surface.Scale,surface.Offset,surface.Repeat);
                    inspectionUvDirty=true;
                }
                if(!selected && inspectionSelectedLines!=null){inspectionSelectedLines=null;inspectionFaces.Clear();inspectionUvDirty=true;}
                Rect view=new Rect((viewport.x-image.x)/image.width,1f-(viewport.yMax-image.y)/image.height,viewport.width/image.width,viewport.height/image.height);
                int width=Math.Max(1,(int)Math.Ceiling(viewport.width)),height=Math.Max(1,(int)Math.Ceiling(viewport.height));
                if(!inspectionUvTexture||inspectionUvTexture.width!=width||inspectionUvTexture.height!=height)
                {
                    if(inspectionUvTexture){inspectionUvTexture.Release();UnityEngine.Object.Destroy(inspectionUvTexture);}
                    inspectionUvTexture=new RenderTexture(width,height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);inspectionUvTexture.hideFlags=HideFlags.HideAndDontSave;inspectionUvTexture.filterMode=FilterMode.Bilinear;inspectionUvTexture.wrapMode=TextureWrapMode.Clamp;
                    if(!inspectionUvTexture.Create())throw new InvalidOperationException("There is not enough graphics memory for the UV guide.");inspectionUvDirty=true;
                }
                if(!inspectionUvMaterial)
                {
                    Shader shader=Shader.Find("Hidden/Internal-Colored");if(!shader)throw new InvalidOperationException("The UV display shader is unavailable.");
                    inspectionUvMaterial=new Material(shader);inspectionUvMaterial.hideFlags=HideFlags.HideAndDontSave;inspectionUvMaterial.SetInt("_SrcBlend",1);inspectionUvMaterial.SetInt("_DstBlend",0);inspectionUvMaterial.SetInt("_Cull",0);inspectionUvMaterial.SetInt("_ZWrite",0);inspectionUvMaterial.SetInt("_ZTest",8);
                }
                if(!inspectionUvTexture.IsCreated()){if(!inspectionUvTexture.Create())throw new InvalidOperationException("The UV guide texture is unavailable.");inspectionUvDirty=true;}
                if(inspectionUvDirty||view!=inspectionUvLastView)
                {
                    RenderTexture before=RenderTexture.active;bool write=GL.sRGBWrite;
                    try
                    {
                        RenderTexture.active=inspectionUvTexture;GL.sRGBWrite=false;GL.Clear(false,true,Color.clear);GL.PushMatrix();
                        try
                        {
                            GL.LoadOrtho();if(inspectionUvMaterial.SetPass(0))
                            {
                                GL.Begin(GL.LINES);
                                try
                                {
                                    if(others && inspectionOtherLines!=null)DrawGuideLines(inspectionOtherLines,view,otherColor);
                                    if(all)DrawGuideLines(inspectionUvLines,view,baseColor);
                                    if(selected && selectedEdgeColor.a>0f)DrawGuideLines(inspectionSelectedLines,view,selectedEdgeColor);
                                }
                                finally{GL.End();}
                            }
                        }
                        finally{GL.PopMatrix();}
                    }
                    finally{RenderTexture.active=before;GL.sRGBWrite=write;}
                    inspectionUvLastView=view;inspectionUvDirty=false;
                }
                Color oldColor=GUI.color;
                try{GUI.color=Color.white;StoredColorPictures.Begin(true);GUI.DrawTexture(viewport,inspectionUvTexture,ScaleMode.StretchToFill,true);}
                finally{GUI.color=oldColor;StoredColorPictures.End();}
            }
            catch(Exception ex){inspectionUvFailed=true;inspectionUvProblem="UV guide unavailable: "+ex.Message;}
        }
    }
}
