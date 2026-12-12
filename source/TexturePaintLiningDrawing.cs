using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Projected passes normally see through very close checked meshes. If a
        // separate reverse surface is inside that allowance, the outer shell must
        // still occlude it. Only the paired pass may paint it, at the chosen gap.
        private HashSet<TexturePaintSurface> DrawingShells(DrawingSession state)
        {
            float contact=BrushSurface.MeshContactDistance;
            if (state==null || state.Wrap || !LiningTool || contact<=0) return null;
            HashSet<TexturePaintSurface> shells=null;
            foreach (var hit in state.Samples)
            {
                var probe=hit;
                probe.LiningMaximum=contact;
                var pair=PairLining(probe,true);
                if (pair==null || pair.Outer==pair.Inner) continue;
                if (shells==null) shells=new HashSet<TexturePaintSurface>();
                shells.Add(pair.Outer);
            }
            return shells;
        }

        // The lining shader rechecks the shell, gap and occluders at every texel.
        // A shared-UV texel claimed by the immediately preceding outer pass is
        // skipped so a partially opaque stroke or erase is only applied once.
        private void SetDrawingLining(ref TexturePaintGpuNative.Parameters p, PaintLining pair,
            bool group, bool sharesPrimary)
        {
            p.Flags |= TexturePaintGpuNative.LiningFlag;
            if (sharesPrimary) p.Flags |= TexturePaintGpuNative.LiningSharesPrimaryFlag;
            p.SmearDelta = pair.Outward;
            p.Reserved = pair.SignedMaximum;
            int first = group ? multiGpuBook.StartFace(pair.Outer) : 0;
            p.Reserved2 = first;
            p.Reserved3 = first + pair.Outer.Surface.FaceCount;
        }

        private void AppendDrawingLining(DrawingSession state, int index, GpuPaintTarget item,
            PaintSample outer, TexturePaintSurface mesh, Vector3 forward, bool projected, DrawingBatch primary)
        {
            if (state.LiningMaximum <= 0f) return;

            // Resolve once per origin (including mirrors and overtex1). The lining
            // may belong to another checked target. Cache misses as well as hits
            // so growing a drag doesn't repeatedly raycast every checked mesh.
            int key = -1 - (index * 2 + (item == gpuLinked ? 1 : 0));
            PaintLining pair;
            if (!state.LiningPairs.TryGetValue(key, out pair))
            {
                if (!state.Group) outer.OwnerSurface = mesh;
                outer.LiningMaximum = state.LiningMaximum;
                outer.LiningOnly = state.LiningOnly;
                pair = PairLining(outer, state.Group);
                state.LiningPairs.Add(key, pair);
            }
            if (pair == null || item.Document != pair.Document) return;
            state.LiningFound = true;

            var sample = LiningSample(outer, pair);
            var inner = pair.Inner;
            TexturePaintGpuNative.Triangle[] faces;
            TexturePaintWrapPatch chart=null;
            if (projected)
            {
                faces = state.Group
                    ? multiGpuBook.ProjectedDrawing(item.Document, sample.Hit, sample.Radius, sample.Right,
                        sample.Up, state.Tip, sample.View, state.Depth, inner)
                    : TexturePaintProjectionChart.Project(inner, item.Document, sample.Hit, sample.Radius,
                        sample.Right, sample.Up, state.Tip, state.Depth);
            }
            else if (state.Group)
            {
                MultiWrapGeometry.PreparedPatch joined;
                if (!state.GroupCharts.TryGetValue(key, out joined))
                {
                    var book = multiGpuBook.WrapGeometry;
                    TexturePaintSurface.Hit combined;
                    if (!book.TryGetCombinedHit(inner, sample.Hit, out combined)) return;
                    var patch = TexturePaintWrapPatch.CreateDrawing(book.Geometry, combined, sample.Right,
                        sample.Up, forward, sample.View, state.Depth, EffectiveWrapMaximumBend, book.Topology, state.Stretch);
                    joined = new MultiWrapGeometry.PreparedPatch(book, patch,
                        book.ComponentFor(inner, sample.Hit.Face), combined.Point);
                    state.GroupCharts.Add(key, joined);
                }
                chart = joined.Patch;
                faces = multiGpuBook.Dab(item.Document, sample.Hit, sample.Radius, sample.Right, sample.Up,
                    state.Tip, sample.View, joined, inner);
            }
            else
            {
                if (!state.Charts.TryGetValue(key, out chart))
                {
                    chart = TexturePaintWrapPatch.CreateDrawing(inner, sample.Hit, sample.Right,
                        sample.Up, forward, sample.View, state.Depth, EffectiveWrapMaximumBend, inner.GetWrapTopology(), state.Stretch);
                    state.Charts.Add(key, chart);
                }
                faces = inner.PrepareGpuDab(sample.Hit, sample.Radius, sample.Right, sample.Up,
                    item.Document.Width, item.Document.Height, state.Tip, true, EffectiveWrapMaximumBend, chart);
            }
            if (faces.Length != 0)
                AddDrawingBatch(state, item, sample, inner, faces, forward, projected, chart, primary);
        }
    }
}
