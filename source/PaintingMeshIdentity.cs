using System;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace ClothingFitPreview
{
    // Shared read-only mesh utilities; no fitting or mesh deformation implementation.
    internal static class PaintingMeshIdentity
    {
        internal static int SubmeshForMaterial(Mesh mesh, int slot)
        {
            if (!mesh || slot < 0 || mesh.subMeshCount == 0) return -1;
            // Unity renders additional material slots as further passes over the last submesh.
            return Math.Min(slot, mesh.subMeshCount - 1);
        }

        internal static Vector3[] BakeWorld(SkinnedMeshRenderer r)
        {
            Mesh baked=new Mesh();
            try
            {
                r.BakeMesh(baked);Vector3 scale=r.transform.lossyScale;
                if(Math.Abs(scale.x)<1e-8f||Math.Abs(scale.y)<1e-8f||Math.Abs(scale.z)<1e-8f)throw new IOException("Zero renderer scale.");
                // Unity's baked skinned vertices already include hierarchy scale.
                // A rotated child under nonuniformly scaled parents has shear in
                // localToWorldMatrix; dividing its columns by lossyScale leaves
                // that shear behind and distorts converted clothing accessories.
                // Reapply only world rotation/translation. This same conversion
                // is used by fitting, highlights and paint picking, without
                // changing the renderer, bones, scale or blendshape weights.
                Matrix4x4 effective=Matrix4x4.TRS(r.transform.position,r.transform.rotation,Vector3.one);
                Vector3[] v=baked.vertices;for(int i=0;i<v.Length;i++)v[i]=effective.MultiplyPoint3x4(v[i]);return v;
            }
            finally {UnityEngine.Object.Destroy(baked);}
        }

        internal static string Topology(Mesh mesh)
        {
            using(MemoryStream stream=new MemoryStream())using(BinaryWriter w=new BinaryWriter(stream))
            {
                w.Write(mesh.vertexCount);w.Write(mesh.subMeshCount);
                for(int s=0;s<mesh.subMeshCount;s++){int[] indices=mesh.GetIndices(s);w.Write(indices.Length);foreach(int i in indices)w.Write(i);}w.Flush();
                using(SHA256 sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }

    }
}
