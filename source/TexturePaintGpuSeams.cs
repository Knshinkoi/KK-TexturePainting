using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.44.2): padding options (replace the old three-way UV seam protection).
    // Width: how far padding reaches (2, 4, 8 or 16 px). PadAll: every mesh on Owner (the
    // character) that uses the texture grows padding from its own UV pieces, not only the
    // painted or checked ones. OtherUvSets: keep the other UV sets of the meshes clear.
    internal sealed class TexturePaintSeamOptions
    {
        internal int Width = 8;
        internal bool PadAll = true, OtherUvSets = true;
        internal bool ProtectSameGarment;
        internal Transform Owner;
        internal Func<Renderer,Transform> GarmentRoot;
    }

    internal static partial class TexturePaintGpuSeams
    {
        // Checked once before a stroke. Capture reuses its arrays, so reference
        // identity cannot detect a changed UV layout. Pose and selection do not
        // change UV gutter ownership and intentionally do not enter this hash.
        internal static long Fingerprint(TexturePaintSurface surface, Texture texture, int width, int height,
            TexturePaintSeamOptions options)
        {
            unchecked
            {
                long hash = 1469598103934665603L;
                Mix(ref hash, width); Mix(ref hash, height);
                Mix(ref hash, options.Width); Mix(ref hash, options.PadAll ? 1 : 0); Mix(ref hash, options.OtherUvSets ? 1 : 0);
                Mix(ref hash, options.ProtectSameGarment ? 1 : 0);
                Mix(ref hash, options.Owner ? options.Owner.GetInstanceID() : 0);
                Mix(ref hash, texture ? texture.GetInstanceID() : 0);
                Mix(ref hash, texture ? texture.width : 0); Mix(ref hash, texture ? texture.height : 0);
                if (surface == null) { Mix(ref hash, -1); return hash; }
                Mix(ref hash, surface.UvChannel); Mix(ref hash, surface.Repeat ? 1 : 0);
                Mix(ref hash, surface.Scale.x.GetHashCode()); Mix(ref hash, surface.Scale.y.GetHashCode());
                Mix(ref hash, surface.Offset.x.GetHashCode()); Mix(ref hash, surface.Offset.y.GetHashCode());
                Mix(ref hash, surface.UV == null ? -1 : surface.UV.Length);
                if (surface.UV != null) foreach (Vector2 uv in surface.UV)
                { Mix(ref hash, uv.x.GetHashCode()); Mix(ref hash, uv.y.GetHashCode()); }
                Mix(ref hash, surface.Triangles == null ? -1 : surface.Triangles.Length);
                if (surface.Triangles != null) foreach (int index in surface.Triangles) Mix(ref hash, index);
                Mix(ref hash, surface.SourceFaces == null ? -1 : surface.SourceFaces.Length);
                if (surface.SourceFaces != null) foreach (int face in surface.SourceFaces) Mix(ref hash, face);
                return hash;
            }
        }
        private static void Mix(ref long hash, int value)
        { unchecked { hash = (hash ^ (uint)value) * 1099511628211L; } }

        // By Claude (0.50.12): the same result as Apply, written into 'target' (kept between calls).
        // Only the rectangle x0..x1, y0..y1 of the composite is copied (the rest of 'target' already
        // holds it); every gutter pixel is then worked out again. Each gutter pixel has one source and
        // gutter pixels are never sources, so the result equals Apply(original, composite, pairs).
        internal static byte[] ApplyInto(byte[] original, byte[] composite, uint[] pairs, byte[] target, int width, int x0, int y0, int x1, int y1)
        {
            if (original == null || composite == null || original.Length != composite.Length || composite.Length % 4 != 0 ||
                pairs == null || pairs.Length % 2 != 0 || width <= 0) throw new ArgumentException("Invalid seam padding data.");
            int height = composite.Length / 4 / width;
            if (target == null || target.Length != composite.Length) { target = new byte[composite.Length]; x0 = y0 = 0; x1 = width; y1 = height; }
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(width, x1); y1 = Math.Min(height, y1);
            if (x0 == 0 && y0 == 0 && x1 == width && y1 == height) Buffer.BlockCopy(composite, 0, target, 0, composite.Length);
            else if (x1 > x0) for (int y = y0; y < y1; y++) Buffer.BlockCopy(composite, (y * width + x0) * 4, target, (y * width + x0) * 4, (x1 - x0) * 4);
            int pixels = composite.Length / 4;
            for (int i = 0; i < pairs.Length; i += 2)
            {
                if (pairs[i] >= pixels || pairs[i + 1] >= pixels) throw new ArgumentException("Seam padding addresses pixels outside the texture.");
                int destination = (int)pairs[i] * 4, source = (int)pairs[i + 1] * 4;
                for (int channel = 0; channel < 4; channel++)
                    target[destination + channel] = composite[source + channel] != original[source + channel] && composite[destination + channel] == original[destination + channel]
                        ? composite[source + channel] : composite[destination + channel];
            }
            return target;
        }

        internal static byte[] Apply(byte[] original, byte[] composite, uint[] pairs)
        {
            if (original == null || composite == null || original.Length != composite.Length || composite.Length % 4 != 0 ||
                pairs == null || pairs.Length % 2 != 0) throw new ArgumentException("Invalid seam padding data.");
            byte[] result = (byte[])composite.Clone();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                if (pairs[i] >= composite.Length / 4 || pairs[i + 1] >= composite.Length / 4)
                    throw new ArgumentException("Seam padding addresses pixels outside the texture.");
                int destination = (int)pairs[i] * 4, source = (int)pairs[i + 1] * 4;
                for (int channel = 0; channel < 4; channel++)
                    if (composite[source + channel] != original[source + channel] && composite[destination + channel] == original[destination + channel])
                        result[destination + channel] = composite[source + channel];
            }
            return result;
        }

        // By Claude (0.41.6/0.41.7): skin overlays are exported over transparent
        // black. A gutter pixel takes its neighbour's colour when it is less
        // opaque, including faint paint a soft 3D brush leaves beside a seam.
        internal static byte[] ApplyOverEmpty(byte[] pixels, uint[] pairs)
        {
            int filled;
            return ApplyOverEmpty(pixels, pairs, out filled);
        }
        internal static byte[] ApplyOverEmpty(byte[] pixels, uint[] pairs, out int filled)
        {
            filled = 0;
            if (pixels == null || pixels.Length % 4 != 0 || pairs == null || pairs.Length % 2 != 0)
                throw new ArgumentException("Invalid seam padding data.");
            byte[] result = (byte[])pixels.Clone();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                if (pairs[i] >= pixels.Length / 4 || pairs[i + 1] >= pixels.Length / 4)
                    throw new ArgumentException("Seam padding addresses pixels outside the texture.");
                int destination = (int)pairs[i] * 4, source = (int)pairs[i + 1] * 4;
                if (pixels[source + 3] <= pixels[destination + 3] || pixels[source + 3] <= result[destination + 3]) continue;
                for (int channel = 0; channel < 4; channel++) result[destination + channel] = pixels[source + channel];
                filled++;
            }
            return result;
        }

        // By Claude (0.44.3): what one UV set of one mesh slot does for the padding map:
        // 0 nothing, 1 pads (grows padding from its UV pieces), 2 protected (kept clear).
        // With PadAll off it gives exactly the 0.44.1 rules (Strict = OtherUvSets on,
        // Chosen UVs only = OtherUvSets off); SeamMapTest checks every case.
        internal static int SeamRole(bool selected, bool padded, bool active, bool sameAsActive, bool otherUvSets)
        {
            if (!active && !otherUvSets) return 0;
            if (selected && (active || sameAsActive)) return 0;
            if (padded && !active && sameAsActive) return 0;
            return padded && active ? 1 : 2;
        }

        // Called at target preparation, never per brush impression. The map
        // contains destination/source pixel pairs for preview-only gutter copy.
        internal static uint[] Build(Renderer target, int slot, Material material, string property, int width, int height,
            TexturePaintSurface paintingSurface, TexturePaintSeamOptions options, out string note,
            Dictionary<Renderer,Dictionary<int,Material>> selectedSlots = null)
        {
            return BuildWithMaterials(target, slot, material, property, width, height, paintingSurface, options, out note, selectedSlots, null);
        }

        internal static uint[] BuildWithMaterials(Renderer target, int slot, Material material, string property, int width, int height,
            TexturePaintSurface paintingSurface, TexturePaintSeamOptions options, out string note,
            Dictionary<Renderer,Dictionary<int,Material>> selectedSlots, Func<Renderer,int,Material> originalMaterial)
        {
            try
            {
                if (!target || !material || paintingSurface == null) throw new InvalidOperationException("no painting surface");
                if (paintingSurface.SourceFaces != null)
                    throw new InvalidOperationException("linked overtex1 uses a special UV mapping");
                int count = ValidateImage(width, height);
                bool[] primary = new bool[count], blocked = new bool[count]; long work = 0;
                Transform garment = options.ProtectSameGarment || options.GarmentRoot == null ? null : options.GarmentRoot(target);
                bool[] targetFootprint = options.OtherUvSets || garment ? new bool[count] : null;
                Texture texture = material.HasProperty(property) ? material.GetTexture(property) : null;
                if (texture && texture.wrapMode != TextureWrapMode.Repeat && texture.wrapMode != TextureWrapMode.Clamp)
                    throw new InvalidOperationException("unsupported texture wrapping");
                bool repeat = paintingSurface.Repeat;
                for (int t = 0; t < paintingSurface.Triangles.Length; t += 3)
                {
                    Vector2 a = Mapped(paintingSurface.UV[paintingSurface.Triangles[t]], paintingSurface.Scale, paintingSurface.Offset);
                    Vector2 b = Mapped(paintingSurface.UV[paintingSurface.Triangles[t + 1]], paintingSurface.Scale, paintingSurface.Offset);
                    Vector2 c = Mapped(paintingSurface.UV[paintingSurface.Triangles[t + 2]], paintingSurface.Scale, paintingSurface.Offset);
                    CoverCenters(primary, width, height, a.x, a.y, b.x, b.y, c.x, c.y, repeat, ref work);
                    if (targetFootprint != null)
                        CoverTriangle(targetFootprint, width, height, a.x, a.y, b.x, b.y, c.x, c.y, repeat, ref work);
                }

                int activeUv = paintingSurface.UvChannel;
                if (options.OtherUvSets)
                    CoverSlotUvs(target, slot, material, property, activeUv, width, height, repeat,
                        true, true, false, primary, blocked, null, ref work);

                // By Claude (0.44.2): the meshes in the scene that may use this texture (not loaded
                // assets that are never shown), plus the painted or checked ones.
                var renderers = new List<Renderer>();
                if (selectedSlots != null) renderers.AddRange(selectedSlots.Keys);
                Renderer[] users = Resources.FindObjectsOfTypeAll<Renderer>();
                if (users.Length > 12000) throw new InvalidOperationException("too many texture users to check");
                foreach (Renderer user in users)
                    if (user && user.gameObject.scene.IsValid() && (selectedSlots == null || !selectedSlots.ContainsKey(user))) renderers.Add(user);
                if (!renderers.Contains(target)) renderers.Add(target);
                var protectedSlots = new List<SeamSlot>();
                bool shareSeam = false;
                foreach (Renderer renderer in renderers)
                {
                    if (!renderer) continue;
                    Dictionary<int,Material> groupSlots = null;
                    if (selectedSlots != null) selectedSlots.TryGetValue(renderer,out groupSlots);
                    // Meshes of the character that use the texture pad too (when chosen).
                    bool ownMesh = options.PadAll && options.Owner && renderer.transform.IsChildOf(options.Owner);
                    Material[] materials = renderer.sharedMaterials;
                    for (int m = 0; m < materials.Length; m++)
                    {
                        if (renderer == target && m == slot) continue;
                        Material groupMaterial = null;
                        bool groupMember = groupSlots != null && groupSlots.TryGetValue(m,out groupMaterial);
                        Material user = groupMember ? groupMaterial : originalMaterial == null ? materials[m] : originalMaterial(renderer, m);
                        if (!user || !texture || !user.HasProperty(property) || user.GetTexture(property) != texture) continue;
                        bool padded = groupMember || ownMesh;
                        if (garment && renderer != target && options.GarmentRoot(renderer) == garment)
                        {
                            // The active edge owns its filtering pixels. Sibling texels can
                            // still donate to gutters outside that edge, if padding scope allows.
                            CoverSlotUvs(renderer, m, user, property, activeUv, width, height, repeat, options.OtherUvSets,
                                false, padded, primary, blocked, targetFootprint, ref work);
                            shareSeam = true;
                        }
                        else protectedSlots.Add(new SeamSlot(renderer, m, user, padded));
                    }
                }
                if (targetFootprint != null)
                    for (int i = 0; i < count; i++) if (targetFootprint[i]) blocked[i] = false;
                bool[] seamPriority = shareSeam ? targetFootprint : null;
                // These slots retain protection even where they overlap the active edge.
                foreach (var other in protectedSlots)
                    CoverSlotUvs(other.Renderer, other.Index, other.Material, property, activeUv, width, height, repeat,
                        options.OtherUvSets, false, other.Padded, primary, blocked, seamPriority, ref work);

                // Very many UV edges at a wide padding: try narrower before giving up.
                int used = Math.Max(1, Math.Min(16, options.Width));
                int[] mapSource = null; ushort[] mapDistance = null; // By Claude (0.48.2): shared by the narrower retries
                uint[] result = MapWithSeamPriority(primary, blocked, width, height, repeat, used, ref mapSource, ref mapDistance, seamPriority);
                while (result == null && used > 2)
                {
                    used /= 2;
                    result = MapWithSeamPriority(primary, blocked, width, height, repeat, used, ref mapSource, ref mapDistance, seamPriority);
                }
                if (result == null) throw new InvalidOperationException("too many UV edges");
                note = "Padding ready: " + (result.Length / 2) + " pixels, " + used + " px wide" +
                    (used < options.Width ? " (narrowed from " + options.Width + " px: this texture has very many UV edges)." : ".");
                return result;
            }
            catch (Exception ex) { note = "Padding skipped: " + ex.Message + ". Painting is unaffected."; return new uint[0]; }
        }
        private struct SeamSlot
        {
            internal readonly Renderer Renderer;
            internal readonly int Index;
            internal readonly Material Material;
            internal readonly bool Padded;
            internal SeamSlot(Renderer renderer, int index, Material material, bool padded)
            { Renderer = renderer; Index = index; Material = material; Padded = padded; }
        }

        private static void CoverSlotUvs(Renderer renderer, int slot, Material material, string property, int activeUv,
            int width, int height, bool repeat, bool otherUvSets, bool targetSlot, bool padded, bool[] primary, bool[] blocked,
            bool[] sourceExclusion, ref long work)
        {
            Mesh mesh = MeshOf(renderer);
            if (!mesh || mesh.subMeshCount == 0) throw new InvalidOperationException("a texture user has no readable mesh");
            int sub = Math.Min(slot, mesh.subMeshCount - 1);
            if (mesh.GetTopology(sub) != MeshTopology.Triangles) throw new InvalidOperationException("non-triangle texture user");
            int[] indices = mesh.GetTriangles(sub);
            Vector2[][] sets = { mesh.uv, mesh.uv2, mesh.uv3, mesh.uv4 };
            Vector2 scale = material.HasProperty(property) ? material.GetTextureScale(property) : Vector2.one;
            Vector2 offset = material.HasProperty(property) ? material.GetTextureOffset(property) : Vector2.zero;
            for (int channel = 0; channel < sets.Length; channel++)
            {
                bool active = channel == activeUv;
                if ((active && targetSlot) || (!active && !otherUvSets)) continue;
                Vector2[] uv = sets[channel];
                if (uv.Length == 0) continue;
                if (uv.Length != mesh.vertexCount) throw new InvalidOperationException("incomplete UVs");
                if (!active && Same(sets[activeUv], uv)) continue; // active coverage already accounts for these coordinates
                bool duplicate = false;
                if (!active)
                    for (int prior = 0; prior < channel; prior++)
                        if (Same(sets[prior], uv)) { duplicate = true; break; }
                if (duplicate) continue;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector2 a = Mapped(uv[indices[i]], scale, offset);
                    Vector2 b = Mapped(uv[indices[i + 1]], scale, offset);
                    Vector2 c = Mapped(uv[indices[i + 2]], scale, offset);
                    if (padded && active)
                        CoverCentersOutside(primary, width, height, a.x, a.y, b.x, b.y, c.x, c.y, repeat, sourceExclusion, ref work);
                    CoverTriangle(blocked, width, height, a.x, a.y, b.x, b.y, c.x, c.y, repeat, ref work);
                }
            }
        }

        private static Vector2 Mapped(Vector2 uv, Vector2 scale, Vector2 offset) { return Vector2.Scale(uv, scale) + offset; }
        private static Mesh MeshOf(Renderer renderer)
        {
            var skin = renderer as SkinnedMeshRenderer; if (skin) return skin.sharedMesh;
            MeshFilter filter = renderer.GetComponent<MeshFilter>(); return filter ? filter.sharedMesh : null;
        }
        private static bool Same(Vector2[] a, Vector2[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!a[i].Equals(b[i])) return false;
            return true;
        }
    }
}
