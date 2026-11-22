using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ClothingFitPreview
{
    // Windows GDI supplies installed fonts without adding System.Drawing to the
    // game's Mono runtime. White antialiased glyphs become black brush ink with
    // matching alpha; the bitmap's bottom-up rows already match texture UVs.
    internal static class GdiTextBrush
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct LogFont
        {
            internal int Height, Width, Escapement, Orientation, Weight;
            internal byte Italic, Underline, Strikeout, Charset, OutPrecision, ClipPrecision, Quality, Pitch;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Face;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfo
        {
            internal uint Size; internal int Width, Height;
            internal ushort Planes, BitCount;
            internal uint Compression, ImageSize;
            internal int XPels, YPels; internal uint Used, Important;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Size
        {
            internal int Width, Height;
        }
        private delegate int FontCallback(IntPtr font, IntPtr metric, uint type, IntPtr state);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontIndirectW(ref LogFont font);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int EnumFontFamiliesExW(IntPtr dc, ref LogFont font, FontCallback callback, IntPtr state, uint flags);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool GetTextExtentPoint32W(IntPtr dc, string text, int count, out Size size);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool TextOutW(IntPtr dc, int x, int y, string text, int count);
        [DllImport("gdi32.dll")] private static extern int SetTextCharacterExtra(IntPtr dc, int extra);
        [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
        [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();

        internal static string[] Fonts()
        {
            var fonts = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero)
                return new[] { "Arial" };
            try
            {
                var request = new LogFont { Charset = 1, Face = "" };
                FontCallback callback = delegate (IntPtr pointer, IntPtr metric, uint type, IntPtr state)
                {
                    var found = (LogFont)Marshal.PtrToStructure(pointer, typeof(LogFont));
                    if (!string.IsNullOrEmpty(found.Face) && found.Face[0] != '@')
                        fonts.Add(found.Face);
                    return 1;
                };
                EnumFontFamiliesExW(dc, ref request, callback, IntPtr.Zero, 0);
                GC.KeepAlive(callback);
            }
            finally { DeleteDC(dc); }
            if (fonts.Count == 0)
                fonts.Add("Arial");
            var result = new string[fonts.Count];
            fonts.CopyTo(result);
            Array.Sort(result, StringComparer.CurrentCultureIgnoreCase);
            return result;
        }

        private static IntPtr Font(string name, int size, bool bold, bool italic)
        {
            var font = new LogFont { Height = -size, Weight = bold ? 700 : 400, Italic = (byte)(italic ? 1 : 0), Charset = 1, Quality = 4, Face = name };
            IntPtr result = CreateFontIndirectW(ref font);
            if (result == IntPtr.Zero)
                throw new InvalidOperationException("Windows could not open this font. Choose another font.");
            return result;
        }

        internal static byte[] Render(int size, string text, string name, bool bold, bool italic, float spacing, float lineSpacing, int alignment)
        {
            var pixels = new byte[checked(size * size * 4)];
            if (string.IsNullOrEmpty(text))
                return pixels;
            var lines = text.Replace("\r", "").Split('\n');
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bitmap = IntPtr.Zero, font = IntPtr.Zero, previousBitmap = IntPtr.Zero, previousFont = IntPtr.Zero;
            if (dc == IntPtr.Zero)
                throw new InvalidOperationException("Windows could not prepare the text brush.");
            try
            {
                var info = new BitmapInfo { Size = 40, Width = size, Height = size, Planes = 1, BitCount = 32 };
                IntPtr bits;
                bitmap = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
                if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
                    throw new InvalidOperationException("Windows could not allocate the text brush.");
                previousBitmap = SelectObject(dc, bitmap);
                Marshal.Copy(pixels, 0, bits, pixels.Length);
                font = Font(name, 64, bold, italic);
                previousFont = SelectObject(dc, font);
                SetTextCharacterExtra(dc, (int)Math.Round(spacing));
                float widest = 1;
                Size measure;
                int lineHeight = 64;
                foreach (string line in lines)
                    if (GetTextExtentPoint32W(dc, line, line.Length, out measure))
                    {
                        widest = Math.Max(widest, measure.Width);
                        lineHeight = Math.Max(lineHeight, measure.Height);
                    }
                int margin = Math.Max(1, Math.Min(16, size / 16));
                float scale = Math.Min((size - 2f * margin) / widest, (size - 2f * margin) / (lineHeight * (1 + (lines.Length - 1) * lineSpacing)));
                SelectObject(dc, previousFont);
                DeleteObject(font);
                font = Font(name, Math.Max(1, (int)(64 * scale)), bold, italic);
                SelectObject(dc, font);
                SetTextCharacterExtra(dc, (int)Math.Round(spacing * scale));
                SetBkMode(dc, 1);
                SetTextColor(dc, 0x00ffffff);
                float y = margin;
                foreach (string line in lines)
                {
                    GetTextExtentPoint32W(dc, line, line.Length, out measure);
                    int x = alignment == 1 ? (size - measure.Width) / 2 : alignment == 2 ? size - margin - measure.Width : margin;
                    if (!TextOutW(dc, x, (int)Math.Round(y), line, line.Length))
                        throw new InvalidOperationException("Windows could not draw this text. Try a different font.");
                    y += lineHeight * scale * lineSpacing;
                }
                GdiFlush();
                Marshal.Copy(bits, pixels, 0, pixels.Length);
                for (int at = 0; at < pixels.Length; at += 4)
                {
                    pixels[at + 3] = (byte)((pixels[at] + pixels[at + 1] + pixels[at + 2] + 1) / 3);
                    pixels[at] = pixels[at + 1] = pixels[at + 2] = 0;
                }
                return pixels;
            }
            finally
            {
                if (previousFont != IntPtr.Zero)
                    SelectObject(dc, previousFont);
                if (previousBitmap != IntPtr.Zero)
                    SelectObject(dc, previousBitmap);
                if (font != IntPtr.Zero)
                    DeleteObject(font);
                if (bitmap != IntPtr.Zero)
                    DeleteObject(bitmap);
                DeleteDC(dc);
            }
        }
    }
}
