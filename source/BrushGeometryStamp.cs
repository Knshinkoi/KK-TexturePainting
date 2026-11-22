using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // Read-only pose snapshot for the brush's private picking geometry. Camera movement
    // is deliberately absent: it changes projection, not the mesh that must be baked.
    internal sealed class BrushGeometryStamp
    {
        private const float BoneIdentityInterval=.5f;
        private SkinnedMeshRenderer renderer;
        private Mesh mesh;
        private Transform rootBone;
        private Transform[] bones;
        private Matrix4x4 rendererMatrix,rootMatrix;
        private Matrix4x4[] boneMatrices;
        private bool[] bonePresent;
        private float[] shapeWeights;
        private int vertexCount,subMeshCount;
        private bool captured,rootPresent,bindingsChanged;
        private float nextBoneIdentityCheck;

        // Does not accept a new geometry snapshot. The caller must Capture only after
        // successfully refreshing its baked surface. Once a rebind is observed it stays
        // dirty until then, even while the allocation-prone bones getter is throttled.
        internal bool Changed(SkinnedMeshRenderer current)
        {
            if(!captured||!current||current!=renderer||!current.sharedMesh||!current.transform)return true;
            Mesh currentMesh=current.sharedMesh;
            if(currentMesh!=mesh||currentMesh.vertexCount!=vertexCount||currentMesh.subMeshCount!=subMeshCount||currentMesh.blendShapeCount!=shapeWeights.Length)return true;
            if(!SameMatrix(current.transform.localToWorldMatrix,rendererMatrix))return true;
            Transform currentRoot=current.rootBone;
            if(currentRoot!=rootBone||(bool)currentRoot!=rootPresent)return true;
            if(currentRoot&&!SameMatrix(currentRoot.localToWorldMatrix,rootMatrix))return true;
            if(bindingsChanged)return true;
            for(int i=0;i<bones.Length;i++)
            {
                Transform bone=bones[i];
                if((bool)bone!=bonePresent[i])return true;
                if(bone&&!SameMatrix(bone.localToWorldMatrix,boneMatrices[i]))return true;
            }
            for(int i=0;i<shapeWeights.Length;i++)
            {
                float weight=current.GetBlendShapeWeight(i);
                if(!Finite(weight)||weight!=shapeWeights[i])return true;
            }
            float now=Time.realtimeSinceStartup;
            if(!Finite(now)||now>=nextBoneIdentityCheck||now<nextBoneIdentityCheck-BoneIdentityInterval)
            {
                nextBoneIdentityCheck=Finite(now)?now+BoneIdentityInterval:0;
                Transform[] currentBones=current.bones;
                if(currentBones==null||currentBones.Length!=bones.Length)bindingsChanged=true;
                else for(int i=0;i<bones.Length;i++)if(currentBones[i]!=bones[i]){bindingsChanged=true;break;}
            }
            return bindingsChanged;
        }

        internal void Capture(SkinnedMeshRenderer current)
        {
            // A failed capture must never make invalid picking geometry look current.
            captured=false;
            if(!current)throw new ArgumentNullException("current");
            if(!current.sharedMesh||!current.transform)throw new InvalidOperationException("The brush mesh is no longer available.");
            Matrix4x4 nextRenderer=current.transform.localToWorldMatrix;
            RequireFinite(nextRenderer);
            Transform nextRoot=current.rootBone;
            Matrix4x4 nextRootMatrix=nextRoot?nextRoot.localToWorldMatrix:Matrix4x4.identity;
            RequireFinite(nextRootMatrix);
            Transform[] nextBones=current.bones;
            if(nextBones==null)throw new InvalidOperationException("The brush mesh has no bone array.");
            if(boneMatrices==null||boneMatrices.Length!=nextBones.Length)
            {boneMatrices=new Matrix4x4[nextBones.Length];bonePresent=new bool[nextBones.Length];}
            for(int i=0;i<nextBones.Length;i++)
            {
                Transform bone=nextBones[i];
                Matrix4x4 matrix=bone?bone.localToWorldMatrix:Matrix4x4.identity;
                RequireFinite(matrix);boneMatrices[i]=matrix;bonePresent[i]=bone;
            }
            Mesh nextMesh=current.sharedMesh;
            if(shapeWeights==null||shapeWeights.Length!=nextMesh.blendShapeCount)shapeWeights=new float[nextMesh.blendShapeCount];
            for(int i=0;i<shapeWeights.Length;i++)
            {
                float weight=current.GetBlendShapeWeight(i);
                if(!Finite(weight))throw new InvalidOperationException("The brush mesh has a non-finite blendshape weight.");
                shapeWeights[i]=weight;
            }
            renderer=current;mesh=nextMesh;bones=nextBones;rootBone=nextRoot;
            rendererMatrix=nextRenderer;rootMatrix=nextRootMatrix;rootPresent=nextRoot;
            vertexCount=nextMesh.vertexCount;subMeshCount=nextMesh.subMeshCount;
            float now=Time.realtimeSinceStartup;
            nextBoneIdentityCheck=Finite(now)?now+BoneIdentityInterval:0;
            bindingsChanged=false;captured=true;
        }

        private static bool SameMatrix(Matrix4x4 a,Matrix4x4 b)
        {
            // Compare the actual values instead of Unity's approximate matrix operator:
            // a small bone motion can still matter at a narrow visible-surface boundary.
            for(int i=0;i<16;i++)if(!Finite(a[i])||a[i]!=b[i])return false;
            return true;
        }
        private static void RequireFinite(Matrix4x4 matrix)
        {for(int i=0;i<16;i++)if(!Finite(matrix[i]))throw new InvalidOperationException("The brush mesh has a non-finite transform.");}
        private static bool Finite(float value){return !float.IsNaN(value)&&!float.IsInfinity(value);}
    }
}
