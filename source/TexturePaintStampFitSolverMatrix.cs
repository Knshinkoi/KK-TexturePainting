using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintStampFitSolver
    {
        // Symmetric positive-definite free-vertex stiffness matrix. Only the
        // ordering changes: no damping or artificial diagonal is introduced.
        private sealed class StampFitMatrix
        {
            private readonly int count;
            private readonly int[] orderedVertices;
            private readonly double[] factor;
            private readonly double[] solveX, solveY;
            internal int HalfBandwidth { get; private set; }

            internal StampFitMatrix(int[] triangles, double[] gradients, double[] weights,
                bool[] pinned, double[] initial, double[] fixedRhs, WorkGuard work)
            {
                int[] vertexToFree = new int[pinned.Length];
                var freeToVertex = new List<int>();
                for (int v = 0; v < pinned.Length; v++)
                {
                    vertexToFree[v] = -1;
                    if (!pinned[v]) { vertexToFree[v] = freeToVertex.Count; freeToVertex.Add(v); }
                }
                count = freeToVertex.Count;
                solveX = new double[count]; solveY = new double[count];
                if (count == 0)
                {
                    orderedVertices = new int[0]; factor = new double[0]; return;
                }
                var coefficients = new Dictionary<long, double>();
                for (int f = 0; f < weights.Length; f++)
                {
                    if ((f & 127) == 0) work.Charge(128 * 90);
                    int g = f * 6;
                    for (int a = 0; a < 3; a++)
                    {
                        int vertex = triangles[f * 3 + a], row = vertexToFree[vertex];
                        if (row < 0) continue;
                        for (int b = 0; b < 3; b++)
                        {
                            int other = triangles[f * 3 + b], column = vertexToFree[other];
                            double value = weights[f] * (gradients[g + a * 2] * gradients[g + b * 2] +
                                gradients[g + a * 2 + 1] * gradients[g + b * 2 + 1]);
                            if (!Finite(value)) throw new StopException("Non-finite stamp matrix coefficient.");
                            if (column < 0)
                            {
                                fixedRhs[vertex * 2] += value * initial[other * 2];
                                fixedRhs[vertex * 2 + 1] += value * initial[other * 2 + 1];
                            }
                            else if (row >= column)
                            {
                                long key = PairKey(row, column);
                                double existing; coefficients.TryGetValue(key, out existing);
                                coefficients[key] = existing + value;
                            }
                        }
                    }
                }
                var adjacent = new List<int>[count];
                for (int i = 0; i < count; i++) adjacent[i] = new List<int>();
                foreach (KeyValuePair<long, double> pair in coefficients)
                {
                    if (!Finite(pair.Value)) throw new StopException("Non-finite assembled stamp matrix.");
                    int row = (int)(pair.Key >> 32), column = (int)(pair.Key & 0xffffffffL);
                    if (row != column && pair.Value != 0) { adjacent[row].Add(column); adjacent[column].Add(row); }
                }
                int[] order = ReverseCuthillMcKee(adjacent, work), inverse = new int[count];
                orderedVertices = new int[count];
                for (int i = 0; i < count; i++) { inverse[order[i]] = i; orderedVertices[i] = freeToVertex[order[i]]; }
                int bandwidth = 0;
                foreach (KeyValuePair<long, double> pair in coefficients)
                {
                    if (pair.Value == 0) continue;
                    int row = inverse[(int)(pair.Key >> 32)], column = inverse[(int)(pair.Key & 0xffffffffL)];
                    bandwidth = Math.Max(bandwidth, Math.Abs(row - column));
                }
                HalfBandwidth = bandwidth;
                long slots = (long)count * (bandwidth + 1);
                if (slots > MaximumBandSlots) throw new StopException("Stamp matrix storage limit reached.");
                // Bound both memory and arithmetic before allocating/factoring.
                // A narrow-but-long matrix and a short-wide matrix differ greatly
                // in factor work despite similar storage requirements.
                work.Charge(slots * (bandwidth + 1));
                factor = new double[(int)slots];
                foreach (KeyValuePair<long, double> pair in coefficients)
                {
                    if (pair.Value == 0) continue;
                    int row = inverse[(int)(pair.Key >> 32)], column = inverse[(int)(pair.Key & 0xffffffffL)];
                    if (row < column) { int swap = row; row = column; column = swap; }
                    factor[Index(row, column)] = pair.Value;
                }
                Factorize(work);
            }

            private static long PairKey(int row, int column) { return ((long)row << 32) | (uint)column; }
            private int Index(int row, int column) { return column * (HalfBandwidth + 1) + row - column; }

            private static int[] ReverseCuthillMcKee(List<int>[] adjacency, WorkGuard work)
            {
                int n = adjacency.Length;
                var visited = new bool[n]; var queue = new int[n]; var order = new int[n];
                int output = 0;
                Comparison<int> compare = delegate(int a, int b)
                {
                    int result = adjacency[a].Count.CompareTo(adjacency[b].Count);
                    return result != 0 ? result : a.CompareTo(b);
                };
                // Deterministic degree ordering. This is an exact permutation;
                // the numerical solution does not depend on matching SciPy's
                // tie order, although the resulting bandwidth can differ.
                for (int i = 0; i < n; i++) { if ((i & 127) == 0) work.Check(); adjacency[i].Sort(compare); }
                while (output < n)
                {
                    work.Charge(n);
                    int seed = -1;
                    for (int i = 0; i < n; i++)
                        if (!visited[i] && (seed < 0 || compare(i, seed) < 0)) seed = i;
                    int head = 0, tail = 0; queue[tail++] = seed; visited[seed] = true;
                    while (head < tail)
                    {
                        if ((head & 127) == 0) work.Check();
                        int vertex = queue[head++]; order[output++] = vertex;
                        List<int> neighbors = adjacency[vertex];
                        for (int i = 0; i < neighbors.Count; i++)
                        {
                            int next = neighbors[i];
                            if (visited[next]) continue;
                            visited[next] = true; queue[tail++] = next;
                        }
                    }
                }
                Array.Reverse(order); return order;
            }

            private void Factorize(WorkGuard work)
            {
                int band = HalfBandwidth;
                for (int column = 0; column < count; column++)
                {
                    work.Check();
                    int diagonalIndex = Index(column, column);
                    double diagonal = factor[diagonalIndex];
                    for (int k = Math.Max(0, column - band); k < column; k++)
                    {
                        double value = factor[Index(column, k)]; diagonal -= value * value;
                    }
                    if (!Finite(diagonal) || diagonal <= 0)
                        throw new StopException("Stamp matrix is not positive definite.");
                    diagonal = Math.Sqrt(diagonal); factor[diagonalIndex] = diagonal;
                    int last = Math.Min(count - 1, column + band);
                    for (int row = column + 1; row <= last; row++)
                    {
                        if ((row & 63) == 0) work.Check();
                        double value = factor[Index(row, column)];
                        for (int k = Math.Max(0, row - band); k < column; k++)
                            value -= factor[Index(row, k)] * factor[Index(column, k)];
                        value /= diagonal;
                        if (!Finite(value)) throw new StopException("Non-finite stamp matrix factor.");
                        factor[Index(row, column)] = value;
                    }
                }
            }

            internal void Solve(double[] rhs, double[] fixedRhs, double[] output, WorkGuard work)
            {
                if (count == 0) return;
                // Covers both coordinate columns, both triangular solves, and
                // their repeated use across every ARAP iteration.
                work.Charge((long)count * (HalfBandwidth + 1) * 4);
                for (int i = 0; i < count; i++)
                {
                    int vertex = orderedVertices[i] * 2;
                    solveX[i] = rhs[vertex] - fixedRhs[vertex]; solveY[i] = rhs[vertex + 1] - fixedRhs[vertex + 1];
                }
                for (int row = 0; row < count; row++)
                {
                    if ((row & 63) == 0) work.Check();
                    double x = solveX[row], y = solveY[row];
                    for (int k = Math.Max(0, row - HalfBandwidth); k < row; k++)
                    {
                        double value = factor[Index(row, k)]; x -= value * solveX[k]; y -= value * solveY[k];
                    }
                    double diagonal = factor[Index(row, row)]; solveX[row] = x / diagonal; solveY[row] = y / diagonal;
                }
                for (int row = count - 1; row >= 0; row--)
                {
                    if ((row & 63) == 0) work.Check();
                    double x = solveX[row], y = solveY[row];
                    int last = Math.Min(count - 1, row + HalfBandwidth);
                    for (int k = row + 1; k <= last; k++)
                    {
                        double value = factor[Index(k, row)]; x -= value * solveX[k]; y -= value * solveY[k];
                    }
                    double diagonal = factor[Index(row, row)]; x /= diagonal; y /= diagonal;
                    if (!Finite(x) || !Finite(y)) throw new StopException("Non-finite stamp matrix solution.");
                    solveX[row] = x; solveY[row] = y;
                    int vertex = orderedVertices[row] * 2; output[vertex] = x; output[vertex + 1] = y;
                }
            }
        }
    }
}
