using System.IO;

namespace ClothingFitPreview
{
    // Read the canvas size on the import stream before Unity allocates a decoded texture.
    internal static class PlacementImageHeader
    {
        internal static void ReadDimensions(Stream stream, out int width, out int height)
        {
            long start = stream.Position;
            try
            {
                int signature = ReadUInt16(stream);
                if (signature == 0xffd8) ReadJpeg(stream, out width, out height);
                else if (signature == 0x8950) ReadPng(stream, out width, out height);
                else throw InvalidHeader();
                if (width <= 0 || height <= 0) throw InvalidHeader();
            }
            finally { stream.Position = start; }
        }

        private static void ReadPng(Stream stream, out int width, out int height)
        {
            if (ReadUInt16(stream) != 0x4e47 || ReadUInt32(stream) != 0x0d0a1a0a ||
                ReadUInt32(stream) != 13 || ReadUInt32(stream) != 0x49484452 ||
                stream.Length - stream.Position < 17) throw InvalidHeader();
            uint w = ReadUInt32(stream), h = ReadUInt32(stream);
            if (w > int.MaxValue || h > int.MaxValue) throw InvalidHeader();
            width = (int)w;
            height = (int)h;
        }

        private static void ReadJpeg(Stream stream, out int width, out int height)
        {
            // Skip even large APP/EXIF/ICC payloads without reading them. Limit actual
            // marker work for corrupt files that contain nothing but marker fill bytes.
            int markerBudget = 1 << 20;
            while (true)
            {
                if (ReadByte(stream) != 0xff) throw InvalidHeader();
                int marker;
                do
                {
                    if (--markerBudget == 0) throw InvalidHeader();
                    marker = ReadByte(stream);
                } while (marker == 0xff);

                if (marker == 0xda || marker == 0xd9 || marker == 0xd8 || marker == 0)
                    throw InvalidHeader();
                if (marker == 0x01 || (marker >= 0xd0 && marker <= 0xd7)) continue;

                int length = ReadUInt16(stream);
                if (length < 2 || length - 2 > stream.Length - stream.Position) throw InvalidHeader();
                // All JPEG start-of-frame markers have the same dimensions layout.
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                {
                    if (length < 11) throw InvalidHeader();
                    ReadByte(stream); // sample precision
                    height = ReadUInt16(stream);
                    width = ReadUInt16(stream);
                    int components = ReadByte(stream);
                    if (components == 0 || length != 8 + 3 * components) throw InvalidHeader();
                    return;
                }
                stream.Seek(length - 2, SeekOrigin.Current);
            }
        }

        private static int ReadByte(Stream stream)
        {
            int value = stream.ReadByte();
            if (value < 0) throw InvalidHeader();
            return value;
        }

        private static int ReadUInt16(Stream stream)
        {
            return (ReadByte(stream) << 8) | ReadByte(stream);
        }

        private static uint ReadUInt32(Stream stream)
        {
            return ((uint)ReadUInt16(stream) << 16) | (uint)ReadUInt16(stream);
        }

        private static IOException InvalidHeader()
        {
            return new IOException("Could not read image dimensions from the PNG or JPG header.");
        }
    }
}
