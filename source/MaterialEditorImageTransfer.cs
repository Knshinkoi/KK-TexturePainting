using System;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class MaterialEditorImageTransfer
    {
        internal static byte[] AssignAndVerify(Texture2D expected, Func<Texture> assign,
            Action<Texture> checkDestination, Func<Texture,byte[]> readPixels)
        {
            // KK_MaterialEditor 4.0.3 TextureFromBytes blits to the garment's live
            // RenderTexture and leaves it bound. Restore the caller's target even on failure.
            var previous=RenderTexture.active;
            bool write=GL.sRGBWrite;
            try
            {
                GL.sRGBWrite=QualitySettings.activeColorSpace==ColorSpace.Linear;
                var applied=assign();
                RenderTexture.active=previous;
                GL.sRGBWrite=write;
                if(!applied || applied.width!=expected.width || applied.height!=expected.height)
                    throw new IOException("Material Editor did not return the expected texture size.");
                checkDestination(applied);
                byte[] pixels=expected.GetRawTextureData();
                byte[] actual=readPixels(applied);
                if(Matches(pixels,actual))return actual;

                // Material Editor caches the decoded RT by exact PNG bytes. A previous
                // version may already have drawn UI over that cached image. Repair it
                // only after verifying the returned image is assigned to all intended slots.
                var cached=applied as RenderTexture;
                if(cached)
                {
                    GL.sRGBWrite=cached.sRGB && QualitySettings.activeColorSpace==ColorSpace.Linear;
                    Graphics.Blit(expected,cached);
                    RenderTexture.active=previous;
                    GL.sRGBWrite=write;
                    actual=readPixels(cached);
                    if(Matches(pixels,actual))return actual;
                }
                throw new IOException("The assigned texture differs from the finished PNG. Export the texture and import it in Material Editor.");
            }
            finally
            {
                RenderTexture.active=previous;
                GL.sRGBWrite=write;
            }
        }

        // By Claude (0.43.18): also used by the send check for a renderer showing another texture object.
        internal static bool SamePixels(byte[] expected,byte[] actual) { return Matches(expected,actual); }

        private static bool Matches(byte[] expected,byte[] actual)
        {
            if(expected.Length!=actual.Length)return false;
            for(int i=0;i<expected.Length;i++)
                if(Math.Abs(expected[i]-actual[i])>1)return false;
            return true;
        }
    }
}
