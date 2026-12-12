using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        private sealed class ResolutionState
        {
            internal int Width, Height;
            internal AtlasAxis AtlasX, AtlasY;
            internal bool AtlasRepeats;
            internal bool ChangeRoomBackup;
            internal RoomBackup Backup;
            internal bool? SeparatedSkinBase;
            internal byte[] Original, Selection, UvBaseCoverage;
        }

        internal int VisibleLayerCount
        {
            get { int count = 0; foreach (var layer in Layers) if (layer.Visible && !layer.IsMask) count++; return count; } // By Claude (0.50.109): masks are not layers here
        }

        internal void CombineVisibleLayers()
        {
            EndStroke();
            if (VisibleLayerCount < 2) return;
            CheckOperationMemory(MergeEstimate());
            // Prepare both images before changing either stack. A failed allocation
            // must leave linked layers and their Undo history together.
            TexturePaintLayer merged = BuildVisibleLayer();
            TexturePaintLayer linked = Companion == null ? null : Companion.BuildVisibleLayer();
            Structural(delegate
            {
                ReplaceVisibleLayers(merged);
                if (Companion != null) Companion.Structural(delegate { Companion.ReplaceVisibleLayers(linked); });
            });
        }

        private long MergeEstimate()
        {
            long bytes = Original.LongLength;
            foreach (var layer in Layers) if (layer.Visible) bytes += (long)layer.Tiles.Count * TileBytes;
            return bytes + (Companion == null ? 0 : Companion.MergeEstimate());
        }

        // A layer specifies four independent coverage weights, separate from its RGBA values.
        // Accumulate its contribution without mixing any of the base texture into the paint.
        private struct LayerChannel
        {
            internal float Coverage, Premultiplied;
            internal void Add(float value, float amount)
            {
                Coverage += (1f-Coverage)*amount;
                Premultiplied += (value-Premultiplied)*amount;
            }

            internal void AddLinear(float value, float amount)
            {
                if (amount <= 0) return;
                float next = Coverage + (1f - Coverage) * amount;
                float mixed = Coverage <= 0 ? value : SkinMix(Premultiplied / Coverage, value, amount / next);
                Premultiplied = mixed * next;
                Coverage = next;
            }

            internal void Store(byte[] tile,int at,byte background,byte displayed)
            {
                if(Coverage<=0)return;
                byte coverage=Byte(Coverage);
                if(coverage==0 && displayed==background)return;
                if(coverage==0)coverage=1;
                byte value=RoundByte(Premultiplied/Coverage);
                if(Over(background,value,coverage)!=displayed)
                {
                    // Quantization of an 8-bit layer can shift a blended channel by one.
                    // Keep the closest representation that reproduces the current image.
                    if(Over(background,255,coverage)<displayed || Over(background,0,coverage)>displayed)
                    {
                        // A layer composited in linear light may need more ordinary RGBA
                        // coverage when it is baked into the merged, byte-blended layer.
                        int range = displayed > background ? 255 - background : background;
                        coverage = (byte)((Math.Abs(displayed - background) * 255 + range - 1) / range);
                    }
                    value=RoundByte(background+(displayed-background)*255f/coverage);
                }
                tile[at]=value;
                tile[at+4]=coverage;
            }

            private static byte Over(byte background,byte value,byte weight)
            { return RoundByte(background+(value-background)*weight*(1f/255f)); }
        }

        private struct LayerPaintPixel
        {
            internal LayerChannel Red, Green, Blue, Alpha;
        }

        private sealed class VisibleTileStack
        {
            // By Claude (0.50.109): gathered with masks and clipping (GatherCompose); without them the
            // weights are coverage x opacity, as before.
            private readonly ComposeEntry[] entries=new ComposeEntry[MaxLayers];
            private readonly float[] channelWeights=new float[MaxLayers*4];
            private int count;
            private static bool Read(TexturePaintLayer layer,int key,out byte[] tile){return layer.Tiles.TryGetValue(key,out tile);}

            internal bool Gather(List<TexturePaintLayer> layers,int key,bool skipOriginal=false)
            {
                for(int i=0;i<count;i++)entries[i]=default(ComposeEntry);
                count=GatherCompose(layers,key,Read,entries,skipOriginal,null);
                return count!=0;
            }

            internal LayerPaintPixel Sample(int at, bool skinOverlay = false)
            {
                var p=new LayerPaintPixel();
                ComposeWeights(entries,count,at,channelWeights);
                for(int i=0;i<count;i++)
                {
                    var tile=entries[i].Tile;var layer=entries[i].Layer;
                    float r,g,b; Adjust(tile,at,layer.Hue,layer.Saturation,layer.Brightness,layer.Contrast,out r,out g,out b);
                    // An RGBA placement stores source alpha in weight A. Its RGB weights
                    // were normalized for the flat document and can be 255 at a soft edge.
                    if (skinOverlay && layer.Imported && tile[at+3] == 255 && tile[at+4] > 0 &&
                        tile[at+4] >= tile[at+7] && tile[at+4] == tile[at+5] && tile[at+5] == tile[at+6])
                    {
                        float amount = channelWeights[i*4+3];
                        if (amount <= 0) continue;
                        float visibility = 1 - p.Alpha.Coverage + p.Alpha.Premultiplied / 255f;
                        float previous = visibility * Math.Max(p.Red.Coverage, Math.Max(p.Green.Coverage,p.Blue.Coverage));
                        p.Red.Premultiplied *= visibility;
                        p.Green.Premultiplied *= visibility;
                        p.Blue.Premultiplied *= visibility;
                        p.Red.Coverage = p.Green.Coverage = p.Blue.Coverage = previous;
                        p.Alpha = default(LayerChannel);
                        p.Red.Add(r,amount);
                        p.Green.Add(g,amount);
                        p.Blue.Add(b,amount);
                        continue;
                    }
                    if (layer.UsesLinearSkinBlend)
                    {
                        p.Red.AddLinear(r,channelWeights[i*4]);
                        p.Green.AddLinear(g,channelWeights[i*4+1]);
                        p.Blue.AddLinear(b,channelWeights[i*4+2]);
                    }
                    else
                    {
                        p.Red.Add(r,channelWeights[i*4]);
                        p.Green.Add(g,channelWeights[i*4+1]);
                        p.Blue.Add(b,channelWeights[i*4+2]);
                    }
                    p.Alpha.Add(tile[at+3],channelWeights[i*4+3]);
                }
                return p;
            }
        }

        private TexturePaintLayer BuildVisibleLayer()
        {
            RecomposeRegion(0,0,Width,Height);
            var merged=new TexturePaintLayer("Combined visible layers");
            var keys=new HashSet<int>();
            foreach(var layer in Layers)if(layer.Visible && layer.Opacity>0)keys.UnionWith(layer.Tiles.Keys);
            var stack=new VisibleTileStack();
            foreach(int key in keys)
            {
                if(!stack.Gather(Layers,key))continue;
                byte[] tile=new byte[TileBytes];
                int x0,y0,x1,y1;GetTileBounds(key,out x0,out y0,out x1,out y1);
                bool content=false;
                for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)
                {
                    int local=((y-y0)*TileSize+x-x0)*8, pixel=(y*Width+x)*4;
                    var p=stack.Sample(local);
                    p.Red.Store(tile,local,Original[pixel],Composite[pixel]);
                    p.Green.Store(tile,local+1,Original[pixel+1],Composite[pixel+1]);
                    p.Blue.Store(tile,local+2,Original[pixel+2],Composite[pixel+2]);
                    p.Alpha.Store(tile,local+3,Original[pixel+3],Composite[pixel+3]);
                    content|=HasCoverage(tile,local);
                }
                if(content)merged.Tiles.Add(key,tile);
            }
            return merged;
        }

        private void ReplaceVisibleLayers(TexturePaintLayer merged)
        {
            int insertion = 0;
            TexturePaintLayer original = null;
            // By Claude (0.50.109): a visible layer goes with its mask. A clipped layer whose base is hidden
            // shows nothing, so it is kept rather than lost.
            var remove = new bool[Layers.Count];
            bool baseVisible = false;
            for (int index = 0; index < Layers.Count; index++)
            {
                var layer = Layers[index];
                if (layer.IsMask) { remove[index] = index > 0 && remove[index - 1]; continue; }
                bool clipped = layer.ClipToBelow && !layer.IsOriginal;
                if (!clipped) baseVisible = layer.Visible;
                remove[index] = layer.Visible && (!clipped || baseVisible);
            }
            for (int index = Layers.Count - 1; index >= 0; index--)
                if (remove[index]) { insertion = index; if (Layers[index].IsOriginal) original = Layers[index]; Layers.RemoveAt(index); }
            // By Claude (0.37.0): combining over a visible Original texture layer bakes
            // the result into it; it keeps its name, lock state and bottom position.
            if (original != null)
            { merged.IsOriginal = true; merged.Name = original.Name; merged.Locked = original.Locked; merged.Differs = null; merged.ContentPixels = -1; }
            Layers.Insert(insertion, merged); ActiveLayer = insertion;
            RemoveOrphanMasks(); ClearImpossibleClips(); // By Claude (0.50.109)
            ActiveLayer = Math.Max(0, Math.Min(Layers.IndexOf(merged), Layers.Count - 1));
        }

        internal bool CanResize(bool doubleSize)
        {
            int width = doubleSize ? Width * 2 : Math.Max(1, Width / 2);
            int height = doubleSize ? Height * 2 : Math.Max(1, Height / 2);
            return width <= 4096 && height <= 4096 && (width != Width || height != Height) &&
                (Companion == null || Companion.CanResize(doubleSize));
        }

        internal void ResizeTexture(bool doubleSize)
        {
            EndStroke(); SyncCompanion();
            if (!CanResize(doubleSize)) throw new InvalidOperationException("Texture sizes must stay between 1 and 4096 pixels per side, including linked overtex1.");
            var kind=doubleSize?ResizeKind.Double:ResizeKind.Half;
            CheckOperationMemory(ResizeEstimate(kind));
            PendingResize(kind)();
        }

        private enum ResizeKind { Half, Double, Standard }
        internal static int ResolutionRevision { get; private set; }
        internal static void StandardDimensions(int sourceWidth,int sourceHeight,out int width,out int height)
        {
            long area=(long)sourceWidth*sourceHeight;
            // Rounding two proportional dimensions to whole texels changes area by
            // up to half their perimeter sum. Repeated clicks must not drift a pixel.
            if(Math.Abs(area-2048L*2048)<=(sourceWidth+sourceHeight)*.5+1)
            { width=sourceWidth;height=sourceHeight;return; }
            double scale=Math.Min(2048.0/Math.Sqrt(area),4096.0/Math.Max(sourceWidth,sourceHeight));
            width=Math.Max(1,(int)Math.Round(sourceWidth*scale));
            height=Math.Max(1,(int)Math.Round(sourceHeight*scale));
        }

        private void ResizeDimensions(ResizeKind kind,out int width,out int height)
        {
            if(kind==ResizeKind.Standard){StandardDimensions(Width,Height,out width,out height);return;}
            width=kind==ResizeKind.Double?Width*2:Math.Max(1,Width/2);
            height=kind==ResizeKind.Double?Height*2:Math.Max(1,Height/2);
        }

        internal static List<Action> PrepareStandardResizes(IList<TexturePaintDocument> roots,Action<long> checkWorkspace,long pixelAllowance)
        {
            // Prepare every base, layer stack and Undo snapshot before installing the first one.
            long estimate=0,pixelGrowth=0;
            foreach(var doc in roots)
            {
                if(doc.InStroke || doc.HasPendingOpacity || (doc.Companion!=null && (doc.Companion.InStroke || doc.Companion.HasPendingOpacity)))
                    throw new InvalidOperationException("Finish the current stroke before resizing textures.");
                estimate+=doc.ResizeEstimate(ResizeKind.Standard);
                for(var image=doc;image!=null;image=image.Companion)
                {
                    int w,h;StandardDimensions(image.Width,image.Height,out w,out h);
                    pixelGrowth+=8L*((long)w*h-(long)image.Width*image.Height);
                }
            }
            if(pixelGrowth>pixelAllowance)throw new InvalidOperationException("These sizes would exceed the painting workspace pixel limit. Close unused texture edits first.");
            checkWorkspace(estimate);
            var prepared=new List<Action>(roots.Count);
            foreach(var doc in roots)prepared.Add(doc.PendingResize(ResizeKind.Standard));
            return prepared;
        }

        private Action PendingResize(ResizeKind kind)
        {
            Change change = PrepareResize(kind);
            long paintBytes = LayerBytes(change.NewLayers) + (change.Linked == null ? 0 : LayerBytes(change.Linked.NewLayers));
            if (paintBytes > MaxEditableBytes)
                throw new InvalidOperationException("The resized layers exceed the editable texture size limit. Combine visible layers or close unused layers before enlarging.");
            Action install=PrepareResizeInstallation(change);
            var node=new LinkedListNode<Change>(change);
            return delegate { install(); Push(change,node); Modified=true; };
        }

        private Action PrepareResizeInstallation(Change change)
        {
            var live=new List<TexturePaintLayer>(change.NewLayers.Count);
            foreach(var layer in change.NewLayers)live.Add(layer.Copy());
            Action linked=change.Linked==null?null:Companion.PrepareResizeInstallation(change.Linked);
            return delegate {
                if(change.RemovedCompanion!=null)Companion=null;
                if(linked!=null)linked();
                if(change.NewResolution!=null)ApplyResolution(change.NewResolution);
                Layers.Clear();Layers.AddRange(live);ActiveLayer=change.NewActive;
                Modified=true;estimateDirty=true;AdvanceGpuRevision();DirtyAll();SyncCompanion();
            };
        }

        private void CheckOperationMemory(long bytes)
        {
            if (MemoryAllowance != null && !MemoryAllowance(bytes))
                throw new InvalidOperationException("There is not enough painting workspace memory for this change and its Undo. Save and close another texture edit first.");
        }

        private long ResizeEstimate(ResizeKind kind)
        {
            int width,height; ResizeDimensions(kind,out width,out height);
            long linked=Companion==null?0:Companion.ResizeEstimate(kind);
            if(width==Width && height==Height)return linked;
            long bytes = (long)width * height * (ColorSelectionMask == null ? 8 : 9);
            if (UvBaseCoverage != null) bytes += (width * height + 7) / 8;
            foreach (var layer in Layers) bytes += (long)ResizedTileKeys(layer, width, height).Count * TileBytes;
            return bytes+linked;
        }

        private Change PrepareResize(ResizeKind kind)
        {
            int width,height; ResizeDimensions(kind,out width,out height);
            Change linked=Companion==null?null:Companion.PrepareResize(kind);
            if(width==Width && height==Height)
            {
                var unchanged=CopyLayers();
                return new Change { OldLayers=unchanged, NewLayers=unchanged, OldActive=ActiveLayer, NewActive=ActiveLayer, Linked=linked };
            }
            var change = new Change {
                OldLayers = CopyLayers(), NewLayers = new List<TexturePaintLayer>(),
                OldActive = ActiveLayer, NewActive = ActiveLayer,
                OldResolution = new ResolutionState { Width = Width, Height = Height, Original = Original, Selection = ColorSelectionMask, UvBaseCoverage = UvBaseCoverage, AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats },
                NewResolution = new ResolutionState { Width = width, Height = height, Original = ResizeBase(width, height), Selection = ResizeColorSelection(width,height), UvBaseCoverage = ResizeUvBaseCoverage(width,height), AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats }
            };
            foreach (var layer in Layers) change.NewLayers.Add(ResizeLayer(layer, width, height));
            change.Bytes = Original.LongLength + change.NewResolution.Original.LongLength + LayerBytes(change.OldLayers) + LayerBytes(change.NewLayers) + (ColorSelectionMask == null ? 0 : ColorSelectionMask.LongLength + change.NewResolution.Selection.LongLength);
            change.Bytes += UvCoverageHistoryBytes(change);
            change.Linked=linked;
            return change;
        }

        private void ApplyResolution(ResolutionState state)
        {
            unchecked { ++ResolutionRevision; ++SelectionLayoutRevision; } // By Claude (0.50.235): the master selection link no longer fits
            if (state.ChangeRoomBackup) roomBackup = state.Backup;
            Width = state.Width; Height = state.Height; Original = state.Original;
            UvBaseCoverage = state.UvBaseCoverage;
            if (state.SeparatedSkinBase.HasValue) HasSeparatedSkinBase = state.SeparatedSkinBase.Value;
            // Ordinary resolution changes keep the existing fraction occupied by the source.
            atlasX=state.AtlasX; atlasY=state.AtlasY; atlasRepeats=state.AtlasRepeats;
            columns = (Width + TileSize - 1) / TileSize; Composite = Original;
            SetColorSelection(state.Selection);
            ClearStrokeTile(); dirtyTiles.Clear();
        }

        private byte[] ResizeColorSelection(int width,int height)
        {
            if(ColorSelectionMask==null)return null;
            var result=new byte[width*height];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)
                result[y*width+x]=ColorSelectionMask[Math.Min(Height-1,(int)((y+.5)*Height/height))*Width+Math.Min(Width-1,(int)((x+.5)*Width/width))];
            return result;
        }
        private byte[] ResizeBase(int width, int height, byte[] result = null, byte[] onlyCovered = null)
        {
            if (result == null) result = new byte[checked(width * height * 4)];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
            {
                if (onlyCovered != null && !HasUvBaseBit(onlyCovered, y * width + x)) continue;
                int x0, x1, y0, y1; float fx, fy;
                ResizeTaps(x, width, Width, out x0, out x1, out fx);
                ResizeTaps(y, height, Height, out y0, out y1, out fy);
                for (int channel = 0; channel < 4; channel++)
                {
                    float top = Original[(y0 * Width + x0) * 4 + channel] * (1 - fx) + Original[(y0 * Width + x1) * 4 + channel] * fx;
                    float bottom = Original[(y1 * Width + x0) * 4 + channel] * (1 - fx) + Original[(y1 * Width + x1) * 4 + channel] * fx;
                    result[(y * width + x) * 4 + channel] = RoundByte(top * (1 - fy) + bottom * fy);
                }
            }
            return result;
        }

        private HashSet<int> ResizedTileKeys(TexturePaintLayer layer, int width, int height)
        {
            var keys = new HashSet<int>(); int newColumns = (width + TileSize - 1) / TileSize;
            foreach (int key in layer.Tiles.Keys)
            {
                int x0, y0, x1, y1; GetTileBounds(key, out x0, out y0, out x1, out y1);
                int left = Math.Max(0, (int)Math.Floor((x0 - 1) * (double)width / Width));
                int right = Math.Min(width - 1, (int)Math.Ceiling((x1 + 1) * (double)width / Width));
                int top = Math.Max(0, (int)Math.Floor((y0 - 1) * (double)height / Height));
                int bottom = Math.Min(height - 1, (int)Math.Ceiling((y1 + 1) * (double)height / Height));
                for (int ty = top / TileSize; ty <= bottom / TileSize; ty++)
                    for (int tx = left / TileSize; tx <= right / TileSize; tx++) keys.Add(ty * newColumns + tx);
            }
            return keys;
        }

        private TexturePaintLayer ResizeLayer(TexturePaintLayer layer, int width, int height)
        {
            var result = new TexturePaintLayer(layer.Name) { Visible = layer.Visible, Locked = layer.Locked, Imported = layer.Imported, Baked = layer.Baked, Opacity = layer.Opacity, Saturation = layer.Saturation, Hue = layer.Hue, LockTransparency = layer.LockTransparency, Blend = layer.Blend, Brightness = layer.Brightness, Contrast = layer.Contrast, IsOriginal = layer.IsOriginal, IsMask = layer.IsMask, MaskInverted = layer.MaskInverted, ClipToBelow = layer.ClipToBelow }; // By Claude (0.50.109): masks and clipping
            result.SkinSource = layer.SkinSource;
            result.IsNativeSkinLayer = layer.IsNativeSkinLayer;
            result.LinearSkinBlend = layer.LinearSkinBlend;
            result.LinkGroupId = layer.LinkGroupId; result.LinkGroupNumber = layer.LinkGroupNumber;
            int newColumns = (width + TileSize - 1) / TileSize;
            foreach (int key in ResizedTileKeys(layer, width, height))
            {
                byte[] tile = new byte[TileBytes]; bool content = false;
                int left = key % newColumns * TileSize, top = key / newColumns * TileSize;
                for (int y = top; y < Math.Min(top + TileSize, height); y++)
                    for (int x = left; x < Math.Min(left + TileSize, width); x++)
                    {
                        int x0, x1, y0, y1; float fx, fy;
                        ResizeTaps(x, width, Width, out x0, out x1, out fx); ResizeTaps(y, height, Height, out y0, out y1, out fy);
                        int local = ((y % TileSize) * TileSize + x % TileSize) * 8;
                        for (int channel = 0; channel < 4; channel++)
                        {
                            float amount = 0, value = 0;
                            AccumulateTap(layer, x0, y0, channel, (1 - fx) * (1 - fy), ref amount, ref value);
                            AccumulateTap(layer, x1, y0, channel, fx * (1 - fy), ref amount, ref value);
                            AccumulateTap(layer, x0, y1, channel, (1 - fx) * fy, ref amount, ref value);
                            AccumulateTap(layer, x1, y1, channel, fx * fy, ref amount, ref value);
                            byte coverage = RoundByte(amount);
                            if (coverage == 0) continue;
                            tile[local + channel] = RoundByte(value / amount); tile[local + channel + 4] = coverage; content = true;
                        }
                    }
                if (content) result.Tiles.Add(key, tile);
            }
            return result;
        }

        private void AccumulateTap(TexturePaintLayer layer, int x, int y, int channel, float weight, ref float amount, ref float value)
        {
            byte[] tile; if (!layer.Tiles.TryGetValue(y / TileSize * columns + x / TileSize, out tile)) return;
            int at = ((y % TileSize) * TileSize + x % TileSize) * 8 + channel;
            float coverage = tile[at + 4] * weight; amount += coverage; value += coverage * tile[at];
        }

        private static void ResizeTaps(int pixel, int destination, int source, out int first, out int second, out float mix)
        {
            float coordinate = (pixel + .5f) * source / destination - .5f;
            int floor = (int)Math.Floor(coordinate); mix = coordinate - floor;
            first = Math.Max(0, Math.Min(source - 1, floor)); second = Math.Max(0, Math.Min(source - 1, floor + 1));
        }
    }
}
