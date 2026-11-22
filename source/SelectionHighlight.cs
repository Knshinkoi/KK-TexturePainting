using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Private draw-only meshes. Never replaces a user's mesh/materials or creates scene renderers.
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
        internal void Set(IEnumerable<Renderer> selected,int materialSlot=-1)
        {
            if(disposed)return;
            if(renderFailure!=null)throw new InvalidOperationException("Could not draw the selected mesh highlight.",renderFailure);
            highlightedSlot=materialSlot;
            foreach(var s in surfaces)s.Wanted=false;
            foreach(var r in selected)
            {
                if(!r||!r.enabled||!r.gameObject.activeInHierarchy)continue;
                Mesh source=SourceMesh(r);if(!source)continue;
                Surface found;
                if(!byRenderer.TryGetValue(r,out found)){found=new Surface{Renderer=r,Source=source};surfaces.Add(found);byRenderer.Add(r,found);}
                else if(found.Source!=source){found.Release();found.Source=source;found.NextBake=0;}
                found.Wanted=true;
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
                    if(highlightedSlot<0)
                        for(int submesh=0;submesh<s.Baked.subMeshCount;submesh++)Graphics.DrawMeshNow(s.Baked,matrix,submesh);
                    else if(highlightedSlot<s.Baked.subMeshCount)
                        Graphics.DrawMeshNow(s.Baked,matrix,highlightedSlot);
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
