using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Private draw-only meshes. Never replaces a user's mesh/materials or creates scene renderers.
    // By Claude (0.50.150): which color the model light uses (see SelectionHighlight.TintColor).
    internal enum HighlightTint { Point, StackFlash, Mesh, Material }

    internal sealed class SelectionHighlight:IDisposable
    {
        private sealed class Surface
        {
            internal Renderer Renderer;
            internal Mesh Source,Baked;
            internal Color32[] Colors;
            internal float NextBake;
            internal readonly BrushGeometryStamp Stamp = new BrushGeometryStamp();
            internal bool Wanted;
            internal readonly HashSet<int> Submeshes = new HashSet<int>(); // empty = use the shared slot
            internal void Release(){if(Baked)UnityEngine.Object.Destroy(Baked);Baked=null;Colors=null;}
        }
        private readonly List<Surface> surfaces=new List<Surface>();
        private readonly Dictionary<Renderer,Surface> byRenderer=new Dictionary<Renderer,Surface>();
        private readonly Plane[] frustum=new Plane[6];
        private Material material;
        private Camera viewCamera;
        private bool disposed,haveFrustum;
        private float nextCameraRefresh;
        private Matrix4x4 lastViewProjection;
        private Exception renderFailure;
        private int highlightedSlot=-1;
        private float drawnAlpha=.42f; // By Claude (0.50.116): lowered while a highlight fades out
        // By Claude (0.50.149): the layer stack light that appears and fades is orange, like the selected layer row
        // (UiLayersTheme orange 232,147,44).
        // By Claude (0.50.150): a mesh row lights blue and a material slot row lavender, in Work and in Painting
        // targets, like the blue mesh list and the lavender material list. Whole items (garment tiles, Body, Hair,
        // Accessories, Projects accessories) stay green. Blue and lavender are brighter and a little stronger than
        // the UI colors so they show on dark garments.
        internal static readonly Color PointGreen=new Color(.15f,1,.08f),StackFlashOrange=new Color(232/255f,147/255f,44/255f),
            MeshBlue=new Color(.30f,.62f,1f),MaterialLavender=new Color(.76f,.54f,1f);
        internal const float PointAlpha=.42f,MeshMaterialAlpha=.52f;
        private HighlightTint drawnTint=HighlightTint.Point;
        internal static Color TintColor(HighlightTint tint)
        {
            switch(tint)
            {
                case HighlightTint.StackFlash: return new Color(StackFlashOrange.r,StackFlashOrange.g,StackFlashOrange.b,PointAlpha);
                case HighlightTint.Mesh: return new Color(MeshBlue.r,MeshBlue.g,MeshBlue.b,MeshMaterialAlpha);
                case HighlightTint.Material: return new Color(MaterialLavender.r,MaterialLavender.g,MaterialLavender.b,MeshMaterialAlpha);
                default: return new Color(PointGreen.r,PointGreen.g,PointGreen.b,PointAlpha);
            }
        }
        internal SelectionHighlight()
        {
            Shader shader=Shader.Find("Hidden/Internal-Colored");if(!shader)throw new InvalidOperationException("Overlay shader missing.");
            material=new Material(shader);material.hideFlags=HideFlags.HideAndDontSave;
            material.SetInt("_SrcBlend",5);material.SetInt("_DstBlend",10);material.SetInt("_Cull",0);material.SetInt("_ZWrite",0);material.SetInt("_ZTest",8);
            material.SetColor("_Color",new Color(.15f,1,.08f,.42f));material.SetFloat("_ZBias",-1);
            Camera.onPostRender+=Render;
        }
        private static Mesh SourceMesh(Renderer renderer)
        {
            var skin=renderer as SkinnedMeshRenderer;if(skin)return skin.sharedMesh;
            var filter=renderer is MeshRenderer?renderer.GetComponent<MeshFilter>():null;
            return filter?filter.sharedMesh:null;
        }
        // By Claude (0.50.116): slots gives each renderer its own material slots (others use materialSlot);
        // strength (0-1) scales the green for a fade.
        internal void Set(IEnumerable<Renderer> selected,int materialSlot=-1,Dictionary<Renderer,List<int>> slots=null,float strength=1f,HighlightTint tint=HighlightTint.Point)
        {
            if(disposed)return;
            if(renderFailure!=null)throw new InvalidOperationException("Could not draw the selected mesh highlight.",renderFailure);
            highlightedSlot=materialSlot;
            Color color=TintColor(tint); // By Claude (0.50.150)
            float alpha=color.a*Mathf.Clamp01(strength);
            if(material&&(alpha!=drawnAlpha||tint!=drawnTint)){material.SetColor("_Color",new Color(color.r,color.g,color.b,alpha));drawnAlpha=alpha;drawnTint=tint;}
            foreach(var s in surfaces)s.Wanted=false;
            foreach(var r in selected)
            {
                if(!r||!r.enabled||!r.gameObject.activeInHierarchy)continue;
                Mesh source=SourceMesh(r);if(!source)continue;
                Surface found;
                if(!byRenderer.TryGetValue(r,out found)){found=new Surface{Renderer=r,Source=source};surfaces.Add(found);byRenderer.Add(r,found);}
                else if(found.Source!=source){found.Release();found.Source=source;found.NextBake=0;}
                found.Wanted=true;
                found.Submeshes.Clear();
                List<int> own;
                if(slots!=null&&slots.TryGetValue(r,out own))
                    foreach(int slotIndex in own)found.Submeshes.Add(PaintingMeshIdentity.SubmeshForMaterial(source,slotIndex));
            }
            for(int i=surfaces.Count-1;i>=0;i--)if(!surfaces[i].Wanted){var s=surfaces[i];s.Release();byRenderer.Remove(s.Renderer);surfaces.RemoveAt(i);}
            if(!viewCamera||!viewCamera.enabled||viewCamera.targetTexture||Time.realtimeSinceStartup>=nextCameraRefresh)
            {
                viewCamera=Camera.main;
                if(!viewCamera||!viewCamera.enabled||viewCamera.targetTexture)
                {viewCamera=null;foreach(var c in Camera.allCameras)if(c&&c.enabled&&!c.targetTexture&&(viewCamera==null||c.depth>viewCamera.depth))viewCamera=c;}
                nextCameraRefresh=Time.realtimeSinceStartup+.15f;haveFrustum=false;
            }
        }
        private void UpdateFrustum(Camera camera)
        {
            Matrix4x4 vp=camera.projectionMatrix*camera.worldToCameraMatrix;
            if(haveFrustum&&vp==lastViewProjection)return;
            lastViewProjection=vp;haveFrustum=true;
            // Six clip half-spaces, normalized in place; no per-frame plane-array allocation.
            for(int i=0;i<6;i++)
            {
                int row=i/2;float sign=(i%2==0)?1:-1;
                Vector3 n=new Vector3(vp[3,0]+sign*vp[row,0],vp[3,1]+sign*vp[row,1],vp[3,2]+sign*vp[row,2]);
                float length=n.magnitude;
                if(length<1e-8f){haveFrustum=false;return;}
                frustum[i]=new Plane(n/length,(vp[3,3]+sign*vp[row,3])/length);
            }
        }
        private void Render(Camera camera)
        {
            if(disposed||renderFailure!=null||!material||!camera||camera!=viewCamera||camera.targetTexture||!camera.enabled||surfaces.Count==0)return;
            UpdateFrustum(camera);
            GL.PushMatrix();
            try
            {
                GL.LoadProjectionMatrix(camera.projectionMatrix);GL.modelview=camera.worldToCameraMatrix;
                foreach(var s in surfaces)
                {
                    var r=s.Renderer;
                    if(!r||SourceMesh(r)!=s.Source||!r.enabled||!r.gameObject.activeInHierarchy||(camera.cullingMask&(1<<r.gameObject.layer))==0)continue;
                    if(haveFrustum&&!GeometryUtility.TestPlanesAABB(frustum,r.bounds))continue;
                    var skin=r as SkinnedMeshRenderer;
                    if(!s.Baked||(skin&&(s.Stamp.Changed(skin)||Time.realtimeSinceStartup>=s.NextBake)))
                    {
                        if(!s.Baked){s.Baked=skin?new Mesh():UnityEngine.Object.Instantiate(s.Source);s.Baked.hideFlags=HideFlags.HideAndDontSave;if(skin)s.Baked.MarkDynamic();}
                        if(skin){skin.BakeMesh(s.Baked);s.Stamp.Capture(skin);}
                        if(s.Colors==null||s.Colors.Length!=s.Baked.vertexCount)
                        {
                            s.Colors=new Color32[s.Baked.vertexCount];
                            for(int i=0;i<s.Colors.Length;i++)s.Colors[i]=new Color32(255,255,255,255);
                        }
                        // BakeMesh also copies source vertex colors. Override only our private copy
                        // so black/transparent garment colors cannot hide the selection overlay.
                        s.Baked.colors32=s.Colors;s.NextBake=Time.realtimeSinceStartup+.15f;
                    }
                    if(!material.SetPass(0))continue;
                    // BakeMesh includes hierarchy scale (including accessory scale/shear).
                    // Match Fitter.BakeWorld: apply only the renderer's world rotation/translation.
                    var matrix=skin?Matrix4x4.TRS(r.transform.position,r.transform.rotation,Vector3.one):r.localToWorldMatrix;
                    if(s.Submeshes.Count>0)
                    {
                        foreach(int submesh in s.Submeshes)if(submesh>=0&&submesh<s.Baked.subMeshCount)Graphics.DrawMeshNow(s.Baked,matrix,submesh);
                    }
                    else if(highlightedSlot<0)
                        for(int submesh=0;submesh<s.Baked.subMeshCount;submesh++)Graphics.DrawMeshNow(s.Baked,matrix,submesh);
                    else
                    {
                        int submesh=PaintingMeshIdentity.SubmeshForMaterial(s.Baked,highlightedSlot);
                        if(submesh>=0)Graphics.DrawMeshNow(s.Baked,matrix,submesh);
                    }
                }
            }
            catch(Exception ex){renderFailure=ex;}
            finally{GL.PopMatrix();}
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;Camera.onPostRender-=Render;
            foreach(var s in surfaces)s.Release();surfaces.Clear();byRenderer.Clear();
            if(material)UnityEngine.Object.Destroy(material);material=null;viewCamera=null;
        }
    }
}
