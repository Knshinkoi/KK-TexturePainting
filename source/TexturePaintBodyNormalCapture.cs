using System;
using System.Collections.Generic;
using System.Threading;
using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool BodyProjectionHasSource(int sourceMode)
        {
            Renderer body=character ? character.rendBody : null;
            Mesh mesh=body ? ClothingUvController.MeshForRenderer(body) : null;
            if (!mesh) return false;
            var materials=body.sharedMaterials;
            var slots=sourceMode==7 ? FormDetailMapSlots : FormMainMapSlots;
            for (int i=0;i<materials.Length;i++)
            {
                int submesh=PaintingMeshIdentity.SubmeshForMaterial(mesh,i);
                var material=MultiOriginalMaterial(body,i);
                if (!material || submesh<0 || mesh.GetTopology(submesh)!=MeshTopology.Triangles || mesh.GetIndexCount(submesh)==0) continue;
                foreach(string prop in slots)
                {
                    if(!material.HasProperty(prop))continue;
                    Texture image=AssignedPaintTexture(material,prop);
                    var entry=ExistingMultiEntry(MultiDocumentKey(body,i,prop),image);
                    if (image || entry!=null && entry.Document!=null) return true;
                }
            }
            return false;
        }

        private sealed class BodyProjectionWorker
        {
            internal volatile bool Cancelled, Done;
            internal Exception Error;
            internal BodyNormalProjection Job;
            internal void Run(object unused)
            {
                try { Job.Compute(delegate {return Cancelled;}); }
                catch(Exception ex){Error=ex;}
                finally {Done=true;}
            }
        }

        private IEnumerable<int> BuildBodyNormalProjection(byte[] below,byte[] selection,
            Dictionary<int,byte[]> tiles, Action reserveTile)
        {
            var body=character ? character.rendBody : null;
            if(!body || !target || target==body || document==null || !document.IsNormalMap)
                throw new InvalidOperationException("Choose a garment with a normal map.");
            var skinMesh=ClothingUvController.MeshForRenderer(body);
            if(!skinMesh) throw new InvalidOperationException("The character's body mesh is unavailable.");
            var garmentMesh=ClothingUvController.MeshForRenderer(target);
            int garmentSubmesh=PaintingMeshIdentity.SubmeshForMaterial(garmentMesh,slot);
            if(garmentSubmesh<0) throw new InvalidOperationException("The garment mesh is unavailable.");
            var materials=body.sharedMaterials;
            int n=Math.Min(skinMesh.subMeshCount,materials.Length);
            long workBytes=(long)document.Width*document.Height*12 +
                (long)garmentMesh.vertexCount*80+(long)garmentMesh.GetIndexCount(garmentSubmesh)*4+
                BodyNormalProjection.ReverseFaceBytes(garmentMesh.vertexCount,(int)garmentMesh.GetIndexCount(garmentSubmesh)/3);
            for (int i=0;i<n;i++)
                if (skinMesh.GetTopology(i)==MeshTopology.Triangles && skinMesh.GetIndexCount(i)!=0)
                    workBytes+=(long)skinMesh.vertexCount*64+(long)skinMesh.GetIndexCount(i)*48;
            EnsureWorkspaceGrowth(workBytes);
            bodyNormalsScratch+=workBytes;
            BodyProjectionWorker worker=null;
            try
            {
                bool detail=bodySourceMode==7;
                var capture=new FormNormalCapture();
                var sources=new List<BodyNormalProjection.Source>();
                bool anyMap=false;
                for(int i=0;i<n;i++)
                {
                    if(skinMesh.GetTopology(i)!=MeshTopology.Triangles || skinMesh.GetIndexCount(i)==0) continue;
                    var geom=RuntimeCapture.CaptureMesh(body,i);
                    NormalMapInput input=null;
                    // Cast against each body surface once. Keep its original map when present,
                    // then check extra material passes on that surface for a missing map.
                    int slotEnd=i==skinMesh.subMeshCount-1 ? materials.Length : i+1;
                    for(int sourceSlot=i; sourceSlot<slotEnd && input==null; sourceSlot++)
                    {
                        Material material=MultiOriginalMaterial(body,sourceSlot);
                        if(!material) continue;
                        string shader=material.shader?material.shader.name:"";
                        var proxy=new BakePiece {Renderer=body,Slot=sourceSlot};
                        bool standard=shader=="Standard" || shader=="Standard (Specular setup)";
                        input=CaptureFormNormalMap(proxy,geom,material,detail?FormDetailMapSlots:FormMainMapSlots,
                            detail,standard,capture,false);
                        if(input!=null)
                        {
                            input.FlipGreen=bodyProjectionFlipGreen;
                            anyMap=true;
                        }
                    }
                    // Unmapped body slots still stop the first ray; never borrow
                    // a normal from a more distant body surface behind a miss.
                    sources.Add(new BodyNormalProjection.Source {Mesh=geom,Map=input});
                }
                if (!anyMap)
                    throw new InvalidOperationException("The character's body has no "+(detail?"detail normal map":"normal map")+" to project.");
                bodyNormalsScratch+=capture.Bytes;
                workBytes+=capture.Bytes;
                var cloth=RuntimeCapture.CaptureMesh(target,slot);
                var materialDst=SourceMaterial();
                int channel=PaintUvChannel(materialDst,document.Property,uvChannel);
                V2[] uv=channel==0?cloth.UV0:cloth.UV1;
                if(uv==null || uv.Length!=cloth.Positions.Length)
                    throw new InvalidOperationException("The garment has no coordinates in the selected UV set.");
                Vector2 scale,offset; Texture image;
                PaintTextureMapping(materialDst,document.Property,out scale,out offset,out image);
                var mapped=new V2[uv.Length];
                for(int i=0;i<mapped.Length;i++)
                    mapped[i]=new V2(uv[i].X*scale.x+offset.x, uv[i].Y*scale.y+offset.y);
                var job=new BodyNormalProjection {
                    Body=sources.ToArray(), Garment=cloth, DestinationUv=mapped, Repeat=!image || image.wrapMode==TextureWrapMode.Repeat,
                    Cutout=ResolvePaintCutout(target,slot,garmentMesh,materialDst,null,true),
                    Width=document.Width,Height=document.Height,Linear=QualitySettings.activeColorSpace==ColorSpace.Linear,
                    Below=below,Selection=selection,Reach=bodyProjectionReachMm*.001f,
                    Strength=bodyProjectionStrength*.01f,Fade=bodyProjectionFade,Full=bodyProjectionFullMm*.001f,
                    End=bodyProjectionFadeMm*.001f,Softness=bodyProjectionSoftness*.01f };
                worker=new BodyProjectionWorker {Job=job};
                if(!ThreadPool.QueueUserWorkItem(worker.Run))
                    throw new InvalidOperationException("The projection worker could not start.");
                while(!worker.Done) yield return 0;
                if(worker.Error!=null) throw new InvalidOperationException(worker.Error.Message,worker.Error);
                foreach(int step in job.WriteTiles(tiles,reserveTile)) yield return step;
            }
            finally
            {
                if(worker!=null) worker.Cancelled=true;
                bodyNormalsScratch-=workBytes;
            }
        }
    }
}
