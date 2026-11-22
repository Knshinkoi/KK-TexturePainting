using System;

namespace BodyNormalBaker
{
    // Plain managed snapshots: the worker must never call Unity or touch live objects.
    internal sealed class MeshData
    {
        public V3[] Positions, Normals, Tangents;
        public float[] Handedness;
        public V2[] UV0, UV1;
        public int[] Triangles;
    }

    internal enum NormalEncoding { Rgb, UnityAG, UnityRG }
    internal sealed class ImageData
    {
        public int Width, Height;
        // Bottom row first, matching Unity GetPixels and mesh UVs.
        public Rgba[] Pixels = null;
        // Runtime snapshots use packed RGBA32 to avoid expanding every 4K
        // texture to a 268 MB float array. Either representation is supported.
        public byte[] RgbaBytes;
    }
    internal sealed class NormalMapInput
    {
        public ImageData Image;
        public NormalEncoding Encoding;
        public float Strength = 1;
        public int UvChannel;
        // Unity shaders commonly sample detail UV1 in the mesh's UV0 tangent frame.
        public bool UseUv0Tangents = true;
        public V2 Scale = new V2(1, 1), Offset = new V2(0, 0);
        public bool FlipGreen;
        public bool Repeat = true;
    }
}
