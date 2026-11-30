using System;
using System.Collections.Generic;
using Face = ClothingFitPreview.TexturePaintGpuNative.LookupFace;
using Word = ClothingFitPreview.TexturePaintGpuNative.LookupWord;

namespace ClothingFitPreview
{
    internal sealed partial class MultiGpuGeometryBook
    {
        // The BVH can refit to a new pose while keeping these UVs and original face indices.
        private Face[] smearFaces;
        private Word[] smearWords;
        private IList<int>[] smearFirstIslands;
        private const int MaxSmearFaces = 500000;
        private const int MaxSmearWords = 4194304;

        internal void GetSmearLookup(Dictionary<TexturePaintDocument,int> indices, out Face[] faces, out Word[] words)
        {
            bool cached = smearFaces != null;
            if (cached) foreach (var part in parts)
            {
                var surface = part.Target.Surface;
                if (surface.Surface.FaceCount != 0 &&
                    (smearFaces[part.Offset].SourceIndex != indices[part.Target.Document] ||
                    !ReferenceEquals(smearFirstIslands[part.Owner - 1], surface.GetUvIslandFaces(0))))
                { cached = false; break; }
            }
            if (cached) { faces = smearFaces; words = smearWords; return; }

            var last = parts[parts.Count - 1];
            int count = last.Offset + last.Target.Surface.Surface.FaceCount;
            if (count <= 0 || count > MaxSmearFaces)
                throw new NotSupportedException("The checked meshes exceed the GPU Smear lookup face budget.");
            faces = new Face[count];
            var collected = new List<Word>();
            var firstIslands = new IList<int>[parts.Count];
            var scratch = new SmearIslandWords();
            long work = 0;
            foreach (var part in parts)
            {
                var surface = part.Target.Surface;
                var triangles = surface.Triangles;
                int dimension = checked(part.Width * part.Height);
                scratch.SetImageSize(dimension);
                var islands = new Dictionary<IList<int>,SmearWordRange>();
                int source = indices[part.Target.Document];
                for (int i = 0; i < surface.Surface.FaceCount; i++)
                {
                    var island = surface.GetUvIslandFaces(i);
                    if (i == 0) firstIslands[part.Owner - 1] = island;
                    var range = new SmearWordRange();
                    if (island != null && !islands.TryGetValue(island, out range))
                    {
                        // Same triangle-center and wrapping rules as the reference path. Build each
                        // island once, even when several participating faces belong to it.
                        try { SendUvCoverage.SmearIslandSpans(surface, island, part.Width, part.Height, ref work, scratch.WriteSpan); }
                        catch (InvalidOperationException error) { throw new NotSupportedException(error.Message, error); }
                        range = scratch.AppendTo(collected);
                        islands.Add(island, range);
                    }
                    int t = i * 3;
                    faces[part.Offset + i] = new Face {
                        Ua = part.UV[triangles[t]], Ub = part.UV[triangles[t+1]], Uc = part.UV[triangles[t+2]],
                        Scale = part.Scale, Offset = part.Shift, Owner = part.Owner, SourceIndex = source,
                        Width = part.Width, Height = part.Height, Repeat = part.Repeat ? 1 : 0,
                        WordStart = range.Start, WordCount = range.Count, Selected = (int)Scene[part.Offset + i].Selected
                    };
                }
            }
            words = collected.ToArray();
            smearWords = words;
            smearFirstIslands = firstIslands;
            smearFaces = faces;
        }

        private struct SmearWordRange
        {
            internal int Start, Count;
        }

        private sealed class SmearIslandWords
        {
            // A single scratch bit per texture pixel, reused for every island. Only
            // nonempty words are transferred, sorted for the GPU's binary lookup.
            private uint[] scratch = new uint[0];
            private readonly List<int> used = new List<int>();
            internal void SetImageSize(int pixels)
            {
                int count = (pixels + 31) / 32;
                if (count > scratch.Length) scratch = new uint[count];
            }

            internal void WriteSpan(int start, int length)
            {
                int lastPixel = start + length - 1;
                int firstWord = start >> 5, lastWord = lastPixel >> 5;
                for (int index = firstWord; index <= lastWord; index++)
                {
                    uint bits = uint.MaxValue;
                    if (index == firstWord) bits &= uint.MaxValue << (start & 31);
                    if (index == lastWord) bits &= uint.MaxValue >> (31 - (lastPixel & 31));
                    if (scratch[index] == 0) used.Add(index);
                    scratch[index] |= bits;
                }
            }

            internal SmearWordRange AppendTo(List<Word> target)
            {
                if (used.Count > MaxSmearWords - target.Count)
                    throw new NotSupportedException("These UV islands exceed the GPU Smear lookup coverage budget.");
                var range = new SmearWordRange { Start = target.Count, Count = used.Count };
                used.Sort();
                foreach (int index in used)
                {
                    target.Add(new Word { LinearWord = (uint)index, Bits = scratch[index] });
                    scratch[index] = 0;
                }
                used.Clear();
                return range;
            }
        }
    }
}
