using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Intersect in texture space. Keep the two original faces and their affine
    // coordinates so the same patch can be drawn on either posed mesh.
    internal static class TexturePaintUvOverlaps
    {
        internal struct Face
        {
            internal int A, B, C, Index;
        }

        internal struct Vertex
        {
            internal Vector2 UV, SelectedWeights, OtherWeights;
        }

        internal struct Patch
        {
            internal int OtherIsland;
            internal Face SelectedFace, OtherFace;
            internal Vertex A, B, C;
        }

        internal sealed class Result
        {
            internal readonly List<Patch> Triangles = new List<Patch>();
            internal int[] OtherIslands = new int[0];
        }

        internal static Result Build(Vector2[] positions, int[][] islandFaces, int selected,
            Vector2 scale, Vector2 offset, bool repeat, Func<bool> cancel = null)
        {
            var builder = new Builder(positions, scale, offset, repeat, cancel);
            return builder.Build(islandFaces, selected);
        }

        private struct Point
        {
            internal double X, Y;
            internal Point(double x, double y) { X = x; Y = y; }
        }

        private struct Box
        {
            internal double Left, Bottom, Right, Top;

            internal bool Overlaps(Box b)
            {
                return Left < b.Right && Right > b.Left && Bottom < b.Top && Top > b.Bottom;
            }

            internal void Enclose(Box b)
            {
                Left = Math.Min(Left, b.Left); Bottom = Math.Min(Bottom, b.Bottom);
                Right = Math.Max(Right, b.Right); Top = Math.Max(Top, b.Top);
            }
        }

        // A triangle translated into one repeat tile. Bounds are clipped to the
        // displayed tile, while A/B/C retain the original affine mapping.
        private struct Tile
        {
            internal Face Face;
            internal Point A, B, C;
            internal Box Bounds;
            internal double Area;

            internal Vector2 Weights(Point point)
            {
                return new Vector2((float)(Cross(A, point, C) / Area), (float)(Cross(A, B, point) / Area));
            }
        }

        private static double Cross(Point a, Point b, Point p)
        {
            return (b.X-a.X)*(p.Y-a.Y) - (b.Y-a.Y)*(p.X-a.X);
        }

        // Roundoff at a shared diagonal must not create a sliver of overlap.
        private static double Side(Point a, Point b, Point p)
        {
            double left = (b.X-a.X)*(p.Y-a.Y), right = (b.Y-a.Y)*(p.X-a.X);
            double distance = left-right;
            return Math.Abs(distance) <= 4e-15*(Math.Abs(left)+Math.Abs(right)) ? 0 : distance;
        }

        private sealed class Builder
        {
            private readonly Vector2[] positions;
            private readonly Vector2 scale, offset;
            private readonly bool repeat;
            private readonly Func<bool> cancel;
            private readonly Result result = new Result();
            private readonly List<Tile> selectedTiles = new List<Tile>();
            private readonly List<Node> nodes = new List<Node>();
            private readonly Point[] scratchA = new Point[12], scratchB = new Point[12];
            private int work;

            internal Builder(Vector2[] positions, Vector2 scale, Vector2 offset, bool repeat, Func<bool> cancel)
            {
                this.positions = positions;
                this.scale = scale;
                this.offset = offset;
                this.repeat = repeat;
                this.cancel = cancel;
            }

            private void CountWork()
            {
                if ((work++ & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (work > 16000000) throw new InvalidOperationException("This UV layout has too many intersecting or repeated faces to show its overlaps.");
            }

            internal Result Build(int[][] faces, int selected)
            {
                CountWork();
                if (faces == null || selected < 0 || selected >= faces.Length || faces.Length < 2) return result;
                VisitFaces(faces[selected], -1);
                if (selectedTiles.Count == 0) return result;
                BuildNode(0, selectedTiles.Count);
                var matches = new List<int>();
                for (int i = 0; i < faces.Length; i++)
                {
                    if (i == selected) continue;
                    int before = result.Triangles.Count;
                    VisitFaces(faces[i], i);
                    if (result.Triangles.Count != before) matches.Add(i);
                }
                result.OtherIslands = matches.ToArray();
                return result;
            }

            private Point Mapped(int index)
            {
                Vector2 uv = Vector2.Scale(positions[index], scale) + offset;
                if (float.IsNaN(uv.x) || float.IsNaN(uv.y) || Math.Abs(uv.x) > 100000 || Math.Abs(uv.y) > 100000)
                    throw new InvalidOperationException("This mesh has UV coordinates outside the range the editor can display.");
                return new Point(uv.x, uv.y);
            }

            private void VisitFaces(int[] indices, int island)
            {
                for (int i = 0; i+2 < indices.Length; i+=3)
                {
                    CountWork();
                    Face face = new Face { A=indices[i], B=indices[i+1], C=indices[i+2], Index=i/3 };
                    Point a = Mapped(face.A), b = Mapped(face.B), c = Mapped(face.C);
                    double area = Side(a,b,c);
                    if (area == 0) continue;
                    double minX = Math.Min(a.X, Math.Min(b.X,c.X)), maxX = Math.Max(a.X, Math.Max(b.X,c.X));
                    double minY = Math.Min(a.Y, Math.Min(b.Y,c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y,c.Y));
                    int x0 = repeat ? (int)Math.Floor(minX) : 0, x1 = repeat ? (int)Math.Ceiling(maxX)-1 : 0;
                    int y0 = repeat ? (int)Math.Floor(minY) : 0, y1 = repeat ? (int)Math.Ceiling(maxY)-1 : 0;
                    if ((long)(x1-x0+1)*(y1-y0+1) > 4096)
                        throw new InvalidOperationException("A UV face repeats too many times to show its overlaps.");
                    for (int y=y0; y<=y1; y++) for (int x=x0; x<=x1; x++)
                    {
                        CountWork();
                        Box bounds = new Box { Left=Math.Max(0,minX-x), Right=Math.Min(1,maxX-x),
                            Bottom=Math.Max(0,minY-y), Top=Math.Min(1,maxY-y) };
                        if (bounds.Left >= bounds.Right || bounds.Bottom >= bounds.Top) continue;
                        Tile tile = new Tile { Face=face, Area=area, Bounds=bounds,
                            A=new Point(a.X-x,a.Y-y), B=new Point(b.X-x,b.Y-y), C=new Point(c.X-x,c.Y-y) };
                        if (island >= 0) VisitNode(0, tile, island);
                        else
                        {
                            if (selectedTiles.Count >= 262144) throw new InvalidOperationException("The selected island has too many repeated faces to check.");
                            selectedTiles.Add(tile);
                        }
                    }
                }
            }

            private struct Node
            {
                internal Box Bounds;
                internal int LeftChild, RightChild, Start, Count;
            }

            private sealed class TileOrder : IComparer<Tile>
            {
                internal static readonly TileOrder X = new TileOrder(true), Y = new TileOrder(false);
                private readonly bool x;
                private TileOrder(bool x) { this.x=x; }
                public int Compare(Tile a, Tile b)
                {
                    return x ? (a.Bounds.Left+a.Bounds.Right).CompareTo(b.Bounds.Left+b.Bounds.Right)
                        : (a.Bounds.Bottom+a.Bounds.Top).CompareTo(b.Bounds.Bottom+b.Bounds.Top);
                }
            }

            // Index only the selected island. All other islands stream through
            // this tree once, even for garments comprising many small islands.
            private int BuildNode(int start, int count)
            {
                CountWork();
                Box bounds = selectedTiles[start].Bounds;
                for (int i=1; i<count; i++) bounds.Enclose(selectedTiles[start+i].Bounds);
                int index = nodes.Count;
                Node node = new Node { Bounds=bounds, Start=start, Count=count };
                nodes.Add(node);
                if (count > 8)
                {
                    selectedTiles.Sort(start, count, bounds.Right-bounds.Left >= bounds.Top-bounds.Bottom ? TileOrder.X : TileOrder.Y);
                    int left = count/2;
                    node.Count = 0;
                    node.LeftChild = BuildNode(start,left);
                    node.RightChild = BuildNode(start+left,count-left);
                    nodes[index] = node;
                }
                return index;
            }

            private void VisitNode(int index, Tile other, int island)
            {
                CountWork();
                Node node = nodes[index];
                if (!node.Bounds.Overlaps(other.Bounds)) return;
                if (node.Count == 0)
                {
                    VisitNode(node.LeftChild,other,island);
                    VisitNode(node.RightChild,other,island);
                    return;
                }
                for (int i=node.Start; i<node.Start+node.Count; i++)
                {
                    Tile selected = selectedTiles[i];
                    if (selected.Bounds.Overlaps(other.Bounds)) Intersect(selected,other,island);
                }
            }

            // Start with the common clipped bounding box. Six half-planes
            // (three per face) leave only their true intersection in the tile.
            private void Intersect(Tile selected, Tile other, int island)
            {
                double x0=Math.Max(selected.Bounds.Left,other.Bounds.Left), x1=Math.Min(selected.Bounds.Right,other.Bounds.Right);
                double y0=Math.Max(selected.Bounds.Bottom,other.Bounds.Bottom), y1=Math.Min(selected.Bounds.Top,other.Bounds.Top);
                Point[] polygon=scratchA, temp=scratchB;
                polygon[0]=new Point(x0,y0); polygon[1]=new Point(x1,y0);
                polygon[2]=new Point(x1,y1); polygon[3]=new Point(x0,y1);
                int count=4;
                ClipTriangle(selected,ref polygon,ref temp,ref count);
                ClipTriangle(other,ref polygon,ref temp,ref count);
                if (count < 3) return;
                Vertex first = MakeVertex(polygon[0],selected,other);
                for (int i=1; i+1<count; i++)
                {
                    if (Side(polygon[0],polygon[i],polygon[i+1]) <= 0) continue;
                    Vertex b=MakeVertex(polygon[i],selected,other), c=MakeVertex(polygon[i+1],selected,other);
                    // The rendering paths use floats; skip fragments that have
                    // collapsed to an edge at the actual display precision.
                    if (Cross(new Point(first.UV.x,first.UV.y), new Point(b.UV.x,b.UV.y), new Point(c.UV.x,c.UV.y)) <= 0) continue;
                    if (result.Triangles.Count >= 262144) throw new InvalidOperationException("There are too many overlapping UV patches to display.");
                    result.Triangles.Add(new Patch { OtherIsland=island, SelectedFace=selected.Face, OtherFace=other.Face,
                        A=first, B=b, C=c });
                }
            }

            private static Vertex MakeVertex(Point p, Tile selected, Tile other)
            {
                return new Vertex { UV=new Vector2((float)p.X,(float)p.Y),
                    SelectedWeights=selected.Weights(p), OtherWeights=other.Weights(p) };
            }

            private static void ClipTriangle(Tile tile, ref Point[] polygon, ref Point[] temp, ref int count)
            {
                Point a=tile.A, b=tile.B, c=tile.C;
                if (tile.Area < 0) { b=tile.C; c=tile.B; }
                Clip(a,b,ref polygon,ref temp,ref count);
                Clip(b,c,ref polygon,ref temp,ref count);
                Clip(c,a,ref polygon,ref temp,ref count);
            }

            private static void Clip(Point a, Point b, ref Point[] polygon, ref Point[] temp, ref int count)
            {
                if (count < 3) return;
                int nextCount=0;
                Point previous=polygon[count-1];
                double last=Side(a,b,previous);
                for (int i=0; i<count; i++)
                {
                    Point point=polygon[i];
                    double side=Side(a,b,point);
                    if ((last>0 && side<0) || (last<0 && side>0))
                    {
                        double t=last/(last-side);
                        temp[nextCount++]=new Point(previous.X+(point.X-previous.X)*t, previous.Y+(point.Y-previous.Y)*t);
                    }
                    if (side>=0) temp[nextCount++]=point;
                    previous=point; last=side;
                }
                count=nextCount;
                Point[] swap=polygon; polygon=temp; temp=swap;
            }
        }
    }
}
