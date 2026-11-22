using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // A borrowed live surface and caller-owned mask. Painting owns neither the
    // renderer nor its mesh: the same tools work before and after fitting.
    internal sealed class PaintTarget
    {
        internal readonly SkinnedMeshRenderer Renderer;
        internal readonly Mesh Mesh;
        internal readonly float[] Mask;
        internal readonly int[] Groups;
        private readonly Action validation;

        internal PaintTarget(SkinnedMeshRenderer renderer,Mesh mesh,float[] mask,int[] groups,Action validate)
        {
            if(!renderer||!mesh||mask==null)throw new ArgumentException("A paint target is incomplete.");
            if(mask.Length!=mesh.vertexCount)throw new ArgumentException("Paint mask does not match mesh vertices.");
            if(groups!=null&&groups.Length!=mask.Length)throw new ArgumentException("Layer groups do not match mesh vertices.");
            Renderer=renderer;Mesh=mesh;Mask=mask;Groups=groups;validation=validate;
        }
        internal void Validate()
        {
            if(validation!=null)validation();
            if(!Renderer||!Mesh||Renderer.sharedMesh!=Mesh||Mesh.vertexCount!=Mask.Length)
                throw new InvalidOperationException("A painted mesh changed ("+(Renderer?Renderer.name:"missing mesh")+"). Start a new painting session for that mesh.");
        }
    }
}
