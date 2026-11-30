using System;
using System.Collections.Generic;
using Group = ClothingFitPreview.TexturePaintGpuNative.GroupedSmearGroup;
using Tap = ClothingFitPreview.TexturePaintGpuNative.GroupedSmearTap;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class GpuSmearCapacityException : NotSupportedException
        {
            internal GpuSmearCapacityException() : base("This Smear dab exceeds the GPU packet limit. Use a smaller brush or select CPU painting for this stroke.") { }
        }

        // Keep one sparse buffer per donor/receiver pair for the duration of the stroke.
        // Texels were already accepted in paint-target order, including shared-UV deduplication.
        private sealed class GpuSmearPackets
        {
            internal const int MaxContexts = 256;
            private const int MaxTaps = 4194304;
            private sealed class Range
            {
                internal TexturePaintDocument Destination, Source;
                internal Group Group;
                internal Tap[] Pixels = new Tap[16];
            }

            private readonly Dictionary<TexturePaintDocument,int> indices = new Dictionary<TexturePaintDocument,int>();
            private readonly Dictionary<int,Range> pairs = new Dictionary<int,Range>();
            private readonly List<Range> used = new List<Range>();
            private readonly int[] contexts;
            private Group[] groups = new Group[4];
            private Tap[] packed = new Tap[0];
            private Range last;
            private int count;
            internal bool Any { get { return count != 0; } }

            internal GpuSmearPackets(IList<GpuPaintTarget> targets)
            {
                contexts = new int[targets.Count];
                for (int i=0; i<targets.Count; ++i)
                {
                    indices.Add(targets[i].Document, i);
                    contexts[i] = targets[i].Id;
                }
            }

            internal void BeginDab()
            {
                foreach (var range in used) range.Group.Count = 0;
                used.Clear();
                last = null;
                count = 0;
            }

            internal void Collect(TexturePaintDocument destination, TexturePaintDocument source, int pixel, float sourceX,
                float sourceY, int validTaps, bool repeat, int channels, float strength)
            {
                if (count == MaxTaps) throw new GpuSmearCapacityException();
                if (last == null || last.Destination != destination || last.Source != source)
                {
                    int dst = indices[destination], src = indices[source];
                    int key = dst * MaxContexts + src;
                    if (!pairs.TryGetValue(key, out last))
                    {
                        last = new Range { Destination = destination, Source = source, Group = new Group { Destination = dst, Source = src } };
                        pairs.Add(key, last);
                    }
                    if (last.Group.Count == 0)
                    {
                        last.Group.Channels = channels;
                        last.Group.LockTransparency = destination.Active.LockTransparency ? 1 : 0;
                        used.Add(last);
                    }
                }
                int index = last.Group.Count;
                if (index == last.Pixels.Length) Array.Resize(ref last.Pixels, index * 2);
                last.Pixels[index] = new Tap { DestinationPixel=(uint)pixel, SourceX=sourceX, SourceY=sourceY,
                    Strength=strength, ValidTaps=(uint)validTaps, Repeat=repeat ? 1u : 0u };
                last.Group.Count++;
                count++;
            }

            internal IEnumerable<int> Submit()
            {
                if (groups.Length < used.Count) Array.Resize(ref groups, used.Count);
                var taps = used[0].Pixels;
                if (used.Count > 1)
                {
                    if (packed.Length < count) Array.Resize(ref packed, Math.Max(count, Math.Min(MaxTaps, packed.Length * 2)));
                    taps = packed;
                }
                int offset = 0;
                for (int i=0; i<used.Count; ++i)
                {
                    var range = used[i];
                    range.Group.First = offset;
                    groups[i] = range.Group;
                    if (used.Count > 1) Array.Copy(range.Pixels, 0, taps, offset, range.Group.Count);
                    offset += range.Group.Count;
                }
                // A single command snapshots every referenced layer before a single destination can change.
                int result;
                do
                {
                    result = TexturePaintGpuNative.GroupedSmearDab(contexts, groups, used.Count, taps, count);
                    if (result == -2) yield return 0;
                } while (result == -2);
                TexturePaintGpuNative.Check(contexts[0], result);
            }
        }
    }
}
