using System;
using System.Collections.Generic;
using UnityEngine;
using Gpu = ClothingFitPreview.TexturePaintGpuNative;

namespace ClothingFitPreview
{
    // Geometry and scanline runs for one drag. Documents sharing mesh slots
    // share one output bitset; unrelated documents start on word boundaries.
    internal sealed class BrushBoxGpuPacket
    {
        internal Gpu.BoxView View;
        internal readonly List<Gpu.BoxReceiver> Receivers = new List<Gpu.BoxReceiver>();
        internal readonly List<Gpu.BoxSpan> Spans = new List<Gpu.BoxSpan>();
        internal Gpu.BoxDepth[] Depth;
        internal int[] Starts, Indices;
        internal readonly List<Gpu.BoxMap> Maps = new List<Gpu.BoxMap>();
        private readonly Dictionary<PaintCutout,int> mapIds = new Dictionary<PaintCutout,int>();
        private readonly Dictionary<BrushSurface,int> treeIds = new Dictionary<BrushSurface,int>();
        internal readonly Dictionary<TexturePaintDocument,int> Offsets = new Dictionary<TexturePaintDocument,int>();
        internal int PixelsPerWord = 32;
        internal int Words { get; private set; }
        internal long SampleCount { get; private set; }
        internal int AlphaBytes { get; private set; }
        private readonly Action<long> checkMemory;
        private long lastReserve;

        internal BrushBoxGpuPacket(Action<long> checkMemory) { this.checkMemory = checkMemory; }

        internal int TreeId(BrushSurface tree)
        {
            int id;
            if (!treeIds.TryGetValue(tree, out id)) treeIds.Add(tree, id = treeIds.Count);
            return id;
        }

        internal int AlphaMap(PaintCutout cutout, int a, int b, int c, out Vector2 uv, out Vector2 ub, out Vector2 uc)
        {
            uv = ub = uc = Vector2.zero;
            if (cutout == null || (uint)a >= cutout.UV.Length || (uint)b >= cutout.UV.Length || (uint)c >= cutout.UV.Length) return 0;
            uv = cutout.UV[a]; ub = cutout.UV[b] - uv; uc = cutout.UV[c] - uv;
            int id;
            if (mapIds.TryGetValue(cutout, out id)) return id;
            id = Maps.Count + 1;
            Maps.Add(new Gpu.BoxMap { Offset = AlphaBytes, Width = cutout.Width, Height = cutout.Height,
                Threshold = cutout.Threshold, Flags = (cutout.Repeat ? 1 : 0) | (cutout.PointFilter ? 2 : 0) });
            AlphaBytes = checked(AlphaBytes + cutout.Coverage.Length);
            mapIds.Add(cutout, id);
            CheckSize(false);
            return id;
        }

        internal byte[] PackAlpha()
        {
            byte[] buffer = new byte[AlphaBytes];
            foreach (var pair in mapIds)
                Buffer.BlockCopy(pair.Key.Coverage, 0, buffer, Maps[pair.Value - 1].Offset, pair.Key.Coverage.Length);
            return buffer;
        }

        internal int AddReceiver(BrushSurface tree, int face, int a, int b, int c, TexturePaintDocument doc, bool repeat,
            Vector4 s, Vector4 sb, Vector4 sc, Vector3 eyeA, Vector3 eb, Vector3 ec, Vector2 uv, Vector2 ub, Vector2 uc)
        {
            int offset;
            if (!Offsets.TryGetValue(doc, out offset))
            {
                offset = Words;
                Words = checked(Words + (doc.Width * doc.Height + PixelsPerWord - 1) / PixelsPerWord);
                Offsets.Add(doc, offset);
            }
            Vector2 alpha, alphaB, alphaC;
            int id = AlphaMap(tree.Cutout, a, b, c, out alpha, out alphaB, out alphaC);
            Receivers.Add(new Gpu.BoxReceiver { Tree = TreeId(tree), Face = face, Width = doc.Width, Height = doc.Height,
                S = s, SB = sb, SC = sc, EyeA = eyeA, EB = eb, EC = ec, UV = uv, UB = ub, UC = uc, Alpha = alpha,
                AlphaB = alphaB, AlphaC = alphaC, Map = id, Repeat = repeat ? 1 : 0, WordOffset = offset });
            return Receivers.Count - 1;
        }

        internal void AddSpan(int receiver, int first, int last, int row, float startX, float sampleY)
        {
            int length = checked(last - first + 1);
            SampleCount += length;
            for (int offset = 0; offset < length; offset += 64)
                Spans.Add(new Gpu.BoxSpan { Receiver = receiver, X = first + offset, Y = row, Count = Math.Min(64, length - offset),
                    StartX = startX + offset, SampleY = sampleY });
            CheckSize(false);
        }

        internal long DeviceBytes
        {
            get { return (long)Receivers.Count * 176 + (long)Spans.Count * 24 + (Depth == null ? 0L : Depth.LongLength * 80)
                + (Indices == null ? 0L : Indices.LongLength * 4) + (Starts == null ? 0L : Starts.LongLength * 4)
                + (long)View.UiWidth * View.UiHeight / 8 + AlphaBytes + (long)Maps.Count * 20 + Words * 8L + 4096; }
        }

        internal void CheckSize(bool force)
        {
            // Covers managed packet, pin/copy on submission, result and document masks.
            long bytes = DeviceBytes * 3 + Words * (2L * PixelsPerWord);
            if (force || bytes >= lastReserve + 1024 * 1024)
            {
                checkMemory(bytes);
                lastReserve = bytes;
            }
        }
    }
}
