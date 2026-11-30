using System;
using System.Collections.Generic;
using UnityEngine;
using Gpu = ClothingFitPreview.TexturePaintGpuNative;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private IEnumerable<int> CalculateGpuBrushBox(ModelBrushBox b, IntPtr device)
        {
            var packet = new BrushBoxGpuPacket(bytes => EnsureWorkspaceGrowth(bytes + b.Ui.LongLength + b.Depth.EstimatedBytes));
            float softness = b.Paint == null ? 0f : b.Paint.Softness;
            if (softness > 0 && !Gpu.SupportsFeatheredBox) throw new InvalidOperationException("GPU helper lacks feathered paint");
            packet.PixelsPerWord = softness > 0 ? 4 : 32;
            packet.View = new Gpu.BoxView { Left = b.View.Box.xMin, Top = b.View.Box.yMin,
                X0 = b.Footprint.xMin, Y0 = b.Footprint.yMin, X1 = b.Footprint.xMax, Y1 = b.Footprint.yMax, Softness = softness,
                Orthographic = b.View.Orthographic ? 1 : 0, UiX = b.UiLeft, UiY = b.UiTop, UiWidth = b.UiWidth, UiHeight = b.UiHeight };
            foreach (var t in b.Targets)
                foreach (int step in RasterBoxTarget(b, t, false, packet)) yield return step;
            if (packet.Spans.Count == 0) { b.Engine = "CPU · no visible geometry in box"; yield break; }
            if (!forceGpuBrushBoxes && SmallSimpleModelBox(b, packet))
            {
                b.CpuReason = "small box on simple geometry";
                yield break;
            }

            foreach (int step in b.Depth.WriteGpuDepth(packet)) yield return step;
            packet.CheckSize(true);
            if (packet.DeviceBytes > PaintMemoryPreferences.Bytes - (long)GpuWorkspaceBytes())
                throw new InvalidOperationException("GPU memory allowance reached");
            var hidden = new byte[(b.Ui.Length + 7) / 8];
            for (int i = 0; i < b.Ui.Length; i++)
            {
                if (b.Ui[i] == 2) hidden[i >> 3] |= (byte)(1 << (i & 7));
                if ((i & 65535) == 65535) yield return 1;
            }
            if (!BoxScopeCurrent(b)) yield break;
            var pixels = new byte[checked(packet.Words * packet.PixelsPerWord)];
            int handle = Gpu.BrushBoxModel(device, packet.View, packet.Words, packet.Spans.ToArray(), packet.Receivers.ToArray(),
                packet.Depth, packet.Starts, packet.Indices, packet.Maps.ToArray(), packet.PackAlpha(), hidden);
            if (handle <= 0) throw new InvalidOperationException("GPU box submission was declined");
            try
            {
                float started = Time.realtimeSinceStartup;
                while (true)
                {
                    GL.IssuePluginEvent(gpuRenderCallback, 1);
                    int state = Gpu.BrushBoxRead(handle, pixels);
                    if (state == 1) break;
                    if (state < 0) throw new InvalidOperationException("GPU selection readback failed");
                    if (Time.realtimeSinceStartup - started > 5f) throw new InvalidOperationException("GPU selection timed out");
                    yield return 0;
                    if (!BoxScopeCurrent(b)) yield break;
                }
                var completed = new Dictionary<TexturePaintDocument,byte[]>();
                foreach (var pair in packet.Offsets)
                {
                    int count = pair.Key.Width * pair.Key.Height;
                    byte[] mask;
                    if (count == pixels.Length) mask = pixels;
                    else
                    {
                        mask = new byte[count];
                        Buffer.BlockCopy(pixels, pair.Value * packet.PixelsPerWord, mask, 0, count);
                    }
                    completed.Add(pair.Key, mask);
                }
                foreach (var pair in completed)
                {
                    b.Masks[pair.Key] = pair.Value;
                    b.MaskBytes += pair.Value.LongLength;
                }
                b.Engine = b.Mirror ? "GPU + CPU mirror · 3D model" : "GPU · 3D model";
            }
            finally { Gpu.BrushBoxRelease(handle); }
        }

        private static bool SmallSimpleModelBox(ModelBrushBox box, BrushBoxGpuPacket packet)
        {
            // A small quad takes less time locally than one GPU readback.
            // Count actual UV samples and the depth triangles they can meet.
            // Keep complex garments on the GPU even when the box is narrow.
            if (box.Mirror || box.Depth.FaceCount > 16) return false;
            int targetFaces = 0;
            foreach (var target in box.Targets)
            {
                targetFaces += target.Geometry.Surface.FaceCount;
                if (targetFaces > 32) return false;
            }
            int depthFactor = Math.Max(1, (box.Depth.FaceCount + 3) / 4);
            return packet.SampleCount * depthFactor <= 70000;
        }
    }
}
