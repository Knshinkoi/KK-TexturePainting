using System;
using System.Collections.Generic;
using UnityEngine;
using Native = ClothingFitPreview.TexturePaintGpuNative;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private GpuSmearBlockers multiSmearBlockers;

        private sealed class GpuSmearBlockers
        {
            // A projected dab uses a held visibility scene. The CPU also checks
            // renderer visibility while the stroke runs, including unchecked meshes.
            private readonly Renderer[] renderers;
            private readonly bool[] visible;

            internal GpuSmearBlockers(List<MultiBlocker> blockers)
            {
                renderers = new Renderer[blockers.Count];
                visible = new bool[blockers.Count];
                for (int i = 0; i < blockers.Count; i++)
                {
                    renderers[i] = blockers[i].Renderer;
                    visible[i] = Visible(renderers[i]);
                }
            }

            private static bool Visible(Renderer renderer)
            {
                return renderer && renderer.enabled && renderer.gameObject.activeInHierarchy;
            }

            internal bool Matches(List<MultiBlocker> blockers)
            {
                if (blockers.Count != renderers.Length) return false;
                for (int i = 0; i < renderers.Length; i++)
                {
                    var renderer = blockers[i].Renderer;
                    if (!ReferenceEquals(renderer, renderers[i]) || Visible(renderer) != visible[i]) return false;
                }
                return true;
            }
        }

        private sealed class GpuSmearLookup
        {
            private const int MaxTriangles = 16384;
            private readonly MultiGpuGeometryBook book;
            private readonly long headroom;
            private long reservedBytes;
            private readonly int[] receiverTriangleCapacity, receiverJobCapacity;
            private int dabJobs, largestJobCount, largestBatch, largestChart, largestGrid, largestIndexCount;
            private readonly int[] contexts;
            private readonly Dictionary<TexturePaintDocument,int> indices = new Dictionary<TexturePaintDocument,int>();
            private readonly Native.LookupBatch[] batches;
            private Native.LookupFace[] faces;
            private Native.LookupWord[] words;
            private Native.LookupChart[] chart = new Native.LookupChart[0];
            private Native.Triangle[] triangles = new Native.Triangle[0];
            private int batchCount, triangleCount, chartCount;
            private float chartReach, cellSize;
            private Vector2 previous;
            private bool allowLocal;
            internal bool Any { get { return triangleCount != 0; } }

            internal GpuSmearLookup(MultiGpuGeometryBook book, IList<GpuPaintTarget> targets, long lookupHeadroomBytes)
            {
                if (!Native.SupportsSmearLookup || targets.Count == 0 || targets.Count > GpuSmearPackets.MaxContexts)
                    throw new NotSupportedException("GPU Smear surface lookup is unavailable for these targets.");
                this.book = book;
                headroom = lookupHeadroomBytes;
                receiverTriangleCapacity = new int[targets.Count];
                receiverJobCapacity = new int[targets.Count];
                contexts = new int[targets.Count];
                batches = new Native.LookupBatch[targets.Count];
                for (int i = 0; i < targets.Count; i++)
                {
                    contexts[i] = targets[i].Id;
                    indices.Add(targets[i].Document, i);
                }
                book.GetSmearLookup(indices, out faces, out words);
                reservedBytes = (long)faces.Length * 72 + (long)words.Length * 8 + 32;
                CheckHeadroom();
            }

            private void CheckHeadroom()
            {
                if (reservedBytes > headroom)
                    throw new NotSupportedException("These Smear lookup buffers exceed the remaining GPU painting allowance.");
            }

            // The helper grows each resource independently and reuses it in later dabs.
            private void Reserve(ref int capacity, int count, int stride)
            {
                if (count <= capacity) return;
                reservedBytes += (long)(count - capacity) * stride;
                capacity = count;
                CheckHeadroom();
            }

            private int ChartCell(float coordinate)
            {
                return Mathf.FloorToInt(Mathf.Clamp(coordinate, -chartReach, chartReach) / cellSize);
            }

            private void ReserveChart()
            {
                if (chartCount == 0) return;
                if (cellSize <= 0 || chartReach <= 0 || chartReach / cellSize > 35f)
                    throw new NotSupportedException("The GPU cannot index this Smear surface chart.");
                int side = ChartCell(chartReach) - ChartCell(-chartReach) + 1, entries = 0;
                for (int i = 0; i < chartCount; i++)
                {
                    var t = chart[i];
                    int x0 = ChartCell(Math.Min(t.A.x, Math.Min(t.B.x, t.C.x)));
                    int y0 = ChartCell(Math.Min(t.A.y, Math.Min(t.B.y, t.C.y)));
                    int x1 = ChartCell(Math.Max(t.A.x, Math.Max(t.B.x, t.C.x)));
                    int y1 = ChartCell(Math.Max(t.A.y, Math.Max(t.B.y, t.C.y)));
                    entries += (x1 - x0 + 1) * (y1 - y0 + 1);
                }
                Reserve(ref largestChart, chartCount, 28);
                Reserve(ref largestGrid, side * side, 8);
                Reserve(ref largestIndexCount, entries, 4);
            }

            internal IEnumerable<int> Prepare()
            {
                if (faces == null) yield break;
                int result;
                while ((result = Native.SetSmearLookup(contexts, faces, words)) == -2) yield return 0;
                if (result == -3) throw new NotSupportedException("The GPU could not fit these Smear surfaces.");
                Native.Check(contexts[0], result);
                faces = null;
                words = null;
            }

            internal void BeginDab(MultiWrapGeometry.PreparedPatch donor, Vector2 previousChartPoint, bool local)
            {
                batchCount = triangleCount = dabJobs = 0;
                chartCount = donor == null ? 0 : donor.WriteSmearChart(book, ref chart);
                chartReach = donor == null ? 0 : donor.Patch.SmearChartReach;
                cellSize = donor == null ? 0 : donor.Patch.SmearChartCellSize;
                previous = previousChartPoint;
                allowLocal = local;
                ReserveChart();
            }

            internal void Add(GpuPaintTarget target, Native.Triangle[] receivers, Native.Parameters brush)
            {
                if (receivers.Length == 0) return;
                if (receivers.Length > MaxTriangles - triangleCount) throw new GpuSmearCapacityException();
                int destination = indices[target.Document], jobs = 0;
                foreach (var t in receivers)
                {
                    long area = ((long)t.X1 - t.X0 + 1) * ((long)t.Y1 - t.Y0 + 1);
                    long count = (area + 255) / 256;
                    if (count > 16384 - dabJobs - jobs) throw new GpuSmearCapacityException();
                    jobs += (int)count;
                }
                dabJobs += jobs;
                Reserve(ref largestJobCount, dabJobs, 256 * 40);
                Reserve(ref largestBatch, receivers.Length, 4);
                Reserve(ref receiverTriangleCapacity[destination], receivers.Length, 128);
                Reserve(ref receiverJobCapacity[destination], jobs, 8);
                int end = triangleCount + receivers.Length;
                if (triangles.Length < end) Array.Resize(ref triangles, Math.Max(end, Math.Min(MaxTriangles, triangles.Length * 2)));
                Array.Copy(receivers, 0, triangles, triangleCount, receivers.Length);
                batches[batchCount++] = new Native.LookupBatch {
                    Brush = brush, Destination = destination, First = triangleCount, Count = receivers.Length,
                    PreviousX = previous.x, PreviousY = previous.y, AllowLocal = allowLocal ? 1 : 0,
                    ChartReach = chartReach, ChartCellSize = cellSize
                };
                triangleCount = end;
            }

            internal IEnumerable<int> Submit()
            {
                int result;
                while ((result = Native.GroupedSmearLookup(contexts, batches, batchCount, triangles, triangleCount, chart, chartCount)) == -2)
                    yield return 0;
                if (result == -3) throw new GpuSmearCapacityException();
                Native.Check(contexts[0], result);
            }
        }
    }
}
