using System.IO;

namespace ClothingFitPreview
{
    internal static class BundledArtwork
    {
        internal static byte[] ReadPng(string name)
        {
            using (var stream = typeof(BundledArtwork).Assembly.GetManifestResourceStream("TexturePainting.Artwork." + name + ".png"))
            {
                if (stream == null) throw new FileNotFoundException("Missing built-in artwork", name);
                using (var reader = new BinaryReader(stream)) return reader.ReadBytes(checked((int)stream.Length));
            }
        }
    }
}
