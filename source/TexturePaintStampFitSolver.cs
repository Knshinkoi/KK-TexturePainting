using System;

namespace ClothingFitPreview
{
    // Numeric worker only. Inputs are a captured, accepted-edge chart; no Unity
    // objects or mesh queries are accessed here. The output still requires the
    // submission-precision overlap/trim validator before it may paint anything.
    internal static partial class TexturePaintStampFitSolver
    {
        internal sealed class Input
        {
            internal int[] FaceIds;
            internal int[] CornerVertices;
            internal double[] WorldCorners;
            internal double[] InitialCoordinates;
            internal int SeedFaceIndex;
            internal double[] SeedCoordinates;
            internal double Radius;
            internal double ConstrainedMotionThreshold = 1e-5;
        }

        internal sealed class Result
        {
            internal double[] PhysicalCoordinates;
            internal double[] InitialPhysicalCoordinates;
            internal int Orientation;
            internal int Iterations;
            internal string Reason;
            internal double Energy;
            internal int HalfBandwidth;
            internal long WorkUnits;
        }

        internal const int MaximumFaces = 12000;
        internal const int MaximumVertices = MaximumFaces * 3;
        internal const int MaximumIterations = 250;
        internal const long MaximumBandSlots = 4000000;
        internal const long MaximumBoundaryPairs = 250000;
        internal const long MaximumWorkUnits = 300000000;
        private const double DeterminantFloor = 1e-10;

        internal sealed class WorkGuard
        {
            private readonly Func<bool> cancelled;
            internal long Units { get; private set; }
            internal WorkGuard(Func<bool> isCancelled) { cancelled = isCancelled; }
            internal void Check()
            {
                if (cancelled != null && cancelled()) throw new StopException("Stamp fitting cancelled.");
            }
            internal void Charge(long units)
            {
                Check();
                if (units < 0 || units > MaximumWorkUnits - Units)
                    throw new StopException("Stamp fitting work limit reached.");
                Units += units;
            }
        }

        internal sealed class StopException : Exception
        {
            internal StopException(string reason) : base(reason) { }
        }

        private sealed class Prepared
        {
            internal int Faces, Vertices, Orientation;
            internal int[] Triangles;
            internal bool[] Pinned;
            internal double[] Gradients, Weights, Initial, FixedRhs;
            internal StampFitMatrix Matrix;
            internal StampFitBoundary Boundary;
        }

        internal static bool TrySolve(Input input, Func<bool> cancelled, out Result result)
        {
            result = new Result();
            var work = new WorkGuard(cancelled);
            try
            {
                work.Check();
                Prepared p = Prepare(input, work);
                result.Orientation = p.Orientation;
                result.HalfBandwidth = p.Matrix.HalfBandwidth;
                result.InitialPhysicalCoordinates = Expand(p.Initial, p.Triangles, input.Radius);
                double[] full = (double[])p.Initial.Clone();
                double[] candidate = new double[full.Length], next = new double[full.Length];
                double[] rhs = new double[full.Length];
                double[] baseJ = new double[p.Faces * 4], candidateJ = new double[baseJ.Length], nextJ = new double[baseJ.Length];
                double[] rotations = new double[baseJ.Length], nextRotations = new double[baseJ.Length];
                FillJacobians(full, p, baseJ, work);
                double energy = Energy(baseJ, p, rotations, work);
                string reason = "Iteration limit reached.";
                for (int iteration = 0; iteration < MaximumIterations; iteration++)
                {
                    work.Check();
                    Array.Clear(rhs, 0, rhs.Length);
                    for (int f = 0; f < p.Faces; f++)
                    {
                        if ((f & 127) == 0) work.Charge(128 * 24);
                        int j = f * 4, g = f * 6;
                        double weight = p.Weights[f];
                        for (int c = 0; c < 3; c++)
                        {
                            int v = p.Triangles[f * 3 + c] * 2;
                            double gx = p.Gradients[g + c * 2], gy = p.Gradients[g + c * 2 + 1];
                            rhs[v] += weight * (rotations[j] * gx + rotations[j + 1] * gy);
                            rhs[v + 1] += weight * (rotations[j + 2] * gx + rotations[j + 3] * gy);
                        }
                    }
                    Array.Copy(full, candidate, full.Length);
                    p.Matrix.Solve(rhs, p.FixedRhs, candidate, work);
                    FillJacobians(candidate, p, candidateJ, work);
                    double step = 1, nextEnergy = energy;
                    bool accepted = false;
                    int[] sweptPairs = null;
                    bool sweepPrepared = false;
                    for (int line = 0; line < 40; line++)
                    {
                        work.Check();
                        bool valid = true;
                        for (int j = 0; j < baseJ.Length; j++)
                            nextJ[j] = step == 1 ? candidateJ[j] : baseJ[j] + step * (candidateJ[j] - baseJ[j]);
                        for (int f = 0; f < p.Faces; f++)
                        {
                            if ((f & 255) == 0) work.Charge(256 * 8);
                            int j = f * 4;
                            double determinant = (nextJ[j] * nextJ[j + 3] - nextJ[j + 1] * nextJ[j + 2]) * p.Orientation;
                            if (!Finite(determinant) || determinant <= DeterminantFloor) { valid = false; break; }
                        }
                        if (valid)
                        {
                            if (!sweepPrepared && step < 1 && p.Boundary.PairCount >= 256)
                            {
                                sweptPairs = p.Boundary.SweptPairs(full, candidate, work);
                                sweepPrepared = true;
                            }
                            valid = p.Boundary.Valid(full, candidate, step, sweptPairs, work);
                        }
                        if (valid)
                        {
                            nextEnergy = Energy(nextJ, p, nextRotations, work);
                            if (nextEnergy <= energy + 1e-12) { accepted = true; break; }
                        }
                        step *= .5;
                    }
                    if (!accepted) { reason = "Feasibility or energy line search stalled."; break; }
                    double maxMoveSquared = 0;
                    for (int v = 0; v < p.Vertices; v++)
                    {
                        int i = v * 2;
                        // Copy pinned values explicitly: exact seed placement is
                        // retained even after many accepted damped steps.
                        next[i] = p.Pinned[v] ? p.Initial[i] : full[i] + step * (candidate[i] - full[i]);
                        next[i + 1] = p.Pinned[v] ? p.Initial[i + 1] : full[i + 1] + step * (candidate[i + 1] - full[i + 1]);
                        double dx = next[i] - full[i], dy = next[i + 1] - full[i + 1];
                        maxMoveSquared = Math.Max(maxMoveSquared, dx * dx + dy * dy);
                    }
                    Swap(ref full, ref next); Swap(ref baseJ, ref nextJ); Swap(ref rotations, ref nextRotations);
                    energy = nextEnergy;
                    result.Iterations = iteration + 1;
                    double tolerance = step <= 1.0 / 16 ? input.ConstrainedMotionThreshold : 1e-7;
                    if (maxMoveSquared < tolerance * tolerance)
                    {
                        reason = step <= 1.0 / 16 ? "Constrained update tolerance reached." : "Small update tolerance reached.";
                        break;
                    }
                }
                work.Check();
                result.PhysicalCoordinates = Expand(full, p.Triangles, input.Radius);
                result.Energy = energy; result.Reason = reason; result.WorkUnits = work.Units;
                return true;
            }
            catch (StopException ex)
            {
                result.PhysicalCoordinates = null; result.Reason = ex.Message; result.WorkUnits = work.Units;
                return false;
            }
        }

        private static Prepared Prepare(Input input, WorkGuard work)
        {
            if (input == null || input.FaceIds == null || input.CornerVertices == null || input.WorldCorners == null ||
                input.InitialCoordinates == null || input.SeedCoordinates == null)
                throw new StopException("Incomplete stamp fitting arrays.");
            int faces = input.FaceIds.Length, vertices = input.InitialCoordinates.Length / 2;
            if (faces < 1 || faces > MaximumFaces || vertices < 3 || vertices > MaximumVertices ||
                input.CornerVertices.Length != faces * 3 || input.WorldCorners.Length != faces * 9 ||
                input.InitialCoordinates.Length != vertices * 2 || input.SeedCoordinates.Length != 6 ||
                input.SeedFaceIndex < 0 || input.SeedFaceIndex >= faces || !Finite(input.Radius) || input.Radius <= 1e-12 ||
                !Finite(input.ConstrainedMotionThreshold) || input.ConstrainedMotionThreshold < 1e-7 || input.ConstrainedMotionThreshold > 1e-5)
                throw new StopException("Stamp fitting input or size limit is invalid.");
            var p = new Prepared { Faces = faces, Vertices = vertices, Triangles = input.CornerVertices,
                Gradients = new double[faces * 6], Weights = new double[faces], Initial = new double[vertices * 2],
                Pinned = new bool[vertices], FixedRhs = new double[vertices * 2] };
            var used = new bool[vertices];
            for (int i = 0; i < input.CornerVertices.Length; i++)
            {
                int v = input.CornerVertices[i];
                if (v < 0 || v >= vertices) throw new StopException("Invalid stamp chart sector.");
                used[v] = true;
            }
            for (int v = 0; v < vertices; v++) if (!used[v]) throw new StopException("Unused stamp chart sector.");
            for (int i = 0; i < input.InitialCoordinates.Length; i++)
                if (!Finite(input.InitialCoordinates[i])) throw new StopException("Non-finite initial stamp chart.");
            for (int i = 0; i < 6; i++)
                if (!Finite(input.SeedCoordinates[i])) throw new StopException("Non-finite stamp seed.");
            int seed = input.SeedFaceIndex * 3;
            int a = p.Triangles[seed], b = p.Triangles[seed + 1], cseed = p.Triangles[seed + 2];
            if (a == b || a == cseed || b == cseed) throw new StopException("Collapsed stamp seed.");
            double invRadius = 1 / input.Radius;
            double sx = input.InitialCoordinates[a * 2] * invRadius, sy = input.InitialCoordinates[a * 2 + 1] * invRadius;
            double ex = input.InitialCoordinates[b * 2] * invRadius - sx, ey = input.InitialCoordinates[b * 2 + 1] * invRadius - sy;
            double fx = input.InitialCoordinates[cseed * 2] * invRadius - sx, fy = input.InitialCoordinates[cseed * 2 + 1] * invRadius - sy;
            double det = ex * fy - ey * fx;
            if (!Finite(det) || Math.Abs(det) <= 1e-20) throw new StopException("Unusable initial stamp seed.");
            double tx = input.SeedCoordinates[0] * invRadius, ty = input.SeedCoordinates[1] * invRadius;
            double ux = input.SeedCoordinates[2] * invRadius - tx, uy = input.SeedCoordinates[3] * invRadius - ty;
            double vx = input.SeedCoordinates[4] * invRadius - tx, vy = input.SeedCoordinates[5] * invRadius - ty;
            double m00 = (fy * ux - ey * vx) / det, m01 = (fy * uy - ey * vy) / det;
            double m10 = (-fx * ux + ex * vx) / det, m11 = (-fx * uy + ex * vy) / det;
            for (int v = 0; v < vertices; v++)
            {
                double x = input.InitialCoordinates[v * 2] * invRadius - sx, y = input.InitialCoordinates[v * 2 + 1] * invRadius - sy;
                p.Initial[v * 2] = x * m00 + y * m10 + tx;
                p.Initial[v * 2 + 1] = x * m01 + y * m11 + ty;
                if (!Finite(p.Initial[v * 2]) || !Finite(p.Initial[v * 2 + 1])) throw new StopException("Unusable initial stamp transform.");
            }
            for (int c = 0; c < 3; c++)
            {
                int v = p.Triangles[seed + c]; p.Pinned[v] = true;
                p.Initial[v * 2] = input.SeedCoordinates[c * 2] * invRadius;
                p.Initial[v * 2 + 1] = input.SeedCoordinates[c * 2 + 1] * invRadius;
            }
            double totalArea = 0;
            for (int f = 0; f < faces; f++)
            {
                if ((f & 127) == 0) work.Charge(128 * 60);
                int w = f * 9, g = f * 6;
                double ax = (input.WorldCorners[w + 3] - input.WorldCorners[w]) * invRadius;
                double ay = (input.WorldCorners[w + 4] - input.WorldCorners[w + 1]) * invRadius;
                double az = (input.WorldCorners[w + 5] - input.WorldCorners[w + 2]) * invRadius;
                double bx = (input.WorldCorners[w + 6] - input.WorldCorners[w]) * invRadius;
                double by = (input.WorldCorners[w + 7] - input.WorldCorners[w + 1]) * invRadius;
                double bz = (input.WorldCorners[w + 8] - input.WorldCorners[w + 2]) * invRadius;
                double length = Math.Sqrt(ax * ax + ay * ay + az * az);
                double cx = ay * bz - az * by, cy = az * bx - ax * bz, cz = ax * by - ay * bx;
                double crossLength = Math.Sqrt(cx * cx + cy * cy + cz * cz);
                double along = (ax * bx + ay * by + az * bz) / length, height = crossLength / length;
                if (!Finite(length) || !Finite(height) || !Finite(along) || length <= 1e-15 || height <= 1e-15)
                    throw new StopException("Degenerate physical stamp triangle.");
                p.Gradients[g + 2] = 1 / length; p.Gradients[g + 3] = -along / (length * height);
                p.Gradients[g + 4] = 0; p.Gradients[g + 5] = 1 / height;
                p.Gradients[g] = -p.Gradients[g + 2]; p.Gradients[g + 1] = -p.Gradients[g + 3] - p.Gradients[g + 5];
                p.Weights[f] = crossLength * .5; totalArea += p.Weights[f];
            }
            if (!Finite(totalArea) || totalArea <= 0) throw new StopException("Unusable physical stamp area.");
            for (int f = 0; f < faces; f++) p.Weights[f] /= totalArea;
            var jacs = new double[faces * 4]; FillJacobians(p.Initial, p, jacs, work);
            int sj = input.SeedFaceIndex * 4;
            p.Orientation = jacs[sj] * jacs[sj + 3] - jacs[sj + 1] * jacs[sj + 2] < 0 ? -1 : 1;
            for (int f = 0; f < faces; f++)
            {
                int j = f * 4;
                double value = (jacs[j] * jacs[j + 3] - jacs[j + 1] * jacs[j + 2]) * p.Orientation;
                if (!Finite(value) || value <= DeterminantFloor) throw new StopException("Initial stamp chart folds or collapses.");
            }
            p.Boundary = new StampFitBoundary(p.Triangles, work);
            if (!p.Boundary.Valid(p.Initial, p.Initial, 0, null, work)) throw new StopException("Initial stamp boundary crosses.");
            p.Matrix = new StampFitMatrix(p.Triangles, p.Gradients, p.Weights, p.Pinned, p.Initial, p.FixedRhs, work);
            return p;
        }

        private static void FillJacobians(double[] coordinates, Prepared p, double[] output, WorkGuard work)
        {
            for (int f = 0; f < p.Faces; f++)
            {
                if ((f & 255) == 0) work.Charge(256 * 24);
                int j = f * 4, g = f * 6;
                double a = 0, b = 0, c = 0, d = 0;
                for (int corner = 0; corner < 3; corner++)
                {
                    int v = p.Triangles[f * 3 + corner] * 2;
                    double gx = p.Gradients[g + corner * 2], gy = p.Gradients[g + corner * 2 + 1];
                    a += coordinates[v] * gx; b += coordinates[v] * gy;
                    c += coordinates[v + 1] * gx; d += coordinates[v + 1] * gy;
                }
                output[j] = a; output[j + 1] = b; output[j + 2] = c; output[j + 3] = d;
            }
        }

        private static double Energy(double[] jacobians, Prepared p, double[] rotations, WorkGuard work)
        {
            double energy = 0;
            for (int f = 0; f < p.Faces; f++)
            {
                if ((f & 255) == 0) work.Charge(256 * 24);
                int j = f * 4, sign = p.Orientation;
                double a = jacobians[j] + sign * jacobians[j + 3];
                double b = jacobians[j + 2] - sign * jacobians[j + 1];
                double scale = Math.Max(Math.Abs(a), Math.Abs(b));
                if (!Finite(scale) || scale < 1e-30) throw new StopException("Indeterminate stamp rotation.");
                double length = scale * Math.Sqrt((a / scale) * (a / scale) + (b / scale) * (b / scale));
                a /= length; b /= length;
                rotations[j] = a; rotations[j + 1] = -sign * b;
                rotations[j + 2] = b; rotations[j + 3] = sign * a;
                double error = 0;
                for (int k = 0; k < 4; k++) { double e = jacobians[j + k] - rotations[j + k]; error += e * e; }
                energy += p.Weights[f] * error;
            }
            if (!Finite(energy)) throw new StopException("Non-finite stamp fitting energy.");
            return energy;
        }

        private static double[] Expand(double[] coordinates, int[] triangles, double radius)
        {
            var output = new double[triangles.Length * 2];
            for (int i = 0; i < triangles.Length; i++)
            {
                output[i * 2] = coordinates[triangles[i] * 2] * radius;
                output[i * 2 + 1] = coordinates[triangles[i] * 2 + 1] * radius;
                if (!Finite(output[i * 2]) || !Finite(output[i * 2 + 1])) throw new StopException("Non-finite physical stamp result.");
            }
            return output;
        }

        internal static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static void Swap(ref double[] a, ref double[] b) { double[] swap = a; a = b; b = swap; }
    }
}
