using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintGpuNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct LookupFace
        {
            internal Vector2 Ua, Ub, Uc, Scale, Offset;
            internal int SourceIndex, Owner, Width, Height, Repeat, WordStart, WordCount, Selected;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct LookupWord
        {
            internal uint LinearWord, Bits;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct LookupChart
        {
            internal Vector2 A, B, C;
            internal int SceneFace;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct LookupBatch
        {
            internal Parameters Brush;
            internal int Destination, First, Count;
            internal float PreviousX, PreviousY;
            internal int AllowLocal;
            internal float ChartReach, ChartCellSize;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SetSmearLookupCall(int host, IntPtr ids, int contextCount, IntPtr faces, int faceCount,
            IntPtr words, int wordCount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GroupedSmearLookupCall(IntPtr ids, int contextCount, IntPtr batches, int batchCount,
            IntPtr triangles, int triangleCount, IntPtr chart, int chartCount);

        private static SetSmearLookupCall setSmearLookup;
        private static GroupedSmearLookupCall groupedSmearLookup;
        internal static bool SupportsSmearLookup { get; private set; }

        private static void LoadSmearLookup()
        {
            SupportsSmearLookup = SupportsGroupedSmear && GetProcAddress(loaded, "CFMP_GetSmearLookupVersion") != IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetSmearLookupVersion")() == 1 &&
                GetProcAddress(loaded, "CFMP_SetSmearLookup") != IntPtr.Zero && GetProcAddress(loaded, "CFMP_GroupedSmearLookup") != IntPtr.Zero;
            if (!SupportsSmearLookup) return;
            if (Marshal.SizeOf(typeof(LookupFace)) != 72 || Marshal.SizeOf(typeof(LookupWord)) != 8 ||
                Marshal.SizeOf(typeof(LookupChart)) != 28 || Marshal.SizeOf(typeof(LookupBatch)) != 176)
                throw new InvalidOperationException("The GPU Smear surface lookup packet has an incompatible layout.");
            setSmearLookup = Bind<SetSmearLookupCall>("CFMP_SetSmearLookup");
            groupedSmearLookup = Bind<GroupedSmearLookupCall>("CFMP_GroupedSmearLookup");
        }

        internal static int SetSmearLookup(int[] contexts, LookupFace[] faces, LookupWord[] words)
        {
            using (var ids = new Pin(contexts)) using (var geometry = new Pin(faces)) using (var coverage = new Pin(words))
                return setSmearLookup(contexts[0], ids.Pointer, contexts.Length, geometry.Pointer, faces.Length, coverage.Pointer, words.Length);
        }

        internal static int GroupedSmearLookup(int[] contexts, LookupBatch[] batches, int batchCount,
            Triangle[] triangles, int triangleCount, LookupChart[] chart, int chartCount)
        {
            using (var ids = new Pin(contexts)) using (var b = new Pin(batches)) using (var t = new Pin(triangles)) using (var c = new Pin(chart))
                return groupedSmearLookup(ids.Pointer, contexts.Length, b.Pointer, batchCount, t.Pointer, triangleCount, c.Pointer, chartCount);
        }
    }
}
