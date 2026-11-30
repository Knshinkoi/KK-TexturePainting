using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void ApplyFaceSelectionHits(List<TexturePaintSurface> meshes, List<long> hits, bool replace, bool remove)
        {
            NoteFaceSelectionMethod(meshes, hits, replace, remove); // By Claude (0.50.113): which method lights up
            if (SelectingUvIslands)
            {
                // Prepare the whole operation before clearing the old selection.
                // Many hit triangles can belong to the same island, and a mesh
                // can share its paint texture with another checked mesh.
                var islands = new Dictionary<TexturePaintSurface, HashSet<IList<int>>>();
                foreach (long hit in hits)
                {
                    TexturePaintSurface mesh = meshes[(int)(hit >> 32)];
                    IList<int> island = mesh.GetUvIslandFaces((int)(hit & 0xffffffffL));
                    if (island == null) continue;
                    HashSet<IList<int>> chosen;
                    if (!islands.TryGetValue(mesh, out chosen)) islands.Add(mesh, chosen = new HashSet<IList<int>>());
                    chosen.Add(island);
                }
                if (replace) foreach (var mesh in meshes) mesh.SelectedFaces.Clear();
                foreach (var entry in islands)
                    foreach (var island in entry.Value)
                    {
                        if (remove) entry.Key.SelectedFaces.ExceptWith(island);
                        else entry.Key.SelectedFaces.UnionWith(island);
                    }
                return;
            }

            if (replace) foreach (var mesh in meshes) mesh.SelectedFaces.Clear();
            foreach (long hit in hits)
            {
                HashSet<int> selected = meshes[(int)(hit >> 32)].SelectedFaces;
                int face = (int)(hit & 0xffffffffL);
                if (remove) selected.Remove(face);
                else selected.Add(face);
            }
        }
    }
}
