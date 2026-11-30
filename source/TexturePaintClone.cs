using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.77). Clone tool (C): paints with texture copied from another spot.
    // Ctrl+click sets the spot to copy from. On the model it is pinned to the fabric (mesh, face and
    // position in that face), so it stays put when the camera turns. Each stroke keeps the on-screen
    // gap between the pinned spot and where the stroke starts. For every texel the brush covers, it
    // looks at the spot that same gap away on screen, finds which checked mesh and texture point is
    // there, and copies that texture's unlit color. This works across meshes and UV pieces. In the 2D
    // view the gap is measured in texture pixels on the same texture. The CPU sampler is also the compatibility path.
    internal sealed partial class TexturePaintSurface
    {
        internal delegate bool CloneSampler(Vector3 point, int px, int py, out Color32 color, out float amount);
        // Set only while a Clone stroke job runs (main thread). Null for every other stroke.
        internal static CloneSampler ActiveClone;
        internal delegate bool HealSampler(TexturePaintDocument destination, Vector3 point, float radius, out Vector3 correction, out int blend);
        internal static HealSampler ActiveHeal;
        internal Vector2 TextureUv(Vector2 meshUv) { return Transform(meshUv); }
    }

    internal sealed partial class TexturePaintDocument
    {
        private readonly ComposeEntry[] cloneEntries = new ComposeEntry[MaxLayers]; // By Claude (0.50.109)
        private readonly float[] cloneWeights = new float[MaxLayers * 4];
        private bool CloneTile(TexturePaintLayer layer, int key, bool strokeStart, out byte[] tile)
        {
            if (strokeStart && stroke != null && layer == Active && stroke.Before.TryGetValue(key, out tile)) return tile != null;
            return layer.Tiles.TryGetValue(key, out tile);
        }

        // Read the composite, or the active layer's pixels and their coverage.
        internal void CloneTexel(int x, int y, bool layerOnly, out float r, out float g, out float b, out float a, out float amount, bool strokeStart = false)
        {
            ReadCloneTexel(x, y, layerOnly, out r, out g, out b, out a, out amount, strokeStart, null, false);
        }

        private void ReadCloneTexel(int x, int y, bool layerOnly, out float r, out float g, out float b, out float a, out float amount,
            bool strokeStart, TexturePaintLayer sourceLayer, bool respectLayerAlpha)
        {
            int key = (y / TileSize) * columns + x / TileSize, local = ((y % TileSize) * TileSize + x % TileSize) * 8;
            byte[] tile;
            if (layerOnly)
            {
                var layer = sourceLayer ?? Active;
                if (layer == null || !CloneTile(layer, key, strokeStart, out tile)) { r = g = b = a = amount = 0; return; }
                r = tile[local]; g = tile[local + 1]; b = tile[local + 2]; a = tile[local + 3];
                int rgbCoverage = Math.Max(Math.Max(tile[local + 4], tile[local + 5]), tile[local + 6]);
                int alphaCoverage = tile[local + 7];
                amount = (respectLayerAlpha ? rgbCoverage : Math.Max(rgbCoverage, alphaCoverage)) / 255f * Clamp(layer.Opacity);
                if (respectLayerAlpha) amount *= 1f - alphaCoverage / 255f * (1f - a / 255f);
                return;
            }
            int pixel = (y * Width + x) * 4;
            r = Original[pixel]; g = Original[pixel + 1]; b = Original[pixel + 2]; a = Original[pixel + 3]; amount = 1;
            if (HasMasksOrClips) // By Claude (0.50.109): masks and clipping, as RecomposeRegion
            {
                LayerTileReader read = delegate(TexturePaintLayer l, int k, out byte[] t) { return CloneTile(l, k, strokeStart, out t); };
                int count = GatherCompose(Layers, key, read, cloneEntries, false, TransformHidden);
                ComposeWeights(cloneEntries, count, local, cloneWeights);
                for (int i = 0; i < count; i++)
                {
                    var layer = cloneEntries[i].Layer; tile = cloneEntries[i].Tile; float sr, sg, sb;
                    Adjust(tile, local, layer.Hue, layer.Saturation, layer.Brightness, layer.Contrast, out sr, out sg, out sb);
                    if (layer.Blend != 0) { sr = BlendChannel(layer.Blend, r, sr); sg = BlendChannel(layer.Blend, g, sg); sb = BlendChannel(layer.Blend, b, sb); }
                    r += (sr - r) * cloneWeights[i * 4];
                    g += (sg - g) * cloneWeights[i * 4 + 1];
                    b += (sb - b) * cloneWeights[i * 4 + 2];
                    a += (tile[local + 3] - a) * cloneWeights[i * 4 + 3];
                    cloneEntries[i] = default(ComposeEntry);
                }
                return;
            }
            foreach (var layer in Layers)
            {
                if (!layer.Visible || layer == TransformHidden || layer.Opacity <= 0 || !CloneTile(layer, key, strokeStart, out tile)) continue;
                float opacity = layer.Opacity / 255f, sr, sg, sb;
                Adjust(tile, local, layer.Hue, layer.Saturation, layer.Brightness, layer.Contrast, out sr, out sg, out sb);
                if (layer.Blend != 0) { sr = BlendChannel(layer.Blend, r, sr); sg = BlendChannel(layer.Blend, g, sg); sb = BlendChannel(layer.Blend, b, sb); }
                r += (sr - r) * tile[local + 4] * opacity;
                g += (sg - g) * tile[local + 5] * opacity;
                b += (sb - b) * tile[local + 6] * opacity;
                a += (tile[local + 3] - a) * tile[local + 7] * opacity;
            }
        }

        // Bilinear sample at texel coordinates (0,0 = centre of the first texel). False outside a
        // non-repeating texture.
        internal bool SampleClone(float tx, float ty, bool repeat, bool layerOnly, bool respectAlpha, out Color32 color, out float amount)
        {
            return SampleCloneAt(tx, ty, repeat, layerOnly, respectAlpha, false, out color, out amount);
        }

        internal bool SampleCloneAt(float tx, float ty, bool repeat, bool layerOnly, bool respectAlpha, bool strokeStart, out Color32 color, out float amount)
        {
            return SampleCloneLayerAt(tx, ty, repeat, layerOnly, respectAlpha, strokeStart, null, out color, out amount);
        }

        internal bool SampleCloneLayerAt(float tx, float ty, bool repeat, bool layerOnly, bool respectAlpha, bool strokeStart,
            TexturePaintLayer sourceLayer, out Color32 color, out float amount)
        {
            color = new Color32(); amount = 0;
            if (float.IsNaN(tx) || float.IsNaN(ty)) return false;
            int x0 = (int)Math.Floor(tx), y0 = (int)Math.Floor(ty); float fx = tx - x0, fy = ty - y0;
            float r = 0, g = 0, b = 0, a = 0, weight = 0;
            for (int k = 0; k < 4; k++)
            {
                int x = x0 + (k & 1), y = y0 + (k >> 1);
                float w = ((k & 1) != 0 ? fx : 1 - fx) * ((k >> 1) != 0 ? fy : 1 - fy);
                if (w <= 0) continue;
                if (repeat) { x %= Width; if (x < 0) x += Width; y %= Height; if (y < 0) y += Height; }
                else if (x < 0 || y < 0 || x >= Width || y >= Height) continue;
                float cr, cg, cb, ca, ce; ReadCloneTexel(x, y, layerOnly, out cr, out cg, out cb, out ca, out ce, strokeStart, sourceLayer, respectAlpha);
                if (ce <= 0) continue;
                // Weight before interpolation so hidden RGB cannot bleed across a decal edge.
                if (respectAlpha && !layerOnly) ce *= ca / 255f;
                float m = w * ce;
                r += cr * m; g += cg * m; b += cb * m; a += ca * m; weight += m;
            }
            if (weight <= 1e-6f) return false;
            color = new Color32(RoundByte(r / weight), RoundByte(g / weight), RoundByte(b / weight), RoundByte(a / weight));
            amount = weight;
            return true;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private const int CloneTool = 8;
        private bool pickingCloneSource;
        private bool WantsCloneSource(bool control) { return pickingCloneSource || control; }
        private bool cloneAligned = true, cloneLayerOnly, cloneRespectAlpha = true, cloneHeal;
        private bool CloneMainColor { get { return PaintAcrossCheckedMeshes ? MultiPaintsMainColor : mode == 0 && !mainTransparency; } }
        // The pin on the model (owner surface, face, barycentric) and, for the 2D view, its texel.
        private TexturePaintSurface clonePinSurface; private int clonePinFace = -1; private Vector3 clonePinBary;
        private CloneSourceCoverage clonePinCoverage;
        private Vector3 cloneAlignedWorldOffset;
        private TexturePaintDocument clonePinDocument; private Vector2 clonePinTexel; private bool clonePinOnModel, clonePinInTexture;
        private TexturePaintDocument cloneLayerDocument;
        private object cloneLayerIdentity;
        private CloneStroke cloneStroke;
        private Vector2 cloneCanvasLastTexel; private bool cloneCanvasMoved;

        private bool CloneToolAvailable { get { return !IsNormalTarget; } }
        private bool BrushLikeTool { get { return tool == 0 || tool == 1 || tool == 4 || tool == 5 || tool == CloneTool; } }

        private sealed class CloneStroke
        {
            internal TexturePaintingPanel Panel; internal Camera Camera; internal Vector2 Offset; internal bool LayerOnly, RespectAlpha;
            internal readonly HashSet<int> GpuConfigured = new HashSet<int>();
            internal CloneHealTones Heal;
            internal TexturePaintSurface DonorSurface;
            internal TexturePaintDocument DonorDocument;
            internal TexturePaintDocument LayerDocument;
            internal TexturePaintLayer PickedLayer;
            internal TexturePaintLayer SourceLayer(TexturePaintDocument target) { return target == LayerDocument ? PickedLayer : null; }
            internal bool AcceptsDonor(TexturePaintSurface piece, TexturePaintDocument doc)
            {
                return (DonorSurface == null || DonorSurface == piece) && (!LayerOnly || doc == LayerDocument);
            }
            internal bool Canvas; internal TexturePaintDocument CanvasDocument; internal Vector2 TexelOffset; internal bool CanvasRepeat;
            internal struct Tap { internal TexturePaintSurface Surface; internal TexturePaintDocument Document; internal Vector2 Texel; internal bool Repeat; internal bool Hit; }
            internal readonly Dictionary<long, Tap> Taps = new Dictionary<long, Tap>();
            internal bool Sample(Vector3 point, int px, int py, out Color32 color, out float amount)
            { return Panel.SampleCloneSource(this, point, px, py, out color, out amount); }
            internal bool SampleTone(TexturePaintDocument destination, Vector3 point, float radius, out Vector3 correction)
            { return Panel.CloneHealCorrection(this, destination, point, radius, out correction); }
            internal bool SampleHeal(TexturePaintDocument destination, Vector3 point, float radius, out Vector3 correction, out int blend)
            {
                blend = Heal.Blend;
                return SampleTone(destination, point, radius, out correction);
            }
        }

        private sealed class CloneSourceCoverage
        {
            internal TexturePaintDocument Document;
            internal long Revision;
            internal int[] Triangles;
            internal Vector2[] Uv;
            internal Vector2 Scale, Offset;
            internal PaintCutout Cutout;
            internal bool Repeat, Transparent;

            internal bool Matches(TexturePaintDocument doc, TexturePaintSurface piece, PaintCutout cutout)
            {
                return Document == doc && Revision == doc.GpuRevision && Triangles == piece.Triangles &&
                    Uv == piece.UV && Scale.Equals(piece.Scale) && Offset.Equals(piece.Offset) &&
                    Repeat == piece.Repeat && Cutout == cutout;
            }
        }

        // Runs a queued paint job with this stroke's clone source visible to the texel loop.
        private IEnumerator<int> CloneJob(IEnumerator<int> inner)
        {
            if (tool != CloneTool || cloneStroke == null) return inner;
            return CloneJobRun(cloneStroke, inner);
        }
        private static CloneStroke runningClone;
        private static IEnumerator<int> CloneJobRun(CloneStroke clone, IEnumerator<int> inner)
        {
            TexturePaintSurface.CloneSampler sampler = clone.Sample;
            TexturePaintSurface.HealSampler heal = clone.Heal == null ? null : (TexturePaintSurface.HealSampler)clone.SampleHeal;
            while (true)
            {
                bool more;
                runningClone = clone;
                TexturePaintSurface.ActiveClone = sampler;
                TexturePaintSurface.ActiveHeal = heal;
                try { more = inner.MoveNext(); }
                finally { TexturePaintSurface.ActiveClone = null; TexturePaintSurface.ActiveHeal = null; runningClone = null; }
                if (!more) yield break;
                yield return inner.Current;
            }
        }

        private bool SampleCloneSource(CloneStroke clone, Vector3 point, int px, int py, out Color32 color, out float amount)
        {
            color = new Color32(); amount = 0;
            if (clone.Canvas)
                return clone.CanvasDocument.SampleCloneLayerAt(px + clone.TexelOffset.x, py + clone.TexelOffset.y, clone.CanvasRepeat, clone.LayerOnly, clone.RespectAlpha, clone.Heal != null,
                    clone.SourceLayer(clone.CanvasDocument), out color, out amount);
            if (!clone.Camera) return false;
            Vector3 screen = clone.Camera.WorldToScreenPoint(point);
            if (screen.z <= 0) return false;
            Vector2 at = new Vector2(screen.x, Screen.height - screen.y) + clone.Offset - new Vector2(.5f, .5f);
            int ix = Mathf.FloorToInt(at.x), iy = Mathf.FloorToInt(at.y); float fx = at.x - ix, fy = at.y - iy;
            var taps = new CloneStroke.Tap[4]; int hits = 0, best = -1; float bestWeight = -1;
            for (int k = 0; k < 4; k++)
            {
                taps[k] = CloneTap(clone, ix + (k & 1), iy + (k >> 1));
                if (!taps[k].Hit) continue;
                hits++;
                float w = ((k & 1) != 0 ? fx : 1 - fx) * ((k >> 1) != 0 ? fy : 1 - fy);
                if (w > bestWeight) { bestWeight = w; best = k; }
            }
            if (best < 0) return false;
            Vector2 texel = taps[best].Texel;
            if (hits == 4)
            {
                // Between four screen pixels on one texture piece, blend their texture positions so
                // the copy keeps texture detail finer than a screen pixel.
                bool together = true;
                for (int k = 1; k < 4 && together; k++)
                    together = taps[k].Document == taps[0].Document && (taps[k].Texel - taps[0].Texel).sqrMagnitude < 64f;
                if (together)
                    texel = Vector2.Lerp(Vector2.Lerp(taps[0].Texel, taps[1].Texel, fx), Vector2.Lerp(taps[2].Texel, taps[3].Texel, fx), fy);
            }
            var donor = taps[best].Document;
            return donor.SampleCloneLayerAt(texel.x, texel.y, taps[best].Repeat, clone.LayerOnly, clone.RespectAlpha, clone.Heal != null,
                clone.SourceLayer(donor), out color, out amount);
        }

        // Which checked mesh and texture point is seen at one screen pixel; cached for the stroke.
        private CloneStroke.Tap CloneTap(CloneStroke clone, int x, int y, bool source = true)
        {
            long key = ((long)y << 32) ^ (uint)x;
            CloneStroke.Tap tap;
            if (!clone.Taps.TryGetValue(key, out tap))
            {
                tap = FindCloneTap(clone, x, y);
                if (clone.Taps.Count < 4000000) clone.Taps[key] = tap;
            }
            // Test the nearest visible hit. A different checked material can cover
            // the donor but cannot supply unrelated color beyond a transparent badge.
            if (source && !clone.AcceptsDonor(tap.Surface, tap.Document))
                return default(CloneStroke.Tap);
            return tap;
        }

        private CloneStroke.Tap FindCloneTap(CloneStroke clone, int x, int y)
        {
            var tap = new CloneStroke.Tap();
            Ray ray = ScreenRay(clone.Camera, new Vector2(x + .5f, y + .5f));
            TexturePaintSurface.Hit hit; TexturePaintSurface owner = null; TexturePaintDocument owned = null;
            if (PaintAcrossCheckedMeshes)
            {
                var keep = multiHitSurface;
                try { if (MultiRaycast(ray, out hit)) owner = multiHitSurface; }
                finally { multiHitSurface = keep; }
                if (owner != null) foreach (var t in multiTargets) if (t.Surface == owner) { owned = t.Document; break; }
            }
            else if (surface != null && surface.Raycast(ray, out hit)) { owner = surface; owned = document; }
            else hit = default(TexturePaintSurface.Hit);
            if (owner != null && owned != null)
            {
                Vector2 uv = owner.TextureUv(hit.UV);
                tap.Surface = owner; tap.Document = owned; tap.Repeat = owner.Repeat; tap.Hit = true;
                tap.Texel = new Vector2(uv.x * owned.Width - .5f, uv.y * owned.Height - .5f);
            }
            return tap;
        }

        // ---- The source pin ----

        private void PinCloneLayer(TexturePaintDocument doc)
        {
            cloneLayerDocument = doc;
            cloneLayerIdentity = doc == null || doc.Active == null ? null : doc.Active.CloneIdentity;
        }

        private TexturePaintLayer PinnedCloneLayer()
        {
            if (cloneLayerDocument != null && cloneLayerIdentity != null)
                foreach (var layer in cloneLayerDocument.Layers)
                    if (layer.CloneIdentity == cloneLayerIdentity) return layer;
            return null;
        }

        private bool BindCloneLayer(CloneStroke clone)
        {
            if (!clone.LayerOnly) return true;
            clone.LayerDocument = cloneLayerDocument;
            clone.PickedLayer = PinnedCloneLayer();
            if (clone.PickedLayer != null) return true;
            Message("The source layer is no longer available. Ctrl+click to pick a new source.");
            return false;
        }

        private TexturePaintDocument ModelCloneDocument(TexturePaintSurface owner)
        {
            if (!PaintAcrossCheckedMeshes) return document;
            foreach (var target in multiTargets) if (target.Surface == owner) return target.Document;
            return null;
        }

        private void SetCloneSourceOnModel(TexturePaintSurface.Hit hit, TexturePaintSurface owner, bool announce)
        {
            if (owner == null || owner.Positions == null || owner.Triangles == null || hit.Face < 0 || hit.Face * 3 + 2 >= owner.Triangles.Length) return;
            int at = hit.Face * 3;
            Vector3 a = owner.Positions[owner.Triangles[at]], b = owner.Positions[owner.Triangles[at + 1]], c = owner.Positions[owner.Triangles[at + 2]];
            clonePinBary = Barycentric(hit.Point, a, b, c);
            if (owner != clonePinSurface) clonePinCoverage = null;
            cloneAlignedWorldOffset = Vector3.zero;
            clonePinSurface = owner; clonePinFace = hit.Face; clonePinOnModel = true;
            TexturePaintDocument owned = ModelCloneDocument(owner);
            clonePinDocument = owned; clonePinInTexture = owned != null;
            // In composite mode an aligned stroke may place the next pin on a
            // different document. Keep its layer in sync for a later mode switch.
            if (announce || owned != cloneLayerDocument) PinCloneLayer(owned);
            if (owned != null)
            {
                Vector2 uv = owner.TextureUv(hit.UV);
                clonePinTexel = new Vector2(Mathf.Floor(uv.x * owned.Width), Mathf.Floor(uv.y * owned.Height));
            }
            cloneCanvasMoved = false;
            if (announce) { pickingCloneSource = false; Message("Clone source set on the model. Paint where you want the copy."); }
        }

        private void SetCloneSourceOnCanvas(Vector2 uv)
        {
            if (document == null) return;
            pickingCloneSource = false;
            clonePinCoverage = null;
            clonePinDocument = document; clonePinInTexture = true; clonePinOnModel = false; clonePinSurface = null;
            PinCloneLayer(document);
            clonePinTexel = CloneCanvasTexel(uv);
            cloneCanvasMoved = false;
            Message("Clone source set in 2D view. Paint in 2D view to copy from it. On the model, Ctrl+click the model to set a source there.");
        }

        private Vector2 CloneCanvasTexel(Vector2 uv)
        {
            return new Vector2(Mathf.Clamp(Mathf.FloorToInt(uv.x * document.Width), 0, document.Width - 1),
                Mathf.Clamp(Mathf.FloorToInt(uv.y * document.Height), 0, document.Height - 1));
        }

        private static Vector3 Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 v0 = b - a, v1 = c - a, v2 = p - a;
            float d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1), d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1);
            float denom = d00 * d11 - d01 * d01;
            if (Mathf.Abs(denom) < 1e-20f) return new Vector3(1, 0, 0);
            float v = (d11 * d20 - d01 * d21) / denom, w = (d00 * d21 - d01 * d20) / denom;
            return new Vector3(1 - v - w, v, w);
        }

        // The source belongs to a checked target even between invalidating and rebuilding the camera's picking cache.
        private MultiPaintTarget CheckedCloneSource()
        {
            foreach (var item in multiTargets)
                if (item.Surface == clonePinSurface && item.Document == clonePinDocument) return item;
            return null;
        }

        private bool HasModelCloneSource()
        {
            var s = clonePinSurface;
            return clonePinOnModel && s != null && s.Positions != null && s.Triangles != null &&
                clonePinFace >= 0 && clonePinFace < s.Triangles.Length / 3 &&
                (PaintAcrossCheckedMeshes ? CheckedCloneSource() != null : s == surface && clonePinDocument == document);
        }

        private bool ClonePinWorld(out Vector3 world)
        {
            world = Vector3.zero;
            var s = clonePinSurface;
            if (!HasModelCloneSource()) return false;

            int at = clonePinFace * 3;
            world = s.Positions[s.Triangles[at]] * clonePinBary.x + s.Positions[s.Triangles[at + 1]] * clonePinBary.y + s.Positions[s.Triangles[at + 2]] * clonePinBary.z;
            return true;
        }

        private bool ClonePinScreen(Camera camera, out Vector2 gui)
        {
            gui = Vector2.zero; Vector3 world;
            if (!camera || !ClonePinWorld(out world)) return false;
            if (PaintAcrossCheckedMeshes && !IsMultiViewTarget(CheckedCloneSource(), camera.cullingMask, false)) return false;
            Vector3 screen = camera.WorldToScreenPoint(world + (cloneAligned ? cloneAlignedWorldOffset : Vector3.zero));
            if (screen.z <= 0) return false;
            gui = new Vector2(screen.x, Screen.height - screen.y);
            return true;
        }

        // ---- Strokes ----

        private bool UsesTransparentCloneSource(TexturePaintSurface piece, TexturePaintDocument doc)
        {
            var cutout = piece.Surface == null ? null : piece.Surface.Cutout;
            if (clonePinCoverage != null && clonePinCoverage.Matches(doc,piece,cutout)) return clonePinCoverage.Transparent;
            doc.RecomposeDirty();
            bool transparent = SendUvCoverage.HasMappedTransparency(doc.Composite, doc.Width, doc.Height, piece.UV,
                piece.Triangles, piece.Scale, piece.Offset, piece.Repeat, 4, 255);
            if (!transparent && cutout != null)
                transparent = SendUvCoverage.HasMappedTransparency(cutout.Coverage, cutout.Width, cutout.Height,
                    cutout.UV, piece.Triangles, Vector2.one, Vector2.zero, cutout.Repeat, 1, Mathf.CeilToInt(cutout.Threshold * 255f));
            clonePinCoverage = new CloneSourceCoverage { Document=doc, Revision=doc.GpuRevision, Triangles=piece.Triangles,
                Uv=piece.UV, Scale=piece.Scale, Offset=piece.Offset, Repeat=piece.Repeat, Cutout=cutout, Transparent=transparent };
            return transparent;
        }

        private bool BeginCloneModelStroke(Camera camera, Vector2 pointer)
        {
            Vector2 source;
            if (!clonePinOnModel) { Message("Ctrl+click the model on the spot you want to copy from first."); return false; }
            if (!ClonePinScreen(camera, out source) || source.x < 0 || source.y < 0 || source.x > Screen.width || source.y > Screen.height)
            { Message("The clone source is not on screen. Turn the camera until it is visible, or Ctrl+click a new spot."); return false; }
            cloneStroke = new CloneStroke { Panel = this, Camera = camera, Offset = source - pointer, Heal = cloneHeal && CloneMainColor ? NewHealSettings() : null, LayerOnly = cloneLayerOnly, RespectAlpha = CloneMainColor && cloneRespectAlpha };
            if (!BindCloneLayer(cloneStroke)) { cloneStroke = null; return false; }
            if (PaintAcrossCheckedMeshes && cloneStroke.RespectAlpha && UsesTransparentCloneSource(clonePinSurface,clonePinDocument))
            {
                cloneStroke.DonorSurface = clonePinSurface;
                cloneStroke.DonorDocument = clonePinDocument;
            }
            return true;
        }

        // Aligned: the pin moves with the stroke, so the next stroke continues where this one stopped.
        private void EndCloneModelStroke(Camera camera, Vector2 pointer)
        {
            var clone = cloneStroke;
            if (!cloneAligned || clone == null || clone.Canvas || !camera) return;
            TexturePaintSurface.Hit hit;
            var keep = multiHitSurface;
            Vector2 next = pointer + clone.Offset;
            try
            {
                if (PaintRaycast(camera, next, out hit))
                {
                    var owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
                    if (clone.AcceptsDonor(owner, ModelCloneDocument(owner)))
                    { SetCloneSourceOnModel(hit, owner, false); return; }
                }
                Vector3 anchor;
                if ((clone.DonorSurface != null || clone.LayerOnly) && ClonePinWorld(out anchor))
                {
                    // Keep alignment even when the source ends over empty space or the
                    // jacket beside the donor. The next drag can travel back onto it.
                    float depth = camera.WorldToScreenPoint(anchor + cloneAlignedWorldOffset).z;
                    cloneAlignedWorldOffset = camera.ScreenToWorldPoint(new Vector3(next.x, Screen.height-next.y, depth)) - anchor;
                }
            }
            finally { multiHitSurface = keep; }
        }

        private bool BeginCloneCanvasStroke(Vector2 uv)
        {
            if (!clonePinInTexture || clonePinDocument != document)
            { Message("Ctrl+click the spot to copy from in 2D view (or on this texture on the model) first."); return false; }
            Vector2 pointer = CloneCanvasTexel(uv);
            if (cloneAligned && cloneCanvasMoved && cloneStroke != null && cloneStroke.Canvas && cloneStroke.CanvasDocument == document)
                clonePinTexel = cloneCanvasLastTexel + cloneStroke.TexelOffset;
            cloneStroke = new CloneStroke { Panel = this, Canvas = true, CanvasDocument = document, TexelOffset = clonePinTexel - pointer,
                Heal = cloneHeal && mode == 0 && !mainTransparency ? NewHealSettings() : null,
                LayerOnly = cloneLayerOnly, RespectAlpha = mode == 0 && !mainTransparency && cloneRespectAlpha, CanvasRepeat = surface != null && surface.Repeat };
            if (!BindCloneLayer(cloneStroke)) { cloneStroke = null; return false; }
            cloneCanvasLastTexel = pointer; cloneCanvasMoved = cloneAligned;
            return true;
        }

        private void NoteCloneCanvasPointer(Vector2 uv)
        {
            if (tool != CloneTool || document == null) return;
            cloneCanvasLastTexel = CloneCanvasTexel(uv);
        }

        // ---- Markers ----

        private void DrawCloneMarker(Camera camera, Vector2 mouse)
        {
            if (tool != CloneTool) return;
            Vector2 at;
            if (gesture && cloneStroke != null && !cloneStroke.Canvas) at = mouse + cloneStroke.Offset;
            else
            {
                bool visible = ClonePinScreen(camera, out at) &&
                    new Rect(0, 0, Screen.width, Screen.height).Contains(at);
                if (hasHover && !makerFraming && !MirrorPositioning && !Event.current.alt)
                    DrawClonePickHint(mouse, new Rect(0, 0, Screen.width, Screen.height), visible);
                if (!visible) return;
            }
            DrawCloneCross(at, new Color(.36f, .66f, 1f, 1f));
        }

        private void DrawCloneCross(Vector2 at, Color color)
        {
            Color shade = new Color(0, 0, 0, .7f);
            Circle(at + Vector2.one, 8, shade, 2); Circle(at, 8, color, 2);
            Line(at + new Vector2(-13, 1), at + new Vector2(-4, 1), shade, 2); Line(at + new Vector2(4, 1), at + new Vector2(13, 1), shade, 2);
            Line(at + new Vector2(-13, 0), at + new Vector2(-4, 0), color, 2); Line(at + new Vector2(4, 0), at + new Vector2(13, 0), color, 2);
            Line(at + new Vector2(0, -13), at + new Vector2(0, -4), color, 2); Line(at + new Vector2(0, 4), at + new Vector2(0, 13), color, 2);
        }

        private Texture2D cloneCanvasCross;

        // The model reticle clips each line against floating windows in screen space.
        // In 2D, draw a single glyph in the canvas's own GUI group and clipping space.
        private void DrawCloneCanvasCross(Vector2 at, Color color)
        {
            const int size = 64;
            if (!cloneCanvasCross)
            {
                cloneCanvasCross = new Texture2D(size, size, TextureFormat.RGBA32, false);
                cloneCanvasCross.name = "Clone source marker";
                cloneCanvasCross.hideFlags = HideFlags.HideAndDontSave;
                cloneCanvasCross.wrapMode = TextureWrapMode.Clamp;
                cloneCanvasCross.filterMode = FilterMode.Bilinear;
                var pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs((x + .5f) * .5f - 16f), dy = Mathf.Abs((y + .5f) * .5f - 16f);
                    float ring = Mathf.Abs(Mathf.Sqrt(dx * dx + dy * dy) - 8f);
                    float along = Mathf.Max(dx, dy);
                    float arm = Mathf.Max(Mathf.Min(dx, dy), Mathf.Max(4f - along, along - 13f));
                    float distance = Mathf.Min(ring, arm);
                    float ink = Mathf.Clamp01((1.2f - distance) * 2f);
                    float outline = Mathf.Clamp01((2f - distance) * 2f);
                    pixels[y * size + x] = new Color(ink, ink, ink, Mathf.Lerp(.75f * outline, 1f, ink));
                }
                cloneCanvasCross.SetPixels32(pixels);
                cloneCanvasCross.Apply(false, true);
            }
            Color prior = GUI.color;
            try
            {
                GUI.color = color;
                GUI.DrawTexture(new Rect(at.x - 16f, at.y - 16f, 32f, 32f), cloneCanvasCross);
            }
            finally { GUI.color = prior; }
        }

        private void DrawClonePickHint(Vector2 mouse, Rect bounds, bool hasSource, bool onCanvas = false)
        {
            bool picking = WantsCloneSource(Event.current.control);
            if (!picking && hasSource) return;
            if (picking)
            {
                Color pickColor = new Color(.45f, .80f, 1f, 1f);
                if (onCanvas) DrawCloneCanvasCross(mouse, pickColor);
                else DrawCloneCross(mouse, pickColor);
            }
            string hint = picking ? "Click to set source" : "Pick source… or Ctrl + click";
            float w = Mathf.Min(bounds.width, GUI.skin.box.CalcSize(new GUIContent(hint)).x + 12f);
            GUI.Box(new Rect(Mathf.Clamp(mouse.x + 16, bounds.x, bounds.xMax - w),
                Mathf.Clamp(mouse.y + 18, bounds.y, Mathf.Max(bounds.y, bounds.yMax - 24f)), w, 24), hint);
        }

        private void DrawCloneCanvasMarker(Rect viewport, Rect image)
        {
            if (tool != CloneTool || Event.current.type != EventType.Repaint || document == null) return;
            bool hasSource = clonePinInTexture && clonePinDocument == document;
            Vector2 mouse = Event.current.mousePosition;
            bool showHint = !canvasStroke && !gesture && !Busy && active && enabled && CanEditTarget && !TargetHidden &&
                !makerFraming && !picker.IsOpen && textureGeometryReady && !Event.current.alt && GUIUtility.hotControl == 0 &&
                viewport.Contains(mouse) && image.Contains(mouse) && (WantsCloneSource(Event.current.control) || !hasSource);
            if (!hasSource && !showHint) return;
            GUI.BeginGroup(viewport);
            try
            {
                if (hasSource)
                {
                    Vector2 texel = clonePinTexel;
                    bool followStroke = cloneStroke != null && cloneStroke.Canvas && cloneStroke.CanvasDocument == document &&
                        (canvasStroke || (cloneAligned && cloneCanvasMoved));
                    if (followStroke) texel = cloneCanvasLastTexel + cloneStroke.TexelOffset;
                    float u = (texel.x + .5f) / document.Width, v = (texel.y + .5f) / document.Height;
                    bool repeat = followStroke ? cloneStroke.CanvasRepeat : clonePinOnModel && clonePinSurface != null && clonePinSurface.Repeat;
                    if (repeat) { u = Mathf.Repeat(u, 1f); v = Mathf.Repeat(v, 1f); }
                    if (u >= 0 && u <= 1 && v >= 0 && v <= 1)
                    {
                        Vector2 at = new Vector2(image.x + u * image.width, image.yMax - v * image.height);
                        DrawCloneCanvasCross(at - viewport.position, new Color(.36f, .66f, 1f, 1f));
                    }
                }
                if (showHint) DrawClonePickHint(mouse - viewport.position, new Rect(0, 0, viewport.width, viewport.height), hasSource, true);
            }
            finally { GUI.EndGroup(); }
        }

        // ---- Options (in the Paint tools window, in place of the paint color) ----

        private static readonly GUIContent[] CloneSourceContent = {
            new GUIContent("What you see", "Copy the texture as it looks: every visible layer and the texture under them. The copy goes onto the active layer."),
            new GUIContent("Active layer only", "Ctrl+click to pick from the selected layer, including baked paint. You can then select a different layer to paint onto. Empty areas of the source layer leave the destination alone.")
        };

        private void DrawCloneOptions(UiTheme theme)
        {
            theme.PrepareProjectStyles();
            bool modelSource = HasModelCloneSource();
            bool canvasSource = clonePinInTexture && clonePinDocument == document && document != null;
            bool ready = modelSource || canvasSource;
            string title = pickingCloneSource ? "Click the spot to copy" :
                ready ? (modelSource ? "Source set on model" : "Source set in 2D") : "Choose a clone source";
            if (ready && cloneLayerOnly && !pickingCloneSource)
            {
                var sourceLayer = PinnedCloneLayer();
                title = sourceLayer == null ? "Pick a new source layer" : title + " · " + sourceLayer.Name;
            }
            string help = pickingCloneSource ? "Click a spot on the model or in the 2D view." :
                ready ? "Paint where you want the copy. Ctrl + click to move the source." :
                "Pick on the model or in the 2D view. Shortcut: Ctrl + click.";
            GUILayout.BeginVertical(theme.CloneSourceBox);
            GUILayout.BeginHorizontal();
            GUILayout.Label(title, theme.CloneSourceTitle);
            if (GUILayout.Button(new GUIContent(pickingCloneSource ? "Cancel" : ready ? "Pick a new source…" : "Pick source…",
                "Use the next left click to choose the spot to copy. Cancel keeps the previous source."),
                theme.CloneSourceButton, GUILayout.ExpandWidth(false)))
                pickingCloneSource = !pickingCloneSource;
            GUILayout.EndHorizontal();
            GUILayout.Label(help, theme.MeshDetail);
            GUILayout.EndVertical();
            GUILayout.Label(new GUIContent("Copy from", "What the Clone brush copies at its source."), theme.MeshDetail);
            int choice = GUILayout.Toolbar(cloneLayerOnly ? 1 : 0, CloneSourceContent);
            cloneLayerOnly = choice == 1;
            if (CloneMainColor || (mode == 0 && !mainTransparency))
                cloneRespectAlpha = GUILayout.Toggle(cloneRespectAlpha, new GUIContent("Respect source transparency",
                    "Transparent pixels leave the destination alone. In multimesh mode, picking a mesh with transparency copies only that mesh, so the fabric behind a decal stays out of the copy. Turn off to sample all checked meshes and their hidden colors."));
            cloneAligned = GUILayout.Toggle(cloneAligned, new GUIContent("Aligned (the source follows each stroke)",
                "On: the source moves along with your strokes, so lifting the brush and painting again continues the copy where you stopped. Off: every stroke starts copying from the spot you Ctrl+clicked."));
        }
    }
}
