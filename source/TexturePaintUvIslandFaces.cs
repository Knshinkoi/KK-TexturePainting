using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintSurface
    {
        private Renderer uvIslandRenderer;
        private Mesh uvIslandMesh;
        private bool findUvIslandMesh;
        private int uvIslandChannel;
        private int[] uvIslandTriangles;
        private Vector2[] uvIslandCoordinates, unshiftedUvs;

        // Hair gloss moves on the rendered surface with the view and light.
        // UV islands still follow the fixed secondary UV seams of the mesh.
        internal void RememberUnshiftedUvs(V2[] coordinates)
        {
            if (coordinates == null) { unshiftedUvs = null; return; }
            if (unshiftedUvs != null && unshiftedUvs.Length == coordinates.Length)
            {
                int i = 0;
                while (i < coordinates.Length && unshiftedUvs[i].x == coordinates[i].X && unshiftedUvs[i].y == coordinates[i].Y) i++;
                if (i == coordinates.Length) return;
            }
            unshiftedUvs = new Vector2[coordinates.Length];
            for (int i = 0; i < coordinates.Length; i++) unshiftedUvs[i] = new Vector2(coordinates[i].X, coordinates[i].Y);
        }
        private UvIslandFaceMap uvIslandFaces;

        private void RememberUvIslandRenderer(Renderer renderer)
        {
            uvIslandRenderer = renderer;
            findUvIslandMesh = true;
        }

        // Use the original paint surface. The 2D preview can duplicate triangles
        // for repeated UVs and gives callers the original face IDs for those hits.
        internal IList<int> GetUvIslandFaces(int sourceFace)
        {
            if (Triangles == null || UV == null || MissingHairGlossUvs || sourceFace < 0 || sourceFace >= Triangles.Length / 3)
                return null;
            Vector2[] islandUvs = unshiftedUvs ?? UV;
            Mesh mesh = uvIslandMesh;
            if (findUvIslandMesh)
            {
                mesh = ClothingUvController.MeshForRenderer(uvIslandRenderer);
                findUvIslandMesh = false;
            }
            if (uvIslandFaces == null || uvIslandTriangles != Triangles || uvIslandCoordinates != islandUvs ||
                uvIslandChannel != UvChannel || !ReferenceEquals(uvIslandMesh, mesh))
            {
                // UV Editor welds continuous split edges in mesh-local geometry.
                // A posed split edge may move apart under different skin weights.
                Vector3[] rest = ReferenceEquals(mesh, null) ? Positions : UvIslandRestPositions(mesh);
                uvIslandFaces = new UvIslandFaceMap(rest, islandUvs, Triangles);
                uvIslandMesh = mesh;
                uvIslandTriangles = Triangles;
                uvIslandCoordinates = islandUvs;
                uvIslandChannel = UvChannel;
            }
            return uvIslandFaces.ForFace(sourceFace);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Vector3[] UvIslandRestPositions(Mesh mesh)
        {
            return mesh && mesh.isReadable && mesh.vertexCount == UV.Length ? mesh.vertices : Positions;
        }
    }

    // Converts the UV Editor's vertex groups into original triangle indices,
    // the unit used by Face selection, Fill, Undo, and the painting engines.
    internal sealed class UvIslandFaceMap
    {
        private readonly int[] islandByFace;
        private readonly IList<int>[] facesByIsland;

        internal UvIslandFaceMap(Vector3[] positions, Vector2[] uv, int[] triangles)
        {
            var topology = new TextureUvIslands(uv.Length, triangles, positions, uv);
            islandByFace = new int[triangles.Length / 3];
            facesByIsland = new IList<int>[topology.Faces.Length];
            var faces = new int[facesByIsland.Length][];
            var next = new int[facesByIsland.Length];
            for (int island = 0; island < faces.Length; island++)
                faces[island] = new int[topology.Faces[island].Length / 3];
            for (int face = 0; face < islandByFace.Length; face++)
            {
                int island = topology.IslandOf[triangles[face * 3]];
                islandByFace[face] = island;
                faces[island][next[island]++] = face;
            }
            for (int island = 0; island < faces.Length; island++)
                facesByIsland[island] = Array.AsReadOnly(faces[island]);
        }

        internal IList<int> ForFace(int face)
        {
            return facesByIsland[islandByFace[face]];
        }
    }
}
