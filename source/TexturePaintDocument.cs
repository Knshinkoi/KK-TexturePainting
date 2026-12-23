using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ClothingFitPreview
{
    internal enum SkinLayerSource : byte { None, Overlay, Underlay }
    internal enum LayerSetting { Opacity, Saturation, Brightness, Contrast, Hue, Blend }

    // Sparse RGBA paint + independent per-channel coverage. Coverage is not
    // texture alpha: erasing RGB must never cut holes in the garment.
    internal sealed class TexturePaintLayer
    {
        internal string Name;
        internal bool Visible = true, Locked;
        // Set at the operation that created the layer; restoring a project is not an import.
        internal bool Imported;
        internal SkinLayerSource SkinSource;
        // A real component of this document's separated skin. Independent copies
        // keep the badge but cannot stand in for a deleted native component.
        internal bool IsNativeSkinLayer;
        internal bool LinearSkinBlend;
        internal bool UsesLinearSkinBlend { get { return LinearSkinBlend && Blend == 0; } }
        internal float Opacity = 1, Saturation = 1;
        // By Claude (0.43.71): Brightness -1..1 (0 unchanged), Contrast 0..2 (1 unchanged).
        internal float Brightness = 0, Contrast = 1;
        internal bool HasAdjustments { get { return Brightness != 0 || Contrast != 1; } }
        // By Claude (0.50.77): Hue shift in degrees (-180..180, 0 unchanged; kept to 0.01 degree so the
        // GPU helper gets the same value), and Lock transparency (painting changes only the color of
        // pixels that already have paint; their coverage stays as it is).
        internal float Hue;
        internal bool LockTransparency;
        // By Claude (0.50.109): IsMask = this layer is the mask of the layer directly under it
        // (TexturePaintLayerMasks.cs); MaskInverted flips it; ClipToBelow = show only where the
        // nearest unclipped layer below shows.
        internal bool IsMask, MaskInverted, ClipToBelow;
        internal bool ShowTint; // Session only: Show mask on model (never saved)
        // By Claude (0.43.95): how the layer mixes with what is under it (TexturePaintDocument.BlendNames).
        internal int Blend;
        // Set when Bake effects creates this layer.
        internal bool Baked;
        internal object PathRepeatOwner; // Session-only identity, including structural Undo/Redo copies.
        internal object CloneIdentity = new object(); // The same logical layer across undo, redo and reordering.
        // Project membership. Standalone layer files can be imported into unrelated projects.
        internal string LinkGroupId;
        internal int LinkGroupNumber;
        internal int ContentPixels = -1;
        internal readonly Dictionary<int, byte[]> Tiles = new Dictionary<int, byte[]>();
        // By Claude (0.37.0): the "Original texture" layer is a full copy of the base
        // at full coverage, always at the bottom. Differs lists the tiles whose
        // pixels no longer match the base; it is rebuilt lazily when unknown.
        internal bool IsOriginal;
        internal HashSet<int> Differs;
        internal TexturePaintLayer(string name) { Name = name; }
        internal TexturePaintLayer EmptyCompanion()
        {
            return new TexturePaintLayer(Name) {
                Visible = Visible, Locked = Locked, Opacity = Opacity, Saturation = Saturation, Hue = Hue,
                LockTransparency = LockTransparency, Brightness = Brightness, Contrast = Contrast,
                IsMask = IsMask, MaskInverted = MaskInverted, ClipToBelow = ClipToBelow,
                Blend = Blend, IsOriginal = IsOriginal, Imported = Imported, Baked = Baked, SkinSource = SkinSource, ContentPixels = 0
            };
        }
        internal TexturePaintLayer Copy()
        {
            var copy = new TexturePaintLayer(Name) { Visible = Visible, Locked = Locked, Imported = Imported, Opacity = Opacity, Saturation = Saturation, Hue = Hue, LockTransparency = LockTransparency, Baked = Baked, Blend = Blend, Brightness = Brightness, Contrast = Contrast, ContentPixels = ContentPixels, IsOriginal = IsOriginal, IsMask = IsMask, MaskInverted = MaskInverted, ClipToBelow = ClipToBelow, ShowTint = ShowTint };
            if (Differs != null) copy.Differs = new HashSet<int>(Differs);
            copy.SkinSource = SkinSource;
            copy.IsNativeSkinLayer = IsNativeSkinLayer;
            copy.LinearSkinBlend = LinearSkinBlend;
            copy.PathRepeatOwner = PathRepeatOwner;
            copy.CloneIdentity = CloneIdentity;
            copy.LinkGroupId = LinkGroupId;
            copy.LinkGroupNumber = LinkGroupNumber;
            foreach (var pair in Tiles) copy.Tiles.Add(pair.Key, pair.Value);
            return copy;
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        internal const int TileSize = 32, TileBytes = TileSize * TileSize * 8;
        internal const int MaxLayers = 16;
        internal const long MaxEditableBytes = 256L * 1024 * 1024;
        internal int Width { get; private set; }
        internal int Height { get; private set; }
        internal byte[] Original { get; private set; }
        // A body/face Main texture whose stored skin artwork has been separated into paint layers.
        // The live material contains the dressed skin and cannot be used to refresh this base.
        internal bool HasSeparatedSkinBase { get; private set; }
        // Tool choices last for this open texture. New custom slots start with RGB.
        internal int CustomPaintChannel;
        internal int CustomNoiseChannel = -1;
        // Bits mark base texels copied by a UV move. Their RGBA is already in Original.
        // On project reopen, only the rest of the base follows the live material.
        internal byte[] UvBaseCoverage;
        internal bool LoadedFromFile { get; private set; }
        internal TexturePaintDocument Companion;
        private bool linkedChild;
        private Change linkedChange;
        internal long PixelBytes { get { return (long)Width * Height * 8 + (Companion == null ? 0 : Companion.PixelBytes); } }
        private void SyncCompanion() { if (Companion != null) { Companion.linkedChild = true; Companion.ActiveLayer = Math.Min(ActiveLayer, Companion.Layers.Count - 1); Companion.MemoryAllowance = MemoryAllowance; } }
        internal byte[] Composite { get; private set; }
        internal readonly List<TexturePaintLayer> Layers = new List<TexturePaintLayer>();
        private int activeLayer;
        private long gpuRevision = 1;
        // A resident GPU copy is valid only while this document revision and
        // document identity remain unchanged. Selection is part of that state:
        // the same pixels in a different active layer have different behavior.
        internal long GpuRevision { get { return gpuRevision; } }
        internal int ActiveLayer
        {
            get { return activeLayer; }
            set { if (activeLayer != value) { activeLayer = value; AdvanceGpuRevision(true); } }
        }
        private void AdvanceGpuRevision() { AdvanceGpuRevision(false); }
        // By Claude (0.50.12): 'regionKnown' = the caller also marked every changed tile (DirtyTile/DirtyAll)
        // or changed no pixels. Any other change makes readers of the change log refresh everything.
        private void AdvanceGpuRevision(bool regionKnown) { unchecked { gpuRevision++; } if (!regionKnown) referenceOpenAll = true; }
        // By Claude (0.50.237): the revisions that only changed layer settings (the layer sliders). The GPU
        // preview of any revision in that run can take the new settings alone instead of every layer's pixels.
        private long settingsOnlyFrom = -1, settingsOnlyTop = -1;
        private void AdvanceLayerSettingsRevision()
        {
            long before = gpuRevision;
            AdvanceGpuRevision(true);
            if (settingsOnlyTop != before) settingsOnlyFrom = before;
            settingsOnlyTop = gpuRevision;
        }
        internal bool OnlyLayerSettingsChangedSince(long revision)
        {
            return settingsOnlyTop == gpuRevision && revision != gpuRevision && revision >= settingsOnlyFrom && revision < gpuRevision;
        }
        internal GpuLayerInfo GpuLayerInfoOf(TexturePaintLayer layer)
        {
            return new GpuLayerInfo { Opacity = layer.Opacity, Saturation = layer.Saturation, Reserved1 = PackAdjustments(layer.Brightness, layer.Contrast), Visible = GpuVisibleBits(layer) };
        }
        internal GpuLayerInfo[] GpuLayerSettings()
        {
            var result = new GpuLayerInfo[Layers.Count];
            for (int i = 0; i < result.Length; i++) result[i] = GpuLayerInfoOf(Layers[i]);
            return result;
        }

        // By Claude (0.50.12): where the picture changed, for readers other than the painter (the live view
        // of other meshes sharing this texture). The painter owns the dirty tiles; this log is separate, so
        // several readers can each ask "what changed since my last look" without taking marks from anyone.
        private struct ReferenceMark { internal long Sequence; internal bool All; internal int X0, Y0, X1, Y1; }
        private readonly List<ReferenceMark> referenceMarks = new List<ReferenceMark>();
        private long referenceSequence;
        private bool referenceOpenAll = true;
        private int referenceX0 = int.MaxValue, referenceY0 = int.MaxValue, referenceX1, referenceY1;
        private void NoteReferenceArea(int x0, int y0, int x1, int y1)
        {
            if (x0 < referenceX0) referenceX0 = x0; if (y0 < referenceY0) referenceY0 = y0;
            if (x1 > referenceX1) referenceX1 = x1; if (y1 > referenceY1) referenceY1 = y1;
        }
        // The area changed after 'since' (a value this returned before; -1 = never looked). False means
        // everything must be read again. 'now' is the value to pass next time.
        internal bool ReferenceChangeSince(long since, out int x0, out int y0, out int x1, out int y1, out long now)
        {
            if (referenceOpenAll || referenceX1 > referenceX0)
            {
                referenceSequence++;
                referenceMarks.Add(new ReferenceMark { Sequence = referenceSequence, All = referenceOpenAll, X0 = referenceX0, Y0 = referenceY0, X1 = referenceX1, Y1 = referenceY1 });
                if (referenceMarks.Count > 64) referenceMarks.RemoveAt(0);
                referenceOpenAll = false; referenceX0 = referenceY0 = int.MaxValue; referenceX1 = referenceY1 = 0;
            }
            now = referenceSequence; x0 = y0 = int.MaxValue; x1 = y1 = 0;
            if (since < 0 || (referenceMarks.Count > 0 && referenceMarks[0].Sequence > since + 1)) { x0 = y0 = 0; x1 = Width; y1 = Height; return false; }
            foreach (var mark in referenceMarks)
            {
                if (mark.Sequence <= since) continue;
                if (mark.All) { x0 = y0 = 0; x1 = Width; y1 = Height; return false; }
                if (mark.X0 < x0) x0 = mark.X0; if (mark.Y0 < y0) y0 = mark.Y0; if (mark.X1 > x1) x1 = mark.X1; if (mark.Y1 > y1) y1 = mark.Y1;
            }
            if (x1 <= x0 || y1 <= y0) { x0 = y0 = x1 = y1 = 0; }
            return true;
        }
        internal string Identity, Property;
        internal bool MirrorX,MirrorY,TrueMirror=true;
        internal bool UvMirrorX=true,UvMirrorY;internal float UvMirrorU=.5f,UvMirrorV=.5f; internal float MirrorU=.5f,MirrorV=.5f;
        internal bool Modified;
        internal Func<long,bool> MemoryAllowance;
        internal int DirtyX0, DirtyY0, DirtyX1, DirtyY1;
        private int columns;
        private readonly HashSet<int> dirtyTiles = new HashSet<int>();
        private bool allDirty;
        private readonly byte[][] composeTiles = new byte[MaxLayers][];
        private readonly float[] composeOpacity = new float[MaxLayers], composeSaturation = new float[MaxLayers];
        private readonly float[] composeBrightness = new float[MaxLayers], composeContrast = new float[MaxLayers]; // By Claude (0.43.71)
        private readonly float[] composeHue = new float[MaxLayers]; // By Claude (0.50.77)
        private readonly int[] composeBlend = new int[MaxLayers]; // By Claude (0.43.95)
        // By Claude (0.50.12): per layer slot in a compose: 0 = neutral (bytes as they are), 1 = brightness and
        // contrast only (lookup table, the same formula), 2 = with saturation (the full Adjust).
        private readonly int[] composeKind = new int[MaxLayers];
        private readonly float[][] composeTable = new float[MaxLayers][];
        private readonly float[][] layerTables = new float[MaxLayers][];
        private readonly float[] layerTableBrightness = new float[MaxLayers], layerTableContrast = new float[MaxLayers];
        private float[] LayerTable(int index, float brightness, float contrast)
        {
            float[] table = layerTables[index];
            if (table != null && layerTableBrightness[index] == brightness && layerTableContrast[index] == contrast) return table;
            if (table == null) layerTables[index] = table = new float[256];
            var probe = new byte[3];
            for (int v = 0; v < 256; v++)
            {
                probe[0] = probe[1] = probe[2] = (byte)v; float r, g, b;
                Adjust(probe, 0, 1f, brightness, contrast, out r, out g, out b);
                table[v] = r;
            }
            layerTableBrightness[index] = brightness; layerTableContrast[index] = contrast;
            return table;
        }
        private readonly LinkedList<Change> undo = new LinkedList<Change>();
        private readonly LinkedList<Change> redo = new LinkedList<Change>();
        private Change stroke, opacityChange;
        private readonly Dictionary<int, float[]> strokeAmounts = new Dictionary<int, float[]>();
        // By Claude (0.43.34): normal-map strokes keep each texel's highest bump
        // so far. A lower bump from a later dab no longer overwrites a higher one,
        // which made a stroke's relief depend on the drawing direction.
        private readonly Dictionary<int, float[]> strokeHeights = new Dictionary<int, float[]>();
        private int strokeTileKey = -1;
        private byte[] strokeTile;
        private byte[] strokeTileBefore;
        private float[] strokeTileAmounts;
        private bool strokeTileStateReady, strokeTileRecorded;
        private long historyBytes;
        private long estimatedBytes;
        private bool estimateDirty=true;
        internal const int MaxHistorySteps = 10;
        private const long HistoryBudget = 96L * 1024 * 1024;
        internal bool InStroke { get { return stroke != null; } }
        internal bool HasPendingOpacity { get { return opacityChange != null; } }
        internal bool CanUndo { get { return undo.Count != 0; } }
        internal bool CanRedo { get { return redo.Count != 0; } }
        internal object UndoToken { get { return undo.Last == null ? null : undo.Last.Value.Token; } }
        internal object RedoToken { get { return redo.Last == null ? null : redo.Last.Value.Token; } }
        internal bool KeepsHistoryToken(object token, bool forward)
        {
            foreach (var step in forward ? redo : undo)
                if (step.Token == token) return true;
            return false;
        }
        internal bool HasDirty { get { return DirtyX1 > DirtyX0 && DirtyY1 > DirtyY0; } }
        internal TexturePaintLayer Active { get { return Layers[ActiveLayer]; } }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct GpuLayerInfo
        {
            internal float Opacity;
            internal uint Visible; internal float Saturation; internal uint Reserved1; // By Claude (0.43.71): Reserved1 = brightness and contrast (PackAdjustments)
        }
        internal sealed class GpuSnapshot
        {
            internal int Width, Height, ActiveLayer;
            internal long Revision;
            // Original is borrowed until the native enqueue call has copied it.
            // The sparse tile/index buffers are private copies; native work must
            // never retain a managed pointer after that enqueue call returns.
            internal byte[] Original, TileBytes;
            internal int[] TileIndices;
            internal GpuLayerInfo[] Layers;
        }
        internal GpuSnapshot CreateGpuSnapshot()
        {
            if (!TexturePaintGpuNative.SupportsLinearSkinBlend && Layers.Exists(layer => layer.Visible && layer.UsesLinearSkinBlend))
                throw new NotSupportedException("The installed GPU helper predates linear skin blending. This texture uses CPU painting.");
            if (HasMasksOrClips && !TexturePaintGpuNative.SupportsLayerMasks) // By Claude (0.50.109)
                throw new InvalidOperationException("Layer masks and Clip to layer below need the TexturePaintingGpu.dll that came with this version. Install both files together, or switch the painting engine to CPU.");
            int tileCount = columns * ((Height + TileSize - 1) / TileSize);
            int count = 0;
            foreach (TexturePaintLayer layer in Layers) count = checked(count + layer.Tiles.Count);
            long extra = (long)count * TileBytes + (long)Layers.Count * tileCount * sizeof(int) + Layers.Count * 16L;
            if (extra > int.MaxValue || (MemoryAllowance != null && !MemoryAllowance(extra)))
                throw new InvalidOperationException("The painting memory limit is reached. Save and close another texture edit before preparing GPU painting.");
            var snapshot = new GpuSnapshot
            {
                Width = Width, Height = Height, Revision = GpuRevision,
                ActiveLayer = stroke == null ? ActiveLayer : stroke.Layer, Original = Original,
                Layers = new GpuLayerInfo[Layers.Count],
                TileIndices = new int[checked(Layers.Count * tileCount)],
                TileBytes = new byte[checked(count * TileBytes)]
            };
            for (int i = 0; i < snapshot.TileIndices.Length; i++) snapshot.TileIndices[i] = -1;
            int next = 0;
            for (int index = 0; index < Layers.Count; index++)
            {
                TexturePaintLayer layer = Layers[index];
                snapshot.Layers[index] = GpuLayerInfoOf(layer); // By Claude (0.43.15): hidden while transformed; 0.50.109: masks and clipping (GpuVisibleBits)
                foreach (var tile in layer.Tiles)
                {
                    if (tile.Key < 0 || tile.Key >= tileCount || tile.Value == null || tile.Value.Length != TileBytes)
                        throw new InvalidOperationException("This painting layer contains an invalid tile. GPU painting was not started.");
                    snapshot.TileIndices[index * tileCount + tile.Key] = next;
                    Buffer.BlockCopy(tile.Value, 0, snapshot.TileBytes, next * TileBytes, TileBytes);
                    next++;
                }
            }
            return snapshot;
        }

        // Import only after native work has finished. This is still the same
        // ordinary CPU stroke: EndStroke creates its Undo action, and CancelStroke
        // restores both primary and linked textures if either import fails.
        // Validation and large buffer allocations precede mutation. A rejected
        // batch therefore leaves the current layer unchanged; a caller also
        // cancels the ordinary stroke if any later bookkeeping allocation fails.
        internal int ImportGpuTiles(int[] keys, byte[] pixels, long expectedRevision = -1)
        {
            if (stroke == null) throw new InvalidOperationException("GPU paint has no active stroke to receive its result.");
            if (expectedRevision >= 0 && expectedRevision != GpuRevision)
                throw new InvalidOperationException("The painting layer changed while GPU paint was running. The current stroke was not imported.");
            if (keys == null || pixels == null || pixels.LongLength != (long)keys.Length * TileBytes)
                throw new ArgumentException("GPU painting returned an invalid tile buffer.");
            TexturePaintLayer layer = Layers[stroke.Layer];
            if (layer.Locked || !layer.Visible) throw new InvalidOperationException("Choose an unlocked, visible layer before importing GPU paint.");
            int tileCount = columns * ((Height + TileSize - 1) / TileSize);
            var seen = new HashSet<int>();
            var changed = new List<int>();
            int newTiles = 0;
            for (int entry = 0; entry < keys.Length; entry++)
            {
                int key = keys[entry];
                if (key < 0 || key >= tileCount || !seen.Add(key)) throw new ArgumentException("GPU painting returned an invalid or duplicate tile.");
                byte[] old; layer.Tiles.TryGetValue(key, out old);
                int x0, y0, x1, y1; GetTileBounds(key, out x0, out y0, out x1, out y1);
                bool differs = false;
                for (int y = 0; y < y1-y0 && !differs; y++)
                    for (int x = 0; x < (x1-x0)*8; x++)
                    {
                        int at = y*TileSize*8+x;
                        if (pixels[entry*TileBytes+at] != (old == null ? 0 : old[at])) { differs = true; break; }
                    }
                if (!differs) continue;
                changed.Add(entry); if (old == null) newTiles++;
            }
            if (changed.Count == 0) return 0;
            if (LayerBytes(Layers) + (long)newTiles * TileBytes > MaxEditableBytes)
                throw new InvalidOperationException("The editable layer limit is reached. Export or remove a layer before adding more paint.");
            if (MemoryAllowance != null && !MemoryAllowance((long)changed.Count * TileBytes))
                throw new InvalidOperationException("The painting memory limit is reached. Save and close another texture edit before importing GPU paint.");
            var replacements = new byte[changed.Count][];
            for (int i = 0; i < changed.Count; i++)
            {
                int entry = changed[i], key = keys[entry];
                byte[] old; layer.Tiles.TryGetValue(key, out old);
                byte[] replacement = old == null ? new byte[TileBytes] : (byte[])old.Clone();
                int x0, y0, x1, y1; GetTileBounds(key, out x0, out y0, out x1, out y1);
                // Border tiles can be partial for non-square/non-power-of-two
                // images. Their unused bytes are never editable paint.
                for (int y = 0; y < y1-y0; y++)
                    Buffer.BlockCopy(pixels, entry*TileBytes+y*TileSize*8, replacement, y*TileSize*8, (x1-x0)*8);
                replacements[i] = replacement;
            }
            EnsureContentCount(layer);
            for (int i = 0; i < changed.Count; i++)
            {
                int key = keys[changed[i]]; byte[] old; layer.Tiles.TryGetValue(key, out old);
                if (!stroke.Before.ContainsKey(key)) stroke.Before.Add(key, old);
                byte[] replacement = replacements[i];
                for (int at = 0; at < TileBytes; at += 8)
                {
                    bool had = HasCoverage(old, at), has = HasCoverage(replacement, at);
                    if (had != has) layer.ContentPixels += has ? 1 : -1;
                }
                layer.Tiles[key] = replacement; DirtyTile(key);
            }
            ClearStrokeTile(); estimateDirty = true; AdvanceGpuRevision(true);
            return changed.Count;
        }
        // Count unique retained arrays, not every reference in an Undo snapshot.
        // This cache is updated incrementally while brushing; a full recount is
        // needed only after a completed history/layer operation.
        internal long EstimatedBytes
        {
            get
            {
                if(!estimateDirty)return estimatedBytes + (Companion == null ? 0 : Companion.EstimatedBytes);
                var arrays=new HashSet<byte[]>();arrays.Add(Original);arrays.Add(Composite);if(NormalBefore!=null)arrays.Add(NormalBefore);if(normalBeforeSpare!=null)arrays.Add(normalBeforeSpare);if(ColorSelectionMask!=null)arrays.Add(ColorSelectionMask);
                AddLayerArrays(arrays,Layers);
                if (roomBackup != null) arrays.Add(roomBackup.Data);
                if (UvBaseCoverage != null) arrays.Add(UvBaseCoverage);
                foreach(Change change in undo)AddChangeArrays(arrays,change);
                foreach(Change change in redo)AddChangeArrays(arrays,change);
                AddChangeArrays(arrays,stroke);AddChangeArrays(arrays,opacityChange);
                long total=(long)(strokeAmounts.Count+strokeHeights.Count)*TileSize*TileSize*4;
                if (skinGutterFlags != null) total += (long)skinGutterFlags.Count * TileSize * TileSize;
                foreach(byte[] bytes in arrays)total+=bytes.LongLength;
                estimatedBytes=total;estimateDirty=false;return total + (Companion == null ? 0 : Companion.EstimatedBytes);
            }
        }
        private static void AddLayerArrays(HashSet<byte[]> arrays,List<TexturePaintLayer> layers)
        {if(layers!=null)foreach(TexturePaintLayer layer in layers)foreach(byte[] bytes in layer.Tiles.Values)arrays.Add(bytes);}
        private static void AddChangeArrays(HashSet<byte[]> arrays,Change change)
        {
            if(change==null)return;
            if(change.OldResolution!=null && change.OldResolution.Backup!=null)arrays.Add(change.OldResolution.Backup.Data);
            if(change.NewResolution!=null && change.NewResolution.Backup!=null)arrays.Add(change.NewResolution.Backup.Data);
            if(change.OldResolution!=null){arrays.Add(change.OldResolution.Original);if(change.OldResolution.Selection!=null)arrays.Add(change.OldResolution.Selection);}
            if(change.NewResolution!=null){arrays.Add(change.NewResolution.Original);if(change.NewResolution.Selection!=null)arrays.Add(change.NewResolution.Selection);}
            if(change.OldResolution!=null && change.OldResolution.UvBaseCoverage!=null)arrays.Add(change.OldResolution.UvBaseCoverage);
            if(change.NewResolution!=null && change.NewResolution.UvBaseCoverage!=null)arrays.Add(change.NewResolution.UvBaseCoverage);
            foreach(byte[] bytes in change.Before.Values)if(bytes!=null)arrays.Add(bytes);
            foreach(byte[] bytes in change.After.Values)if(bytes!=null)arrays.Add(bytes);
            AddLayerArrays(arrays,change.OldLayers);AddLayerArrays(arrays,change.NewLayers);AddChangeArrays(arrays,change.Linked);
            if(change.Selection!=null)AddSelectionArrays(arrays,change.Selection);
            var companion=change.AddedCompanion ?? change.RemovedCompanion;
            if(companion!=null)
            {
                arrays.Add(companion.Original);arrays.Add(companion.Composite);
                if(companion.UvBaseCoverage!=null)arrays.Add(companion.UvBaseCoverage);
                AddLayerArrays(arrays,companion.Layers);
            }
        }

        internal sealed class HistoryLine
        {
            internal object Token;
            internal string Text;
        }

        internal void ReadHistory(bool forward, List<HistoryLine> lines)
        {
            for (var node = (forward ? redo : undo).Last; node != null; node = node.Previous)
                lines.Add(new HistoryLine { Token = node.Value.Token, Text = DescribeChange(node.Value) });
        }

        internal string DescribeHistoryToken(object token, bool forward)
        {
            foreach (var step in forward ? redo : undo)
                if (ReferenceEquals(step.Token, token)) return DescribeChange(step);
            return null;
        }

        private static string DescribeChange(Change step)
        {
            if (step.ActionName != null) return step.ActionName;
            if (step.Selection != null) return "Change selection";
            if (step.NewResolution != null) return "Resize texture to " + step.NewResolution.Width + " Ã— " + step.NewResolution.Height;
            if (step.AddedCompanion != null) return "Link companion texture";
            if (step.OldLayers == null) return "Edit pixels on layer " + (step.Layer + 1);
            var before = step.OldLayers;
            var after = step.NewLayers;
            if (after.Count > before.Count)
            {
                int added = after.Count - before.Count;
                if (added > 1) return "Add " + added + " layers";
                if (step.NewActive < 0 || step.NewActive >= after.Count) return "Add layer";
                var layer = after[step.NewActive];
                return (layer.Baked ? "Bake " : "Add layer Â· ") + layer.Name;
            }
            if (after.Count < before.Count) return "Remove or combine layers";
            for (int i = 0; i < after.Count; i++)
            {
                if (before[i].Name != after[i].Name) return "Rename or reorder layers";
                if (before[i].Visible != after[i].Visible) return (after[i].Visible ? "Show " : "Hide ") + after[i].Name;
                if (before[i].Locked != after[i].Locked) return (after[i].Locked ? "Lock " : "Unlock ") + after[i].Name;
                if (before[i].LockTransparency != after[i].LockTransparency) return (after[i].LockTransparency ? "Lock transparency Â· " : "Unlock transparency Â· ") + after[i].Name;
                if (before[i].Opacity != after[i].Opacity || before[i].Blend != after[i].Blend ||
                    before[i].Saturation != after[i].Saturation || before[i].Hue != after[i].Hue || before[i].Brightness != after[i].Brightness ||
                    before[i].Contrast != after[i].Contrast) return "Adjust layer Â· " + after[i].Name;
            }
            return "Edit layer";
        }

        private sealed class Change
        {
            // A group can remember this step without retaining tile snapshots after eviction.
            internal readonly object Token = new object();
            internal string ActionName;
            internal ResolutionState OldResolution, NewResolution;
            internal int Layer;
            internal Change Linked;
            internal TexturePaintDocument AddedCompanion, RemovedCompanion;
            internal readonly Dictionary<int, byte[]> Before = new Dictionary<int, byte[]>();
            internal readonly Dictionary<int, byte[]> After = new Dictionary<int, byte[]>();
            internal List<TexturePaintLayer> OldLayers, NewLayers;
            internal int OldActive, NewActive;
            internal long Bytes;
            internal bool Appearance = true;
            internal SelectionStep Selection; // By Claude (0.43.34): a selection-only step
        }

        internal TexturePaintDocument(int width, int height, byte[] original, string identity, string property, bool takeOwnership = false)
        {
            if (width < 1 || height < 1 || width > 4096 || height > 4096 || original == null || original.Length != checked(width * height * 4))
                throw new ArgumentException("Texture dimensions or pixels are invalid (maximum 4096).");
            Width = width; Height = height; columns = (width + TileSize - 1) / TileSize;
            // Only callers owning a private readback buffer may transfer it. A fresh
            // working image shares the immutable base until a pixel actually differs.
            Original = takeOwnership ? original : (byte[])original.Clone(); Composite = Original;
            Identity = identity; Property = property; Layers.Add(new TexturePaintLayer("Layer 1"));
            DirtyAll();
        }

        // A linked texture may first be enabled after main-only edits already
        // have Undo history. Its attachment must be undone before those older
        // actions: they have no linked payload and cannot resize its layer stack.
        internal void AttachCompanion(TexturePaintDocument companion)
        {
            if (companion != null && Object.ReferenceEquals(Companion, companion)) return;
            if (companion == null || Companion != null || Object.ReferenceEquals(companion, this) ||
                Property != "_MainTex" || companion.Property != "_overtex1" || companion.Identity != Identity ||
                companion.Companion != null || companion.Layers.Count != Layers.Count ||
                Layers.Count < 1 || Layers.Count > MaxLayers)
                throw new InvalidOperationException("The linked overtex1 layers do not match the main texture. Your current edits were kept.");
            if (InStroke || companion.InStroke || companion.opacityChange != null || companion.linkedChange != null ||
                companion.undo.Count != 0 || companion.redo.Count != 0)
                throw new InvalidOperationException("Finish the current edits before linking overtex1.");
            for (int index = 0; index < Layers.Count; index++)
            {
                TexturePaintLayer main = Layers[index], linked = companion.Layers[index];
                if (main == null || linked == null || main.Name != linked.Name || main.Visible != linked.Visible ||
                    main.Locked != linked.Locked || main.Opacity != linked.Opacity || main.Saturation != linked.Saturation || main.Hue != linked.Hue || main.LockTransparency != linked.LockTransparency || main.Brightness != linked.Brightness || main.Contrast != linked.Contrast)
                    throw new InvalidOperationException("The linked overtex1 layer settings do not match. Your current edits were kept.");
            }

            bool needsHistory = undo.Count != 0 || redo.Count != 0 || opacityChange != null;
            long extra = companion.EstimatedBytes + (needsHistory ? Layers.Count * 4096L : 0);
            if (MemoryAllowance != null && !MemoryAllowance(extra))
                throw new InvalidOperationException("The painting memory limit is reached. Save and close another texture edit before linking overtex1.");
            Change change = null; LinkedListNode<Change> node = null;
            if (needsHistory)
            {
                // Structural snapshots keep this action separate from pixel
                // changes, including when the selected layer has no paint.
                change = new Change { AddedCompanion = companion, OldLayers = CopyLayers(), NewLayers = CopyLayers(),
                    OldActive = ActiveLayer, NewActive = ActiveLayer, Appearance = false };
                change.Bytes = LayerBytes(change.OldLayers) + LayerBytes(change.NewLayers) + companion.EstimatedBytes + 4096;
                node = new LinkedListNode<Change>(change);
            }
            // Finish an opacity drag while the document is still main-only.
            // Its Undo entry must precede the attachment, never acquire a child.
            CommitOpacity();
            Companion = companion; SyncCompanion(); estimateDirty = true; AdvanceGpuRevision();
            if (change != null) { Push(change, node); Modified = true; }
            // Initial target preparation is not a user edit: it has no history
            // to separate and must not create an empty Undo or unsaved warning.
        }

        // Coverage describes a real edit, including a black value or transparent
        // paint. Visibility and layer opacity deliberately do not affect this label.
        internal bool HasLayerPaint
        {
            get
            {
                return HasOwnLayerPaint || (Companion != null && Companion.HasOwnLayerPaint);
            }
        }
        internal bool LayerHasContent(int index)
        {
            if (index < 0 || index >= Layers.Count) return false;
            return OwnLayerContent(Layers[index]) || (Companion != null && Companion.LayerHasContent(index));
        }
        internal bool HasOwnLayerPaint
        {
            get
            {
                if (UvBaseCoverage != null) return true;
                foreach(var layer in Layers)if(OwnLayerContent(layer))return true;
                return false;
            }
        }
        // An untouched Original texture layer reproduces the base exactly: it is not paint.
        private bool OwnLayerContent(TexturePaintLayer layer)
        {
            if (layer.IsOriginal) return layer.Saturation!=1 || layer.Hue!=0 || layer.HasAdjustments || OriginalDiffs(layer).Count != 0;
            EnsureContentCount(layer); return layer.ContentPixels != 0;
        }
        private static bool HasCoverage(byte[] tile, int at)
        { return tile != null && (tile[at+4] != 0 || tile[at+5] != 0 || tile[at+6] != 0 || tile[at+7] != 0); }
        private static void EnsureContentCount(TexturePaintLayer layer)
        {
            if (layer.ContentPixels >= 0) return;
            int count=0;
            foreach(byte[] tile in layer.Tiles.Values)
                for(int at=0;at<tile.Length;at+=8)if(HasCoverage(tile,at))count++;
            layer.ContentPixels=count;
        }
        internal void BeginStroke() { BeginNamedStroke(null); }

        internal void BeginNamedStroke(string actionName)
        {
            CommitOpacity(); if (stroke != null) return;
            if (Active.Locked || !Active.Visible) throw new InvalidOperationException("Choose an unlocked, visible layer before painting.");
            SyncCompanion(); if (Companion != null) Companion.BeginNamedStroke(actionName);
            if(IsNormalMap)
            {
                // By Claude (0.43.19): reuse the previous stroke's copy instead of
                // making a new full-size one (up to 64 MB) on every click.
                RecomposeRegion(0,0,Width,Height);
                byte[] spare=normalBeforeSpare;normalBeforeSpare=null;
                if(spare!=null&&spare.Length==Composite.Length){Buffer.BlockCopy(Composite,0,spare,0,spare.Length);NormalBefore=spare;}
                else{CheckOperationMemory((long)Width*Height*4);NormalBefore=(byte[])Composite.Clone();}
                estimateDirty=true;
            }
            stroke = new Change { Layer = ActiveLayer, ActionName = actionName }; strokeAmounts.Clear(); strokeHeights.Clear(); ClearStrokeTile();
        }
        internal void EndStroke()
        {
            CommitOpacity(); if (stroke == null) return;
            ApplySkinStrokeSeams();
            if (Companion != null) Companion.EndStroke();
            ClearSkinStrokeSeams();
            Change done = stroke; stroke = null; CanvasStrokeMask = null; KeepNormalSpare(); strokeAmounts.Clear(); strokeHeights.Clear(); ClearStrokeTile(); estimateDirty=true;
            if (done.Before.Count == 0 && (Companion == null || Companion.linkedChange == null)) return;
            foreach (var pair in done.Before)
            {
                byte[] tile; Layers[done.Layer].Tiles.TryGetValue(pair.Key, out tile);
                done.After[pair.Key] = tile;
                done.Bytes += (pair.Value == null ? 0 : pair.Value.Length) + (tile == null ? 0 : tile.Length);
            }
            NoteOriginalTiles(Layers[done.Layer], done.Before.Keys);
            Push(done); Modified = true;
        }
        internal void CancelStroke(bool recompose = true)
        {
            if (stroke == null) return;
            if (Companion != null) Companion.CancelStroke(recompose);
            ClearSkinStrokeSeams();
            ApplyTiles(stroke.Before, stroke.Layer); stroke = null; CanvasStrokeMask = null; KeepNormalSpare(); strokeAmounts.Clear(); strokeHeights.Clear(); ClearStrokeTile(); estimateDirty=true;
            // The in-game cancel button leaves display rebuilding to the
            // existing time-budgeted upload queue instead of blocking a frame.
            if (recompose) RecomposeDirty();
        }

        internal bool CanErasePixel(int x, int y, int channels)
        {
            if (stroke == null || x < 0 || y < 0 || x >= Width || y >= Height) return false;
            byte[] tile;
            if (!ReadStrokeTile(Layers[stroke.Layer], y / TileSize * columns + x / TileSize, out tile)) return false;
            int local = (y % TileSize * TileSize + x % TileSize) * 8 + 4;
            return ((channels & 1) != 0 && tile[local] != 0) || ((channels & 2) != 0 && tile[local+1] != 0)
                || ((channels & 4) != 0 && tile[local+2] != 0) || ((channels & 8) != 0 && tile[local+3] != 0);
        }
        private void ClearStrokeTile()
        { strokeTileKey=-1;strokeTile=strokeTileBefore=null;strokeTileAmounts=null;strokeTileStateReady=false; }
        private bool ReadStrokeTile(TexturePaintLayer layer,int key,out byte[] tile)
        {
            if(strokeTileKey!=key){layer.Tiles.TryGetValue(key,out strokeTile);strokeTileKey=key;strokeTileStateReady=false;}
            tile=strokeTile;return tile!=null;
        }
        private void PrepareStrokeTileState(int key)
        {
            if(strokeTileStateReady)return;
            strokeTileRecorded=stroke.Before.TryGetValue(key,out strokeTileBefore);
            strokeAmounts.TryGetValue(key,out strokeTileAmounts);strokeTileStateReady=true;
        }

        // For every stroke use the pre-stroke tile and a capped accumulation.
        // Repeated brush stamps cannot exceed the user's stroke opacity.
        internal void PaintPixel(int x, int y, byte r, byte g, byte b, byte a, int channels, float amount, float opacity, bool erase, float bumpHeight = -1)
        {
            PaintPixelWithCoverage(x, y, r, g, b, a, channels, amount, opacity, erase, bumpHeight, 1f);
        }

        internal void PaintPixelWithCoverage(int x, int y, byte r, byte g, byte b, byte a, int channels, float amount, float opacity, bool erase, float bumpHeight, float coverageLimit)
        {
            if (stroke == null || x < 0 || y < 0 || x >= Width || y >= Height || amount <= 0 || opacity <= 0 || (channels & 15) == 0 || float.IsNaN(amount) || float.IsNaN(opacity)) return;
            if (!ColorAllowsPixel(x,y)) return;
            TexturePaintLayer layer = Layers[stroke.Layer];
            if (layer.Locked || !layer.Visible) return;
            int key = (y / TileSize) * columns + x / TileSize;
            int localPixel = (y % TileSize) * TileSize + x % TileSize, local = localPixel * 8;
            byte[] tile;
            bool exists = ReadStrokeTile(layer, key, out tile);
            if (!exists && erase) return;
            // By Claude (0.50.77): Lock transparency never adds or removes coverage, so the eraser does nothing
            // and empty tiles stay empty.
            bool keepShape = layer.LockTransparency;
            if (keepShape && (erase || !exists)) return;
            if (!exists && LayerBytes(Layers) + TileBytes > MaxEditableBytes) throw new InvalidOperationException("The editable layer limit is reached. Export or remove a layer before adding more paint.");
            PrepareStrokeTileState(key);
            if(!strokeTileRecorded&&MemoryAllowance!=null&&!MemoryAllowance(TileBytes+TileSize*TileSize*4))
                throw new InvalidOperationException("The painting workspace memory limit is reached. Save and close another texture's edits before painting more.");
            if (bumpHeight >= 0)
            {
                // By Claude (0.43.34): only a higher bump changes this texel.
                float[] heights;
                if (!strokeHeights.TryGetValue(key, out heights))
                {
                    heights = new float[TileSize * TileSize]; strokeHeights.Add(key, heights);
                    if(!estimateDirty)estimatedBytes+=TileSize*TileSize*4;
                }
                if (bumpHeight <= heights[localPixel]) return;
                heights[localPixel] = bumpHeight;
            }
            float[] amounts=strokeTileAmounts;
            if (amounts==null) { amounts = new float[TileSize * TileSize]; strokeAmounts.Add(key, amounts); strokeTileAmounts=amounts; if(!estimateDirty)estimatedBytes+=TileSize*TileSize*4; }
            float prior = amounts[localPixel];
            float next = 1 - (1 - prior) * (1 - Clamp(amount));
            // Closely spaced fine dabs can build pigment only up to the local
            // coverage estimate. Never undo coverage laid down by another dab.
            if (coverageLimit < 1f) next = Math.Max(prior, Math.Min(next, coverageLimit));
            // A higher bump still replaces the relief when the coverage is already full.
            if (next <= prior + .000001f && bumpHeight < 0) return;
            amounts[localPixel] = next;
            float strength = next * Clamp(opacity);
            byte[] before=strokeTileBefore;
            if (!strokeTileRecorded)
            {
                before = tile; stroke.Before.Add(key, before);
                strokeTileBefore=before;strokeTileRecorded=true;
                tile = exists ? (byte[])tile.Clone() : new byte[TileBytes]; layer.Tiles[key] = tile;
                strokeTile=tile;
                if(!estimateDirty)estimatedBytes+=TileBytes;
            }
            EnsureContentCount(layer); bool hadCoverage = HasCoverage(tile, local);
            if (skinGutterFlags != null) ProtectDirectSkinWrite(key,local,channels);
            ApplyPaintInk(before,tile,local,r,g,b,a,channels,strength,keepShape,erase);
            bool hasCoverage = HasCoverage(tile, local);
            if (hadCoverage != hasCoverage) layer.ContentPixels += hasCoverage ? 1 : -1;
            Dirty(x, y); AdvanceGpuRevision(true);
        }

        private static void ApplyPaintInk(byte[] before, byte[] tile, int local, byte r, byte g, byte b, byte a,
            int channels, float strength, bool keepShape, bool erase)
        {
            for (int channel = 0; channel < 4; channel++)
            {
                if ((channels & (1 << channel)) == 0) continue;
                float oldCoverage = before == null ? 0 : before[local + channel + 4] / 255f;
                if (keepShape)
                {
                    if (oldCoverage <= 0) continue;
                    byte ink = channel == 0 ? r : channel == 1 ? g : channel == 2 ? b : a;
                    float was = before[local + channel] / 255f;
                    tile[local + channel] = Byte(was * (1 - strength) + ink / 255f * strength);
                    continue;
                }
                if (erase) tile[local + channel + 4] = Byte(oldCoverage * (1 - strength));
                else
                {
                    float coverage = oldCoverage * (1 - strength) + strength;
                    byte value = channel == 0 ? r : channel == 1 ? g : channel == 2 ? b : a;
                    float old = before == null ? 0 : before[local + channel] / 255f;
                    tile[local + channel] = Byte((old * oldCoverage * (1 - strength) + value / 255f * strength) / Math.Max(coverage, .000001f));
                    tile[local + channel + 4] = Byte(coverage);
                }
            }
        }

        // Each smudge dab reads a stable snapshot of the active layer. Copy a
        // destination tile only when it is actually touched; scan order cannot
        // drag freshly written paint farther than the user's stroke movement.
        internal sealed class SmearSnapshot
        {
            internal readonly Dictionary<int,byte[]> Tiles;
            internal SmearSnapshot(TexturePaintLayer layer) { Tiles = new Dictionary<int,byte[]>(layer.Tiles); }
        }
        private readonly byte[] smearValues = new byte[8];
        private struct SmearTap { internal byte[] Tile; internal int Local; internal float Weight; }
        private readonly SmearTap[] smearTaps = new SmearTap[4];
        internal SmearSnapshot CaptureSmear() { return new SmearSnapshot(Active); }
        internal void SmearPixel(int x, int y, float sourceX, float sourceY, int channels, float strength, bool repeat, SmearSnapshot snapshot)
        {
            SmearPixelFrom(x, y, sourceX, sourceY, channels, strength, repeat, snapshot, this, snapshot, null);
        }

        internal bool SmearPixelFrom(int x, int y, float sourceX, float sourceY, int channels, float strength, bool repeat,
            SmearSnapshot snapshot, TexturePaintDocument sourceDocument, SmearSnapshot sourceSnapshot, BitArray sourceCenters)
        {
            if (snapshot == null || sourceSnapshot == null || !AllowsSmearPixel(x,y,sourceX,sourceY,channels,strength)) return false;
            TexturePaintLayer layer = Layers[stroke.Layer];
            int key = y / TileSize * columns + x / TileSize, local = (y % TileSize * TileSize + x % TileSize) * 8;
            byte[] old; snapshot.Tiles.TryGetValue(key, out old);
            float mix = Clamp(strength);
            byte[] values = smearValues; bool changed = false;
            int tapMask;
            float weight = PrepareSmearTaps(sourceDocument, sourceSnapshot, sourceX, sourceY, repeat, sourceCenters, out tapMask);
            if (weight <= 1e-6f) return false;
            for (int c = 0; c < 4; c++)
            {
                if ((channels & (1 << c)) == 0)
                {
                    values[c] = old == null ? (byte)0 : old[local+c];
                    values[c+4] = old == null ? (byte)0 : old[local+c+4];
                    continue;
                }
                float value, coverage; SampleSmearChannel(c, weight, out value, out coverage);
                float oldCoverage = old == null ? 0 : old[local+c+4] / 255f;
                float oldValue = old == null ? 0 : old[local+c] / 255f;
                float nextCoverage = oldCoverage + (coverage-oldCoverage)*mix;
                float nextValue = nextCoverage > .000001f ? (oldValue*oldCoverage*(1-mix)+value*coverage*mix)/nextCoverage : 0;
                values[c] = Byte(nextValue);
                values[c+4] = Byte(nextCoverage);
                if (layer.LockTransparency) KeepShape(values, c, old, local); // By Claude (0.50.77)
                if ((old == null ? 0 : old[local+c]) != values[c] || (old == null ? 0 : old[local+c+4]) != values[c+4]) changed = true;
            }
            for (int i=0;i<4;i++) smearTaps[i].Tile=null;
            if (changed) CommitLayerValues(layer,key,local,old,values,x,y,"smearing");
            return true;
        }
        // By Claude (0.50.77): Lock transparency for Smear and Blur: the pixel keeps its coverage; only a
        // pixel that already has paint in this channel takes the new color.
        private static void KeepShape(byte[] values, int c, byte[] old, int local)
        {
            byte coverage = old == null ? (byte)0 : old[local + c + 4];
            if (coverage == 0) { values[c] = old == null ? (byte)0 : old[local + c]; values[c + 4] = 0; return; }
            if (values[c + 4] == 0) values[c] = old[local + c];
            values[c + 4] = coverage;
        }
        // By Claude (0.43.55): the layer tile write shared by Smear and Blur (moved unchanged from SmearPixel).
        private void CommitLayerValues(TexturePaintLayer layer,int key,int local,byte[] old,byte[] values,int x,int y,string action)
        {
            byte[] tile; bool exists = ReadStrokeTile(layer,key,out tile);
            if (!exists && LayerBytes(Layers)+TileBytes>MaxEditableBytes) throw new InvalidOperationException("The editable layer limit is reached. Export or remove a layer before "+action+" more paint.");
            bool clone = !exists || Object.ReferenceEquals(tile,old);
            if (clone && MemoryAllowance != null && !MemoryAllowance(TileBytes)) throw new InvalidOperationException("The painting memory limit is reached. Save and close another texture edit.");
            PrepareStrokeTileState(key);
            if (!strokeTileRecorded) { stroke.Before.Add(key,tile);strokeTileRecorded=true;strokeTileBefore=tile; }
            if (clone) { tile = exists ? (byte[])tile.Clone() : new byte[TileBytes]; layer.Tiles[key]=tile; strokeTile=tile; estimateDirty=true; }
            EnsureContentCount(layer); bool hadCoverage=HasCoverage(tile,local), hasCoverage=HasCoverage(values,0);
            if (skinGutterFlags != null)
            {
                int changed = 0;
                for (int c=0;c<4;c++)
                    if (tile[local+c] != values[c] || tile[local+c+4] != values[c+4]) changed |= 1 << c;
                ProtectDirectSkinWrite(key,local,changed);
            }
            Buffer.BlockCopy(values,0,tile,local,8); if(hadCoverage!=hasCoverage)layer.ContentPixels+=hasCoverage?1:-1; Dirty(x,y); AdvanceGpuRevision(true);
        }
        private bool AllowsSmearPixel(int x, int y, float sourceX, float sourceY, int channels, float strength)
        {
            return stroke != null && (channels & 15) != 0 && strength > 0 && !float.IsNaN(sourceX) && !float.IsNaN(sourceY) &&
                !float.IsInfinity(sourceX) && !float.IsInfinity(sourceY) && x >= 0 && y >= 0 && x < Width && y < Height &&
                !Layers[stroke.Layer].Locked && Layers[stroke.Layer].Visible && ColorAllowsPixel(x,y);
        }

        // The GPU owns the stroke pixels. Only the island coverage is needed
        // here to decide whether this face may claim the destination texel.
        internal bool CanMapSmearPixel(int x, int y, float sourceX, float sourceY, int channels, float strength,
            TexturePaintDocument source, bool repeat, BitArray centers, out int tapMask)
        {
            tapMask = 0;
            return AllowsSmearPixel(x,y,sourceX,sourceY,channels,strength) &&
                PrepareSmearTaps(source, null, sourceX, sourceY, repeat, centers, out tapMask) > 1e-6f;
        }

        // Resolve the same four bilinear taps once per pixel, not separately
        // for each channel. Keep per-channel arithmetic and tap order intact.
        private float PrepareSmearTaps(TexturePaintDocument source, SmearSnapshot sample, float x, float y, bool repeat, BitArray centers, out int tapMask)
        {
            int x0=(int)Math.Floor(x),y0=(int)Math.Floor(y); float fx=x-x0,fy=y-y0;
            int w=source.Width,h=source.Height;
            float total = 0;
            tapMask = 0;
            for(int iy=0;iy<2;iy++)for(int ix=0;ix<2;ix++)
            {
                int tap=iy*2+ix;smearTaps[tap].Tile=null;
                int px=x0+ix,py=y0+iy;
                if(repeat){px=(px%w+w)%w;py=(py%h+h)%h;}
                else if(px<0||py<0||px>=w||py>=h)continue;
                if (centers != null && !centers[py*w+px]) continue;
                float weight = (ix==0?1-fx:fx)*(iy==0?1-fy:fy);
                // Empty paint is still a source value when the texel lies on the island.
                total += weight;
                tapMask |= 1 << tap;
                if (sample == null) continue;
                byte[] tile; if(!sample.Tiles.TryGetValue(py/TileSize*source.columns+px/TileSize,out tile))continue;
                smearTaps[tap].Tile=tile;
                smearTaps[tap].Local=(py%TileSize*TileSize+px%TileSize)*8;
                smearTaps[tap].Weight=weight;
            }
            return centers == null ? 1f : total;
        }
        private void SampleSmearChannel(int channel,float supportedWeight,out float value,out float coverage)
        {
            float premultiplied=0;coverage=0;
            for(int i=0;i<4;i++)
            {
                byte[] tile=smearTaps[i].Tile;if(tile==null)continue;
                int local=smearTaps[i].Local;float w=smearTaps[i].Weight,a=tile[local+channel+4]/255f;
                coverage+=a*w;premultiplied+=tile[local+channel]/255f*a*w;
            }
            value=coverage>.000001f*supportedWeight?premultiplied/coverage:0;
            coverage/=supportedWeight;
        }

        internal void AddLayer() { if (Layers.Count >= MaxLayers) throw new InvalidOperationException("Each texture supports up to 16 painting layers."); Structural(delegate { Layers.Add(new TexturePaintLayer("Layer " + (Layers.Count + 1))); ActiveLayer = Layers.Count - 1; if (Companion != null) Companion.AddLayer(); }, false); }
        internal void DeleteLayer()
        {
            if (Active.Locked) throw new InvalidOperationException("Unlock the layer before deleting it.");
            Structural(delegate { DeleteActiveUnit(); if (Companion != null) Companion.DeleteLayer(); }); // By Claude (0.50.109): with its mask
        }
        internal void MoveLayer(int offset)
        {
            if (HasMasksOrClips) // By Claude (0.50.109): a layer moves with its mask, past whole layer units
            {
                if (Layers[OwnerIndex(ActiveLayer)].IsOriginal) throw new InvalidOperationException("The Base texture layer always stays at the bottom.");
                int start = OwnerIndex(ActiveLayer), end = UnitEnd(start);
                if (offset > 0 ? end + 1 >= Layers.Count : start - 1 < 0) return;
                if (offset < 0 && Layers[OwnerIndex(start - 1)].IsOriginal) throw new InvalidOperationException("The Base texture layer always stays at the bottom.");
                Structural(delegate { MoveActiveUnit(offset); if (Companion != null) Companion.MoveLayer(offset); });
                return;
            }
            int next = ActiveLayer + offset; if (next < 0 || next >= Layers.Count) return;
            if (Active.IsOriginal || Layers[next].IsOriginal) throw new InvalidOperationException("The Base texture layer always stays at the bottom.");
            Structural(delegate { var layer = Active; Layers.RemoveAt(ActiveLayer); Layers.Insert(next, layer); ActiveLayer = next; if (Companion != null) Companion.MoveLayer(offset); });
        }
        internal void SetLayerVisible(int index, bool value) { if (Layers[index].Visible != value) Structural(delegate { Layers[index].Visible = value; if (Companion != null) Companion.SetLayerVisible(index, value); }); }
        internal void SetLayerOpacity(float value) { SetLayerSettingAt(ActiveLayer, LayerSetting.Opacity, value); }
        internal void RenameLayer(string name) { if (Active.IsOriginal) throw new InvalidOperationException("The Base texture layer keeps its name."); name = (name ?? "").Trim(); if (name.Length > 80) name = name.Substring(0,80); if (name.Length != 0 && name != Active.Name) Structural(delegate { Active.Name = name; if (Companion != null) Companion.RenameLayer(name); }, false); }
        // By Claude (0.43.80): lock or unlock any layer from its row in the list.
        internal void SetLayerLockedAt(int index, bool value) { if (index < 0 || index >= Layers.Count || Layers[index].Locked == value) return; Structural(delegate { Layers[index].Locked = value; if (Companion != null && index < Companion.Layers.Count) Companion.SetLayerLockedAt(index, value); }, false); }
        // By Claude (0.43.95): one Undo step; the linked overtex1 layer follows.
        internal void SetLayerBlend(int mode)
        {
            SetLayerSettingAt(ActiveLayer, LayerSetting.Blend, mode);
            CommitOpacity();
        }
        internal static readonly string[] BlendNames = { "Normal", "Multiply", "Screen", "Overlay", "Soft light", "Darken", "Lighten", "Add" };
        // One color channel (0..255) of the layer 's' over 'b'; the GPU helper uses the same math.
        internal static float BlendChannel(int mode, float b, float s)
        {
            switch (mode)
            {
                case 1: return b * s / 255f;
                case 2: return 255f - (255f - b) * (255f - s) / 255f;
                case 3: return b < 128f ? 2f * b * s / 255f : 255f - 2f * (255f - b) * (255f - s) / 255f;
                case 4: return ((255f - 2f * s) * b * b / 255f + 2f * s * b) / 255f;
                case 5: return Math.Min(b, s);
                case 6: return Math.Max(b, s);
                case 7: return Math.Min(255f, b + s);
                default: return s;
            }
        }
        internal void SetLayerLocked(bool value) { if (Active.Locked != value) Structural(delegate { Active.Locked = value; if (Companion != null) Companion.SetLayerLocked(value); }, false); }
        internal static void Saturate(byte[] tile,int at,float saturation,out float r,out float g,out float b)
        {
            r=tile[at];g=tile[at+1];b=tile[at+2]; if(saturation==1)return;
            float gray=r*.2126f+g*.7152f+b*.0722f;
            r=Math.Max(0,Math.Min(255,gray+(r-gray)*saturation));
            g=Math.Max(0,Math.Min(255,gray+(g-gray)*saturation));
            b=Math.Max(0,Math.Min(255,gray+(b-gray)*saturation));
        }
        // By Claude (0.43.71): saturation, then brightness and contrast, on a layer pixel's color.
        // value' = (value - 127.5) * contrast + 127.5 + brightness * 255, kept in 0..255.
        internal static void Adjust(byte[] tile,int at,float saturation,float brightness,float contrast,out float r,out float g,out float b)
        { Adjust(tile,at,0f,saturation,brightness,contrast,out r,out g,out b); }
        // By Claude (0.50.77): hue first (a turn around the gray axis), then saturation, brightness and contrast.
        // The GPU helper (stroke quality 14) uses the same steps and the same 0.01-degree value.
        internal static void Adjust(byte[] tile,int at,float hue,float saturation,float brightness,float contrast,out float r,out float g,out float b)
        {
            if(hue==0) Saturate(tile,at,saturation,out r,out g,out b);
            else
            {
                r=tile[at];g=tile[at+1];b=tile[at+2];
                float radians=QuantizedHue(hue)*.017453292f, c=(float)Math.Cos(radians), sn=(float)Math.Sin(radians);
                float k=(1f-c)/3f, q=sn*.57735026f, d=c+k;
                float hr=r*d+g*(k-q)+b*(k+q), hg=r*(k+q)+g*d+b*(k-q), hb=r*(k-q)+g*(k+q)+b*d;
                r=Math.Max(0,Math.Min(255,hr));g=Math.Max(0,Math.Min(255,hg));b=Math.Max(0,Math.Min(255,hb));
                if(saturation!=1)
                {
                    float gray=r*.2126f+g*.7152f+b*.0722f;
                    r=Math.Max(0,Math.Min(255,gray+(r-gray)*saturation));
                    g=Math.Max(0,Math.Min(255,gray+(g-gray)*saturation));
                    b=Math.Max(0,Math.Min(255,gray+(b-gray)*saturation));
                }
            }
            if(brightness==0&&contrast==1)return;
            float shift=127.5f+brightness*255f;
            r=Math.Max(0,Math.Min(255,(r-127.5f)*contrast+shift));
            g=Math.Max(0,Math.Min(255,(g-127.5f)*contrast+shift));
            b=Math.Max(0,Math.Min(255,(b-127.5f)*contrast+shift));
        }
        // Both settings in one number for the GPU helper: low 16 bits brightness, high 16 bits
        // contrast - 1, each as a signed 16-bit fraction. 0 means unchanged, so older plugins
        // (which send 0) and older helpers (which ignore it) stay correct for neutral layers.
        // By Claude (0.50.77): hue in hundredths of a degree, as a signed 16-bit number in bits 16-31
        // of the GPU layer's Visible field (0 = unchanged; older helpers ignore those bits).
        internal static float QuantizedHue(float hue)
        {
            if(float.IsNaN(hue))return 0;
            return (short)Math.Round(Math.Max(-180,Math.Min(180,hue))*100)/100f;
        }
        internal static uint PackHue(float hue)
        {
            return (uint)(ushort)(short)Math.Round(Math.Max(-180,Math.Min(180,hue))*100) << 16;
        }
        internal void SetLayerHue(float value) { SetLayerSettingAt(ActiveLayer, LayerSetting.Hue, value); }
        // By Claude (0.50.77): one Undo step; the linked overtex1 layer follows.
        internal void SetLayerLockTransparencyAt(int index, bool value)
        {
            if (index < 0 || index >= Layers.Count || Layers[index].LockTransparency == value) return;
            Structural(delegate { Layers[index].LockTransparency = value; if (Companion != null && index < Companion.Layers.Count) Companion.SetLayerLockTransparencyAt(index, value); }, false);
        }
        internal static uint PackAdjustments(float brightness,float contrast)
        {
            int b=(int)Math.Round(Math.Max(-1,Math.Min(1,brightness))*32767), c=(int)Math.Round(Math.Max(-1,Math.Min(1,contrast-1))*32767);
            return (uint)(ushort)(short)b | ((uint)(ushort)(short)c << 16);
        }
        internal void SetLayerBrightness(float value) { SetLayerSettingAt(ActiveLayer, LayerSetting.Brightness, value); }
        internal void SetLayerContrast(float value) { SetLayerSettingAt(ActiveLayer, LayerSetting.Contrast, value); }
        internal void SetLayerSaturation(float value) { SetLayerSettingAt(ActiveLayer, LayerSetting.Saturation, value); }

        // A linked layer can be anywhere in a peer's stack. Leave its current paint target
        // alone so the live preview and both sides of Undo keep the user's selection.
        internal void SetLayerSettingAt(int index, LayerSetting setting, float value)
        {
            var layer = Layers[index];
            if (layer.IsMask || float.IsNaN(value) || float.IsInfinity(value)) return;
            float previous;
            switch (setting)
            {
                case LayerSetting.Opacity: previous = layer.Opacity; value = Clamp(value); break;
                case LayerSetting.Brightness: previous = layer.Brightness; value = Math.Max(-1, Math.Min(1, value)); break;
                case LayerSetting.Saturation: previous = layer.Saturation; value = Math.Max(0, Math.Min(2, value)); break;
                case LayerSetting.Contrast: previous = layer.Contrast; value = Math.Max(0, Math.Min(2, value)); break;
                case LayerSetting.Hue: previous = layer.Hue; value = QuantizedHue(value); break;
                case LayerSetting.Blend:
                    if (value < 0 || value >= BlendNames.Length || value != (int)value) return;
                    if (layer.IsOriginal && value != 0) throw new InvalidOperationException("The Base texture layer always mixes normally.");
                    previous = layer.Blend;
                    break;
                default: return;
            }
            if (Math.Abs(value - previous) < (setting == LayerSetting.Hue ? .001 : .0001)) return;
            if (opacityChange == null)
            {
                EndStroke();
                opacityChange = new Change { OldLayers = CopyLayers(), OldActive = ActiveLayer };
            }
            SyncCompanion();
            if (Companion != null) Companion.SetLayerSettingAt(index, setting, value);
            switch (setting)
            {
                case LayerSetting.Opacity: layer.Opacity = value; break;
                case LayerSetting.Brightness: layer.Brightness = value; break;
                case LayerSetting.Saturation: layer.Saturation = value; break;
                case LayerSetting.Contrast: layer.Contrast = value; break;
                case LayerSetting.Hue: layer.Hue = value; break;
                case LayerSetting.Blend: layer.Blend = (int)value; break;
            }
            Modified = true;
            AdvanceLayerSettingsRevision();
            foreach (int key in layer.Tiles.Keys) DirtyTile(key);
        }
        internal void CommitOpacity() { if (opacityChange == null) return; if (Companion != null) Companion.CommitOpacity(); var change = opacityChange; opacityChange = null; change.NewLayers = CopyLayers(); change.NewActive = ActiveLayer; change.Bytes = LayerBytes(change.OldLayers) + LayerBytes(change.NewLayers) + 4096; Push(change); }
        private void Structural(Action action, bool appearance = true)
        {
            EndStroke(); SyncCompanion(); var change = new Change { OldLayers = CopyLayers(), OldActive = ActiveLayer, Appearance = appearance };
            action(); change.NewLayers = CopyLayers(); change.NewActive = ActiveLayer;
            change.Bytes = LayerBytes(change.OldLayers) + LayerBytes(change.NewLayers); Push(change); Modified = true; AdvanceGpuRevision(); if (appearance) DirtyAll();
        }
        private static long LayerBytes(List<TexturePaintLayer> layers) { long bytes = 0; foreach (var layer in layers) bytes += (long)layer.Tiles.Count * TileBytes; return bytes; }
        private List<TexturePaintLayer> CopyLayers() { var result = new List<TexturePaintLayer>(); foreach (var layer in Layers) result.Add(layer.Copy()); return result; }
        private void Push(Change change, LinkedListNode<Change> preparedNode = null)
        {
            estimateDirty=true;
            // By Claude (0.43.34): only the newest selection step may still be merged.
            if (undo.Last != null && undo.Last.Value.Selection != null) undo.Last.Value.Selection.Base = null;
            if (Companion != null && change.Selection == null) { if(change.Linked==null)change.Linked = Companion.linkedChange; Companion.linkedChange = null; if (change.Linked != null) change.Bytes += change.Linked.Bytes; }
            if (linkedChild) { linkedChange = change; return; }
            foreach (var item in redo) historyBytes -= item.Bytes;
            redo.Clear(); undo.AddLast(preparedNode ?? new LinkedListNode<Change>(change)); historyBytes += change.Bytes;
            while (historyBytes > HistoryBudget && undo.Count > 1) { historyBytes -= undo.First.Value.Bytes; undo.RemoveFirst(); }
            while (undo.Count > MaxHistorySteps) { historyBytes -= undo.First.Value.Bytes; undo.RemoveFirst(); }
        }
        internal void Undo() { EndStroke(); if (undo.Count == 0) return; var change = undo.Last.Value; undo.RemoveLast(); Apply(change, false); redo.AddLast(change); }
        internal void Redo() { EndStroke(); if (redo.Count == 0) return; var change = redo.Last.Value; redo.RemoveLast(); Apply(change, true); undo.AddLast(change); }
        private void Apply(Change change, bool forward)
        {
            estimateDirty=true; AdvanceGpuRevision(true); // By Claude (0.50.12): each kind of step below marks its own area
            // By Claude (0.43.34): a selection step changes no pixels and no layers.
            if (change.Selection != null) { ApplySelection(change.Selection, forward); return; }
            if(change.RemovedCompanion!=null)Companion=forward?null:change.RemovedCompanion;
            if(change.AddedCompanion!=null&&forward)Companion=change.AddedCompanion;
            if (Companion != null && change.Linked != null) Companion.Apply(change.Linked, forward);
            if(change.AddedCompanion!=null&&!forward)Companion=null;
            if (change.OldResolution != null) { ApplyResolution(forward ? change.NewResolution : change.OldResolution); referenceOpenAll = true; } // By Claude (0.50.12)
            if (change.OldLayers != null)
            {
                Layers.Clear(); foreach (var layer in forward ? change.NewLayers : change.OldLayers) Layers.Add(layer.Copy());
                ActiveLayer = forward ? change.NewActive : change.OldActive;
                referenceOpenAll = true; // By Claude (0.50.12): layers replaced: other readers refresh everything
                if (change.Appearance) DirtyAll();
            }
            else { ApplyTiles(forward ? change.After : change.Before, change.Layer); ActiveLayer = change.Layer; }
            Modified = true;
            SyncCompanion();
        }
        private void ApplyTiles(Dictionary<int, byte[]> values, int layer)
        {
            Layers[layer].ContentPixels=-1;
            foreach (var pair in values) { if (pair.Value == null) Layers[layer].Tiles.Remove(pair.Key); else Layers[layer].Tiles[pair.Key] = pair.Value; DirtyTile(pair.Key); }
            NoteOriginalTiles(Layers[layer], values.Keys);
            if (values.Count != 0) AdvanceGpuRevision(true);
        }

        internal void RecomposeDirty()
        {
            ApplySkinStrokeSeams();
            if (!HasDirty) return;
            if (allDirty) RecomposeRegion(0, 0, Width, Height);
            else foreach (int key in dirtyTiles)
            {
                int x0, y0, x1, y1; GetTileBounds(key, out x0, out y0, out x1, out y1);
                RecomposeRegion(x0, y0, x1, y1);
            }
        }
        // Blend with the same layer order/math as the pixel loop, but resolve
        // sparse layer tiles once per tile instead of once for each pixel.
        // Dirty ownership stays with the caller, including multi-frame uploads.
        internal void RecomposeRegion(int x0,int y0,int x1,int y1)
        {
            x0=Math.Max(0,x0);y0=Math.Max(0,y0);x1=Math.Min(Width,x1);y1=Math.Min(Height,y1);
            if (x0 >= x1 || y0 >= y1) return;
            if (HasMasksOrClips) { RecomposeRegionMasked(x0, y0, x1, y1); return; } // By Claude (0.50.109)
            for (int ty = y0 / TileSize; ty <= (y1 - 1) / TileSize; ty++)
            for (int tx = x0 / TileSize; tx <= (x1 - 1) / TileSize; tx++)
            {
                int key = ty * columns + tx, count = 0;
                for (int li = 0; li < Layers.Count; li++)
                {
                    var layer = Layers[li];
                    byte[] tile; if (!layer.Visible || layer == TransformHidden || layer.Opacity <= 0 || !layer.Tiles.TryGetValue(key, out tile)) continue;
                    composeTiles[count] = tile; composeBlend[count] = layer.UsesLinearSkinBlend ? -1 : layer.Blend; composeSaturation[count] = layer.Saturation; composeHue[count] = layer.Hue; composeBrightness[count] = layer.Brightness; composeContrast[count] = layer.Contrast;
                    composeKind[count] = layer.Saturation != 1 || layer.Hue != 0 ? 2 : layer.Brightness == 0 && layer.Contrast == 1 ? 0 : 1; // By Claude (0.50.12)
                    composeTable[count] = composeKind[count] == 1 && li < MaxLayers ? LayerTable(li, layer.Brightness, layer.Contrast) : null;
                    if (composeKind[count] == 1 && composeTable[count] == null) composeKind[count] = 2;
                    composeOpacity[count++] = layer.Opacity / 255f;
                }
                if (count == 0 && Object.ReferenceEquals(Composite, Original)) continue;
                int left = Math.Max(x0, tx * TileSize), right = Math.Min(x1, (tx + 1) * TileSize);
                int top = Math.Max(y0, ty * TileSize), bottom = Math.Min(y1, (ty + 1) * TileSize);
                for (int y = top; y < bottom; y++) for (int x = left; x < right; x++)
                {
                    int pixel = (y * Width + x) * 4;
                    int local = ((y % TileSize) * TileSize + x % TileSize) * 8;
                    float r = Original[pixel], g = Original[pixel + 1], b = Original[pixel + 2], a = Original[pixel + 3];
                    for (int layer = 0; layer < count; layer++)
                    {
                        byte[] tile = composeTiles[layer]; float opacity = composeOpacity[layer];
                        float sr,sg,sb; int kind=composeKind[layer];
                        if(kind==0){sr=tile[local];sg=tile[local+1];sb=tile[local+2];}
                        else if(kind==1){float[] table=composeTable[layer];sr=table[tile[local]];sg=table[tile[local+1]];sb=table[tile[local+2]];}
                        else Adjust(tile,local,composeHue[layer],composeSaturation[layer],composeBrightness[layer],composeContrast[layer],out sr,out sg,out sb);
                        int mode=composeBlend[layer]; // By Claude (0.43.95): blend with what is under the layer
                        if (mode == -1)
                            BlendSkinRgb(ref r, ref g, ref b, sr, sg, sb, tile[local+4]*opacity, tile[local+5]*opacity, tile[local+6]*opacity);
                        else
                        {
                            if(mode!=0){sr=BlendChannel(mode,r,sr);sg=BlendChannel(mode,g,sg);sb=BlendChannel(mode,b,sb);}
                            r += (sr - r) * tile[local + 4] * opacity;
                            g += (sg - g) * tile[local + 5] * opacity;
                            b += (sb - b) * tile[local + 6] * opacity;
                        }
                        a += (tile[local + 3] - a) * tile[local + 7] * opacity;
                    }
                    byte red=RoundByte(r), green=RoundByte(g), blue=RoundByte(b), alpha=RoundByte(a);
                    if (Object.ReferenceEquals(Composite, Original))
                    {
                        if (red==Original[pixel] && green==Original[pixel+1] && blue==Original[pixel+2] && alpha==Original[pixel+3]) continue;
                        if (MemoryAllowance != null && !MemoryAllowance(Original.LongLength))
                            throw new InvalidOperationException("The painting workspace memory limit is reached. Save and close another texture's edits before painting more.");
                        Composite=(byte[])Original.Clone(); estimateDirty=true;
                    }
                    Composite[pixel]=red; Composite[pixel+1]=green; Composite[pixel+2]=blue; Composite[pixel+3]=alpha;
                }
                // Do not keep tiles from discarded/closed history alive through scratch references.
                for (int i=0;i<count;i++) { composeTiles[i]=null; composeTable[i]=null; }
            }
        }
        internal void GetTileBounds(int key, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = (key % columns) * TileSize; y0 = (key / columns) * TileSize;
            x1 = Math.Min(Width, x0 + TileSize); y1 = Math.Min(Height, y0 + TileSize);
        }
        // Detach a deterministic batch. Paint arriving while it uploads dirties
        // a new batch, so no marks can be lost between frames.
        internal void TakeDirtyTiles(List<int> destination)
        {
            ApplySkinStrokeSeams();
            destination.Clear();
            if (allDirty) for (int key=0;key<columns*((Height+TileSize-1)/TileSize);key++) destination.Add(key);
            else { destination.AddRange(dirtyTiles); destination.Sort(); }
            ClearDirty();
        }
        internal void DirtyAll() { allDirty=true; dirtyTiles.Clear(); DirtyX0 = DirtyY0 = 0; DirtyX1 = Width; DirtyY1 = Height; referenceOpenAll = true; }
        internal void ClearDirty() { allDirty=false; dirtyTiles.Clear(); DirtyX0 = Width; DirtyY0 = Height; DirtyX1 = DirtyY1 = 0; }
        private void DirtyTile(int key)
        {
            if (!allDirty) dirtyTiles.Add(key);
            int x0,y0,x1,y1; GetTileBounds(key,out x0,out y0,out x1,out y1);
            if(x0<DirtyX0)DirtyX0=x0;if(y0<DirtyY0)DirtyY0=y0;if(x1>DirtyX1)DirtyX1=x1;if(y1>DirtyY1)DirtyY1=y1;
            NoteReferenceArea(x0,y0,x1,y1); // By Claude (0.50.12)
        }
        private void Dirty(int x, int y) { DirtyTile((y / TileSize) * columns + x / TileSize); }
        internal static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        private static byte Byte(float v) { return RoundByte(Clamp(v) * 255); }
        internal static byte RoundByte(float v) { return (byte)Math.Max(0, Math.Min(255, (int)(v + .5f))); }

        internal void RefreshBase(byte[] pixels)
        {
            if (pixels == null || pixels.Length != Original.Length) throw new InvalidOperationException("The replacement texture has a different size. Save and close these edits before starting with it.");
            EndStroke();
            pixels = PreserveUvBase(pixels);
            // By Claude (0.50.56, audit #4): the history is refreshed too, sharing one new tile per position.
            freshTiles = new Dictionary<int, byte[]>();
            try { ReseedOriginalLayers(pixels); ReseedOriginalHistory(pixels); }
            finally { freshTiles = null; }
            Buffer.BlockCopy(pixels, 0, Original, 0, pixels.Length); startColorFor = null; DirtyAll(); Modified = true; AdvanceGpuRevision();
        }
        internal void Save(Stream stream)
        {
            EndStroke();
            using (var compressed = new GZipStream(stream, CompressionMode.Compress, true))
            using (var writer = new BinaryWriter(compressed))
            {
                // Version 4 stores layer saturation and separate 2D painting/UV mirror settings.
                // Readers still accept versions 1 through 3; older plugins cannot read new saves.
                // By Claude (0.43.71): version 5 adds layer brightness and contrast. It is written
                // only when a layer uses them, so other saves stay readable by older plugins.
                bool adjusted = false;
                foreach (var layer in Layers) adjusted |= layer.HasAdjustments;
                if (Companion != null) foreach (var layer in Companion.Layers) adjusted |= layer.HasAdjustments;
                // By Claude (0.43.95): version 6 adds the layer blend mode, written only when a layer uses one.
                bool blended = false;
                foreach (var layer in Layers) blended |= layer.Blend != 0;
                if (Companion != null) foreach (var layer in Companion.Layers) blended |= layer.Blend != 0;
                // By Claude (0.50.77): version 7 adds layer hue and Lock transparency, written only when used.
                bool shifted = false;
                foreach (var layer in Layers) shifted |= layer.Hue != 0 || layer.LockTransparency;
                if (Companion != null) foreach (var layer in Companion.Layers) shifted |= layer.Hue != 0 || layer.LockTransparency;
                // By Claude (0.50.109): version 8 adds masks and Clip to layer below, written only when used.
                bool masked = HasMasksOrClips || (Companion != null && Companion.HasMasksOrClips);
                bool exactAtlas = AtlasColumns==0 || AtlasRows==0 || (Companion!=null && (Companion.AtlasColumns==0 || Companion.AtlasRows==0));
                int version = exactAtlas ? 10 : AtlasExpanded || (Companion != null && Companion.AtlasExpanded) ? 9 : masked ? 8 : shifted ? 7 : blended ? 6 : adjusted ? 5 : 4;
                if (UvBaseCoverage != null || (Companion != null && Companion.UvBaseCoverage != null)) version = 11;
                if (HasSeparatedSkinBase) version = 12;
                if (roomBackup != null) version = 14;
                writer.Write("ClothingFitPaint"); writer.Write(version); WriteDocument(writer, version);
                writer.Write(Companion != null); if (Companion != null) Companion.WriteDocument(writer, version);
                if (version >= 13) roomBackup.Write(writer);
                if (HasLayerOrigins || (Companion != null && Companion.HasLayerOrigins))
                {
                    writer.Write(LayerOriginTag);
                    WriteLayerOrigins(writer);
                    if (Companion != null) Companion.WriteLayerOrigins(writer);
                }
            }
            Modified = false; if (Companion != null) Companion.Modified = false;
        }
        // Previous readers finish after the companion document. Keep the origin metadata
        // after both stacks so they can still open the artwork, including the overtex1 paint.
        private static readonly byte[] LayerOriginTag = { (byte)'C', (byte)'F', (byte)'O', (byte)'1' };
        private bool HasLayerOrigins { get { return Layers.Exists(layer => layer.Imported || layer.Baked || layer.SkinSource != SkinLayerSource.None || layer.LinearSkinBlend); } }

        private void WriteLayerOrigins(BinaryWriter writer)
        {
            writer.Write((byte)Layers.Count);
            foreach (var layer in Layers)
                writer.Write((byte)((layer.Imported ? 1 : 0) | (layer.Baked ? 2 : 0) | ((int)layer.SkinSource << 2) |
                    (layer.IsNativeSkinLayer ? 16 : 0) | (layer.LinearSkinBlend ? 32 : 0)));
        }

        private void ReadLayerOrigins(BinaryReader reader)
        {
            if (reader.ReadByte() != Layers.Count) throw new IOException("The saved layer origins do not match the layer stack.");
            foreach (var layer in Layers)
            {
                byte flags = reader.ReadByte();
                layer.Imported = (flags & 1) != 0;
                layer.Baked = (flags & 2) != 0;
                layer.SkinSource = (SkinLayerSource)((flags >> 2) & 3);
                layer.IsNativeSkinLayer = HasSeparatedSkinBase && (flags & 16) != 0 && layer.SkinSource != SkinLayerSource.None;
                layer.LinearSkinBlend = (flags & 32) != 0;
            }
        }

        private void WriteDocument(BinaryWriter writer, int version)
        {
            writer.Write(Width); writer.Write(Height);
            if (version >= 10)
            {
                writer.Write(atlasX.Source); writer.Write(atlasX.Canvas); writer.Write(atlasY.Source); writer.Write(atlasY.Canvas); writer.Write(atlasRepeats);
            }
            else if (version == 9) { writer.Write(AtlasColumns); writer.Write(AtlasRows); writer.Write(atlasRepeats); }
            writer.Write(Identity ?? ""); writer.Write(Property ?? ""); writer.Write(Original.Length); writer.Write(Original);
            if (version >= 12) writer.Write(HasSeparatedSkinBase);
            if (version >= 11)
            {
                writer.Write(UvBaseCoverage != null);
                if (UvBaseCoverage != null) writer.Write(UvBaseCoverage);
            }
            writer.Write(MirrorX);writer.Write(MirrorY);writer.Write(TrueMirror);writer.Write(MirrorU);writer.Write(MirrorV);
            writer.Write(UvMirrorX);writer.Write(UvMirrorY);writer.Write(UvMirrorU);writer.Write(UvMirrorV);
            writer.Write(ActiveLayer); writer.Write(Layers.Count);
            foreach (var layer in Layers)
            {
                writer.Write(layer.Name ?? "Layer"); writer.Write(layer.Visible); writer.Write(layer.Locked); writer.Write(layer.Opacity);
                if (version >= 3) writer.Write(layer.IsOriginal);
                if (version >= 4) writer.Write(layer.Saturation);
                if (version >= 5) { writer.Write(layer.Brightness); writer.Write(layer.Contrast); }
                if (version >= 6) writer.Write(layer.Blend);
                if (version >= 7) { writer.Write(layer.Hue); writer.Write(layer.LockTransparency); }
                if (version >= 8) { writer.Write(layer.IsMask); writer.Write(layer.MaskInverted); writer.Write(layer.ClipToBelow); }
                if (layer.IsOriginal)
                {
                    // Unchanged tiles are rebuilt from the saved base when loading.
                    var changed = OriginalDiffs(layer);
                    writer.Write(changed.Count); foreach (int key in changed) { writer.Write(key); writer.Write(layer.Tiles[key]); }
                    continue;
                }
                writer.Write(layer.Tiles.Count); foreach (var tile in layer.Tiles) { writer.Write(tile.Key); writer.Write(tile.Value); }
            }
        }
        internal static TexturePaintDocument Load(Stream stream, string expectedIdentity, string expectedProperty)
        { return Load(stream, expectedIdentity, expectedProperty, null, null); }
        internal static TexturePaintDocument Load(Stream stream, string expectedIdentity, string expectedProperty, Action<int,int> reservePixels)
        { return Load(stream, expectedIdentity, expectedProperty, reservePixels, null); }
        internal static TexturePaintDocument Load(Stream stream, string expectedIdentity, string expectedProperty, Action<int,int> reservePixels, Action<long> reservePaint)
        {
            using (var compressed = new GZipStream(stream, CompressionMode.Decompress, true))
            using (var reader = new BinaryReader(compressed))
            {
                if (ReadBoundedString(reader,64) != "ClothingFitPaint") throw new IOException("This is not a supported Clothing Fit texture-edits file.");
                int version = reader.ReadInt32(); if (version < 1 || version > 14) throw new IOException("This texture-edits file uses a newer format.");
                long reservedPaint = 0;
                TexturePaintDocument doc = ReadDocument(reader, expectedIdentity, expectedProperty, reservePixels, reservePaint, ref reservedPaint, version);
                if (version >= 2 && reader.ReadBoolean())
                {
                    if (doc.Property != "_MainTex") throw new IOException("Only a main texture may contain linked overtex1 edits.");
                    doc.Companion = ReadDocument(reader, expectedIdentity, "_overtex1", reservePixels, reservePaint, ref reservedPaint, version);
                    if (doc.Companion.Layers.Count != doc.Layers.Count) throw new IOException("Linked texture layers do not match.");
                    doc.SyncCompanion();
                }
                // Legacy payloads have no origin record. Their names and pixels do not
                // distinguish an import or a bake from an ordinary painted layer.
                if (version >= 13) doc.roomBackup = RoomBackup.Read(reader, reservePaint, reservedPaint,version);
                byte[] tag = reader.ReadBytes(LayerOriginTag.Length);
                if (tag.SequenceEqual(LayerOriginTag))
                {
                    doc.ReadLayerOrigins(reader);
                    if (doc.Companion != null) doc.Companion.ReadLayerOrigins(reader);
                }
                return doc;
            }
        }
        private static AtlasAxis ReadAtlasAxis(BinaryReader reader)
        {
            int source=reader.ReadInt32(),canvas=reader.ReadInt32();
            if(source<1 || canvas<source || canvas>4096)throw new IOException("The saved texture has an invalid UV atlas layout.");
            return new AtlasAxis(source,canvas);
        }
        private static TexturePaintDocument ReadDocument(BinaryReader reader, string expectedIdentity, string expectedProperty, Action<int,int> reservePixels, Action<long> reservePaint, ref long reservedPaint, int version)
        {
                int width = reader.ReadInt32(), height = reader.ReadInt32();
                if (width < 1 || height < 1 || width > 4096 || height > 4096) throw new IOException("The saved texture has invalid dimensions.");
                var axisX=new AtlasAxis(1,1);var axisY=new AtlasAxis(1,1);bool repeats=false;
                if(version>=10)
                {
                    axisX=ReadAtlasAxis(reader);axisY=ReadAtlasAxis(reader);repeats=reader.ReadBoolean();
                }
                else if(version==9)
                {
                    int columns=reader.ReadInt32(),rows=reader.ReadInt32();repeats=reader.ReadBoolean();
                    if(!ValidAtlasFactor(columns) || !ValidAtlasFactor(rows))
                        throw new IOException("The saved texture has an invalid UV atlas layout.");
                    axisX=new AtlasAxis(1,columns);axisY=new AtlasAxis(1,rows);
                }
                string identity = ReadBoundedString(reader,4096), property = ReadBoundedString(reader,256);
                if (identity != expectedIdentity || property != expectedProperty) throw new IOException("Choose the mesh, material slot and texture these edits were saved for before loading them.");
                int length = reader.ReadInt32(); if (length != width * height * 4) throw new IOException("The saved texture pixels are invalid.");
                if(reservePixels!=null)reservePixels(width,height);
                byte[] bytes = ReadExact(reader, length);
                var doc = new TexturePaintDocument(width, height, bytes, identity, property, true) { LoadedFromFile = true, atlasX=axisX,atlasY=axisY, atlasRepeats = repeats };
                if (version >= 12 && reader.ReadBoolean())
                {
                    if (property != "_MainTex") throw new IOException("A separated skin base requires a Main texture.");
                    doc.HasSeparatedSkinBase = true;
                }
                if (version >= 11 && reader.ReadBoolean())
                {
                    int countBytes = (width * height + 7) / 8;
                    reservedPaint += countBytes;
                    if (reservePaint != null) reservePaint(reservedPaint);
                    doc.UvBaseCoverage = ReadExact(reader, countBytes);
                }
                if(version>=4){doc.MirrorX=reader.ReadBoolean();doc.MirrorY=reader.ReadBoolean();doc.TrueMirror=reader.ReadBoolean();doc.MirrorU=reader.ReadSingle();doc.MirrorV=reader.ReadSingle();
                doc.UvMirrorX=reader.ReadBoolean();doc.UvMirrorY=reader.ReadBoolean();doc.UvMirrorU=reader.ReadSingle();doc.UvMirrorV=reader.ReadSingle();
                if(float.IsNaN(doc.UvMirrorU)||float.IsNaN(doc.UvMirrorV)||doc.UvMirrorU<0||doc.UvMirrorU>1||doc.UvMirrorV<0||doc.UvMirrorV>1)throw new IOException("Invalid UV mirror position.");
                if(float.IsNaN(doc.MirrorU)||float.IsNaN(doc.MirrorV)||doc.MirrorU<0||doc.MirrorU>1||doc.MirrorV<0||doc.MirrorV>1)throw new IOException("Invalid mirror position.");}
                int active = reader.ReadInt32(), count = reader.ReadInt32();
                if (count < 1 || count > MaxLayers || active < 0 || active >= count) throw new IOException("Invalid layer count.");
                doc.Layers.Clear(); long totalBytes = 0;
                int maxTiles = ((width + TileSize - 1) / TileSize) * ((height + TileSize - 1) / TileSize);
                for (int i = 0; i < count; i++)
                {
                    var layer = new TexturePaintLayer(ReadBoundedString(reader,512)) { Visible = reader.ReadBoolean(), Locked = reader.ReadBoolean(), Opacity = reader.ReadSingle() };
                    if (version >= 3) layer.IsOriginal = reader.ReadBoolean();
                    if (layer.IsOriginal) layer.Name = OriginalLayerName; // By Claude: older saves named it "Original texture"
                    if (version >= 4) layer.Saturation = reader.ReadSingle();
                    if(float.IsNaN(layer.Saturation)||layer.Saturation<0||layer.Saturation>2)throw new IOException("Invalid layer saturation.");
                    if (version >= 5) { layer.Brightness = reader.ReadSingle(); layer.Contrast = reader.ReadSingle(); }
                    if(float.IsNaN(layer.Brightness)||layer.Brightness<-1||layer.Brightness>1||float.IsNaN(layer.Contrast)||layer.Contrast<0||layer.Contrast>2)throw new IOException("Invalid layer brightness or contrast.");
                    if (version >= 6) { layer.Blend = reader.ReadInt32(); if (layer.Blend < 0 || layer.Blend >= BlendNames.Length) throw new IOException("Invalid layer blend mode."); }
                    if (version >= 7)
                    {
                        layer.Hue = reader.ReadSingle(); layer.LockTransparency = reader.ReadBoolean();
                        if (float.IsNaN(layer.Hue) || layer.Hue < -180 || layer.Hue > 180) throw new IOException("Invalid layer hue.");
                        layer.Hue = QuantizedHue(layer.Hue);
                    }
                    if (version >= 8)
                    {
                        layer.IsMask = reader.ReadBoolean(); layer.MaskInverted = reader.ReadBoolean(); layer.ClipToBelow = reader.ReadBoolean();
                        bool belowUsable = doc.Layers.Count > 0 && !doc.Layers[doc.Layers.Count - 1].IsMask && !doc.Layers[doc.Layers.Count - 1].IsOriginal;
                        if ((layer.IsMask && (layer.IsOriginal || !belowUsable || layer.ClipToBelow)) || (layer.MaskInverted && !layer.IsMask) || (layer.ClipToBelow && layer.IsOriginal))
                            throw new IOException("Invalid layer mask or clipping.");
                    }
                    if (layer.Name.Length > 512 || float.IsNaN(layer.Opacity) || layer.Opacity < 0 || layer.Opacity > 1) throw new IOException("Invalid layer settings.");
                    int tileCount = reader.ReadInt32(); if (tileCount < 0 || tileCount > maxTiles) throw new IOException("Invalid tile count.");
                    totalBytes += (long)tileCount * TileBytes; if (totalBytes > MaxEditableBytes) throw new IOException("These saved edits exceed the 256 MB editable-paint limit.");
                    if(reservePaint!=null)reservePaint(reservedPaint + totalBytes);
                    for (int t = 0; t < tileCount; t++)
                    {
                        int key = reader.ReadInt32(); if (key < 0 || key >= maxTiles || layer.Tiles.ContainsKey(key)) throw new IOException("Invalid paint tile.");
                        layer.Tiles.Add(key, ReadExact(reader, TileBytes));
                    }
                    if (layer.IsOriginal)
                    {
                        if (doc.Layers.Count != 0 || doc.UsesOriginalLayer) throw new IOException("The saved Base texture layer is not at the bottom of the stack.");
                        totalBytes += (long)(maxTiles - layer.Tiles.Count) * TileBytes;
                        if (totalBytes > MaxEditableBytes) throw new IOException("These saved edits exceed the 256 MB editable-paint limit.");
                        if(reservePaint!=null)reservePaint(reservedPaint + totalBytes);
                        doc.FillOriginalLayer(layer);
                    }
                    doc.Layers.Add(layer);
                }
                reservedPaint += totalBytes; doc.ActiveLayer = active; doc.RecomposeDirty(); return doc;
        }
        private static string ReadBoundedString(BinaryReader reader,int maximumBytes)
        {
            // BinaryWriter strings use a 7-bit byte count. Validate it before
            // allocating so corrupt saved metadata cannot request huge arrays.
            int count=0;
            for(int shift=0;shift<=28;shift+=7)
            {
                byte part=reader.ReadByte();
                if(shift==28&&(part&0xf8)!=0)throw new IOException("The saved edits contain an invalid text length.");
                count|=(part&127)<<shift;
                if((part&128)==0)
                {
                    if(count<0||count>maximumBytes)throw new IOException("The saved edits contain text beyond the supported length.");
                    try{return new UTF8Encoding(false,true).GetString(ReadExact(reader,count));}
                    catch(DecoderFallbackException){throw new IOException("The saved edits contain unreadable text.");}
                }
            }
            throw new IOException("The saved edits contain an invalid text length.");
        }
        private static byte[] ReadExact(BinaryReader reader, int length) { byte[] bytes = reader.ReadBytes(length); if (bytes.Length != length) throw new EndOfStreamException("The texture-edits file is incomplete."); return bytes; }
    }
}


