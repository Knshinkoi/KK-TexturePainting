using System;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    internal sealed partial class BodyNormalProjection
    {
        // Some clothes draw both sides of the same sheet with two faces.
        // Match a whole triangle before rasterizing it. An isolated overlap
        // between two UV islands must still go through normal conflict checks.
        private struct FaceKey
        {
            public int A, B, C, SignedFace;
            public int Face { get { return Math.Abs(SignedFace) - 1; } }
        }

        internal static long ReverseFaceBytes(int vertices, int faces)
        {
            return 8L * vertices + 17L * faces; // union tree, votes, keys and skip flags
        }

        private int CompareUv(int a, int b)
        {
            V2 p = DestinationUv[a], q = DestinationUv[b];
            int x = p.X.CompareTo(q.X);
            return x != 0 ? x : p.Y.CompareTo(q.Y);
        }

        private int CompareFaces(FaceKey p, FaceKey q)
        {
            int order = CompareUv(p.A, q.A);
            if (order == 0) order = CompareUv(p.B, q.B);
            return order != 0 ? order : CompareUv(p.C, q.C);
        }

        private void SortCorners(ref int a, ref int b, ref int sign)
        {
            if (CompareUv(a,b) <= 0) return;
            int swap = a; a = b; b = swap; sign = -sign;
        }

        private bool ReverseCorner(int a, int b, ref int coincident)
        {
            if (a == b) return false;
            var normals = Garment.Normals;
            if (normals != null && normals.Length == Garment.Positions.Length &&
                V3.Dot(normals[a].Normalized, normals[b].Normalized) > -.99f) return false;
            float d2 = (Garment.Positions[a] - Garment.Positions[b]).LengthSquared;
            if (d2 <= .00002f * .00002f) coincident++;
            return d2 <= .002f * .002f;
        }

        private bool ReversePair(FaceKey p, FaceKey q)
        {
            // Require opposite winding and an entire common edge. A single
            // corner may shift slightly under skinning. Separate linings
            // that sit close to the fabric do not qualify.
            int coincident = 0;
            return (p.SignedFace < 0) != (q.SignedFace < 0) &&
                ReverseCorner(p.A,q.A,ref coincident) && ReverseCorner(p.B,q.B,ref coincident) &&
                ReverseCorner(p.C,q.C,ref coincident) && coincident >= 2;
        }

        private static int RootOf(int[] tree, int v)
        {
            while (tree[v] >= 0)
            {
                if (tree[tree[v]] >= 0) tree[v] = tree[tree[v]];
                v = tree[v];
            }
            return v;
        }

        private static void Join(int[] tree, int a, int b)
        {
            a = RootOf(tree,a); b = RootOf(tree,b);
            if (a == b) return;
            if (tree[a] > tree[b]) { int swap = a; a = b; b = swap; }
            tree[a] += tree[b]; tree[b] = a;
        }

        private float CenterDistance(int face, int[] stack)
        {
            int i = face * 3;
            var tr = Garment.Triangles;
            int a = tr[i], b = tr[i+1], c = tr[i+2];
            V3 bary = new V3(1f/3,1f/3,1f/3);
            Frame frame = GetFrame(Garment,a,b,c,bary,0);
            RayHit hit;
            Frame source;
            if (frame.Tangent.LengthSquared == 0 ||
                Contact(Interpolate(Garment.Positions,a,b,c,bary),frame.Normal,stack,out hit,out source) == null)
                return float.PositiveInfinity;
            return hit.Distance;
        }

        private bool[] FindReverseFaces(Func<bool> cancelled)
        {
            var tr = Garment.Triangles;
            int count = tr.Length / 3;
            if (count < 2) return null;
            var keys = new FaceKey[count];
            for (int i = 0; i < count; i++)
            {
                if ((i & 1023) == 0) CheckCancel(cancelled);
                int a = tr[3*i], b = tr[3*i+1], c = tr[3*i+2], sign = i+1;
                SortCorners(ref a,ref b,ref sign);
                SortCorners(ref b,ref c,ref sign);
                SortCorners(ref a,ref b,ref sign);
                keys[i] = new FaceKey { A=a,B=b,C=c,SignedFace=sign };
            }
            Array.Sort(keys, CompareFaces);
            int pairs = 0;
            for (int i = 0; i < count;)
            {
                CheckCancel(cancelled);
                int end = i+1;
                while (end < count && CompareFaces(keys[i],keys[end]) == 0) end++;
                if (end == i+2 && ReversePair(keys[i],keys[i+1]))
                {
                    keys[pairs++] = keys[i];
                    keys[pairs++] = keys[i+1];
                }
                i = end;
            }
            if (pairs == 0) return null;

            // Choose one side per connected sheet. Voting prevents the inner
            // faces between the legs from picking up the opposite leg across
            // the gap, even with distance fading disabled.
            int vertices = Garment.Positions.Length;
            var tree = new int[vertices];
            for (int i = 0; i < vertices; i++) tree[i] = -1;
            for (int i = 0; i < pairs; i++)
            {
                Join(tree,keys[i].A,keys[i].B);
                Join(tree,keys[i].A,keys[i].C);
            }
            int[] votes = new int[vertices], stack = new int[64];
            for (int i = 0; i < pairs; i += 2)
            {
                if ((i & 63) == 0) CheckCancel(cancelled);
                FaceKey p = keys[i], q = keys[i+1];
                float left = CenterDistance(p.Face,stack), right = CenterDistance(q.Face,stack);
                int vote = right.CompareTo(left);
                votes[RootOf(tree,p.A)] += vote;
                votes[RootOf(tree,q.A)] -= vote;
            }
            var skip = new bool[count];
            for (int i = 0; i < pairs; i += 2)
            {
                FaceKey p = keys[i], q = keys[i+1];
                int x = votes[RootOf(tree,p.A)], y = votes[RootOf(tree,q.A)];
                // No evidence or a tie leaves the original safeguard intact.
                if (x != y) skip[x > y ? q.Face : p.Face] = true;
            }
            return skip;
        }
    }
}
