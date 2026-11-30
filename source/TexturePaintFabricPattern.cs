using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Fit one UV-to-metres transform to each connected fabric panel. Keeping
    // that transform constant inside the panel avoids jumps at triangle edges.
    internal static class TexturePaintFabricPattern
    {
        internal static Vector2[] TileCoordinates(TexturePaintSurface piece, TexturePatternProjection projection)
        {
            return TileCoordinates(piece.Positions, piece.UV, piece.Triangles, projection);
        }

        // Adjacent material slots can divide one continuous UV island. Measure
        // the whole island when those slots write to the same texture.
        internal static void FitShared(List<TexturePaintSurface> pieces, TexturePatternProjection projection,
            Dictionary<TexturePaintSurface,Vector2[]> result)
        {
            int vertices = 0, indices = 0;
            foreach (var piece in pieces) { vertices += piece.UV.Length; indices += piece.Triangles.Length; }
            var uv = new Vector2[vertices]; var positions = new Vector3[vertices]; var triangles = new int[indices];
            int start = 0, next = 0;
            foreach (var piece in pieces)
            {
                Array.Copy(piece.UV, 0, uv, start, piece.UV.Length);
                Array.Copy(piece.Positions, 0, positions, start, piece.UV.Length);
                foreach (int index in piece.Triangles) triangles[next++] = start+index;
                start += piece.UV.Length;
            }
            Vector2[] tiles = TileCoordinates(positions,uv,triangles,projection);
            start = 0;
            foreach (var piece in pieces)
            {
                var part = new Vector2[piece.UV.Length];
                Array.Copy(tiles,start,part,0,part.Length);
                result[piece] = part;
                start += part.Length;
            }
        }

        private static Vector2[] TileCoordinates(Vector3[] positions, Vector2[] uv, int[] triangles, TexturePatternProjection projection)
        {
            var islands = new TextureUvIslands(uv.Length, triangles, positions, uv);
            var tiles = new Vector2[uv.Length];
            for (int island = 0; island < islands.Faces.Length; island++)
            {
                int[] faces = islands.Faces[island];
                double xx = 0, xy = 0, yy = 0, worldArea = 0, uvArea = 0;
                for (int t = 0; t < faces.Length; t += 3)
                {
                    int a = faces[t], b = faces[t+1], c = faces[t+2];
                    Vector2 e = uv[b]-uv[a], f = uv[c]-uv[a];
                    Vector3 p = positions[b]-positions[a], q = positions[c]-positions[a];
                    double det = Math.Abs((double)e.x*f.y - (double)e.y*f.x);
                    double area = Vector3.Cross(p,q).magnitude;
                    if (det < 1e-12 || area < 1e-12) continue;

                    // Polar stretch of the UV-to-surface derivative, weighted
                    // by UV area. The determinant cancels algebraically so a
                    // thin UV sliver never requires a huge reciprocal.
                    Vector3 u = p*f.y-q*e.y, v = q*e.x-p*f.x;
                    double uu = u.sqrMagnitude, vv = v.sqrMagnitude, cross = det*area;
                    double norm = Math.Sqrt(uu+vv+2*cross);
                    xx += (uu+cross)/norm;
                    xy += Vector3.Dot(u,v)/norm;
                    yy += (vv+cross)/norm;
                    worldArea += area;
                    uvArea += det;
                }
                if (uvArea <= 0 || worldArea <= 0) continue;
                double determinant = xx*yy-xy*xy;
                if (determinant <= 0) { xx = yy = 1; xy = 0; determinant = 1; }
                double scale = Math.Sqrt(worldArea/(uvArea*determinant));
                foreach (int vertex in islands.Vertices[island])
                {
                    Vector2 p = uv[vertex];
                    tiles[vertex] = projection.Tile((float)(scale*(xx*p.x+xy*p.y)),
                                                    (float)(scale*(xy*p.x+yy*p.y)));
                }
            }
            return tiles;
        }
    }
}
