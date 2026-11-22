using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // This is the last geometry gate, after fitting and before creating any
    // Unity/GPU map. It validates the actual float coordinates to be submitted.
    // All arrays belong to a worker snapshot; there are no Unity calls here.
    internal static partial class TexturePaintStampFitValidation
    {
        private const int MaximumFaces = 12000;
        private const int MaximumOverlapPairs = 262144;
        private const long MaximumWork = 32000000;
        private const double OverlapTolerance = 1e-10;
        private const double MinimumAreaRatio = 1e-10;
        private const double MaximumSourcePixelDrift = .05;

        internal sealed class Report
        {
            internal string Reason;
            internal int Attempts, InputFaces, RetainedFaces, OverlapPairs;
            internal double RescueWeight, SourcePixelDrift, RemovedAreaFraction;
            internal long Work;
        }

        // Coordinates always retain the original face order (six floats per
        // face). The caller must publish only faces whose keep entry is true.
        // False never returns a partially checked map.
        internal static bool TryValidate(TexturePaintStampFitSolver.Input input,
            TexturePaintStampFitSolver.Result result, int[] adjacentFaces,
            double[] arrival, double sourcePixelsPerMetre, Func<bool> cancelled,
            out bool[] keep, out float[] coords)
        {
            Report report;
            return TryValidate(input, result, adjacentFaces, arrival,
                sourcePixelsPerMetre, cancelled, out keep, out coords, out report);
        }

        internal static bool TryValidate(TexturePaintStampFitSolver.Input input,
            TexturePaintStampFitSolver.Result result, int[] adjacentFaces,
            double[] arrival, double sourcePixelsPerMetre, Func<bool> cancelled,
            out bool[] keep, out float[] coords, out Report report)
        {
            keep = null;
            coords = null;
            report = new Report();
            Budget budget = new Budget(cancelled);
            Data data;
            string reason;
            if (!TryPrepare(input, result, adjacentFaces, arrival,
                sourcePixelsPerMetre, budget, out data, out reason))
                return Fail(report, budget, reason);
            report.InputFaces = data.Count;

            double[] solved = result.PhysicalCoordinates;
            double[] initial = result.InitialPhysicalCoordinates;
            double seedTolerance = Math.Max(input.Radius * 1e-10, 1e-14);
            int seedOffset = data.Seed * 6;
            for (int k = 0; k < 6; ++k)
                if (Math.Abs(solved[seedOffset + k] - input.SeedCoordinates[k]) > seedTolerance)
                    return Fail(report, budget, "The fitted seed does not preserve the physical brush frame.");

            float[] candidate = new float[solved.Length];
            double[] exact = new double[solved.Length];
            bool initialChecked = false;
            // Attempt zero is the unmodified fit. Subsequent attempts move by
            // powers of two toward the SAME seed-pinned starting chart. The
            // hard source-pixel bound prevents this numerical repair changing
            // the design or disguising a materially folded result.
            for (int attempt = 0; attempt <= 25; ++attempt)
            {
                double alpha = attempt == 0 ? 0 : Math.Pow(2, attempt - 25);
                if (attempt > 0 && !initialChecked)
                {
                    initialChecked = true;
                    for (int k = 0; k < 6; ++k)
                        if (Math.Abs(initial[seedOffset + k] - solved[seedOffset + k]) > seedTolerance)
                            return Fail(report, budget, "Initial and fitted seed coordinates disagree.");
                    bool[] initialKeep;
                    int initialOverlaps;
                    if (!TryAnalyze(data, initial, false, budget, out initialKeep,
                        out initialOverlaps, out reason))
                        return Fail(report, budget, "The initial repair reference is not already valid and overlap-free. " + reason);
                }

                report.Attempts = attempt + 1;
                report.RescueWeight = alpha;
                double maximumDrift = 0;
                if (!budget.Spend(data.Count * 6)) return Fail(report, budget, budget.Reason);
                for (int p = 0; p < solved.Length; p += 2)
                {
                    // A float cast is deliberately retained, even for the
                    // first attempt: validating only the doubles misses tiny
                    // inverted or overlapping triangles after submission.
                    candidate[p] = (float)(solved[p] + alpha * (initial[p] - solved[p]));
                    candidate[p + 1] = (float)(solved[p + 1] + alpha * (initial[p + 1] - solved[p + 1]));
                    exact[p] = candidate[p];
                    exact[p + 1] = candidate[p + 1];
                    double drift = Length(exact[p] - solved[p], exact[p + 1] - solved[p + 1]);
                    if (!Finite(drift)) return Fail(report, budget, "Submission coordinates are not finite.");
                    maximumDrift = Math.Max(maximumDrift, drift);
                }
                report.SourcePixelDrift = maximumDrift * sourcePixelsPerMetre;
                if (!Finite(report.SourcePixelDrift) || report.SourcePixelDrift > MaximumSourcePixelDrift)
                    return Fail(report, budget, "Float-coordinate repair would move the artwork by more than 0.05 source pixels.");

                // These operations intentionally round at float precision,
                // just as the submitted geometry does. The second check in
                // TryAnalyze also uses exact doubles of those float values.
                bool positive = true;
                for (int f = 0; f < data.Count; ++f)
                {
                    int p = f * 6;
                    float ax = (float)(candidate[p + 2] - candidate[p]);
                    float ay = (float)(candidate[p + 3] - candidate[p + 1]);
                    float bx = (float)(candidate[p + 4] - candidate[p]);
                    float by = (float)(candidate[p + 5] - candidate[p + 1]);
                    float first = (float)(ax * by), second = (float)(ay * bx);
                    float area = (float)((float)(first - second) * (float)data.Orientation);
                    if (!Finite(area) || area <= data.WorldArea[f] * MinimumAreaRatio)
                    { positive = false; break; }
                }
                if (!positive) continue;

                bool[] accepted;
                int overlaps;
                if (!TryAnalyze(data, exact, true, budget, out accepted, out overlaps, out reason))
                {
                    if (budget.Failed) return Fail(report, budget, budget.Reason);
                    // A fixed work/memory limit is never retried with a larger
                    // allocation, and a disconnected input cannot be repaired
                    // by a different interpolation weight.
                    if (reason == PairCapacityReason || reason == DisconnectedReason)
                        return Fail(report, budget, reason);
                    continue;
                }
                if (!budget.CheckCancellation()) return Fail(report, budget, budget.Reason);
                int retained = 0;
                double retainedArea = 0;
                for (int f = 0; f < data.Count; ++f)
                    if (accepted[f]) { ++retained; retainedArea += data.WorldArea[f]; }
                report.RetainedFaces = retained;
                report.OverlapPairs = overlaps;
                report.RemovedAreaFraction = Math.Max(0, 1 - retainedArea / data.TotalWorldArea);
                report.Work = budget.Work;
                report.Reason = "Accepted exact float coordinates; retained faces are connected, positively oriented, and do not overlap.";
                keep = accepted;
                coords = candidate;
                return true;
            }
            return Fail(report, budget, "No valid float-coordinate map was found within the repair bound.");
        }

        private const string PairCapacityReason = "Overlap pair capacity exceeded; no map was accepted.";
        private const string DisconnectedReason = "The input chart is disconnected from its seed face.";

        private sealed class Data
        {
            internal int Count, Seed;
            internal int[] Faces, Adjacent;
            internal double[] Arrival, WorldArea;
            internal double Radius, Orientation, TotalWorldArea;
        }

        private sealed class Budget
        {
            private readonly Func<bool> cancelled;
            private int untilPoll;
            internal long Work;
            internal bool Failed;
            internal string Reason;
            internal Budget(Func<bool> cancelled) { this.cancelled = cancelled; }
            internal bool Reject(string reason)
            { Failed = true; Reason = reason; return false; }
            internal bool CheckCancellation()
            {
                if (Failed) return false;
                if (cancelled != null && cancelled()) return Reject("Stamp fitting was cancelled.");
                return true;
            }
            internal bool Spend(int units)
            {
                if (Failed) return false;
                Work += units;
                if (Work > MaximumWork)
                { Failed = true; Reason = "The chart exceeded the bounded validation work allowance."; return false; }
                untilPoll -= units;
                if (untilPoll <= 0)
                {
                    untilPoll = 1024;
                    if (!CheckCancellation()) return false;
                }
                return true;
            }
        }

        private static bool Fail(Report report, Budget budget, string reason)
        { report.Work = budget.Work; report.Reason = reason; return false; }

        private static bool TryPrepare(TexturePaintStampFitSolver.Input input,
            TexturePaintStampFitSolver.Result result, int[] adjacent,
            double[] arrival, double sourcePixelsPerMetre, Budget budget,
            out Data data, out string reason)
        {
            data = null;
            reason = "Invalid stamp validation input.";
            if (input == null || result == null || input.FaceIds == null) return false;
            int count = input.FaceIds.Length;
            if (count < 1 || count > MaximumFaces || input.SeedFaceIndex < 0 || input.SeedFaceIndex >= count ||
                input.WorldCorners == null || input.WorldCorners.Length != count * 9 ||
                input.SeedCoordinates == null || input.SeedCoordinates.Length != 6 ||
                result.PhysicalCoordinates == null || result.PhysicalCoordinates.Length != count * 6 ||
                result.InitialPhysicalCoordinates == null || result.InitialPhysicalCoordinates.Length != count * 6 ||
                adjacent == null || adjacent.Length != count * 3 || arrival == null || arrival.Length != count ||
                !Finite(input.Radius) || input.Radius <= 0 ||
                !Finite(sourcePixelsPerMetre) || sourcePixelsPerMetre <= 0 ||
                (result.Orientation != 1 && result.Orientation != -1)) return false;
            if (!budget.Spend(count * 20)) { reason = budget.Reason; return false; }
            HashSet<int> ids = new HashSet<int>();
            double[] areas = new double[count];
            double total = 0;
            for (int f = 0; f < count; ++f)
            {
                if (input.FaceIds[f] < 0 || !ids.Add(input.FaceIds[f]) || !Finite(arrival[f]) || arrival[f] < 0) return false;
                for (int e = 0; e < 3; ++e)
                {
                    int next = adjacent[f * 3 + e];
                    if (next < -1 || next >= count || next == f) return false;
                }
                int p = f * 9;
                for (int k = 0; k < 9; ++k) if (!Finite(input.WorldCorners[p + k])) return false;
                double ax = input.WorldCorners[p + 3] - input.WorldCorners[p];
                double ay = input.WorldCorners[p + 4] - input.WorldCorners[p + 1];
                double az = input.WorldCorners[p + 5] - input.WorldCorners[p + 2];
                double bx = input.WorldCorners[p + 6] - input.WorldCorners[p];
                double by = input.WorldCorners[p + 7] - input.WorldCorners[p + 1];
                double bz = input.WorldCorners[p + 8] - input.WorldCorners[p + 2];
                double x = ay * bz - az * by, y = az * bx - ax * bz, z = ax * by - ay * bx;
                double area = Math.Sqrt(x * x + y * y + z * z);
                if (!Finite(area) || area <= 1e-30) return false;
                areas[f] = area;
                total += area;
            }
            if (!Finite(total) || total <= 0) return false;
            for (int k = 0; k < result.PhysicalCoordinates.Length; ++k)
                if (!Finite(result.PhysicalCoordinates[k]) || !Finite(result.InitialPhysicalCoordinates[k])) return false;
            for (int k = 0; k < 6; ++k) if (!Finite(input.SeedCoordinates[k])) return false;
            data = new Data { Count = count, Seed = input.SeedFaceIndex, Faces = input.FaceIds,
                Adjacent = adjacent, Arrival = arrival, WorldArea = areas, Radius = input.Radius,
                Orientation = result.Orientation, TotalWorldArea = total };
            reason = null;
            return true;
        }

        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

        private static double Length(double x, double y)
        {
            x = Math.Abs(x); y = Math.Abs(y);
            double scale = Math.Max(x, y);
            if (!Finite(scale) || scale == 0) return scale;
            x /= scale; y /= scale;
            return scale * Math.Sqrt(x * x + y * y);
        }
    }
}
