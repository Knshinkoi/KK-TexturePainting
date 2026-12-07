using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class UvTextureCopy
    {
        internal struct PixelSample
        {
            internal int Count;
            private int p0, p1, p2, p3;
            private float w0, w1, w2, w3;

            internal void Add(int pixel, float weight)
            {
                switch (Count++)
                {
                    case 0: p0 = pixel; w0 = weight; break;
                    case 1: p1 = pixel; w1 = weight; break;
                    case 2: p2 = pixel; w2 = weight; break;
                    case 3: p3 = pixel; w3 = weight; break;
                }
            }

            internal int Pixel(int i) { return i == 0 ? p0 : i == 1 ? p1 : i == 2 ? p2 : p3; }
            internal float Weight(int i) { return i == 0 ? w0 : i == 1 ? w1 : i == 2 ? w2 : w3; }
        }

        // Store a source index for simple island translations. Only texels that actually
        // need interpolation pay for four taps. Geometry and edge searches run once per map.
        internal sealed class PixelMap
        {
            private const int BlockSize = 1024;
            private readonly int sourceWidth, width, sourceColumns, columns;
            private int[] destinations, sources;
            private readonly List<PixelSample[]> blends = new List<PixelSample[]>();
            private int blendCount;
            internal int Count { get; private set; }
            internal long MemoryBytes
            {
                get { return (destinations == null ? 0 : destinations.LongLength * 8) + (long)blends.Count * BlockSize * 36; }
            }

            internal PixelMap(int sourceWidth, int width)
            {
                this.sourceWidth = sourceWidth;
                this.width = width;
                sourceColumns = (sourceWidth + TileSize - 1) / TileSize;
                columns = (width + TileSize - 1) / TileSize;
            }

            internal void Allocate(int count)
            {
                destinations = new int[count];
                sources = new int[count];
            }

            internal bool Intersects(UvIslandRoomLayout.Raster raster)
            {
                for(int i=0;i<Count;i++)
                    if(raster.Contains(destinations[i]%width,destinations[i]/width)) return true;
                return false;
            }

            internal void Add(int destination, PixelSample sample, Func<long,bool> allow, long workBytes)
            {
                destinations[Count] = destination;
                if (sample.Count == 1) sources[Count++] = sample.Pixel(0);
                else
                {
                    int slot = blendCount % BlockSize;
                    if (slot == 0)
                    {
                        if (allow != null && !allow(workBytes + (blends.Count + 1L) * BlockSize * 36))
                            throw new InvalidOperationException("The painting memory limit is reached while mapping the moved UVs.");
                        blends.Add(new PixelSample[BlockSize]);
                    }
                    blends[blendCount / BlockSize][slot] = sample;
                    sources[Count++] = ~blendCount;
                    blendCount++;
                }
            }

            private PixelSample Blend(int code)
            {
                int index = ~code;
                return blends[index / BlockSize][index % BlockSize];
            }

            private static void TileAddress(int pixel, int rowWidth, int tileColumns, out int key, out int local)
            {
                int x = pixel % rowWidth, y = pixel / rowWidth;
                key = (y / TileSize) * tileColumns + x / TileSize;
                local = ((y % TileSize) * TileSize + x % TileSize) * 8;
            }

            private static byte Round(float value) { return (byte)Mathf.Clamp(Mathf.RoundToInt(value), 0, 255); }

            private void SampleBase(int code, byte[] source, byte[] result, int offset)
            {
                if (code >= 0)
                {
                    Buffer.BlockCopy(source, code * 4, result, offset, 4);
                    return;
                }
                var sample = Blend(code);
                float r = 0, g = 0, b = 0, a = 0, total = 0;
                for (int j = 0; j < sample.Count; j++)
                {
                    int src = sample.Pixel(j) * 4;
                    float weight = sample.Weight(j);
                    r += weight * source[src]; g += weight * source[src + 1];
                    b += weight * source[src + 2]; a += weight * source[src + 3];
                    total += weight;
                }
                result[offset] = Round(r / total); result[offset + 1] = Round(g / total);
                result[offset + 2] = Round(b / total); result[offset + 3] = Round(a / total);
            }

            internal void ApplyBase(byte[] source, byte[] dest, byte[] destCoverage = null)
            {
                if (ReferenceEquals(source, dest)) throw new ArgumentException("The UV copy needs an independent source snapshot.");
                for (int i = 0; i < Count; i++)
                {
                    int pixel = destinations[i];
                    SampleBase(sources[i], source, dest, pixel * 4);
                    if (destCoverage != null) destCoverage[pixel >> 3] |= (byte)(1 << (pixel & 7));
                }
            }

            internal Dictionary<int,byte[]> BaseTiles(byte[] source)
            {
                var result = new Dictionary<int,byte[]>();
                for (int i = 0; i < Count; i++)
                {
                    int key, local;
                    TileAddress(destinations[i], width, columns, out key, out local);
                    byte[] tile;
                    if (!result.TryGetValue(key, out tile)) result.Add(key, tile = new byte[TexturePaintDocument.TileBytes]);
                    SampleBase(sources[i], source, tile, local);
                    tile[local + 4] = tile[local + 5] = tile[local + 6] = tile[local + 7] = 255;
                }
                return result;
            }

            // Each channel has its own paint coverage (including in a mask layer).
            // Interpolate its premultiplied value so an empty neighbour softens coverage
            // without turning the painted colour black. Texture alpha is an independent channel.
            private void SampleLayer(int code, TexturePaintLayer layer, byte[] result, float[] sums)
            {
                int key, local;
                byte[] tile;
                if (code >= 0)
                {
                    TileAddress(code, sourceWidth, sourceColumns, out key, out local);
                    if (layer.Tiles.TryGetValue(key, out tile)) Buffer.BlockCopy(tile, local, result, 0, 8);
                    else Array.Clear(result, 0, 8);
                    return;
                }
                var sample = Blend(code);
                Array.Clear(sums, 0, 8);
                float total = 0;
                for (int i = 0; i < sample.Count; i++)
                {
                    float weight = sample.Weight(i);
                    total += weight;
                    TileAddress(sample.Pixel(i), sourceWidth, sourceColumns, out key, out local);
                    if (!layer.Tiles.TryGetValue(key, out tile)) continue;
                    for (int channel = 0; channel < 4; channel++)
                    {
                        float coverage = weight * tile[local + 4 + channel];
                        sums[channel] += coverage * tile[local + channel];
                        sums[4 + channel] += coverage;
                    }
                }
                for (int channel = 0; channel < 4; channel++)
                {
                    float coverage = sums[4 + channel];
                    result[channel] = coverage > 0 ? Round(sums[channel] / coverage) : (byte)0;
                    result[4 + channel] = Round(coverage / total);
                }
            }

            // dest already contains its original or resized tiles. They may share their
            // storage with the source, a previous history step, or a parallel document.
            internal long ApplyLayer(TexturePaintLayer source, TexturePaintLayer dest, Func<long,bool> allow = null)
            {
                if (ReferenceEquals(source, dest)) throw new ArgumentException("The UV copy needs an independent layer snapshot.");
                if (Count == 0 || (source.Tiles.Count == 0 && dest.Tiles.Count == 0)) return 0;
                var owned = new HashSet<int>();
                var pixel = new byte[8];
                var sums = new float[8];
                for (int i = 0; i < Count; i++)
                {
                    int key, local;
                    TileAddress(destinations[i], width, columns, out key, out local);
                    SampleLayer(sources[i], source, pixel, sums);
                    byte[] tile;
                    dest.Tiles.TryGetValue(key, out tile);
                    int channel = 0;
                    while (channel < 8 && pixel[channel] == (tile == null ? 0 : tile[local + channel])) channel++;
                    if (channel == 8) continue;
                    if (owned.Add(key))
                    {
                        // Checking the workspace visits every open document. Check the
                        // first allocation and every 32 tiles (256 KiB), then the final size.
                        if (owned.Count == 1 || owned.Count % 32 == 0) CheckLayerBytes(owned.Count, allow);
                        tile = tile == null ? new byte[TexturePaintDocument.TileBytes] : (byte[])tile.Clone();
                        dest.Tiles[key] = tile;
                    }
                    Buffer.BlockCopy(pixel, 0, tile, local, 8);
                }
                if (owned.Count != 0)
                {
                    if (owned.Count > 1 && owned.Count % 32 != 0) CheckLayerBytes(owned.Count, allow);
                    dest.ContentPixels = -1;
                    dest.Differs = null;
                }
                return (long)owned.Count * TexturePaintDocument.TileBytes;
            }

            private static void CheckLayerBytes(int count, Func<long,bool> allow)
            {
                if (allow != null && !allow((long)count * TexturePaintDocument.TileBytes))
                    throw new InvalidOperationException("The painting memory limit is reached while copying an editable UV layer.");
            }
        }
    }
}
