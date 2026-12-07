using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.38.0). When the viewed texture is shared by other meshes of
    // the same item (0.35.0), "Show other meshes" draws their UVs too: in the
    // read-only Show UVs guide and in the UV editor, where they can also be
    // selected and moved. The selected mesh keeps the normal UV colors; every
    // other mesh uses one separate pair of colors. The selection color is shared.
    internal sealed partial class TexturePaintingPanel
    {
        private bool showOtherUvs, otherUvsOffered, uvRestartPending;
        private Color uvOtherLineColor, uvOtherPointColor;
        private static readonly Color DefaultOtherUvLines = new Color(.78f, .46f, 1f, .85f);
        private static readonly Color DefaultOtherUvPoints = new Color(.93f, .84f, 1f);

        private struct SharedUvTarget { internal Renderer Renderer; internal int Slot; }

        // Other meshes registered to the viewed document (the same rule as the
        // orange shared-texture notice). By Claude (0.43.12): multi-mesh painting
        // offers them too, adding the checked meshes that paint this same image.
        private List<SharedUvTarget> SharedUvTargets()
        {
            var list = new List<SharedUvTarget>();
            if (document == null || !target || !PaintRoot || mode == ClothingMaskMode) return list;
            var seen = new HashSet<long>();
            foreach (var entry in documents.Values)
            {
                if (entry.Document != document || !entry.Renderer || (entry.Renderer == target && entry.Slot == slot) ||
                    !OwnsPaintTransform(entry.Renderer.transform)) continue;
                if (seen.Add(((long)entry.Renderer.GetInstanceID() << 8) ^ entry.Slot))
                    list.Add(new SharedUvTarget { Renderer = entry.Renderer, Slot = entry.Slot });
            }
            if (MultiMeshPainting)
                foreach (var item in multiTargets)
                {
                    if (item.Document != document || !item.Renderer || (item.Renderer == target && item.Slot == slot) ||
                        !OwnsPaintTransform(item.Renderer.transform)) continue;
                    if (seen.Add(((long)item.Renderer.GetInstanceID() << 8) ^ item.Slot))
                        list.Add(new SharedUvTarget { Renderer = item.Renderer, Slot = item.Slot });
                }
            return list;
        }

        private bool OtherUvsShown { get { return showOtherUvs && otherUvsOffered; } }

        // Drawn on the Show UVs row. Its presence is decided at Layout so the row
        // keeps the same controls for the whole frame.
        private void DrawOtherUvsOption()
        {
            if (Event.current.type == EventType.Layout)
            {
                otherUvsOffered = document != null && mode != ClothingMaskMode &&
                    (MultiMeshPainting ? SharedUvTargets().Count > 0 : sharedMeshCount > 0);
                if (uvRestartPending) RestartUvEditorForOtherMeshes();
            }
            if (!otherUvsOffered) return;
            bool previous = GUI.enabled;
            GUI.enabled = previous && (inspectionShowUvs || uvEditActive);
            bool next = GUILayout.Toggle(showOtherUvs, new GUIContent("Other meshes with this texture",
                "Also draw the UVs of the other meshes that use this same image, in their own colors. While painting across meshes this includes the checked meshes that paint this image. With Show UVs this is a read-only guide; in the UV editor those UVs can also be selected and moved. Turning it on or off while the UV editor is open restarts the editor, which clears its undo history."));
            GUI.enabled = previous;
            if (next != showOtherUvs)
            {
                showOtherUvs = next; ClearInspectionUvCaches();
                if (uvEditActive) uvRestartPending = true;
            }
        }

        private void RestartUvEditorForOtherMeshes()
        {
            uvRestartPending = false;
            if (!uvEditActive) return;
            bool colors = uvColorsOpen;
            KeepUvCopyTracking(); // By Claude (0.43.21): moved UVs still need their copy
            EndUvEditing();
            try { OpenUvEditorWithGuide(showUvsBeforeReopen); uvColorsOpen = colors; }
            catch (Exception ex) { EndUvEditing(); Message("UV editing: " + ex.Message); }
        }

        private void LoadOtherUvColors()
        {
            uvOtherLineColor = ColorPreferences.Get("uv-edit-other-lines", DefaultOtherUvLines);
            uvOtherPointColor = ColorPreferences.Get("uv-edit-other-points", DefaultOtherUvPoints);
        }

        // ---- Read-only guide (Show UVs) ----

        private TexturePaintUvGuideMath.UvLine[] inspectionOtherLines;
        private string inspectionOtherSignature;

        private static Mesh GuideMesh(Renderer renderer)
        {
            var skin = renderer as SkinnedMeshRenderer; var filter = renderer.GetComponent<MeshFilter>();
            return skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
        }

        // Returns true when the other-mesh lines were rebuilt.
        private bool EnsureInspectionOtherLines()
        {
            if (!OtherUvsShown || document == null) { bool had = inspectionOtherLines != null; inspectionOtherLines = null; inspectionOtherSignature = null; return had; }
            var others = SharedUvTargets();
            var meshes = new Mesh[others.Count];
            bool gloss = document.Property == HairGlossProperty;
            int defaultChannel = mode == ClothingMaskMode ? 0 : uvChannel;
            var channels = gloss ? new int[others.Count] : null;
            var mapped = gloss ? new Vector2[others.Count][] : null;
            var signature = new StringBuilder().Append(defaultChannel).Append('|');
            for (int i = 0; i < others.Count; i++)
            {
                var other = others[i];
                meshes[i] = GuideMesh(other.Renderer);
                signature.Append(other.Renderer.GetInstanceID()).Append(':').Append(other.Slot).Append(':')
                    .Append(meshes[i] ? meshes[i].GetInstanceID() : 0).Append(';');
                if (!gloss) continue;
                Material material = MultiOriginalMaterial(other.Renderer, other.Slot);
                channels[i] = PaintUvChannel(material, document.Property, uvChannel);
                var member = UsesHairGlossShaderMapping(material, document.Property) ? FindMultiTarget(other.Renderer, other.Slot) : null;
                if (member != null && member.Property == document.Property && member.Surface != null && !member.Surface.MissingHairGlossUvs)
                    mapped[i] = member.Surface.UV;
                signature.Append(channels[i]).Append(':').Append(mapped[i] == null ? 0 : mapped[i].GetHashCode()).Append(';');
            }
            string key = signature.ToString();
            if (key == inspectionOtherSignature) return false;
            inspectionOtherSignature = key;
            var lines = new List<TexturePaintUvGuideMath.UvLine>();
            for (int i = 0; i < others.Count; i++)
            {
                var mesh = meshes[i]; int otherSlot = others[i].Slot;
                int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, otherSlot);
                if (submesh < 0 || mesh.GetTopology(submesh) != MeshTopology.Triangles) continue;
                int channel = gloss ? channels[i] : defaultChannel;
                Vector2[] uv = gloss && mapped[i] != null ? mapped[i] : (channel == 1 ? mesh.uv2 : mesh.uv);
                if (uv == null || uv.Length != mesh.vertexCount) continue;
                Material material = MultiOriginalMaterial(others[i].Renderer, otherSlot);
                if (!material) continue;
                // A mesh that cannot be drawn is left out; the selected mesh's guide stays.
                try
                {
                    Vector2 scale, offset; Texture texture;
                    PaintTextureMapping(material, document.Property, out scale, out offset, out texture);
                    bool repeat = !texture || texture.wrapMode == TextureWrapMode.Repeat;
                    int[] triangles = mesh.GetTriangles(submesh);
                    EnsureWorkspaceGrowth((long)uv.Length * 8 + (long)triangles.Length * 16);
                    lines.AddRange(TexturePaintUvGuideMath.BuildUvLines(uv, triangles, scale, offset, repeat));
                }
                catch (Exception) { }
            }
            inspectionOtherLines = lines.ToArray();
            return true;
        }

        // ---- UV editor: several meshes in one combined vertex list ----

        // Each mesh's whole UV array sits in uvPositions at Offset; the selected
        // mesh is always first, so index < uvMainCount means "selected mesh".
        private sealed class UvEditPart
        {
            internal string ResetKey;
            internal Renderer Renderer; internal Mesh Mesh; internal int Offset, Count;
            // One material binding per triangle set. An extra render pass shares the same editable UVs.
            internal readonly List<int> Slots = new List<int>();
            internal bool IncludesSubmesh(int submesh)
            {
                foreach (int index in Slots)
                    if (PaintingMeshIdentity.SubmeshForMaterial(Mesh, index) == submesh) return true;
                return false;
            }
        }
        private readonly List<UvEditPart> uvParts = new List<UvEditPart>();
        private int uvMainCount;
        private int[] uvMainTriangles, uvOtherTriangles;
        private Vector3[] uvVertices;

        private bool UvIsMain(int vertex) { return vertex < uvMainCount; }

        // Builds uvParts, uvPositions, uvTriangles, uvVertices and uvIslands.
        // Other meshes that cannot be edited the same way are left out with a note.
        private void BuildUvEditParts(Mesh mainMesh, Vector2[] mainUvs, int[] mainFaces)
        {
            uvParts.Clear();
            var main = new UvEditPart { Renderer = target, Mesh = mainMesh, Offset = 0, Count = mainUvs.Length };
            main.Slots.Add(slot);
            uvParts.Add(main);
            var faces = new List<int[]> { mainFaces };
            var uvs = new List<Vector2[]> { mainUvs };
            var skipped = new List<string>();
            if (OtherUvsShown)
            {
                foreach (var other in SharedUvTargets())
                {
                    string why = null;
                    try
                    {
                        string reason;
                        if (!ClothingUvController.CanEdit(character, other.Renderer, out reason)) { why = reason; continue; }
                        var mesh = ClothingUvController.MeshForRenderer(other.Renderer);
                        int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, other.Slot);
                        if (submesh < 0 || mesh.GetTopology(submesh) != MeshTopology.Triangles)
                        { why = "its material slot has no triangle faces"; continue; }
                        Material material = MultiOriginalMaterial(other.Renderer, other.Slot);
                        if (!material) { why = "its material is unavailable"; continue; }
                        if (PaintUvChannel(material, document.Property, uvChannel) != uvActiveChannel)
                        { why = "its material uses a different UV set"; continue; }
                        Vector2 otherScale, otherOffset; Texture otherTexture;
                        PaintTextureMapping(material, document.Property, out otherScale, out otherOffset, out otherTexture);
                        bool otherRepeat = !otherTexture || otherTexture.wrapMode == TextureWrapMode.Repeat;
                        if ((otherScale - uvScale).sqrMagnitude > 1e-10f || (otherOffset - uvOffset).sqrMagnitude > 1e-10f || otherRepeat != uvRepeat)
                        { why = "its material uses different texture tiling or offset"; continue; }
                        UvEditPart part = null;
                        foreach (var existing in uvParts) if (existing.Renderer == other.Renderer) { part = existing; break; }
                        if (part != null)
                        {
                            // Another material slot of a mesh that is already included.
                            if (part.IncludesSubmesh(submesh)) continue;
                            part.Slots.Add(other.Slot);
                            int at = uvParts.IndexOf(part);
                            var joined = new List<int>(faces[at]); joined.AddRange(mesh.GetTriangles(submesh));
                            faces[at] = joined.ToArray();
                            continue;
                        }
                        Vector2[] values = uvActiveChannel == 1 ? mesh.uv2 : mesh.uv;
                        if (values == null || values.Length != mesh.vertexCount) { why = "it has no coordinates in this UV set"; continue; }
                        part = new UvEditPart { Renderer = other.Renderer, Mesh = mesh, Count = values.Length };
                        part.Slots.Add(other.Slot);
                        uvParts.Add(part); faces.Add(mesh.GetTriangles(submesh)); uvs.Add(values);
                    }
                    finally { if (why != null) skipped.Add(other.Renderer.name + " (" + why + ")"); }
                }
            }
            int total = 0;
            foreach (var part in uvParts) { part.Offset = total; total += part.Count; }
            uvMainCount = main.Count;
            if (uvParts.Count == 1)
            {
                uvPositions = mainUvs; uvTriangles = uvMainTriangles = faces[0]; uvOtherTriangles = null;
                uvVertices = mainMesh.vertices;
                uvIslands = new TextureUvIslands(mainUvs.Length, faces[0], uvVertices, mainUvs);
            }
            else
            {
                long faceCount = 0; foreach (var list in faces) faceCount += list.Length;
                EnsureWorkspaceGrowth(64L * total + 64L * faceCount);
                uvPositions = new Vector2[total]; uvVertices = new Vector3[total];
                var otherFaces = new List<int>();
                var islandParts = new List<TextureUvIslands>(); var offsets = new List<int>();
                for (int p = 0; p < uvParts.Count; p++)
                {
                    var part = uvParts[p];
                    Array.Copy(uvs[p], 0, uvPositions, part.Offset, part.Count);
                    var positions = part.Mesh.vertices;
                    Array.Copy(positions, 0, uvVertices, part.Offset, part.Count);
                    // Islands are found per mesh, so two meshes never join into one island.
                    islandParts.Add(new TextureUvIslands(part.Count, faces[p], positions, uvs[p])); offsets.Add(part.Offset);
                    if (p > 0) foreach (int index in faces[p]) otherFaces.Add(index + part.Offset);
                }
                uvMainTriangles = faces[0];
                uvOtherTriangles = otherFaces.ToArray();
                var all = new int[uvMainTriangles.Length + uvOtherTriangles.Length];
                Array.Copy(uvMainTriangles, all, uvMainTriangles.Length);
                Array.Copy(uvOtherTriangles, 0, all, uvMainTriangles.Length, uvOtherTriangles.Length);
                uvTriangles = all;
                uvIslands = TextureUvIslands.Combine(islandParts, offsets, total);
            }
            if (skipped.Count != 0)
                Message("UV editor: " + skipped.Count + (skipped.Count == 1 ? " other mesh is" : " other meshes are") + " not shown: " + string.Join("; ", skipped.ToArray()) + ".");
        }

        private bool UvPartsCurrent()
        {
            for (int i = 1; i < uvParts.Count; i++)
            {
                var part = uvParts[i];
                if (!part.Renderer || ClothingUvController.MeshForRenderer(part.Renderer) != part.Mesh) return false;
            }
            return true;
        }

        private static Vector2[] PartSlice(Vector2[] values, UvEditPart part)
        {
            var slice = new Vector2[part.Count];
            Array.Copy(values, part.Offset, slice, 0, part.Count);
            return slice;
        }

        // Checks every included mesh against the editor, then commits only the
        // meshes whose UVs changed. The selected mesh is committed first.
        private void CommitUvParts(Vector2[] next)
        {
            foreach (var part in uvParts)
            {
                var displayed = uvEditChannel == 0 ? part.Mesh.uv : part.Mesh.uv2;
                if (displayed.Length != part.Count) throw new InvalidOperationException("The vertex layout changed.");
                for (int i = 0; i < part.Count; i++)
                    if (!displayed[i].Equals(uvPositions[part.Offset + i]))
                        throw new InvalidOperationException("Another tool changed this UV layout. Reopen the UV editor to pick up its changes.");
            }
            foreach (var part in uvParts)
            {
                bool changed = false;
                for (int i = 0; i < part.Count; i++) if (!next[part.Offset + i].Equals(uvPositions[part.Offset + i])) { changed = true; break; }
                if (!changed) continue;
                ClothingUvController.Commit(character, part.Renderer, uvEditChannel, uvParts.Count == 1 ? next : PartSlice(next, part));
                part.Mesh = ClothingUvController.MeshForRenderer(part.Renderer);
                NoteProjectUvEdit(part.Renderer, uvEditChannel);
            }
            uvEditMesh = uvParts[0].Mesh;
        }

        // The loaded-card layout of every included mesh, in editor order.
        private Vector2[] LoadedUvParts(ClothingUvController controller)
        {
            if (uvParts.Count == 1) return controller.LoadedLayout(target, uvEditChannel);
            var result = new Vector2[uvPositions.Length];
            foreach (var part in uvParts)
            {
                var loaded = controller.LoadedLayout(part.Renderer, uvEditChannel);
                if (loaded.Length != part.Count) return new Vector2[0];
                Array.Copy(loaded, 0, result, part.Offset, part.Count);
            }
            return result;
        }

        private string UvEditMeshNames()
        {
            if (uvParts.Count <= 1) return target.name;
            int others = uvParts.Count - 1;
            return target.name + " and " + others + (others == 1 ? " other mesh" : " other meshes");
        }
    }
}
