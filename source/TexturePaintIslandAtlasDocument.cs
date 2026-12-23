using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // Keep the original rectangle as a ratio on each axis. Resizing a 35/53 atlas
        // down and up must not accumulate a one-pixel error in the refresh footprint.
        private struct AtlasAxis
        {
            internal readonly int Source, Canvas;
            internal AtlasAxis(int source, int canvas) { Source=source; Canvas=canvas; }
            internal int Pixels(int size) { return Math.Max(1,(Source*size+Canvas/2)/Canvas); }
            internal int LegacyFactor { get { return Canvas%Source==0 && ValidAtlasFactor(Canvas/Source) ? Canvas/Source : 0; } }
            internal AtlasAxis Grow(int from,int to) { return from==to ? this : new AtlasAxis(Pixels(from),to); }
        }
        private AtlasAxis atlasX=new AtlasAxis(1,1), atlasY=new AtlasAxis(1,1);
        private bool atlasRepeats;
        internal int AtlasColumns { get { return atlasX.LegacyFactor; } }
        internal int AtlasRows { get { return atlasY.LegacyFactor; } }
        internal bool AtlasExpanded { get { return atlasX.Source!=atlasX.Canvas || atlasY.Source!=atlasY.Canvas; } }
        internal int AtlasBaseWidth { get { return atlasX.Pixels(Width); } }
        internal int AtlasBaseHeight { get { return atlasY.Pixels(Height); } }
        private static bool ValidAtlasFactor(int value) { return value > 0 && value <= 4096 && (value & (value - 1)) == 0; }

        // A changed game texture still describes the unexpanded portion. Keep paintable space,
        // prior expansions and the byte layout of packed maps while replacing that rectangle.
        internal byte[] AtlasReplacementBase(byte[] pixels)
        {
            int w = AtlasBaseWidth, h = AtlasBaseHeight;
            if (pixels == null || pixels.LongLength != 4L * w * h)
                throw new ArgumentException("The source pixels do not fit this texture's original atlas area.");
            var result = (byte[])Original.Clone();
            CopyAtlasRows(pixels, w, h, result, Width, 4);
            VisitAtlasGutter(w, h, Width, Height, atlasRepeats, delegate(int x, int y, int sx, int sy) {
                Buffer.BlockCopy(pixels, (sy * w + sx) * 4, result, (y * Width + x) * 4, 4);
            });
            return result;
        }

        internal Action PrepareLayeredIslandAtlasSize(int width, int height,
            Func<TexturePaintDocument, int, int, UvTextureCopy.PixelMap> mapFor, out long extraBytes,
            Func<TexturePaintDocument, bool> repeats = null, bool preserveCompanionCanvas = false,
            string actionName = "Make room for selected island", Action<long> checkWorkspace = null, UvResetBatch reset = null)
        {
            if (mapFor == null || width < Width || height < Height || (width != Width && height != Height))
                throw new ArgumentException("Choose existing space or expand one side of the canvas.");
            if (width > 4096 || height > 4096)
                throw new InvalidOperationException("The expanded texture exceeds the 4096 pixel canvas limit.");

            if (InStroke || HasPendingOpacity || (Companion != null && (Companion.InStroke || Companion.HasPendingOpacity)))
                throw new InvalidOperationException("Finish the current stroke or layer adjustment before moving an island.");
            Action<long> check = checkWorkspace ?? CheckOperationMemory;
            extraBytes = 0;
            Change pending = PrepareAtlasImage(width, height, mapFor, repeats, actionName, check, ref extraBytes);
            if (Companion != null && !preserveCompanionCanvas)
            {
                int childWidth = ScaledAtlasSize(Companion.Width, width, Width);
                int childHeight = ScaledAtlasSize(Companion.Height, height, Height);
                var linked = Companion.PrepareAtlasImage(childWidth, childHeight, mapFor, repeats, actionName, check, ref extraBytes);
                if (linked != null)
                {
                    if (pending == null) pending = AtlasStackChange(actionName);
                    pending.Linked = linked;
                }
            }
            if (pending == null) return delegate {};
            if (reset != null)
            {
                var backup = reset.Prepare(this);
                if(pending.OldResolution==null) pending.OldResolution=RoomResolution();
                if(pending.NewResolution==null) pending.NewResolution=RoomResolution();
                pending.OldResolution.ChangeRoomBackup = pending.NewResolution.ChangeRoomBackup = true;
                pending.OldResolution.Backup = roomBackup;
                pending.NewResolution.Backup = backup;
                if(roomBackup==null) { extraBytes += backup.Data.LongLength; pending.Bytes += backup.Data.LongLength; }
            }
            check(extraBytes);
            var install = PrepareResizeInstallation(pending);
            var node = new LinkedListNode<Change>(pending);
            return delegate { install(); Push(pending, node); };
        }

        private Change AtlasStackChange(string actionName)
        {
            return new Change { OldLayers = CopyLayers(), NewLayers = CopyLayers(),
                OldActive = ActiveLayer, NewActive = ActiveLayer, ActionName = actionName };
        }

        private static int ScaledAtlasSize(int size,int output,int input)
        {
            long scaled=(long)size*output;
            if(scaled%input!=0)
                throw new InvalidOperationException("The expanded width does not align to whole pixels on the linked texture.");
            if(scaled/input>4096)
                throw new InvalidOperationException("The linked texture would exceed the 4096 pixel canvas limit.");
            return (int)(scaled/input);
        }

        private Change PrepareAtlasImage(int w, int h,
            Func<TexturePaintDocument, int, int, UvTextureCopy.PixelMap> mapFor, Func<TexturePaintDocument, bool> repeats,
            string actionName, Action<long> check, ref long extraBytes)
        {
            bool expand = w != Width || h != Height;
            var map = mapFor(this, w, h);
            if (map != null && map.Count == 0) map = null;
            if (!expand && map == null) return null;
            bool repeat = expand ? repeats != null && repeats(this) : atlasRepeats;

            long texels = (long)w * h;
            long canvasBytes = texels * 8; // Base pixels plus the composed texture.
            if (expand && ColorSelectionMask != null) canvasBytes += texels;
            if (map != null || UvBaseCoverage != null) canvasBytes += (texels + 7) / 8;
            long mapBytes = map == null ? 0 : map.MemoryBytes;
            long baseTileBudget = expand && UsesOriginalLayer ? (long)((w+31)/32)*((h+31)/32)*TileBytes : 0;
            check(extraBytes + canvasBytes + mapBytes + baseTileBudget);

            var change = AtlasStackChange(actionName);
            change.OldResolution = new ResolutionState { Width=Width, Height=Height, Original=Original, Selection=ColorSelectionMask,
                AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats, UvBaseCoverage=UvBaseCoverage };
            byte[] pixels = expand ? ExpandedAtlasBase(w, h, repeat) : (byte[])Original.Clone();
            byte[] coverage = map == null && UvBaseCoverage == null ? null : AtlasBaseCoverage(w, h, repeat);
            if (map != null) map.ApplyBase(Original, pixels, coverage);
            byte[] selection = ColorSelectionMask;
            if (expand && selection != null)
            {
                selection = new byte[w*h];
                CopyAtlasRows(ColorSelectionMask, Width, Height, selection, w, 1);
            }
            change.NewResolution = new ResolutionState { Width=w, Height=h, Original=pixels, Selection=selection,
                AtlasX=atlasX.Grow(Width,w), AtlasY=atlasY.Grow(Height,h), AtlasRepeats=repeat, UvBaseCoverage=coverage };
            extraBytes += canvasBytes;
            change.Bytes = Original.LongLength + pixels.LongLength +
                (UvBaseCoverage == null ? 0 : UvBaseCoverage.LongLength) + (coverage == null ? 0 : coverage.LongLength);
            if (expand && selection != null) change.Bytes += ColorSelectionMask.LongLength + selection.LongLength;

            for (int i = 0; i < Layers.Count; i++)
            {
                var source = Layers[i];
                var destination = expand ? AtlasLayer(source, change.NewResolution, repeat, ref extraBytes) : change.NewLayers[i];
                if (map != null)
                {
                    long allocated = extraBytes + mapBytes;
                    extraBytes += map.ApplyLayer(source, destination, delegate(long bytes) { check(allocated + bytes); return true; });
                }
                change.NewLayers[i] = destination;
            }
            long newBytes = LayerBytes(change.NewLayers);
            if (newBytes > MaxEditableBytes)
                throw new InvalidOperationException("The moved layers exceed the editable texture size limit.");
            change.Bytes += newBytes + LayerBytes(change.OldLayers);
            return change;
        }

        private static bool AllWhite(byte[] pixels)
        {
            for (int i = 0; i < pixels.Length; i++) if (pixels[i] != 255) return false;
            return true;
        }

        private byte[] ExpandedAtlasBase(int w, int h, bool repeat)
        {
            var pixels = new byte[checked(w*h*4)];
            if (IsNormalMap) NormalPaintMath.FillFlat(pixels, NormalLinear);
            else if (Property == "_AlphaMask") for (int i=0; i<pixels.Length; ++i) pixels[i]=255;
            else if (Property == "_ColorMask") for (int i=3; i<pixels.Length; i+=4) pixels[i]=255;
            else if (Property != "_MainTex" && AllWhite(Original)) for (int i=0; i<pixels.Length; ++i) pixels[i]=255; // By Claude (0.50.275): a blank custom slot stays white all over
            CopyAtlasRows(Original, Width, Height, pixels, w, 4);
            VisitNewAtlasGutter(w,h,repeat,delegate(int x,int y,int sx,int sy) {
                Buffer.BlockCopy(Original,(sy*Width+sx)*4,pixels,(y*w+x)*4,4);
            });
            return pixels;
        }

        private byte[] AtlasBaseCoverage(int w, int h, bool repeat)
        {
            // The protected base is refreshed from the garment. Remember precisely
            // which destination pixels belong to the project, even in old UV space.
            var result = new byte[(w*h+7)/8];
            if (UvBaseCoverage == null) return result;
            if (w == Width && h == Height)
            {
                Buffer.BlockCopy(UvBaseCoverage,0,result,0,result.Length);
                return result;
            }
            // Widths can be odd. Copy whole covered spans without visiting empty
            // bytes; repeated expansions may contain only one small moved island.
            for (int i = 0; i < UvBaseCoverage.Length; i++)
            {
                int bits = UvBaseCoverage[i];
                for (int bit = 0; bits != 0; bit++, bits >>= 1)
                {
                    if ((bits & 1) == 0) continue;
                    int from = i * 8 + bit;
                    if (from >= Width * Height) break;
                    int to = from / Width * w + from % Width;
                    result[to >> 3] |= (byte)(1 << (to & 7));
                }
            }
            VisitNewAtlasGutter(w,h,repeat,delegate(int x,int y,int sx,int sy) {
                if (!HasUvBaseBit(UvBaseCoverage, sy * Width + sx)) return;
                int to = y * w + x;
                result[to >> 3] |= (byte)(1 << (to & 7));
            });
            return result;
        }

        private static void CopyAtlasRows(byte[] src, int w, int h, byte[] dst, int dw, int stride)
        {
            for (int y = 0; y < h; y++) Buffer.BlockCopy(src, y*w*stride, dst, y*dw*stride, w*stride);
        }

        private void VisitNewAtlasGutter(int width,int height,bool repeat,Action<int,int,int,int> visit)
        {
            // Fill only newly allocated pixels at the real source edges. Prior strips may
            // contain moved islands or deliberate 2D edits, including on their outer edge.
            VisitAtlasGutter(AtlasBaseWidth,AtlasBaseHeight,width,height,repeat,delegate(int x,int y,int sx,int sy) {
                if(x>=Width || y>=Height)visit(x,y,sx,sy);
            });
        }

        private static void VisitAtlasGutter(int w, int h, int dw, int dh, bool repeat, Action<int,int,int,int> visit)
        {
            // Keep texture filtering across original edges intact. Repeated textures also
            // sample the far edge of the expanded canvas when the old UV is at zero.
            if (dw > w)
                VisitAtlasEdge(w, dw, repeat, delegate(int x, int sourceX) {
                    for (int y = 0; y < h; y++) visit(x, y, sourceX, y);
                });
            if (dh > h)
                VisitAtlasEdge(h, dh, repeat, delegate(int y, int sourceY) {
                    for (int x = 0; x < w; x++) visit(x, y, x, sourceY);
                    // A source refresh can follow separate horizontal and vertical expansions.
                    if (dw > w) VisitAtlasEdge(w, dw, repeat, delegate(int x, int sourceX) { visit(x, y, sourceX, sourceY); });
                });
        }

        private static void VisitAtlasEdge(int size, int expandedSize, bool repeat, Action<int,int> visit)
        {
            int end = Math.Min(expandedSize, size + UvTextureCopy.Padding);
            for (int i = size; i < end; i++) visit(i, repeat ? (i - size) % size : size - 1);
            if (!repeat) return;
            for (int i = Math.Max(end, expandedSize - UvTextureCopy.Padding); i < expandedSize; i++)
                visit(i, ((i - expandedSize) % size + size) % size);
        }

        private TexturePaintLayer AtlasLayer(TexturePaintLayer layer, ResolutionState next, bool repeat, ref long added)
        {
            var result = layer.Copy();
            result.Tiles.Clear(); result.Differs=null; result.ContentPixels=-1;
            int newCols=(next.Width+TileSize-1)/TileSize, rows=(next.Height+TileSize-1)/TileSize;
            var owned=new HashSet<int>();
            foreach (var pair in layer.Tiles)
            {
                int x=pair.Key%columns, y=pair.Key/columns;
                int key=y*newCols+x;
                if ((next.Width>Width && (x+1)*TileSize>Width) || (next.Height>Height && (y+1)*TileSize>Height))
                {
                    // Padding in a partial old tile becomes real pixels after growth.
                    var data=layer.IsOriginal ? AtlasBaseTile(next,x,y) : new byte[TileBytes];
                    int valid=Math.Min(TileSize, Width-x*TileSize)*8;
                    for(int row=0;row<Math.Min(TileSize,Height-y*TileSize);row++)
                        Buffer.BlockCopy(pair.Value,row*TileSize*8,data,row*TileSize*8,valid);
                    result.Tiles.Add(key,data); owned.Add(key);
                }
                else result.Tiles.Add(key,pair.Value);
            }
            if (layer.IsOriginal)
                for (int y=0;y<rows;y++) for(int x=0;x<newCols;x++)
                {
                    int key=y*newCols+x;
                    if (!result.Tiles.ContainsKey(key)) { result.Tiles.Add(key,AtlasBaseTile(next,x,y)); owned.Add(key); }
                }
            if (layer.Tiles.Count>0)
                VisitNewAtlasGutter(next.Width,next.Height,repeat,delegate(int x,int y,int sx,int sy) {
                    byte[] source;
                    if (!layer.Tiles.TryGetValue(sy/TileSize*columns+sx/TileSize,out source)) return;
                    int at=((sy%TileSize)*TileSize+sx%TileSize)*8;
                    if (source[at+4]==0 && source[at+5]==0 && source[at+6]==0 && source[at+7]==0 && !layer.IsOriginal) return;
                    int key=y/TileSize*newCols+x/TileSize;
                    byte[] dest;
                    if (!result.Tiles.TryGetValue(key,out dest)) { dest=new byte[TileBytes]; result.Tiles.Add(key,dest); owned.Add(key); }
                    else if (owned.Add(key)) { dest=(byte[])dest.Clone(); result.Tiles[key]=dest; }
                    Buffer.BlockCopy(source,at,dest,((y%TileSize)*TileSize+x%TileSize)*8,8);
                });
            added+=(long)owned.Count*TileBytes;
            return result;
        }

        private static byte[] AtlasBaseTile(ResolutionState next,int tileX,int tileY)
        {
            byte[] tile=new byte[TileBytes];
            for(int y=tileY*TileSize; y<Math.Min(next.Height,(tileY+1)*TileSize); y++)
                for(int x=tileX*TileSize; x<Math.Min(next.Width,(tileX+1)*TileSize); x++)
                {
                    int dst=((y%TileSize)*TileSize+x%TileSize)*8;
                    Buffer.BlockCopy(next.Original,(y*next.Width+x)*4,tile,dst,4);
                    tile[dst+4]=tile[dst+5]=tile[dst+6]=tile[dst+7]=255;
                }
            return tile;
        }
    }
}
