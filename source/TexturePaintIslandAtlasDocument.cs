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

        internal Action PrepareIslandAtlas(int factorX, int factorY,
            Func<TexturePaintDocument,int,int,Dictionary<int,byte[]>> copyPixels, out long extraBytes,
            Func<TexturePaintDocument,bool> repeats = null, bool preserveCompanionCanvas = false)
        {
            if (factorX < 1 || factorY < 1 || factorX > 2 || factorY > 2 || factorX + factorY > 3 || copyPixels == null)
                throw new ArgumentException("Choose existing space or expand one side of the canvas.");
            return PrepareIslandAtlasSize(checked(Width*factorX),checked(Height*factorY),copyPixels,out extraBytes,repeats,preserveCompanionCanvas);
        }

        internal Action PrepareIslandAtlasSize(int width,int height,
            Func<TexturePaintDocument,int,int,Dictionary<int,byte[]>> copyPixels,out long extraBytes,
            Func<TexturePaintDocument,bool> repeats=null,bool preserveCompanionCanvas=false)
        {
            if(copyPixels==null || width<Width || height<Height || (width!=Width && height!=Height))
                throw new ArgumentException("Choose existing space or expand one side of the canvas.");
            if(width>4096 || height>4096)throw new InvalidOperationException("The expanded texture exceeds the 4096 pixel canvas limit.");
            int linkedWidth=0,linkedHeight=0;
            if(Companion!=null)
            {
                linkedWidth=preserveCompanionCanvas ? Companion.Width : ScaledAtlasSize(Companion.Width,width,Width);
                linkedHeight=preserveCompanionCanvas ? Companion.Height : ScaledAtlasSize(Companion.Height,height,Height);
            }
            long estimate = 0;
            for (var image = this; image != null; image = image.Companion)
            {
                if (image.InStroke || image.HasPendingOpacity)
                    throw new InvalidOperationException("Finish the current stroke or layer adjustment before moving an island.");
                int w=image==this ? width : linkedWidth, h=image==this ? height : linkedHeight;
                if (w!=image.Width || h!=image.Height)
                {
                    estimate += (long)w * h * (image.ColorSelectionMask == null ? 8 : 9);
                    if (image.UsesOriginalLayer) estimate += (long)((w+31)/32)*((h+31)/32)*TileBytes;
                }
            }
            CheckOperationMemory(estimate);
            RecomposeDirty();
            if (Companion != null) Companion.RecomposeDirty();
            var copied = copyPixels(this,width,height);
            var linked = Companion == null || preserveCompanionCanvas ? null : copyPixels(Companion,linkedWidth,linkedHeight);
            bool addLayer = (copied != null && copied.Count > 0) || (linked != null && linked.Count > 0);
            extraBytes = 0;
            if (!addLayer && width==Width && height==Height) return delegate {};
            var pending = AtlasChange(width,height,copied, addLayer, repeats != null && repeats(this), ref extraBytes);
            if (Companion != null)
                pending.Linked = Companion.AtlasChange(linkedWidth,linkedHeight,linked, addLayer, !preserveCompanionCanvas && repeats != null && repeats(Companion), ref extraBytes);
            CheckOperationMemory(extraBytes);
            var install = PrepareResizeInstallation(pending);
            var node = new LinkedListNode<Change>(pending);
            return delegate { install(); Push(pending, node); };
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

        private Change AtlasChange(int w, int h, Dictionary<int,byte[]> copied, bool addLayer, bool repeat, ref long extraBytes)
        {
            if (addLayer && Layers.Count >= MaxLayers)
                throw new InvalidOperationException("The texture already has 16 layers. Free one layer before copying the island.");
            var change = new Change { OldLayers = CopyLayers(), OldActive = ActiveLayer, NewActive = addLayer ? Layers.Count : ActiveLayer,
                ActionName = "Make room for selected island", NewLayers = new List<TexturePaintLayer>() };
            bool expand = w!=Width || h!=Height;
            if (expand)
            {
                var pixels = new byte[checked(w * h * 4)];
                if (IsNormalMap) NormalPaintMath.FillFlat(pixels, NormalLinear);
                else if (Property == "_AlphaMask") for (int i=0; i<pixels.Length; ++i) pixels[i]=255;
                else if (Property == "_ColorMask") for (int i=3; i<pixels.Length; i+=4) pixels[i]=255;
                CopyAtlasRows(Original, Width, Height, pixels, w, 4);
                VisitNewAtlasGutter(w,h,repeat,delegate(int x,int y,int sx,int sy) {
                    Buffer.BlockCopy(Original, (sy * Width + sx)*4, pixels, (y*w+x)*4, 4);
                });
                byte[] selection = null;
                if (ColorSelectionMask != null)
                {
                    selection = new byte[w * h];
                    CopyAtlasRows(ColorSelectionMask, Width, Height, selection, w, 1);
                }
                change.OldResolution = new ResolutionState { Width=Width, Height=Height, Original=Original, Selection=ColorSelectionMask,
                    AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats };
                change.NewResolution = new ResolutionState { Width=w, Height=h, Original=pixels, Selection=selection,
                    AtlasX=atlasX.Grow(Width,w), AtlasY=atlasY.Grow(Height,h), AtlasRepeats=repeat };
                extraBytes += (long)w*h*(selection == null ? 8 : 9);
                change.Bytes += Original.LongLength + pixels.LongLength + (selection == null ? 0 : selection.LongLength + ColorSelectionMask.LongLength);
            }
            foreach (var layer in Layers)
                change.NewLayers.Add(expand ? AtlasLayer(layer, change.NewResolution, repeat, ref extraBytes) : layer.Copy());
            if (addLayer)
            {
                var copy = new TexturePaintLayer("Moved UVs");
                if (copied != null) foreach (var pair in copied) copy.Tiles.Add(pair.Key, pair.Value);
                extraBytes += (long)copy.Tiles.Count * TileBytes;
                change.NewLayers.Add(copy);
            }
            long newBytes = LayerBytes(change.NewLayers);
            if (newBytes > MaxEditableBytes) throw new InvalidOperationException("The expanded layers exceed the editable texture size limit.");
            change.Bytes += newBytes + LayerBytes(change.OldLayers);
            return change;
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
