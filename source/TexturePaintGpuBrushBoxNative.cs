using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintGpuNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BoxView
        {
            internal float Left, Top;
            internal int Columns, Rows, UiX, UiY, UiWidth, UiHeight, Orthographic;
            internal float X0, Y0, X1, Y1, Softness;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BoxSpan
        {
            internal int Receiver, X, Y, Count;
            internal float StartX, SampleY;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BoxReceiver
        {
            internal Vector4 S, SB, SC;
            internal Vector3 EyeA, EB, EC;
            internal Vector2 UV, UB, UC, Alpha, AlphaB, AlphaC;
            internal int Map, Tree, Face, Width, Height, Repeat, WordOffset;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BoxDepth
        {
            internal Vector2 Origin, GradB, GradC, AlphaA, AlphaB, AlphaC;
            internal float Za, Zb, Zc, MinDepth, Contact;
            internal int Tree, Face, Map;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct BoxMap
        {
            internal int Offset, Width, Height, Flags;
            internal float Threshold;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int BoxCanvasCall(IntPtr anchor, int width, int height, IntPtr rects, int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int BoxModelCall(IntPtr anchor, ref BoxView view, int words, IntPtr spans, int spanCount,
            IntPtr receivers, int receiverCount, IntPtr depth, int depthCount, IntPtr starts, int startCount,
            IntPtr indices, int indexCount, IntPtr maps, int mapCount, IntPtr alpha, int alphaCount, IntPtr ui, int uiCount);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void BoxReleaseCall(int handle);
        private static BoxCanvasCall boxCanvas;
        private static BoxModelCall boxModel, boxPaint;
        internal static bool SupportsFeatheredBox { get { return boxPaint != null; } }
        private static BufferCall boxRead;
        private static BoxReleaseCall boxRelease;
        internal static bool SupportsBrushBox { get; private set; }

        private static void LoadBrushBox()
        {
            SupportsBrushBox = GetProcAddress(loaded, "CFMP_GetBrushBoxVersion") != IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetBrushBoxVersion")() == 1;
            if (!SupportsBrushBox) return;
            if (Marshal.SizeOf(typeof(BoxReceiver)) != 160 || Marshal.SizeOf(typeof(BoxDepth)) != 80 ||
                Marshal.SizeOf(typeof(BoxView)) != 56 || Marshal.SizeOf(typeof(BoxSpan)) != 24 || Marshal.SizeOf(typeof(BoxMap)) != 20)
                throw new InvalidOperationException("Incompatible GPU rectangle selection layout.");
            boxCanvas = Bind<BoxCanvasCall>("CFMP_BrushBoxCanvas");
            boxModel = Bind<BoxModelCall>("CFMP_BrushBoxModel");
            boxPaint = GetProcAddress(loaded, "CFMP_BrushBoxPaint") == IntPtr.Zero ? null : Bind<BoxModelCall>("CFMP_BrushBoxPaint");
            boxRead = Bind<BufferCall>("CFMP_BrushBoxRead");
            boxRelease = Bind<BoxReleaseCall>("CFMP_BrushBoxRelease");
        }

        internal static int BrushBoxCanvas(IntPtr anchor, int width, int height, int[] inclusiveRects)
        {
            if (inclusiveRects == null || inclusiveRects.Length % 4 != 0 || inclusiveRects.Length > 16) return -1;
            using (var rects = new Pin(inclusiveRects))
                return boxCanvas(anchor, width, height, rects.Pointer, inclusiveRects.Length / 4);
        }
        internal static int BrushBoxModel(IntPtr anchor, BoxView view, int wordCount, BoxSpan[] spans, BoxReceiver[] receivers,
            BoxDepth[] depth, int[] tileStarts, int[] indices, BoxMap[] maps, byte[] alpha, byte[] uiBits)
        {
            using (var s = new Pin(spans)) using (var r = new Pin(receivers)) using (var d = new Pin(depth))
            using (var t = new Pin(tileStarts)) using (var i = new Pin(indices)) using (var m = new Pin(maps))
            using (var a = new Pin(alpha)) using (var u = new Pin(uiBits))
                return (view.Softness > 0 ? boxPaint : boxModel)(anchor, ref view, wordCount, s.Pointer, spans.Length, r.Pointer, receivers.Length,
                    d.Pointer, depth.Length, t.Pointer, tileStarts.Length, i.Pointer, indices.Length, m.Pointer, maps.Length,
                    a.Pointer, alpha == null ? 0 : alpha.Length, u.Pointer, uiBits == null ? 0 : uiBits.Length);
        }
        internal static int BrushBoxRead(int handle, byte[] destination)
        {
            using (var result = new Pin(destination)) return boxRead(handle, result.Pointer, destination.Length);
        }
        internal static void BrushBoxRelease(int handle) { boxRelease(handle); }
    }
}
