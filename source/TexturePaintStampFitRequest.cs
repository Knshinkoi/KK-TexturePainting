using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Capture the already-connected Flexible domain on the game thread. The worker
    // receives geometry for just this impression and owns its private, unpublished patch.
    internal sealed class TexturePaintStampFitRequest
    {
        internal TexturePaintStampFitSolver.Input Input;
        internal int[] Neighbors;
        internal double[] MeanArrival;
        private TexturePaintWrapPatch patch;
        private readonly double sourcePixelsPerMetre;

        private TexturePaintStampFitRequest(double sourcePixelsPerMetre)
        {
            this.sourcePixelsPerMetre = sourcePixelsPerMetre;
        }

        internal static TexturePaintStampFitRequest Capture(TexturePaintSurface surface, TexturePaintSurface.Hit hit,
            float radius, Vector3 right, Vector3 up, float maximumBend, TextureBrushShape shape, float aspect)
        {
            return CaptureWithTopology(surface, hit, radius, right, up, maximumBend, shape, aspect, null);
        }

        internal static TexturePaintStampFitRequest CaptureWithTopology(TexturePaintSurface surface, TexturePaintSurface.Hit hit,
            float radius, Vector3 right, Vector3 up, float maximumBend, TextureBrushShape shape, float aspect,
            TexturePaintWrapTopology topology)
        {
            if (surface == null || shape == null || !(aspect > 0) || !(radius > 0)) return null;
            // The artwork is centered in a square of Side pixels. Rotation preserves
            // length. Use the more compressed brush axis to bound source-pixel drift.
            double scale = shape.Side * Math.Max(aspect, 1d / aspect) / (2d * radius);
            if (double.IsInfinity(scale) || double.IsNaN(scale)) return null;
            var request = new TexturePaintStampFitRequest(scale);
            try
            {
                request.patch = TexturePaintWrapPatch.CreateCore(surface, hit, radius, right, up, maximumBend,
                    topology, TexturePaintWrapMode.FlexibleImage, null, request);
            }
            catch (TexturePaintWrapException) { return null; }
            return request.Input == null ? null : request;
        }

        internal TexturePaintWrapPatch Solve(Func<bool> cancelled)
        {
            TexturePaintStampFitSolver.Result solution;
            if (cancelled() || !TexturePaintStampFitSolver.TrySolve(Input, cancelled, out solution)) return null;
            bool[] keep;
            float[] coordinates;
            if (!TexturePaintStampFitValidation.TryValidate(Input, solution, Neighbors, MeanArrival,
                    sourcePixelsPerMetre, cancelled, out keep, out coordinates) || cancelled()) return null;
            patch.FinishStampFit(Input.FaceIds, keep, coordinates);
            return patch;
        }
    }

    internal sealed partial class TexturePaintWrapPatch
    {
        private TexturePaintStampFitRequest fitCapture;
        internal bool IsFittedStamp { get; private set; }

        private void CaptureStampDomain(TexturePaintWrapTopology graph, List<int> order,
            Dictionary<int,int> faceIndex, int[] sectors, Vector2[] initial, MappedFace seed, float radius)
        {
            int count = order.Count;
            var input = new TexturePaintStampFitSolver.Input {
                FaceIds = order.ToArray(), CornerVertices = sectors,
                WorldCorners = new double[count * 9], InitialCoordinates = new double[initial.Length * 2],
                SeedFaceIndex = faceIndex[seed.Face], Radius = radius,
                SeedCoordinates = new double[] { seed.A.x, seed.A.y, seed.B.x, seed.B.y, seed.C.x, seed.C.y }
            };
            var adjacent = new int[count * 3];
            var arrival = new double[count];
            for (int v = 0; v < initial.Length; ++v)
            {
                input.InitialCoordinates[2*v] = initial[v].x;
                input.InitialCoordinates[2*v+1] = initial[v].y;
            }
            for (int i = 0; i < count; ++i)
            {
                int face = order[i];
                for (int c = 0; c < 3; ++c)
                {
                    int slot = 3*i+c;
                    Vector3 p = source.Positions[source.Triangles[3*face+c]];
                    input.WorldCorners[3*slot] = p.x;
                    input.WorldCorners[3*slot+1] = p.y;
                    input.WorldCorners[3*slot+2] = p.z;
                    int neighbor;
                    adjacent[slot] = faceIndex.TryGetValue(graph.Next(face,c), out neighbor) ? neighbor : -1;
                    arrival[i] += surfaceDistances[CornerId(face,c)] / 3d;
                }
            }
            fitCapture.Input = input;
            fitCapture.Neighbors = adjacent;
            fitCapture.MeanArrival = arrival;
        }

        internal void FinishStampFit(int[] faceIds, bool[] keep, float[] coordinates)
        {
            // All geometry/distance data belong to this patch. Keep the original
            // surface arrivals for the per-texel reach check on either painting engine.
            faces.Clear();
            mapped.Clear();
            for (int i = 0; i < faceIds.Length; ++i)
            {
                if (!keep[i]) continue;
                int k = i*6;
                Add(new MappedFace { Face = faceIds[i],
                    A = new Vector2(coordinates[k],coordinates[k+1]),
                    B = new Vector2(coordinates[k+2],coordinates[k+3]),
                    C = new Vector2(coordinates[k+4],coordinates[k+5]) });
            }
            Mode = TexturePaintWrapMode.Legacy; // physical XY, no additional disk transform
            DiskCenter = new Vector2(0,0);
            DiskRotation = new Vector2(1,0);
            IsFittedStamp = true;
            OriginalFaceCount = faces.Count;
        }
    }
}
